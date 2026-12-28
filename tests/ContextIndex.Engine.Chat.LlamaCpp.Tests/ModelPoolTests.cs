// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Several chat models, and copies of one, that share the memory of graphics processors.</summary>
public sealed class ModelPoolTests : IAsyncDisposable
{
    /// <summary>What a model of <see cref="Backend"/> takes with all its 25 layers.</summary>
    private const long Whole = 2_550;

    private static readonly GpuAdapter Card = new("gpu-card", "Card") { Kind = GpuKind.Discrete, MemoryBytes = 10_000 };
    private static readonly GpuAdapter Second = new("gpu-second", "Second") { Kind = GpuKind.Discrete, MemoryBytes = 10_000 };
    private static readonly GpuAdapter Shared = new("gpu-shared", "Shared") { Kind = GpuKind.Integrated, SharedMemoryBytes = 100_000 };

    private readonly GpuMemoryBudget _budget = new();
    private readonly RecordingEventSink _events = new();
    private readonly LlamaCppModelPool _pool;
    private Func<ILlamaBackend> _next = () => throw new InvalidOperationException();

    public ModelPoolTests() => _pool = new LlamaCppModelPool(_budget, () => _next());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LlamaCppModelOptions OnGpu => Model.Options with { GpuLayers = LlamaCppModelOptions.AllGpuLayers, Events = _events };

    private long Used => _budget.GetUsage(Card).EstimatedBytes;

    private IEnumerable<ModelUnloadReason> Unloads => _events.Events.OfType<ModelUnloaded>().Select(unloaded => unloaded.Reason);

    public ValueTask DisposeAsync() => _pool.DisposeAsync();

