// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Runs;

namespace ContextIndex.Engine.Embeddings;

/// <summary>
/// One run of an <see cref="EmbeddingDispatcher"/>. A single loop (<see cref="LoopAsync"/>) owns all state, so there is no lock: everything that
/// takes time (reading, a batch, waiting for the pool or the budget) runs beside it and posts what came of it to the inbox. There is at most one
/// reader, one wait for the pool and one for the budget, and one task per running batch, so the inbox stays small.
/// </summary>
internal sealed class EmbeddingDispatcherRun : IAsyncDisposable
{
    /// <summary>The batch size without one in the plan: 32 passages of 256 tokens fill an inference of the ONNX provider.</summary>
    internal const int DefaultBatchTexts = 32;

    private const int MaxBatchTexts = 1_000;

    /// <summary>
    /// How long the source may take before a batch that is not full starts as it is. The source could be waiting for the results of its texts.
    /// </summary>
    internal static readonly TimeSpan FillTime = TimeSpan.FromMilliseconds(100);

    /// <summary>How long a scheduler can hold a batch.</summary>
    internal static readonly TimeSpan HoldTime = TimeSpan.FromSeconds(2);

    /// <summary>A scheduler is not asked for a repeat more often than this while nothing changes.</summary>
    internal static readonly TimeSpan ShortestRepeatWait = TimeSpan.FromMilliseconds(10);

