// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Runs;

/// <summary>
/// Receives the progress of one run for its <see cref="IndexRunMonitor"/>. Thread-safe. A report allocates nothing, except the first one of a device.
/// Reports after <see cref="End"/> change nothing.
/// </summary>
public sealed class IndexRunReporter
{
    private readonly Lock _gate = new();
    private readonly Guid _runId;
    private readonly string _collectionId;
    private readonly StageSlot[] _stages = new StageSlot[Enum.GetValues<EngineStage>().Length];
    private readonly List<DeviceSlot> _devices = [];

    private RunProgressState _state = RunProgressState.Working;
    private EngineStage? _stage;
    private Guid? _sourceId;
    private int _sourceNumber;
    private int _sourceCount;
    private RunCounts _counts = RunCounts.Empty;
    private bool _paused;
    private readonly TimeProvider _time;

    // The time of all pauses that ended, and the beginning of the one that lasts.
    private TimeSpan _pauses;
    private long _pausedAt;

    // Null: something has changed since the last one.
    private IndexRunSnapshot? _snapshot;

    internal IndexRunReporter(Guid runId, string collectionId, TimeProvider time)
    {
        _time = time;
        _runId = runId;
        _collectionId = collectionId;
    }

    internal bool IsEnded
    {
        get
        {
            lock (_gate)
            {
                return HasEnded;
            }
        }
    }

    private bool HasEnded => _state != RunProgressState.Working;

    /// <summary>Says that a stage belongs to the run, so that it is shown before it starts.</summary>
    public void Expect(EngineStage stage)
    {
        var index = IndexOf(stage);
        lock (_gate)
        {
            if (!HasEnded && !_stages[index].IsPart)
            {
                _stages[index].IsPart = true;
                _snapshot = null;
            }
        }
    }

    /// <summary>A stage starts, or goes on.</summary>
    public void BeginStage(EngineStage stage)
    {
        var index = IndexOf(stage);
        lock (_gate)
        {
            if (!HasEnded)
            {
                Begin(index);
            }
        }
    }

    /// <summary>A piece of work of a stage starts. The stage starts with its first one.</summary>
    /// <param name="stage">The stage.</param>
    /// <param name="deviceId">The device that does it; null: none, or it is not known.</param>
    public void Enter(EngineStage stage, string? deviceId = null)
    {
        var index = IndexOf(stage);
        lock (_gate)
        {
            if (HasEnded)
            {
                return;
            }
            Begin(index);
            _stages[index].Workers++;
            if (deviceId is not null)
            {
                DeviceOf(deviceId).Workers++;
            }
        }
    }

    /// <summary>A piece of work ended, whatever came of it. Call it once for every <see cref="Enter"/>, with the same values.</summary>
    public void Leave(EngineStage stage, string? deviceId = null)
    {
        var index = IndexOf(stage);
        lock (_gate)
        {
            if (HasEnded)
            {
                return;
            }
            _stages[index].Workers = Math.Max(0, _stages[index].Workers - 1);
            if (deviceId is not null)
            {
                var device = DeviceOf(deviceId);
                device.Workers = Math.Max(0, device.Workers - 1);
            }
            _snapshot = null;
        }
    }

    /// <summary>More units of a stage are done. To correct the number, for example downwards, use <see cref="Recount"/>.</summary>
    public void Advance(EngineStage stage, long count = 1)
    {
        var index = IndexOf(stage);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        lock (_gate)
        {
            if (!HasEnded && count > 0)
            {
                _stages[index].IsPart = true;
                Start(index);
                _stages[index].Done += count;
                _stages[index].Worked += count;
                Measure(index);
                _snapshot = null;
            }
        }
    }

    /// <summary>
    /// Corrects how many units of a stage are done: sets the number, also to a lower one, for example when documents that were counted are read
    /// again or are left out after all. Normal progress is reported with <see cref="Advance"/>, which only counts up. It does not start the stage
    /// and does not count as work: <see cref="StageProgress.UnitsPerSecond"/> still comes from <see cref="Advance"/> alone. Reports of parallel
    /// work must not arrive after it with units that it has counted already.
    /// </summary>
    /// <param name="stage">The stage; it belongs to the run from then on.</param>
    /// <param name="done">The units that are done now.</param>
    public void Recount(EngineStage stage, long done)
    {
        var index = IndexOf(stage);
        ArgumentOutOfRangeException.ThrowIfNegative(done);
        lock (_gate)
        {
            if (!HasEnded)
            {
                _stages[index].IsPart = true;
                _stages[index].Done = done;
                _snapshot = null;
            }
        }
    }

