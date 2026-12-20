// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ContextIndex.Engine.Hosting;

/// <summary>
/// The engine of a generic host. It opens when the host starts and closes when the host stops. A service that is created before that,
/// such as another hosted service, takes this class and reads <see cref="Engine"/> when it works. Thread-safe.
/// </summary>
public sealed class EngineHost
{
    private readonly IServiceProvider _services;
    private readonly EngineHostingOptions _options;
    private readonly EngineOptions _engineOptions;
    private readonly IndexStoreBase? _store;
    private readonly StoreSet? _stores;
    private readonly IRunJournal _journal;
    private readonly IEmbeddingProvider? _embeddings;
    private readonly TimeProvider _time;
    private readonly ILogger? _logger;
    private readonly CancellationTokenSource _stop = new();

    // Guards the fields below.
    private readonly Lock _gate = new();
    private EngineHostState _state;
    private string? _errorCode;
    private IndexEngine? _engine;
    private RunScheduler? _scheduler;
    private Task _runs = Task.CompletedTask;
    private Task? _closed;

    /// <summary>What is left of the time limit. Only waiting for the engine counts, not the other services of the host.</summary>
    private TimeSpan _remaining;

    internal EngineHost(IServiceProvider services, EngineHostingOptions options)
    {
        _services = services;
        _options = options;
        // Everything the engine uses is created here, before the engine, so the container disposes it after the engine.
        _engineOptions = services.GetRequiredService<EngineOptions>();
        _journal = services.GetRequiredService<IRunJournal>();
        _store = services.GetService<IndexStoreBase>();
        _stores = services.GetService<StoreSet>();
        _embeddings = services.GetService<IEmbeddingProvider>();
        _time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        _logger = services.GetService<ILoggerFactory>()?.CreateLogger("ContextIndex.Engine.Hosting");
        if (options.UseScheduler)
        {
            _ = services.GetRequiredService<SchedulerOptions>();
        }
        _remaining = options.StopTimeout ?? EngineSettings.ReadStopTimeout(options.Configuration) ?? EngineHostingOptions.DefaultStopTimeout;
        if (_remaining <= TimeSpan.Zero || _remaining > TimeSpan.FromDays(1))
        {
            throw new InvalidOperationException("The engine setting StopTimeout must be above zero and at most one day.");
        }
    }

    /// <summary>The open engine. Throws before the host has started and when the engine could not be opened.</summary>
    public IndexEngine Engine
    {
        get
        {
            lock (_gate)
            {
                return _engine ?? throw new InvalidOperationException(
                    "The engine is not open. It opens when the host starts: a service that is created earlier takes EngineHost and reads Engine later.");
            }
        }
    }

    /// <summary>The state and health now. Cheap; does not read the store.</summary>
    public EngineHostStatus GetStatus()
    {
        EngineHostState state;
        string? errorCode;
        IndexEngine? engine;
        RunScheduler? scheduler;
        lock (_gate)
        {
            (state, errorCode, engine, scheduler) = (_state, _errorCode, _engine, _scheduler);
        }
        var status = new EngineHostStatus(state, EngineHealth.Unhealthy) { ErrorCode = errorCode };
        if (engine is null || state == EngineHostState.Stopped)
        {
            return status;
        }
        status = status with
        {
            RebuildRequired = engine.RebuildRequired || (engine.Stores?.Stores.Any(store => store.RebuildRequired) ?? false),
        };
        if (scheduler?.GetStatus() is { } runs)
        {
            status = status with
            {
                RunningRuns = runs.Running,
                WaitingRuns = runs.Collections.Count(collection => collection.Activity is CollectionActivity.Queued
                    or CollectionActivity.WaitingForRetry or CollectionActivity.AwaitingConsent or CollectionActivity.WaitingForConditions),
                PausedCollections = runs.Collections.Count(collection => collection.Activity == CollectionActivity.Paused),
                FailingCollections = runs.Collections.Count(collection => collection.ConsecutiveFailures > 0),
                BlockedCollections = runs.Collections.Count(collection => collection.Activity == CollectionActivity.Blocked),
                UnwatchedFolders = runs.Collections.Sum(collection => collection.UnwatchedFolders.Count),
                BlockingConditions = runs.BlockingConditions,
            };
        }
        if (state != EngineHostState.Running)
        {
            return status;
        }
        var isDegraded = errorCode is not null || status.RebuildRequired || status.FailingCollections > 0;
        return status with { Health = isDegraded ? EngineHealth.Degraded : EngineHealth.Healthy };
    }

