// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
namespace ContextIndex.Engine.Scheduling;

/// <summary>What the journal tells about a run before it starts; null: unknown.</summary>
public sealed record RunEstimate
{
    /// <summary>Documents of the last completed run.</summary>
    public long? Documents { get; init; }

    /// <summary>Duration of the last completed run.</summary>
    public TimeSpan? Duration { get; init; }
}

/// <summary>A run the scheduler wants to start.</summary>
/// <param name="Collection">The collection.</param>
/// <param name="Ticket">The run (<see cref="RunQueued"/>).</param>
/// <param name="Trigger">Why it is wanted.</param>
/// <param name="Estimate">How large it may be. Downloads and paid calls are known only to the host.</param>
public sealed record RunProposal(CollectionRef Collection, long Ticket, RunTrigger Trigger, RunEstimate Estimate)
{
    /// <summary>
    /// When the run became wanted. It stays over retries and repeated questions; after a restart of the scheduler it counts anew. A run
    /// that waited behind another one has the time it was wanted, not the time the other one ended.
    /// </summary>
    public DateTimeOffset? DueSince { get; init; }

    /// <summary>
    /// When the latest reason for this run came up, for example a folder change that joined the waiting run. When it is not after
    /// <see cref="CompletedRunStartedAt"/>, a run that started later has completed since, and may have done this work already.
    /// </summary>
    public DateTimeOffset? LastDueAt { get; init; }

    /// <summary>
    /// The stamp <see cref="CollectionSchedule.ChangeProbe"/> returned for the latest reason; null: that reason came without a stamp
    /// (no probe, a probe that failed, or for example a folder change). Equal to <see cref="CompletedStamp"/>: the last completed run
    /// has that content, so the probe tells of nothing new.
    /// </summary>
    public ChangeStamp? DueStamp { get; init; }

    /// <summary>The stamp of the last completed run (<see cref="ScheduleState.ChangeStamp"/>), when the question is asked; null: none.</summary>
    public ChangeStamp? CompletedStamp { get; init; }

    /// <summary>When the last completed run started, when the question is asked; null: none is known.</summary>
    public DateTimeOffset? CompletedRunStartedAt { get; init; }
}

/// <summary>The answer to a <see cref="RunProposal"/>.</summary>
public sealed record ConsentDecision
{
    private ConsentDecision(bool isApproved, TimeSpan? askAgainAfter)
    {
        IsApproved = isApproved;
        AskAgainAfter = askAgainAfter;
    }

    /// <summary>The run may start. The approval covers its further attempts, until the scheduler stops.</summary>
    public static ConsentDecision Approved { get; } = new(true, null);

    /// <summary>Whether the run may start.</summary>
    public bool IsApproved { get; }

    /// <summary>When the same run is proposed again; null: it is given up, and the next change or rescan proposes a new one.</summary>
    public TimeSpan? AskAgainAfter { get; }

    /// <summary>The run may not start.</summary>
    public static ConsentDecision Declined(TimeSpan? askAgainAfter = null)
    {
        if (askAgainAfter is { } delay)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(delay, TimeSpan.Zero, nameof(askAgainAfter));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(delay, TimeSpan.FromDays(365), nameof(askAgainAfter));
        }
        return new ConsentDecision(false, askAgainAfter);
    }
}

/// <summary>
/// Host port that approves the runs the scheduler wants to start by itself. A run the host asked for (<see cref="RunTrigger.Manual"/>) is
/// not proposed. An open question takes no place of a run.
/// </summary>
public interface IRunConsent
{
    /// <summary>Answers a proposal; may wait for the user. An exception counts as declined, and the run is proposed again later.</summary>
    ValueTask<ConsentDecision> RequestAsync(RunProposal proposal, CancellationToken cancellationToken = default);
}

/// <summary>Ready-made answers.</summary>
public static class RunConsent
{
    /// <summary>Approves every run.</summary>
    public static IRunConsent Approve { get; } = new Fixed(ConsentDecision.Approved);

    /// <summary>Declines every run: only runs the host asks for start.</summary>
    public static IRunConsent Refuse { get; } = new Fixed(ConsentDecision.Declined());

    private sealed class Fixed(ConsentDecision decision) : IRunConsent
    {
        public ValueTask<ConsentDecision> RequestAsync(RunProposal proposal, CancellationToken cancellationToken = default) => new(decision);
    }
}