    /// <summary>How many units a stage has.</summary>
    /// <param name="stage">The stage.</param>
    /// <param name="total">The units; null: not known.</param>
    /// <param name="isFinal">False when more can come.</param>
    public void SetTotal(EngineStage stage, long? total, bool isFinal = true)
    {
        var index = IndexOf(stage);
        ArgumentOutOfRangeException.ThrowIfNegative(total ?? 0, nameof(total));
        lock (_gate)
        {
            if (!HasEnded)
            {
                _stages[index].IsPart = true;
                _stages[index].Total = total;
                _stages[index].IsTotalFinal = isFinal && total is not null;
                _snapshot = null;
            }
        }
    }

    /// <summary>A stage ended. Without this call it ends with the run.</summary>
    /// <param name="stage">The stage; nothing happens when it does not belong to the run.</param>
    /// <param name="state"><see cref="RunProgressState.Completed"/>, <see cref="RunProgressState.Failed"/> or <see cref="RunProgressState.Cancelled"/>.</param>
    public void EndStage(EngineStage stage, RunProgressState state)
    {
        var index = IndexOf(stage);
        ThrowIfNoEnd(state);
        if (state == RunProgressState.Skipped)
        {
            throw new ArgumentOutOfRangeException(nameof(state), state, "Only a whole run is skipped.");
        }
        lock (_gate)
        {
            if (!HasEnded && _stages[index].IsPart)
            {
                _stages[index].State = state;
                _snapshot = null;
            }
        }
    }

    /// <summary>The run waits because of the resource budget, or goes on.</summary>
    public void SetPaused(bool isPaused)
    {
        lock (_gate)
        {
            if (!HasEnded && _paused != isPaused)
            {
                if (isPaused)
                {
                    _pausedAt = _time.GetTimestamp();
                }
                else
                {
                    _pauses += _time.GetElapsedTime(_pausedAt);
                }
                _paused = isPaused;
                _snapshot = null;
            }
        }
    }

