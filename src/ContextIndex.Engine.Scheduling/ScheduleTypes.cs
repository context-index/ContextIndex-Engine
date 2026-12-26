// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling.Watching;

namespace ContextIndex.Engine.Scheduling;

/// <summary>A collection and, when the engine works on a store set, the store that holds it.</summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="StoreId">Its store (<see cref="CollectionSpec.StoreId"/>); null with a single store.</param>
public readonly record struct CollectionRef(string CollectionId, string? StoreId = null)
{
    /// <summary>The reference to a collection of the engine.</summary>
    public static CollectionRef Of(CollectionSpec collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        return new CollectionRef(collection.Id, collection.StoreId);
    }
}

/// <summary>Why a run is wanted.</summary>
public enum RunTrigger
{
    /// <summary>The host asked for it (<see cref="RunScheduler.RequestRun"/>).</summary>
    Manual,

    /// <summary>
    /// Something changed: in a watched folder, or the host said so (<see cref="RunScheduler.NotifyChanged"/>,
    /// <see cref="CollectionSchedule.ChangeProbe"/>).
    /// </summary>
    Change,

    /// <summary>The rescan interval is over.</summary>
    Rescan,

    /// <summary>The scheduler started, or the watched folders were replaced: changes may have been missed.</summary>
    Startup,

    /// <summary>An earlier run was interrupted by the end of its process.</summary>
    Resume,
}

/// <summary>Which of several waiting runs starts first. A run that waits long rises (<see cref="SchedulerOptions.AgingInterval"/>).</summary>
public enum RunPriority
{
    /// <summary>After everything else.</summary>
    Low,

    /// <summary>The default of automatic runs.</summary>
    Normal,

    /// <summary>The default of runs the host asks for.</summary>
    High,
}

/// <summary>How one attempt of a run ended.</summary>
public enum RunOutcome
{
    /// <summary>The run completed.</summary>
    Completed,

    /// <summary>
    /// The run failed, or a source could not be reached. It is tried again when <see cref="RunEnded.NextAttemptAt"/> is set.
    /// </summary>
    Failed,

    /// <summary>Another run writes to the collection (<see cref="IWriteLease"/>); it is tried again.</summary>
    Busy,

    /// <summary>The host did not approve it (<see cref="IRunConsent"/>).</summary>
    Declined,

    /// <summary>It was stopped by a pause or a condition and continues later.</summary>
    Paused,

    /// <summary>It was cancelled and is not tried again.</summary>
    Cancelled,

    /// <summary>The scheduler stopped. With a durable <see cref="IScheduleStore"/> the run is wanted again at the next start.</summary>
    Stopped,
}

/// <summary>When the runs of a collection start.</summary>
/// <param name="Collection">The collection.</param>
public sealed record CollectionSchedule(CollectionRef Collection)
{
    /// <summary>Folders whose changes start a run. A watched collection also runs when the scheduler starts.</summary>
    public IReadOnlyList<WatchFolder> WatchedFolders { get; init; } = [];

    /// <summary>
    /// How long after the end of a run the next one starts without any change; null: never. While a folder cannot be watched
    /// reliably, <see cref="SchedulerOptions.UnwatchedRescanInterval"/> applies when it is shorter.
    /// </summary>
    public TimeSpan? RescanInterval { get; init; }

    /// <summary>
    /// Count <see cref="RescanInterval"/> from the start of the last run instead of from its end (the default). A run that takes longer
    /// than the interval is then followed by the next one at once.
    /// </summary>
    public bool RescanFromRunStart { get; init; }

    /// <summary>
    /// Tells whether the content of the collection changed, for sources the scheduler cannot watch, such as a database. It is asked at
    /// the start of the scheduler, before every rescan, every <see cref="ProbeInterval"/> and before every run; null: none. While the
    /// stamp is the one of the last completed run, no rescan starts and a watched folder is not read at the start; nothing is proposed to
    /// <see cref="IRunConsent"/>, and a rescan or start that is skipped publishes <see cref="RunSkippedUnchanged"/>. Requests, folder
    /// changes, <see cref="RunAtStart"/> and unfinished runs do not depend on it.
    /// </summary>
    public IChangeProbe? ChangeProbe { get; init; }

    /// <summary>
    /// How often <see cref="ChangeProbe"/> is asked between runs; null: only at the start and before rescans and runs. A new stamp counts
    /// as a change, like one in a watched folder. Not asked while a run of the collection works.
    /// </summary>
    public TimeSpan? ProbeInterval { get; init; }

