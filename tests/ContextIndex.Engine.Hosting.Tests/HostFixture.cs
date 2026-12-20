// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Collections.Concurrent;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ContextIndex.Engine.Hosting.Tests;

/// <summary>A real generic host with the engine, a folder with one document and an in-memory store. Waiting is for events.</summary>
internal sealed class HostFixture : IAsyncDisposable
{
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(1);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("engine-hosting-");
    private IHost? _host;

    public HostFixture()
    {
        File.WriteAllText(Path.Combine(_folder.FullName, "a.md"), "alpha");
        Notes = new CollectionSpec("notes", [FileSource.Create(Guid.NewGuid(), _folder.FullName, ScanPolicy.Documents)]);
        Builder.Logging.ClearProviders();
        Builder.Logging.AddProvider(Log);
        Builder.Services.AddSingleton<IEngineEventSink>(Events);
    }

    public static CollectionRef NotesRef { get; } = new("notes");

    public HostApplicationBuilder Builder { get; } = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(
        new HostApplicationBuilderSettings { DisableDefaults = true });

    public IServiceCollection Services => Builder.Services;

    public CollectionSpec Notes { get; }

    public EndedSink Events { get; } = new();

    public LogProvider Log { get; } = new();

    /// <summary>What was disposed, in order.</summary>
    public ConcurrentQueue<string> Disposed { get; } = [];

    public IHost Host => _host ??= Builder.Build();

    public EngineHost Engine => Host.Services.GetRequiredService<EngineHost>();

    public RunScheduler Scheduler => Host.Services.GetRequiredService<RunScheduler>();

    /// <summary>Registers an in-memory store and the engine with the collection "notes", which runs on request.</summary>
    public HostFixture AddEngine(Action<EngineHostingOptions>? configure = null)
    {
        Services.AddSingleton<IndexStoreBase>(_ => new TrackedStore(Disposed));
        Services.AddContextIndexEngine(options =>
        {
            options.OnOpened = (services, engine, _) =>
            {
                engine.SetCollection(Notes);
                services.GetService<RunScheduler>()?.SetSchedule(new CollectionSchedule(NotesRef));
                return ValueTask.CompletedTask;
            };
            configure?.Invoke(options);
        });
        return this;
    }

    public async Task<HostFixture> StartAsync()
    {
        await Host.StartAsync().WaitAsync(Limit);
        return this;
    }

    public Task StopAsync() => Host.StopAsync().WaitAsync(Limit);

    public async Task DisposeHostAsync()
    {
        await ((IAsyncDisposable)Host).DisposeAsync().AsTask().WaitAsync(Limit);
        _host = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await DisposeHostAsync();
        }
        _folder.Delete(recursive: true);
    }
}

internal sealed class TrackedStore(ConcurrentQueue<string> disposed) : InMemoryIndexStore
{
    protected override ValueTask DisposeCoreAsync()
    {
        disposed.Enqueue("store");
        return base.DisposeCoreAsync();
    }
}

/// <summary>A run journal that the container disposes.</summary>
internal sealed class TrackedJournal(ConcurrentQueue<string> disposed) : IRunJournal, IAsyncDisposable
{
    private readonly InMemoryRunJournal _inner = new();

    public ValueTask StartAsync(IndexRun run, CancellationToken cancellationToken = default) => _inner.StartAsync(run, cancellationToken);

    public ValueTask<bool> FinishAsync(IndexRun run, CancellationToken cancellationToken = default) => _inner.FinishAsync(run, cancellationToken);

    public ValueTask<IndexRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default) => _inner.GetAsync(runId, cancellationToken);

    public ValueTask<IReadOnlyList<IndexRun>> ListAsync(RunListQuery query, CancellationToken cancellationToken = default) =>
        _inner.ListAsync(query, cancellationToken);

    public ValueTask DisposeAsync()
    {
        disposed.Enqueue("journal");
        return ValueTask.CompletedTask;
    }
}

/// <summary>Does the run of the engine, but only when the test lets it.</summary>
internal sealed class GatedExecutor(IndexEngine engine, bool ignoresCancellation = false) : IRunExecutor
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async ValueTask<IndexRunResult> RunAsync(
        ScheduledRun run, IProgress<IndexProgress> progress, CancellationToken cancellationToken = default)
    {
        Started.TrySetResult();
        await Gate.Task.WaitAsync(ignoresCancellation ? CancellationToken.None : cancellationToken);
        return await engine.SyncAsync(run.Collection.CollectionId, run.Collection.StoreId, run.Options, progress, cancellationToken);
    }
}

/// <summary>Lets the test wait for the end of a run.</summary>
internal sealed class EndedSink : IEngineEventSink
{
    private readonly System.Threading.Channels.Channel<RunEnded> _ended = System.Threading.Channels.Channel.CreateUnbounded<RunEnded>();

    public ConcurrentQueue<EngineEvent> All { get; } = [];

    private readonly TaskCompletionSource<long> _embedded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Publish(EngineEvent engineEvent)
    {
        All.Enqueue(engineEvent);
        if (engineEvent is RunEnded ended)
        {
            _ended.Writer.TryWrite(ended);
        }
        if (engineEvent is StageMeasured { Stage: EngineStage.Embed } measured)
        {
            _embedded.TrySetResult(measured.Count);
        }
    }

    /// <summary>The number of vectors of the first embedding, which follows the end of a run.</summary>
    public Task<long> EmbeddedAsync() => _embedded.Task.WaitAsync(HostFixture.Limit);

    public async Task<RunEnded> NextAsync() => await _ended.Reader.ReadAsync().AsTask().WaitAsync(HostFixture.Limit);
}

/// <summary>An embedding model without a file: every text has the same vector.</summary>
internal sealed class FakeEmbeddings(ConcurrentQueue<string> disposed) : IEmbeddingProvider, IAsyncDisposable
{
    public VectorSpace Space { get; } = new("fake", "1", 2, EmbeddingPooling.Mean, EmbeddingNormalization.L2);

    public int MaxInputTokens => 512;

    public int PreferredBatchSize => 8;

    public ConcurrentQueue<EmbeddingPurpose> Calls { get; } = [];

    public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
        IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken)
    {
        Calls.Enqueue(purpose);
        return ValueTask.FromResult<IReadOnlyList<EmbeddingResult>>([.. inputs.Select(_ => EmbeddingResult.Success(new float[] { 1, 0 }))]);
    }

    public ValueTask DisposeAsync()
    {
        disposed.Enqueue("embeddings");
        return ValueTask.CompletedTask;
    }
}

internal sealed class LogProvider : ILoggerProvider, ILogger
{
    public ConcurrentQueue<(LogLevel Level, string Text)> Entries { get; } = [];

    public ILogger CreateLogger(string categoryName) =>
        categoryName == "ContextIndex.Engine.Hosting" ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Enqueue((logLevel, formatter(state, exception)));

    public void Dispose()
    {
    }
}