    /// <summary>The run goes on with a source.</summary>
    /// <param name="sourceId">The source.</param>
    /// <param name="number">Its number in the run, from 1.</param>
    /// <param name="count">How many sources the run has.</param>
    public void SetSource(Guid sourceId, int number, int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, number);
        lock (_gate)
        {
            if (!HasEnded)
            {
                (_sourceId, _sourceNumber, _sourceCount) = (sourceId, number, count);
                _snapshot = null;
            }
        }
    }

    /// <summary>
    /// What was committed so far (<see cref="IndexRunSnapshot.Counts"/>). A number lower than the one reported before is kept at the higher one,
    /// for example when reports of parallel work arrive out of order: what a monitor shows never goes backwards.
    /// </summary>
    public void SetCounts(RunCounts counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        lock (_gate)
        {
            if (!HasEnded)
            {
                // A new object only for a report that would go back: the usual one allocates nothing.
                _counts = counts.Skipped >= _counts.Skipped && counts.Unchanged >= _counts.Unchanged && counts.Reindexed >= _counts.Reindexed
                    && counts.Added >= _counts.Added && counts.Changed >= _counts.Changed
                    && counts.Removed >= _counts.Removed && counts.Rejected >= _counts.Rejected
                    && counts.PassagesWritten >= _counts.PassagesWritten
                    ? counts
                    : new RunCounts
                    {
                        Skipped = Math.Max(_counts.Skipped, counts.Skipped),
                        Unchanged = Math.Max(_counts.Unchanged, counts.Unchanged),
                        Reindexed = Math.Max(_counts.Reindexed, counts.Reindexed),
                        Added = Math.Max(_counts.Added, counts.Added),
                        Changed = Math.Max(_counts.Changed, counts.Changed),
                        Removed = Math.Max(_counts.Removed, counts.Removed),
                        Rejected = Math.Max(_counts.Rejected, counts.Rejected),
                        PassagesWritten = Math.Max(_counts.PassagesWritten, counts.PassagesWritten),
                    };
                _snapshot = null;
            }
        }
    }

    /// <summary>What became of a device.</summary>
    public void SetDeviceState(string deviceId, EmbeddingDeviceState state)
    {
        ArgumentNullException.ThrowIfNull(deviceId);
        lock (_gate)
        {
            if (!HasEnded)
            {
                DeviceOf(deviceId).State = state;
                _snapshot = null;
            }
        }
    }

    /// <summary>A device computed more vectors. The stage is reported with <see cref="Advance"/>, when they are stored.</summary>
    public void AdvanceDevice(string deviceId, long count = 1)
    {
        ArgumentNullException.ThrowIfNull(deviceId);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        lock (_gate)
        {
            if (!HasEnded)
            {
                DeviceOf(deviceId).Done += count;
                _snapshot = null;
            }
        }
    }

    /// <summary>
    /// The run ended; the monitor is free for the next one. A stage that still worked ends the same way. One that never started is completed in a
    /// completed run, because there was nothing to do, and stays waiting in any other.
    /// </summary>
    /// <param name="state">
    /// <see cref="RunProgressState.Completed"/>, <see cref="RunProgressState.Failed"/>, <see cref="RunProgressState.Cancelled"/> or
    /// <see cref="RunProgressState.Skipped"/>.
    /// </param>
    public void End(RunProgressState state)
    {
        ThrowIfNoEnd(state);
        lock (_gate)
        {
            if (HasEnded)
            {
                return;
            }
            foreach (ref var stage in _stages.AsSpan())
            {
                stage.Workers = 0;
                if (stage.State == RunProgressState.Working || (stage.State == RunProgressState.Waiting && state == RunProgressState.Completed))
                {
                    stage.State = state;
                }
            }
            foreach (var device in _devices)
            {
                device.Workers = 0;
            }
            _paused = false;
            _state = state;
            _snapshot = null;
        }
    }

    internal IndexRunSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return _snapshot ??= new IndexRunSnapshot
            {
                RunId = _runId,
                CollectionId = _collectionId,
                State = Shown(_state),
                Stage = _stage,
                SourceId = _sourceId,
                SourceNumber = _sourceNumber,
                SourceCount = _sourceCount,
                Counts = _counts,
                Stages = Array.AsReadOnly(ReadStages()),
                Devices = _devices.ConvertAll(device => new DeviceProgress(device.Id, device.State, device.Done, device.Workers)).AsReadOnly(),
            };
        }
    }

    private StageProgress[] ReadStages()
    {
        var stages = new List<StageProgress>(_stages.Length);
        for (var i = 0; i < _stages.Length; i++)
        {
            if (_stages[i] is { IsPart: true } stage)
            {
                var left = stage.Total is { } all && stage.IsTotalFinal && Shown(stage.State) == RunProgressState.Working && stage.Rate is > 0
                    ? Math.Max(0, all - stage.Done) / stage.Rate.Value
                    : (double?)null;
                stages.Add(new StageProgress(
                    (EngineStage)i, Shown(stage.State), stage.Done, stage.Total is { } total ? Math.Max(total, stage.Done) : null, stage.IsTotalFinal, stage.Workers)
                {
                    UnitsPerSecond = stage.Rate,
                    TimeLeft = left is { } seconds && seconds < TimeSpan.MaxValue.TotalSeconds / 2 ? TimeSpan.FromSeconds(seconds) : null,
                });
            }
        }
        return [.. stages];
    }

    private RunProgressState Shown(RunProgressState state) => _paused && state == RunProgressState.Working ? RunProgressState.Paused : state;

    private void Start(int index)
    {
        if (_stages[index].Started is null)
        {
            _stages[index].Started = _time.GetTimestamp();
            _stages[index].PausesBefore = _pauses;
        }
    }

    private void Measure(int index)
    {
        ref var stage = ref _stages[index];
        var seconds = (_time.GetElapsedTime(stage.Started!.Value) - (_pauses - stage.PausesBefore)).TotalSeconds;
        // A batch that had started is finished during a pause: its time is not measured.
        if (!_paused && seconds > 0)
        {
            stage.Rate = stage.Worked / seconds;
        }
    }

    private void Begin(int index)
    {
        Start(index);
        _stages[index].IsPart = true;
        _stages[index].State = RunProgressState.Working;
        _stage = (EngineStage)index;
        _snapshot = null;
    }

    private DeviceSlot DeviceOf(string deviceId)
    {
        // A run has a handful of devices: a list keeps their order and needs no hash.
        foreach (var device in _devices)
        {
            if (string.Equals(device.Id, deviceId, StringComparison.Ordinal))
            {
                return device;
            }
        }
        var added = new DeviceSlot(deviceId);
        _devices.Add(added);
        return added;
    }

    private int IndexOf(EngineStage stage)
    {
        var index = (int)stage;
        ArgumentOutOfRangeException.ThrowIfNegative(index, nameof(stage));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _stages.Length, nameof(stage));
        return index;
    }

    private static void ThrowIfNoEnd(RunProgressState state)
    {
        if (state is not (RunProgressState.Completed or RunProgressState.Failed or RunProgressState.Cancelled or RunProgressState.Skipped))
        {
            throw new ArgumentOutOfRangeException(nameof(state), state, "Only Completed, Failed, Cancelled and Skipped are an end.");
        }
    }

    private struct StageSlot
    {
        public bool IsPart;
        public RunProgressState State;
        public long Done;

        // What Advance added: Done can be corrected, the rate is that of the work.
        public long Worked;
        public long? Total;
        public bool IsTotalFinal;
        public int Workers;
        public long? Started;
        public TimeSpan PausesBefore;
        public double? Rate;
    }

    private sealed class DeviceSlot(string id)
    {
        public string Id { get; } = id;

        public EmbeddingDeviceState State { get; set; }

        public long Done { get; set; }

        public int Workers { get; set; }
    }
}
