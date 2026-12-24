// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Runs;

/// <summary>What the work of a run reports: counts and stage times. Thread-safe.</summary>
public sealed class IndexRunContext
{
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly SortedDictionary<EngineStage, (TimeSpan Busy, long Count)> _stages = [];
    private RunCounts _counts = RunCounts.Empty;

    internal IndexRunContext(Guid runId, TimeProvider time, IndexRunReporter? progress = null)
    {
        RunId = runId;
        _time = time;
        Progress = progress;
    }

    /// <summary>Id of the run in the journal.</summary>
    public Guid RunId { get; }

    /// <summary>
    /// Shows the run while it works (<see cref="IndexRunMonitor"/>); null when nobody watches. <see cref="Measure"/> and <see cref="Counts"/> report to
    /// it. Work of the application adds what they cannot know: the totals, and which device works. The runner reports the end.
    /// </summary>
    public IndexRunReporter? Progress { get; }

    /// <summary>The counts so far; they are recorded also when the run fails or is cancelled.</summary>
    public RunCounts Counts
    {
        get => Volatile.Read(ref _counts);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            Volatile.Write(ref _counts, value);
            Progress?.SetCounts(value);
        }
    }

    /// <summary>
    /// Measures one piece of a stage until the result is disposed. Pieces add up to one summary per stage, also when they run in
    /// parallel.
    /// </summary>
    public StageMeasurement Measure(EngineStage stage) => new(this, stage, _time.GetTimestamp(), showsWorker: true, showsCount: true);

    /// <summary>As <see cref="Measure"/>, for a piece whose progress is reported elsewhere, wholly or in part.</summary>
    internal StageMeasurement MeasureTime(EngineStage stage, bool showsWorker) => new(this, stage, _time.GetTimestamp(), showsWorker, showsCount: false);

    internal void Add(EngineStage stage, long started, long count)
    {
        var elapsed = _time.GetElapsedTime(started);
        lock (_gate)
        {
            var (busy, total) = _stages.GetValueOrDefault(stage);
            _stages[stage] = (busy + elapsed, total + count);
        }
    }

    internal IReadOnlyList<RunStage> Summarize()
    {
        lock (_gate)
        {
            return [.. _stages.Select(stage => new RunStage(stage.Key, stage.Value.Busy, stage.Value.Count, StageProgress.UnitOf(stage.Key)))];
        }
    }
}

/// <summary>A running measurement of <see cref="IndexRunContext.Measure"/>.</summary>
public sealed class StageMeasurement : IDisposable
{
    private readonly IndexRunContext _context;
    private readonly EngineStage _stage;
    private readonly long _started;
    private readonly IndexRunReporter? _worker;
    private readonly IndexRunReporter? _counter;
    private int _disposed;

    internal StageMeasurement(IndexRunContext context, EngineStage stage, long started, bool showsWorker, bool showsCount)
    {
        _context = context;
        _stage = stage;
        _started = started;
        _worker = showsWorker ? context.Progress : null;
        _counter = showsCount ? context.Progress : null;
        _worker?.Enter(stage);
    }

    /// <summary>What this piece processed: documents for Parse, Facts and Write, chunks for Chunk and Embed.</summary>
    public long Count { get; set; }

    /// <summary>Ends the measurement and adds it to the run.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _context.Add(_stage, _started, Count);
            _counter?.Advance(_stage, Math.Max(0, Count));
            _worker?.Leave(_stage);
        }
    }
}