    private static readonly TimeSpan ShortestWait = TimeSpan.FromMilliseconds(1);
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);

    private readonly IEmbeddingPool _pool;
    private readonly IEmbeddingScheduler _scheduler;

    /// <summary>The scheduler, when it is the one of the engine that measures: it knows more about a hold and a batch than the contract can say.</summary>
    private readonly FastDeviceRun? _measuring;

    private readonly EmbeddingDispatcherOptions _options;
    private readonly IAsyncEnumerable<EmbeddingWork> _work;
    private readonly TimeProvider _time;
    private readonly long _origin;

    private readonly CancellationTokenSource _stop;
    private readonly Channel<Action> _inbox = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<EmbeddedWork[]> _results =
        Channel.CreateUnbounded<EmbeddedWork[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly Task _loop;

    // Owned by the loop from here on. First what comes from the plan (UsePlan).
    private int _batchTexts;
    private long _maxTexts;
    private bool _repeats;

    /// <summary>Those of the plan, then those that stood in for them or were in an earlier plan.</summary>
    private Device[] _devices = [];

    private readonly LinkedList<EmbeddingWork> _waiting = new();
    private readonly List<Attempt> _attempts = [];
    private readonly HashSet<EmbeddingSchedulerProblem> _reported = [];
    private int _openBatches;
    private long _untakenTexts;
    private EmbeddingException? _lastFailure;

    // The source. While _reading is set, the reader owns _source and _next.
    private IAsyncEnumerator<EmbeddingWork>? _source;
    private Task<bool>? _next;
    private Task _reader = Task.CompletedTask;
    private bool _reading;
    private bool _sourceIsSlow;
    private bool _ended;

    private Task _watcher = Task.CompletedTask;
    private bool _watching;
    private bool _final;

    private Task _asker = Task.CompletedTask;
    private bool _asking;
    private bool _granted;

    // The time of this turn of the loop: a hold that has not ended for the scheduler has not ended for the timer either.
    private TimeSpan _now;

    private bool _held;
    private int _holds;
    private TimeSpan? _heldSince;

    private ITimer? _timer;
    private TimeSpan? _armedFor;
    private TimeSpan? _repeatAt;

    public EmbeddingDispatcherRun(
        IEmbeddingPool pool, IEmbeddingScheduler scheduler, EmbeddingPoolPlan plan, EmbeddingDispatcherOptions options,
        IAsyncEnumerable<EmbeddingWork> work, CancellationToken cancellationToken)
    {
        _pool = pool;
        _options = options;
        _work = work;
        _time = options.TimeProvider;
        _origin = _time.GetTimestamp();
        UsePlan(plan);
        _measuring = (scheduler as FastDeviceScheduler)?.BeginRun(plan, _batchTexts, _time);
        _scheduler = _measuring ?? scheduler;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(LoopAsync, CancellationToken.None);
    }

    /// <summary>The run ended because it was cancelled. Valid when the results have ended.</summary>
    public bool WasCancelled { get; private set; }

    /// <summary>What each device did. Valid when the results have ended.</summary>
    public IReadOnlyList<EmbeddingDeviceWork> DeviceWork { get; private set; } = [];

    private TimeSpan Now => _time.GetElapsedTime(_origin);

    public IAsyncEnumerable<EmbeddedWork[]> ReadResultsAsync(CancellationToken cancellationToken) => _results.Reader.ReadAllAsync(cancellationToken);

    /// <summary>The caller is done with this many results, so as many texts can be read.</summary>
    public void Taken(int texts) => Post(() => _untakenTexts -= texts);

    /// <summary>The run goes on with another plan. After its end this does nothing.</summary>
    public void ChangePlan(EmbeddingPoolPlan plan) => Post(() =>
    {
        UsePlan(plan);
        _measuring?.ChangePlan(plan, _batchTexts);
        _held = false;
    });

    /// <summary>Takes over a plan. What is known about a device that was there before stays, above all that it failed.</summary>
    private void UsePlan(EmbeddingPoolPlan plan)
    {
        _batchTexts = Math.Clamp(plan.BatchTexts ?? DefaultBatchTexts, 1, MaxBatchTexts);
        _maxTexts = (long)_options.MaxWaitingBatches * _batchTexts;
        _repeats = plan.RepeatLastBatches;
        var planned = new List<Device>();
        foreach (var id in plan.Devices.Select(device => device.DeviceId).Distinct(StringComparer.Ordinal))
        {
            var device = Array.Find(_devices, known => known.Id == id) ?? new Device(id);
            device.MaxTexts = plan.MaxBatchTexts.TryGetValue(id, out var texts) ? Math.Clamp(texts, 1, _batchTexts) : _batchTexts;
            device.IsStandIn = false;
            device.WasPlanned = true;
            planned.Add(device);
        }
        var others = Array.FindAll(_devices, device => !planned.Contains(device));
        foreach (var device in others)
        {
            device.IsStandIn = true;
            if (!device.WasPlanned)
            {
                device.MaxTexts = _batchTexts;
            }
        }
        _devices = [.. planned, .. others];
    }

    /// <summary>Stops the run and waits until nothing of it is running any more.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await _loop;
        _stop.Dispose();
    }

    private void Post(Action message) => _inbox.Writer.TryWrite(message);

    /// <summary>Never throws: an error goes to the caller behind the finished results.</summary>
    private async Task LoopAsync()
    {
        Exception? error = null;
        try
        {
            _source = _work.GetAsyncEnumerator(_stop.Token);
            while (Advance())
            {
                await _inbox.Reader.WaitToReadAsync(_stop.Token);
                while (_inbox.Reader.TryRead(out var message))
                {
                    message();
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            WasCancelled = true;
        }
        catch (Exception exception)
        {
            error = exception;
        }
        try
        {
            await CloseAsync();
        }
        catch (Exception exception)
        {
            error ??= exception;
        }
        _results.Writer.TryComplete(error);
    }

    /// <summary>Starts everything that can start now. False: all work is done.</summary>
    private bool Advance()
    {
        _stop.Token.ThrowIfCancellationRequested();
        _now = Now;
        ReadDevices();
        if (!_watching && !_final)
        {
            _watching = true;
            _watcher = Task.Run(WatchPoolAsync, CancellationToken.None);
        }
        while (StartNextBatch())
        {
        }
        _repeatAt = null;
        if (_ended && _waiting.Count == 0)
        {
            if (_openBatches == 0)
            {
                return false;
            }
            while (_repeats && RepeatBatch())
            {
            }
        }
        _granted = false;
        if (_waiting.Count > 0 && _attempts.Count == 0 && _final && !Array.Exists(_devices, device => device.Places > 0))
        {
            ExceptionDispatchInfo.Throw(_lastFailure ?? Unavailable("NoDevice", null));
        }
        SetTimer();
        return true;
    }

    private void ReadDevices()
    {
        foreach (var device in _devices)
        {
            device.Executor = null;
            device.Places = 0;
        }
        var executors = _pool.Executors;
        if (!executors.Any(executor => Array.Exists(_devices, device => device is { IsStandIn: false, State: EmbeddingDeviceState.Active } && device.Id == executor.DeviceId)))
        {
            // None of the plan is there, for example because a limit forbids them all: the pool may have put another one in their place, or those of an
            // earlier plan are still there.
            _devices =
            [
                .. _devices,
                .. executors.Select(executor => executor.DeviceId).Distinct(StringComparer.Ordinal)
                    .Where(id => !Array.Exists(_devices, device => device.Id == id)).Select(id => new Device(id) { MaxTexts = _batchTexts, IsStandIn = true }),
            ];
        }
        else
        {
            executors = [.. executors.Where(executor => Array.Exists(_devices, device => !device.IsStandIn && device.Id == executor.DeviceId))];
        }
        foreach (var executor in executors)
        {
            // A device that failed stays out for this run, also when the pool opens it again: so a run cannot go on failing for ever.
            if (Array.Find(_devices, planned => planned.Id == executor.DeviceId) is { Executor: null, State: EmbeddingDeviceState.Active } device)
            {
                device.Executor = executor;
                device.Places = Math.Max(0, executor.MaxConcurrentBatches);
                device.WasThere = true;
            }
        }
    }

    private async Task WatchPoolAsync()
    {
        var more = false;
        Exception? error = null;
        try
        {
            more = await _pool.WaitForChangeAsync(_stop.Token);
        }
        catch (Exception exception)
        {
            error = exception;
        }
        Post(() =>
        {
            _watching = false;
            _final = !more;
            _held &= !more;
            if (error is not null)
            {
                // The devices that are there go on. Only when none is left, this is the reason.
                _lastFailure ??= AsEmbeddingException(error);
            }
        });
    }

    private void StartReading()
    {
        var room = _maxTexts - _waiting.Count - _untakenTexts;
        if (_reading || _ended || room <= 0)
        {
            return;
        }
        _reading = true;
        var count = (int)Math.Min(room, _batchTexts);
        var isKnownSlow = _sourceIsSlow;
        _reader = Task.Run(() => ReadAsync(count, isKnownSlow), CancellationToken.None);
    }

    /// <summary>
    /// Reads up to <paramref name="count"/> items; fewer at the end, or when the source needs longer than <see cref="FillTime"/>. It may come back
    /// without any, so that texts that wait already are not held up; only when the source is known to be slow does it wait for the first one.
    /// </summary>
    private async Task ReadAsync(int count, bool isKnownSlow)
    {
        var items = new List<EmbeddingWork>(count);
        bool ended = false, isSlow = false;
        Exception? error = null;
        using var filled = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        try
        {
            Task? fillTime = null;
            while (items.Count < count && !ended)
            {
                _next ??= _source!.MoveNextAsync().AsTask();
                if ((items.Count > 0 || !isKnownSlow) && !_next.IsCompleted)
                {
                    fillTime ??= Task.Delay(FillTime, _time, filled.Token);
                    if (await Task.WhenAny(_next, fillTime) == fillTime)
                    {
                        isSlow = true;
                        break;
                    }
                }
                ended = !await _next;
                _next = null;
                if (!ended)
                {
                    items.Add(_source!.Current is { Text: not null } item
                        ? item
                        : throw new InvalidOperationException("The work has an item without a text."));
                }
            }
        }
        catch (Exception exception)
        {
            error = exception;
        }
        await filled.CancelAsync();
        Post(() =>
        {
            _reading = false;
            if (error is not null)
            {
                ExceptionDispatchInfo.Throw(error);
            }
            _ended = ended;
            _sourceIsSlow = isSlow;
            foreach (var item in items)
            {
                _waiting.AddLast(item);
            }
        });
    }

    private bool StartNextBatch()
    {
        StartReading();
        var count = Math.Min(_waiting.Count, _batchTexts);
        // A smaller batch waits only while the reader is about to fill it.
        if (count == 0 || (count < _batchTexts && _reading && !_sourceIsSlow) || (_held && !HoldIsOver) || !MayRunAnother())
        {
            return false;
        }
        var free = Array.FindAll(_devices, device => device.IsFree);
        if (free.Length == 0 || !MayStart() || Choose(free, count) is not { } chosen)
        {
            return false;
        }
        var items = new EmbeddingWork[Math.Min(count, Math.Min(chosen.MaxTexts, _measuring?.MaxTexts(chosen.Id) ?? int.MaxValue))];
        for (var i = 0; i < items.Length; i++)
        {
            items[i] = _waiting.First!.Value;
            _waiting.RemoveFirst();
        }
        EndHold();
        _openBatches++;
        Start(chosen, new Batch(items));
        return true;
    }

    private TimeSpan HoldLimit => _measuring?.HoldTime ?? HoldTime;

    private bool HoldIsOver => _now - _heldSince >= HoldLimit;

    private bool MayRunAnother() => _attempts.Count < (_options.Budget.GetLimits(WorkKind.Embedding).MaxThreads ?? int.MaxValue);

    /// <summary>Asks the budget for one batch. While it makes the run wait, the batches that run go on.</summary>
    private bool MayStart()
    {
        if (_granted)
        {
            _granted = false;
            return true;
        }
        if (_asking)
        {
            return false;
        }
        var wait = _options.Budget.WaitAsync(WorkKind.Embedding, _options.Progress, _stop.Token);
        if (wait.IsCompletedSuccessfully)
        {
            wait.GetAwaiter().GetResult();
            return true;
        }
        _asking = true;
        _asker = WaitForBudgetAsync(wait);
        return false;
    }

    private async Task WaitForBudgetAsync(ValueTask wait)
    {
        Exception? error = null;
        try
        {
            await wait;
        }
        catch (Exception exception)
        {
            error = exception;
        }
        Post(() =>
        {
            _asking = false;
            if (error is not null)
            {
                ExceptionDispatchInfo.Throw(error);
            }
            _granted = true;
        });
    }

    /// <summary>The device for the next batch; null: the scheduler holds it.</summary>
    private Device? Choose(Device[] free, int count)
    {
        var automatic = free.MinBy(device => device.Running)!;
        if (HoldIsOver)
        {
            return automatic;
        }
        EmbeddingRoute route;
        try
        {
            route = _scheduler.Route(new EmbeddingRouteRequest(
                count,
                CharactersOf(_waiting.Take(count)),
                GetLoads())
            {
                RemainingPassages = _ended ? _waiting.Count : null,
                QueuedPassages = _waiting.Count - count,
                UnfinishedPassages = _ended
                    ? _waiting.Count + _attempts.Where(attempt => !attempt.Abandoned).Select(attempt => attempt.Batch).Distinct().Sum(batch => (long)batch.Items.Length)
                    : null,
                Holds = _holds,
            });
        }
        catch (Exception exception)
        {
            Report(EmbeddingSchedulerProblem.RouteFailed, exception.GetType().Name);
            return automatic;
        }
        if (route.IsHold)
        {
            if (_attempts.Count == 0)
            {
                return automatic;
            }
            _held = true;
            _holds++;
            _heldSince ??= _now;
            return null;
        }
        if (route.DeviceId is not { } id)
        {
            return automatic;
        }
        if (Array.Find(free, device => device.Id == id) is { } named)
        {
            return named;
        }
        Report(
            Array.Exists(_devices, device => device.Id == id && device.Executor is not null)
                ? EmbeddingSchedulerProblem.DeviceBusy
                : EmbeddingSchedulerProblem.DeviceUnknown,
            EngineMessageCodes.EmbeddingSchedulerFailed);
        return automatic;
    }

    private static long CharactersOf(IEnumerable<EmbeddingWork> items) => items.Sum(item => (long)item.Text.Length);

    private EmbeddingExecutorLoad[] GetLoads() =>
    [
        .. _devices.Where(device => device.Executor is not null).Select(device =>
            new EmbeddingExecutorLoad(device.Id, device.Executor!.Info.Kind, device.Running, device.Places) { PassagesPerSecond = device.Speed }),
    ];

    private void EndHold()
    {
        _held = false;
        _holds = 0;
        _heldSince = null;
    }

    private void Report(EmbeddingSchedulerProblem problem, string errorCode)
    {
        if (_reported.Add(problem))
        {
            _options.Events?.Publish(new EmbeddingSchedulerIssue(problem, errorCode));
        }
    }

    /// <summary>Lets a free device compute a running batch as well, as the scheduler says. False: nothing is repeated now.</summary>
    private bool RepeatBatch()
    {
        var open = _attempts.FindAll(attempt => !attempt.Abandoned && attempt.Batch.Attempts == 1);
        if (open.Count == 0 || !MayRunAnother() || !Array.Exists(_devices, device => device.IsFree))
        {
            return false;
        }
        EmbeddingRepeat repeat;
        try
        {
            var now = Now;
            repeat = _scheduler.Repeat(new EmbeddingRepeatRequest(
                [
                    .. open.Select(attempt => new EmbeddingRunningBatch(
                        attempt.Device.Id, attempt.Batch.Items.Length, CharactersOf(attempt.Batch.Items), now - attempt.Started)),
                ],
                GetLoads()));
        }
        catch (Exception exception)
        {
            Report(EmbeddingSchedulerProblem.RepeatFailed, exception.GetType().Name);
            return RepeatOldestBatch();
        }
        if (repeat.IsNone)
        {
            if (repeat.AskAgainAfter is { } wait)
            {
                _repeatAt = _now + (wait < ShortestRepeatWait ? ShortestRepeatWait : wait > LongestWait ? LongestWait : wait);
            }
            return false;
        }
        if (repeat.Batch is not { } index)
        {
            return RepeatOldestBatch();
        }
        if (index >= open.Count || Array.Find(_devices, device => device.IsFree && device.Id == repeat.DeviceId) is not { } chosen
            || open[index].Device == chosen || open[index].Batch.Items.Length > chosen.MaxTexts)
        {
            Report(EmbeddingSchedulerProblem.RepeatInvalid, EngineMessageCodes.EmbeddingSchedulerFailed);
            return RepeatOldestBatch();
        }
        if (!MayStart())
        {
            return false;
        }
        Start(chosen, open[index].Batch);
        return true;
    }

    /// <summary>
    /// Lets the fastest free device compute the oldest batch of a slower one as well. A device that is not known to be slower gets as long as the free
    /// one would need: then it hangs, or is slower than it was.
    /// </summary>
    private bool RepeatOldestBatch()
    {
        foreach (var device in _devices.Where(free => free is { IsFree: true, Speed: not null }).OrderByDescending(free => free.Speed))
        {
            foreach (var attempt in _attempts)
            {
                if (attempt.Abandoned || attempt.Batch.Attempts > 1 || attempt.Device == device || attempt.Batch.Items.Length > device.MaxTexts)
                {
                    continue;
                }
                if (attempt.Device.Speed >= device.Speed)
                {
                    var due = attempt.Started + TimeSpan.FromSeconds(attempt.Batch.Items.Length / device.Speed.Value);
                    if (due > _now)
                    {
                        _repeatAt = _repeatAt < due ? _repeatAt : due;
                        continue;
                    }
                }
                if (!MayStart())
                {
                    return false;
                }
                Start(device, attempt.Batch);
                return true;
            }
        }
        return false;
    }

    private void Start(Device device, Batch batch)
    {
        var attempt = new Attempt(batch, device, Now, CancellationTokenSource.CreateLinkedTokenSource(_stop.Token));
        batch.Attempts++;
        device.Begin(attempt.Started);
        _attempts.Add(attempt);
        _options.Progress?.Enter(EngineStage.Embed, device.Id);
        var executor = device.Executor!;
        // On the thread pool: an executor may compute before it returns its task.
        attempt.Task = Task.Run(() => ComputeAsync(attempt, executor), CancellationToken.None);
    }

    private async Task ComputeAsync(Attempt attempt, IEmbeddingExecutor executor)
    {
        var items = attempt.Batch.Items;
        EmbeddedWork[]? done = null;
        Exception? error = null;
        try
        {
            var results = await EmbedAsync(executor, Array.ConvertAll(items, item => item.Text), attempt.Stop.Token);
            if (results.Count != items.Length)
            {
                throw new InvalidOperationException("The device returned another number of results than texts.");
            }
            if (results.FirstOrDefault(result => result.Error?.Code == EngineMessageCodes.EmbeddingDeviceLost) is { } lost)
            {
                throw new EmbeddingException(lost.Error!);
            }
            done = [.. items.Select((item, i) => new EmbeddedWork(
                item.Id, results[i].DeviceId is null ? results[i] with { DeviceId = attempt.Device.Id } : results[i]))];
        }
        catch (Exception exception)
        {
            error = exception;
        }
        var ended = Now;
        Post(() => OnEnded(attempt, done, error, ended));
    }

    /// <summary>One call, and a second one when the first has failed and the options allow it. The device stays occupied in between.</summary>
    private async ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(IEmbeddingExecutor executor, string[] texts, CancellationToken cancellationToken)
    {
        if (_options.DeviceRetryDelay is not { } delay)
        {
            return await executor.EmbedPassagesAsync(texts, cancellationToken);
        }
        try
        {
            return await executor.EmbedPassagesAsync(texts, cancellationToken);
        }
        catch (Exception exception) when (
            !cancellationToken.IsCancellationRequested && exception is not EmbeddingException { ErrorCode: EngineMessageCodes.EmbeddingDeviceLost })
        {
            await Task.Delay(delay, _time, cancellationToken);
        }
        return await executor.EmbedPassagesAsync(texts, cancellationToken);
    }

    private void OnEnded(Attempt attempt, EmbeddedWork[]? done, Exception? error, TimeSpan ended)
    {
        var (batch, device) = (attempt.Batch, attempt.Device);
        _attempts.Remove(attempt);
        batch.Attempts--;
        device.End(ended);
        _options.Progress?.Leave(EngineStage.Embed, device.Id);
        _held = false;
        if (attempt.Abandoned)
        {
            return;
        }
        attempt.Stop.Dispose();
        if (_stop.IsCancellationRequested)
        {
            return;
        }
        var duration = ended - attempt.Started;
        if (done is null)
        {
            var failure = AsEmbeddingException(error!);
            if (device.State == EmbeddingDeviceState.Active)
            {
                // The first of several batches says what happened.
                device.State = failure.ErrorCode == EngineMessageCodes.EmbeddingDeviceLost
                    ? EmbeddingDeviceState.Lost
                    : EmbeddingDeviceState.Failed;
            }
            _options.Progress?.SetDeviceState(device.Id, device.State);
            _lastFailure = failure;
            if (batch.Attempts == 0)
            {
                _openBatches--;
                EndHold();
                for (var i = batch.Items.Length - 1; i >= 0; i--)
                {
                    _waiting.AddFirst(batch.Items[i]);
                }
            }
            Tell(new EmbeddingBatchCompletion(device.Id, batch.Items.Length, 0, duration, failure.EngineMessage));
            return;
        }
        foreach (var other in _attempts.Where(other => other.Batch == batch))
        {
            // Its source is not disposed: the cancellation may still be running when the attempt ends.
            other.Abandoned = true;
            _ = other.Stop.CancelAsync();
        }
        _openBatches--;
        _untakenTexts += done.Length;
        _results.Writer.TryWrite(done);
        var tokens = done.Sum(item => (long)item.Result.Tokens);
        var passages = done.Count(item => item.Result.Error is null);
        device.Count(done.Length, passages, tokens);
        _options.Progress?.AdvanceDevice(device.Id, passages);
        Tell(new EmbeddingBatchCompletion(device.Id, done.Length, tokens, duration, null));
    }

    private void Tell(EmbeddingBatchCompletion completion)
    {
        try
        {
            _scheduler.Completed(completion);
        }
        catch (Exception exception)
        {
            Report(EmbeddingSchedulerProblem.CompletedFailed, exception.GetType().Name);
        }
    }

    /// <summary>Wakes the loop when a hold ends or a batch may be repeated, whichever comes first.</summary>
    private void SetTimer()
    {
        // A hold that is over needs no timer: the batch then waits for a free device.
        var wake = _held && !HoldIsOver ? _heldSince + HoldLimit : null;
        if (wake is null || _repeatAt < wake)
        {
            wake = _repeatAt;
        }
        if (wake == _armedFor)
        {
            return;
        }
        _timer ??= _time.CreateTimer(_ => Post(() => _armedFor = null), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _armedFor = wake;
        _timer.Change(
            wake is { } at
                ? TimeSpan.FromTicks(Math.Clamp((at - Now).Ticks, ShortestWait.Ticks, LongestWait.Ticks))
                : Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
    }

    /// <summary>Ends what still runs, waits for it, and reports the devices.</summary>
    private async Task CloseAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (_timer is not null)
        {
            await _timer.DisposeAsync();
        }
        foreach (var task in (Task[])[_reader, _watcher, _asker, .. _attempts.Select(attempt => attempt.Task)])
        {
            await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        // Only now: the reader may have started another step of the source, which cannot be disposed before that step has ended.
        if (_next is not null)
        {
            await ((Task)_next).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        var now = Now;
        foreach (var attempt in _attempts)
        {
            attempt.Device.End(now);
            _options.Progress?.Leave(EngineStage.Embed, attempt.Device.Id);
        }
        PublishDevices();
        if (_source is not null)
        {
            await _source.DisposeAsync();
        }
    }

    private void PublishDevices()
    {
        var statuses = _pool.Devices;
        var work = new List<EmbeddingDeviceWork>();
        foreach (var device in _devices)
        {
            var state = device.State != EmbeddingDeviceState.Active
                ? device.State
                : statuses.FirstOrDefault(status => status.DeviceId == device.Id)?.State ?? (device.WasThere ? device.State : (EmbeddingDeviceState?)null);
            if (state is { } known)
            {
                work.Add(new EmbeddingDeviceWork(device.Id, device.Passages, device.Tokens, device.Busy, known));
            }
        }
        DeviceWork = work.AsReadOnly();
        foreach (var device in work)
        {
            _options.Progress?.SetDeviceState(device.DeviceId, device.State);
            _options.Events?.Publish(new EmbeddingDeviceMeasured(device.DeviceId, device.Passages, device.Tokens, device.Busy, device.State));
        }
    }

    private static EmbeddingException AsEmbeddingException(Exception exception) =>
        exception as EmbeddingException ?? Unavailable(exception.GetType().Name, exception);

    private static EmbeddingException Unavailable(string error, Exception? cause) =>
        new(EngineMessage.Create(EngineMessageCodes.EmbeddingDeviceUnavailable, ("Error", error)), cause);

    /// <summary>A device in this run.</summary>
    private sealed class Device(string id)
    {
        private TimeSpan _busySince;
        private long _texts;

        public string Id { get; } = id;

        /// <summary>By the last plan that named it. One that no plan ever named has the size of the current plan.</summary>
        public int MaxTexts { get; set; }

        /// <summary>The current plan does not name it.</summary>
        public bool IsStandIn { get; set; }

        public bool WasPlanned { get; set; }

        /// <summary>Null while the device is not in the pool.</summary>
        public IEmbeddingExecutor? Executor { get; set; }

        /// <summary>The batches it takes at once; 0 without an executor.</summary>
        public int Places { get; set; }

        public bool WasThere { get; set; }

        public EmbeddingDeviceState State { get; set; } = EmbeddingDeviceState.Active;

        public int Running { get; private set; }

        public long Passages { get; private set; }

        public long Tokens { get; private set; }

        public TimeSpan Busy { get; private set; }

        public double? Speed { get; private set; }

        public bool IsFree => Running < Places;

        public void Begin(TimeSpan now)
        {
            if (Running++ == 0)
            {
                _busySince = now;
            }
        }

        public void End(TimeSpan now)
        {
            Running--;
            if (now > _busySince)
            {
                Busy += now - _busySince;
                _busySince = now;
            }
        }

        public void Count(int texts, int passages, long tokens)
        {
            _texts += texts;
            Passages += passages;
            Tokens += tokens;
            Speed = Busy > TimeSpan.Zero ? _texts / Busy.TotalSeconds : null;
        }
    }

    private sealed class Batch(EmbeddingWork[] items)
    {
        public EmbeddingWork[] Items { get; } = items;

        /// <summary>The devices that compute it now: two when it is repeated.</summary>
        public int Attempts { get; set; }
    }

    private sealed class Attempt(Batch batch, Device device, TimeSpan started, CancellationTokenSource stop)
    {
        public Batch Batch { get; } = batch;

        public Device Device { get; } = device;

        public TimeSpan Started { get; } = started;

        public CancellationTokenSource Stop { get; } = stop;

        public Task Task { get; set; } = Task.CompletedTask;

        /// <summary>Another device was faster: what comes of it is thrown away.</summary>
        public bool Abandoned { get; set; }
    }
}