    /// <summary>Opens the engine and lets the application set it up.</summary>
    internal async Task OpenAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_state != EngineHostState.NotStarted)
            {
                throw new InvalidOperationException("The engine of a host starts once.");
            }
            _state = EngineHostState.Starting;
        }
        try
        {
            var engine = await CreateBuilder().OpenAsync(cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                _engine = engine;
            }
            // The container disposes in reverse order of creation: the closer, which stops the runs, must come last.
            var scheduler = _options.UseScheduler ? _services.GetRequiredService<RunScheduler>() : null;
            _ = _services.GetRequiredService<EngineHostCloser>();
            lock (_gate)
            {
                _scheduler = scheduler;
            }
            if (_options.OnOpened is { } onOpened)
            {
                await onOpened(_services, engine, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                _state = EngineHostState.Failed;
                _errorCode = CodeOf(exception);
            }
            _logger?.LogError(exception, "The engine could not be started ({ErrorCode}).", CodeOf(exception));
            throw;
        }
    }

    /// <summary>Starts the scheduler.</summary>
    internal void Run()
    {
        lock (_gate)
        {
            if (_state != EngineHostState.Starting)
            {
                return;
            }
            _state = EngineHostState.Running;
            if (_scheduler is { } scheduler)
            {
                _runs = Task.Run(() => RunSchedulerAsync(scheduler));
            }
        }
    }

    /// <summary>Stops the runs and waits for them, within the time limit. The scheduler saves what is still wanted.</summary>
    internal async Task StopRunsAsync(CancellationToken cancellationToken)
    {
        Task runs;
        lock (_gate)
        {
            if (_state is EngineHostState.Starting or EngineHostState.Running)
            {
                _state = EngineHostState.Stopping;
            }
            runs = _runs;
        }
        await _stop.CancelAsync().ConfigureAwait(false);
        if (!await WaitAsync(runs, cancellationToken).ConfigureAwait(false))
        {
            _logger?.LogWarning("Index runs did not stop in time.");
        }
    }

    /// <summary>Closes the engine and its stores, within the time limit. Closing goes on when the limit is over.</summary>
    internal async Task CloseAsync(CancellationToken cancellationToken)
    {
        Task closed;
        lock (_gate)
        {
            if (_engine is not { } engine)
            {
                return;
            }
            closed = _closed ??= Task.Run(() => CloseEngineAsync(engine, _runs), CancellationToken.None);
        }
        if (!await WaitAsync(closed, cancellationToken).ConfigureAwait(false))
        {
            _logger?.LogWarning("The engine did not close in time.");
        }
    }

    private static string CodeOf(Exception exception) =>
        exception is IEngineMessageException engine ? engine.ErrorCode : exception.GetType().Name;

    private EngineBuilder CreateBuilder()
    {
        var builder = EngineBuilder.Create(_engineOptions).UseRunJournal(_journal);
        if (_embeddings is not null)
        {
            builder.UseEmbeddings(_embeddings);
        }
        return (_store, _stores) switch
        {
            ({ } store, null) => builder.UseStore(store, _options.StoreMode),
            (null, { } stores) => builder.UseStores(stores),
            _ => throw new InvalidOperationException("Register either one IndexStoreBase or one StoreSet as a singleton."),
        };
    }

    private async Task RunSchedulerAsync(RunScheduler scheduler)
    {
        try
        {
            await scheduler.RunAsync(_stop.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Searches still work, so the application goes on; the status shows it.
            lock (_gate)
            {
                _errorCode = CodeOf(exception);
            }
            _logger?.LogError(exception, "The run scheduler has ended ({ErrorCode}). Nothing is indexed until the next start.", CodeOf(exception));
        }
    }

    private async Task CloseEngineAsync(IndexEngine engine, Task runs)
    {
        try
        {
            await engine.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger?.LogError(exception, "The engine was not closed cleanly ({ErrorCode}).", CodeOf(exception));
        }
        // A run can outlive the engine, for example in an executor of the host.
        await runs.ConfigureAwait(false);
        lock (_gate)
        {
            if (_state == EngineHostState.Stopping)
            {
                _state = EngineHostState.Stopped;
            }
        }
    }

    /// <summary>Waits for work that does not throw. False when the limit is over or the caller gives up first.</summary>
    private async Task<bool> WaitAsync(Task work, CancellationToken cancellationToken)
    {
        TimeSpan remaining;
        lock (_gate)
        {
            remaining = _remaining;
        }
        var start = _time.GetTimestamp();
        await work.WaitAsync(remaining, _time, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lock (_gate)
        {
            var left = _remaining - _time.GetElapsedTime(start);
            _remaining = left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
        return work.IsCompleted;
    }
}