    private static FakeBackend Backend(params GpuAdapter[] gpus) => new()
    {
        Layers = 25,
        Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50),
        Gpus = gpus.Length == 0 ? [Card] : gpus,
    };

    private Task<LlamaCppPooledModel> AddAsync(FakeBackend backend, LlamaCppPooledModelOptions? options = null)
    {
        _next = () => backend;
        return _pool.AddAsync(options ?? new LlamaCppPooledModelOptions(OnGpu), Ct);
    }

    private static async Task<string> AskAsync(IChatModel model, CancellationToken? cancellationToken = null)
    {
        var text = string.Empty;
        await foreach (var update in model.GenerateAsync(Model.Question, cancellationToken ?? Ct))
        {
            text += (update as ChatModelText)?.Text;
        }
        return text;
    }

    /// <summary>An answer that has begun and goes on when the test reads it.</summary>
    private static async Task<IAsyncEnumerator<ChatModelUpdate>> BeginAsync(IChatModel model)
    {
        var answer = model.GenerateAsync(Model.Question, Ct).GetAsyncEnumerator(Ct);
        Assert.True(await answer.MoveNextAsync());
        return answer;
    }

    private static async Task EndAsync(IAsyncEnumerator<ChatModelUpdate> answer)
    {
        while (await answer.MoveNextAsync())
        {
        }
        await answer.DisposeAsync();
    }

    private static int Loaded(LlamaCppPooledModel model) => model.Replicas.Count(replica => replica.IsLoaded);

    /// <summary>Says that something waits: it did not end although it had the time to.</summary>
    private static async Task WaitsAsync(Task task) => Assert.NotSame(task, await Task.WhenAny(task, Task.Delay(100, Ct)));

    [Fact]
    public async Task Several_models_stay_in_memory_at_once()
    {
        FakeBackend[] backends = [Backend(), Backend(), Backend()];
        var models = new List<LlamaCppPooledModel>();
        foreach (var backend in backends)
        {
            models.Add(await AddAsync(backend));
        }
        Assert.Equal(0, backends.Sum(backend => backend.Loads));

        for (var round = 0; round < 2; round++)
        {
            foreach (var model in models)
            {
                Assert.Equal("Hello world", await AskAsync(model));
            }
        }

        Assert.All(backends, backend => Assert.Equal((1, 1), (backend.Loads, backend.LiveWeights)));
        Assert.Equal(3 * Whole, Used);
        Assert.Empty(Unloads);
    }

    [Fact]
    public async Task The_model_used_longest_ago_leaves_when_the_memory_is_full()
    {
        _budget.SetMaxBytes(Card.Id, 6_000);
        var (first, second, third) = (await AddAsync(Backend()), await AddAsync(Backend()), await AddAsync(Backend()));
        await AskAsync(first);
        await AskAsync(second);
        await AskAsync(first);

        await AskAsync(third);

        Assert.Equal((1, 0, 1), (Loaded(first), Loaded(second), Loaded(third)));
        Assert.Equal([ModelUnloadReason.Evicted], Unloads);
        Assert.Equal(2 * Whole, Used);
        // It comes back when it is needed, now in the place of the first one.
        await AskAsync(second);
        Assert.Equal((0, 1, 1), (Loaded(first), Loaded(second), Loaded(third)));
    }

    [Fact]
    public async Task Without_a_budget_the_memory_of_the_card_counts()
    {
        var models = new List<LlamaCppPooledModel>();
        for (var i = 0; i < 4; i++)
        {
            models.Add(await AddAsync(Backend()));
            await AskAsync(models[i]);
        }
        Assert.Equal([0, 1, 1, 1], models.Select(Loaded));
    }

    [Fact]
    public async Task A_model_waits_for_the_answers_of_another_one_and_never_takes_its_weights()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        var (busyBackend, waitingBackend) = (Backend(), Backend());
        var (busy, waiting) = (await AddAsync(busyBackend), await AddAsync(waitingBackend));
        var answer = await BeginAsync(busy);

        var asked = AskAsync(waiting);
        await WaitsAsync(asked);
        Assert.Equal((1, 0), (busyBackend.LiveWeights, waitingBackend.Loads));

        await EndAsync(answer);
        Assert.Equal("Hello world", await asked);
        Assert.Equal((0, 1, Whole), (busyBackend.LiveWeights, waitingBackend.LiveWeights, Used));
    }

    [Fact]
    public async Task A_wait_for_room_can_be_cancelled_and_leaves_nothing_behind()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        var (busy, waiting) = (await AddAsync(Backend()), await AddAsync(Backend()));
        var answer = await BeginAsync(busy);
        using var cancellation = new CancellationTokenSource();
        var asked = AskAsync(waiting, cancellation.Token);
        await WaitsAsync(asked);

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        Assert.Equal(Whole, Used);

        await EndAsync(answer);
        Assert.Equal("Hello world", await AskAsync(waiting));
    }

    [Fact]
    public async Task A_model_that_never_fits_fails_and_unloads_nobody()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        var (small, large) = (await AddAsync(Backend()), Backend());
        large.Memory = new LlamaModelMemory([.. Enumerable.Repeat(200L, 24)], 100, 20, 50);
        var tooLarge = await AddAsync(large);
        await AskAsync(small);

        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => AskAsync(tooLarge));

        Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, failure.ErrorCode);
        Assert.Equal((1, 0), (Loaded(small), large.Loads));
    }

    [Fact]
    public async Task With_a_fallback_a_model_without_room_runs_on_the_processor_and_asks_again_later()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        // Not a model of the pool: nobody can unload it.
        var other = _budget.Reserve(Card, ModelKind.Embedding, "embeddings", 1_000);
        var backend = Backend();
        var model = await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu with { GpuFallback = LlamaCppGpuFallback.Processor }));

        await AskAsync(model);
        Assert.Equal((false, EngineMessageCodes.ChatGpuLimited), (model.Replicas[0].UsesGpu, model.Replicas[0].Warning?.Code));

        other.Dispose();
        // The device did not fail, so it is not remembered: also after an unload that nobody asked for, the next load looks for room again.
        Assert.True(model.Members[0].Model.TryEvict());
        await AskAsync(model);
        Assert.Equal(["cpu", Card.Id], backend.Targets);
        Assert.Null(model.Replicas[0].Warning);
    }

    [Fact]
    public async Task Answers_at_the_same_time_get_replicas_and_one_after_the_other_does_not()
    {
        var backend = Backend();
        var model = await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu) { Replicas = 2 });
        await AskAsync(model);
        await AskAsync(model);
        Assert.Equal((1, 1), (backend.Loads, Loaded(model)));

        var first = await BeginAsync(model);
        var second = await BeginAsync(model);
        Assert.Equal((2, 2, 2 * Whole), (backend.Loads, Loaded(model), Used));

        // There are only two: the third answer waits for one of them.
        var third = AskAsync(model);
        await WaitsAsync(third);
        await EndAsync(first);
        Assert.Equal("Hello world", await third);
        await EndAsync(second);
        Assert.Equal(2, backend.Loads);
    }

    [Fact]
    public async Task A_replica_is_loaded_only_when_the_loaded_ones_are_full()
    {
        var backend = Backend();
        var model = await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu with { MaxParallelGenerations = 2 }) { Replicas = 2 });
        var first = await BeginAsync(model);
        var second = await BeginAsync(model);
        Assert.Equal(1, backend.Loads);
        var third = await BeginAsync(model);
        Assert.Equal(2, backend.Loads);
        await Task.WhenAll(EndAsync(first), EndAsync(second), EndAsync(third));
    }

    [Fact]
    public async Task Without_room_for_a_replica_the_answer_waits_for_the_loaded_one()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        var backend = Backend();
        var model = await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu) { Replicas = 2 });
        var first = await BeginAsync(model);

        var second = AskAsync(model);
        await WaitsAsync(second);
        await EndAsync(first);

        Assert.Equal("Hello world", await second);
        Assert.Equal((1, Whole), (backend.Loads, Used));
        Assert.Empty(Unloads);
        // The replica that found no room is no failed load.
        Assert.Equal(ModelLoadOutcome.Loaded, Assert.Single(_events.Events.OfType<ModelLoadMeasured>()).Outcome);
    }

    [Fact]
    public async Task Replicas_go_to_different_graphics_processors_and_not_to_an_integrated_one()
    {
        var backend = Backend(Shared, Card, Second);
        var model = await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu) { Replicas = 3 });
        IAsyncEnumerator<ChatModelUpdate>[] answers = [await BeginAsync(model), await BeginAsync(model), await BeginAsync(model)];

        Assert.Equal([Card.Id, Second.Id, Card.Id], backend.Targets);
        Assert.Equal([Card.Id, Second.Id, Card.Id], model.Replicas.Select(replica => replica.Gpu?.Id));
        await Task.WhenAll(answers.Select(EndAsync));
    }

    [Fact]
    public async Task Another_graphics_processor_is_taken_before_a_model_is_unloaded()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        FakeBackend[] backends = [Backend(Card, Second), Backend(Card, Second)];
        foreach (var backend in backends)
        {
            await AskAsync(await AddAsync(backend));
        }
        Assert.Equal([Card.Id, Second.Id], backends.SelectMany(backend => backend.Targets));
        Assert.Empty(Unloads);
    }

    [Fact]
    public async Task A_graphics_processor_the_application_chose_is_kept()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        FakeBackend[] backends = [Backend(Card, Second), Backend(Card, Second)];
        foreach (var backend in backends)
        {
            await AskAsync(await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu with { GpuId = Card.Id })));
        }
        Assert.Equal([Card.Id, Card.Id], backends.SelectMany(backend => backend.Targets));
        Assert.Equal([ModelUnloadReason.Evicted], Unloads);
    }

    [Fact]
    public async Task The_budget_of_a_model_limits_the_layers_of_each_replica()
    {
        var backend = Backend();
        var model = await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu) { Replicas = 2, MaxGpuMemoryBytes = 1_100 });
        var expected = backend.Memory!.LayersWithin(1_100);
        Assert.InRange(expected, 1, 24);

        await Task.WhenAll(EndAsync(await BeginAsync(model)), EndAsync(await BeginAsync(model)));

        Assert.Equal(expected, backend.LoadedLayers[0]);
        Assert.All(_budget.GetUsage(Card).Models, use => Assert.InRange(use.EstimatedBytes, 1, 1_100));
        Assert.Equal(EngineMessageCodes.ChatGpuLimited, model.Replicas[0].Warning?.Code);
    }

    [Fact]
    public async Task A_budget_of_the_whole_model_changes_nothing_and_one_of_zero_keeps_it_on_the_processor()
    {
        var (whole, none) = (Backend(), Backend());
        var enough = await AddAsync(whole, new LlamaCppPooledModelOptions(OnGpu) { MaxGpuMemoryBytes = Whole });
        await AskAsync(enough);
        await AskAsync(await AddAsync(none, new LlamaCppPooledModelOptions(OnGpu) { MaxGpuMemoryBytes = 0 }));

        Assert.Equal([25], whole.LoadedLayers);
        Assert.Null(enough.Replicas[0].Warning);
        Assert.Equal(["cpu"], none.Targets);
    }

    [Fact]
    public async Task Each_model_leaves_after_its_own_idle_time()
    {
        var time = new ManualTime();
        var minute = TimeSpan.FromMinutes(1);
        var options = OnGpu with { TimeProvider = time };
        var brief = await AddAsync(Backend(), new LlamaCppPooledModelOptions(options with { IdleUnloadDelay = minute }));
        var lasting = await AddAsync(Backend(), new LlamaCppPooledModelOptions(options with { IdleUnloadDelay = Timeout.InfiniteTimeSpan }));
        var none = await AddAsync(Backend(), new LlamaCppPooledModelOptions(options with { IdleUnloadDelay = TimeSpan.Zero }));
        await AskAsync(brief);
        await AskAsync(lasting);
        await AskAsync(none);
        Assert.Equal((1, 1, 0), (Loaded(brief), Loaded(lasting), Loaded(none)));

        time.Advance(minute);

        Assert.Equal((0, 1, Whole), (Loaded(brief), Loaded(lasting), Used));
        Assert.All(Unloads, reason => Assert.Equal(ModelUnloadReason.Idle, reason));
    }

    [Fact]
    public async Task Weights_of_unknown_size_are_counted_once_loaded_and_can_leave()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        var unknown = Backend();
        unknown.Memory = null;
        await AskAsync(await AddAsync(unknown));
        Assert.Equal(2_500, Used);

        await AskAsync(await AddAsync(Backend()));

        Assert.Equal((0, Whole), (unknown.LiveWeights, Used));
    }

    [Fact]
    public async Task After_a_failed_device_the_replica_finds_room_on_the_next_one()
    {
        _budget.SetMaxBytes(Second.Id, 3_000);
        var resident = await AddAsync(Backend(Second));
        await AskAsync(resident);
        var backend = Backend(Card, Second);
        backend.OnStartOn = target =>
        {
            if (target.Key == Card.Id)
            {
                throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelFailed));
            }
        };
        var model = await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu with { GpuFallback = LlamaCppGpuFallback.NextGpu }));

        Assert.Equal("Hello world", await AskAsync(model));

        Assert.Equal([Card.Id, Second.Id], backend.Targets);
        Assert.Equal((0, 0L, Whole), (Loaded(resident), Used, _budget.GetUsage(Second).EstimatedBytes));
    }

    [Fact]
    public async Task A_failed_load_gives_its_room_back()
    {
        var backend = Backend();
        backend.OnLoad = _ => throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelLoadFailed));
        var model = await AddAsync(backend);
        await Assert.ThrowsAsync<ChatFailureException>(() => AskAsync(model));
        Assert.Equal(0, Used);
    }

    [Fact]
    public async Task A_model_is_loaded_before_the_first_answer_and_unloaded_on_request()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        var backend = Backend();
        var (idle, model) = (await AddAsync(Backend()), await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu) { Replicas = 2 }));
        await idle.LoadAsync(Ct);

        await model.LoadAsync(Ct);
        await model.LoadAsync(Ct);

        Assert.Equal((0, 1, 1), (Loaded(idle), Loaded(model), backend.Loads));
        var answer = await BeginAsync(model);
        Assert.False(await model.UnloadAsync(Ct));
        await EndAsync(answer);
        Assert.True(await model.UnloadAsync(Ct));
        Assert.Equal((0, 0L), (Loaded(model), Used));
    }

    [Fact]
    public async Task Disposing_ends_answers_and_waits_and_gives_the_memory_back()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        FakeBackend[] backends = [Backend(), Backend(), Backend()];
        var busy = await AddAsync(backends[0]);
        var waiting = await AddAsync(backends[1]);
        var removed = await AddAsync(backends[2]);
        await removed.DisposeAsync();
        Assert.False(backends[2].VocabularyOpen);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => AskAsync(removed));

        var answer = await BeginAsync(busy);
        var asked = AskAsync(waiting);
        await WaitsAsync(asked);
        var disposing = _pool.DisposeAsync().AsTask();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => asked);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => EndAsync(answer));
        await disposing;
        Assert.Equal((0, 0L), (backends.Sum(backend => backend.LiveWeights), Used));
        Assert.All(backends, backend => Assert.False(backend.VocabularyOpen));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => AddAsync(Backend()));
    }

    [Fact]
    public async Task Options_and_requests_are_checked_at_once()
    {
        var options = new LlamaCppPooledModelOptions(OnGpu);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => AddAsync(Backend(), options with { Replicas = 0 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => AddAsync(Backend(), options with { MaxGpuMemoryBytes = -1 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => AddAsync(Backend(), new LlamaCppPooledModelOptions(OnGpu with { ContextTokens = 1 })));

        var model = await AddAsync(Backend());
        Assert.Equal(2, model.CountTokens("two words"));
        Assert.Equal(4096, model.Info.ContextTokens);
        Assert.Throws<ArgumentException>(() => { _ = model.GenerateAsync(Model.Question with { Thinking = true }, Ct); });
    }

    [Fact]
    public async Task Many_answers_of_many_models_stay_within_the_budget_and_all_end()
    {
        _budget.SetMaxBytes(Card.Id, 6_000);
        var most = 0L;
        var backends = new List<FakeBackend>();
        // One for each replica: the fake is not made for several at once.
        _next = () =>
        {
            var backend = Backend();
            backend.OnLoad = _ => InterlockedMax(ref most, Used);
            backends.Add(backend);
            return backend;
        };
        var models = new List<LlamaCppPooledModel>();
        for (var i = 0; i < 4; i++)
        {
            var idle = i % 2 == 0 ? TimeSpan.Zero : Timeout.InfiniteTimeSpan;
            models.Add(await _pool.AddAsync(new LlamaCppPooledModelOptions(OnGpu with { IdleUnloadDelay = idle }) { Replicas = 2 }, Ct));
        }

        var answers = await Task.WhenAll(Enumerable.Range(0, 400).Select(i => Task.Run(() => AskAsync(models[i * 7 % 4]), Ct))).WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.All(answers, answer => Assert.Equal("Hello world", answer));
        Assert.InRange(most, Whole, 6_000);
        Assert.InRange(backends.Sum(backend => backend.LiveWeights), 0, 2);
        await _pool.DisposeAsync();
        Assert.Equal((0, 0L), (backends.Sum(backend => backend.LiveWeights), Used));
    }

    private static void InterlockedMax(ref long target, long value)
    {
        long seen;
        while ((seen = Interlocked.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }
}