    /// <summary>
    /// Save the stamp that <see cref="ChangeProbe"/> returns after a completed run, instead of the one read before it (the default). For a
    /// source that a run itself writes to, such as a database that also holds the index: the earlier stamp would be old at once, and every
    /// run would lead to the next. The price: the probe cannot tell a change of someone else during the run from a write of the run, so
    /// such a change is only noticed through <see cref="RunScheduler.NotifyChanged"/>, a watched folder or a later change. A probe that
    /// throws after the run leaves the earlier stamp.
    /// </summary>
    public bool ReadStampAfterRun { get; init; }

    /// <summary>
    /// Asked when an attempt returns a result that counts as failed, for example because one source could not be reached: true counts it
    /// as completed, so it is not tried again. <see cref="RunEnded.ReasonCode"/> then still has the code. Null (the default): no result
    /// is accepted. Not asked when the executor throws, or for a busy or cancelled run. Called on a thread-pool thread; after an exception
    /// the run stays failed and <see cref="SchedulerPortFailed"/> is published.
    /// </summary>
    public Func<IndexRunResult, bool>? AcceptPartialResult { get; init; }

    /// <summary>Run when the scheduler starts, also without watched folders.</summary>
    public bool RunAtStart { get; init; }

    /// <summary>Priority of the automatic runs.</summary>
    public RunPriority Priority { get; init; } = RunPriority.Normal;

    /// <summary>A lane with its own limit (<see cref="SchedulerOptions.Lanes"/>); null: only the shared limit.</summary>
    public string? Lane { get; init; }

    /// <summary>A schedule that watches every <see cref="FileSource"/> of the collection.</summary>
    public static CollectionSchedule Watch(CollectionSpec collection, TimeSpan? rescanInterval = null)
    {
        ArgumentNullException.ThrowIfNull(collection);
        return new CollectionSchedule(CollectionRef.Of(collection))
        {
            WatchedFolders = [.. collection.Sources.OfType<FileSource>().Select(WatchFolder.Of)],
            RescanInterval = rescanInterval,
        };
    }
}

/// <summary>
/// A value of the host that changes when the content of a collection changes, such as a row version or a hash. The scheduler only compares
/// it for equality (ordinal) and saves it (<see cref="ScheduleState.ChangeStamp"/>), so it should hold no text or path of a document.
/// </summary>
public sealed record ChangeStamp
{
    /// <summary>Creates a stamp.</summary>
    /// <param name="value">Not empty.</param>
    public ChangeStamp(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        Value = value;
    }

    /// <summary>The value of the host.</summary>
    public string Value { get; }
}

/// <summary>Host port that reads the current <see cref="ChangeStamp"/> of a collection (<see cref="CollectionSchedule.ChangeProbe"/>).</summary>
public interface IChangeProbe
{
    /// <summary>
    /// The stamp of the content as it is now. It should be cheap. Called on a thread-pool thread. After an exception a due run starts
    /// anyway, a poll does nothing, and <see cref="SchedulerPortFailed"/> is published.
    /// </summary>
    ValueTask<ChangeStamp> ReadAsync(CollectionRef collection, CancellationToken cancellationToken = default);
}

/// <summary>Options of <see cref="RunScheduler.RequestRun"/>.</summary>
public sealed record RunRequestOptions
{
    /// <summary>Priority of the run.</summary>
    public RunPriority Priority { get; init; } = RunPriority.High;

    /// <summary>Read every document again (<see cref="IndexRunOptions.IgnoreChangeTokens"/>).</summary>
    public bool Repair { get; init; }

    /// <summary>Run also while a condition (<see cref="IRunCondition"/>) holds runs back, for example on battery.</summary>
    public bool IgnoreConditions { get; init; }
}

/// <summary>Growing delays between attempts: the first delay, then twice as long each time up to the longest.</summary>
/// <param name="Initial">The first delay.</param>
/// <param name="Maximum">The longest delay.</param>
public sealed record RetryDelays(TimeSpan Initial, TimeSpan Maximum)
{
    /// <summary>The delay after this many attempts in a row without success, from 1.</summary>
    public TimeSpan After(int attempts)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempts, 1);
        var delay = Initial;
        for (var attempt = 1; attempt < attempts && delay < Maximum; attempt++)
        {
            delay = delay > Maximum / 2 ? Maximum : delay * 2;
        }
        return delay < Maximum ? delay : Maximum;
    }

    internal void Validate(string name)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Initial, TimeSpan.Zero, name);
        ArgumentOutOfRangeException.ThrowIfLessThan(Maximum, Initial, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Maximum, TimeSpan.FromDays(365), name);
    }
}
