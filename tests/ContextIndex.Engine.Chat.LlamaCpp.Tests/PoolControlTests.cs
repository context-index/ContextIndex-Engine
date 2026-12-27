// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>What a host controls in a pool: models it keeps, no waiting, the idle time, what it sees of the replicas and of evictions.</summary>
public sealed class PoolControlTests : IAsyncDisposable
{
    /// <summary>What a model of <see cref="Backend"/> takes with all its 25 layers.</summary>
    private const long Whole = 2_550;

    private static readonly GpuAdapter Card = new("gpu-card", "Card") { Kind = GpuKind.Discrete, MemoryBytes = 10_000 };
    private static readonly GpuAdapter Second = new("gpu-second", "Second") { Kind = GpuKind.Discrete, MemoryBytes = 10_000 };

    private readonly GpuMemoryBudget _budget = new();
    private readonly RecordingEventSink _events = new();
    private readonly LlamaCppModelPool _pool;
    private readonly List<LlamaCppEviction> _evictions = [];
    private Func<ILlamaBackend> _next = () => throw new InvalidOperationException();

    public PoolControlTests()
    {
        _pool = new LlamaCppModelPool(_budget, () => _next());
        _pool.Evicted += _evictions.Add;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LlamaCppModelOptions OnGpu => Model.Options with { GpuLayers = LlamaCppModelOptions.AllGpuLayers, Events = _events };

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

    private static async Task<string> AskAsync(IChatModel model)
    {
        var text = string.Empty;
        await foreach (var update in model.GenerateAsync(Model.Question, Ct))
        {
            text += (update as ChatModelText)?.Text;
        }
        return text;
    }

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

    private static async Task<ChatFailureException> FailsAsync(Task task) => await Assert.ThrowsAsync<ChatFailureException>(() => task);

    [Fact]
    public async Task A_kept_model_is_not_evicted_although_it_was_used_longest_ago()
    {
        _budget.SetMaxBytes(Card.Id, 6_000);
        var kept = await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnGpu) { Keep = true });
        var other = await AddAsync(Backend());
        var third = await AddAsync(Backend());
        await AskAsync(kept);
        await AskAsync(other);

        await AskAsync(third);

        Assert.Equal((1, 0, 1), (Loaded(kept), Loaded(other), Loaded(third)));
        var eviction = Assert.Single(_evictions);
        Assert.Same(other, eviction.Model);
        Assert.Same(third, eviction.For);
        Assert.Equal([ModelUnloadReason.Evicted], Unloads);
    }

    [Fact]
    public async Task When_only_kept_models_are_in_the_way_the_load_fails_and_does_not_wait()
    {
        _budget.SetMaxBytes(Card.Id, 6_000);
        var (first, second) = (await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnGpu) { Keep = true }), await AddAsync(Backend()));
        second.Keep = true;
        var third = await AddAsync(Backend());
        await AskAsync(first);
        await AskAsync(second);

        var failure = await FailsAsync(AskAsync(third));

        Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, failure.ErrorCode);
        Assert.Equal((1, 1, 0), (Loaded(first), Loaded(second), Loaded(third)));
        Assert.Empty(_evictions);

        // The host lets one go: it can be evicted now.
        second.Keep = false;
        await AskAsync(third);
        Assert.Equal((1, 0, 1), (Loaded(first), Loaded(second), Loaded(third)));
    }

    [Fact]
    public async Task A_kept_model_is_not_evicted_while_it_is_unused_and_the_other_waits_for_nothing()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        var kept = await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnGpu) { Keep = true });
        var other = await AddAsync(Backend());
        await AskAsync(kept);

        var failure = await FailsAsync(AskAsync(other));

        Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, failure.ErrorCode);
        Assert.Equal(1, Loaded(kept));
        Assert.Equal(Whole, _budget.GetUsage(Card).EstimatedBytes);
    }

    [Fact]
    public async Task A_model_that_does_not_wait_fails_at_once_while_answers_hold_the_memory()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        var busy = await AddAsync(Backend());
        var impatient = await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnGpu) { WaitForRoom = false });
        var answer = await BeginAsync(busy);

        var failure = await FailsAsync(AskAsync(impatient));
        Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, failure.ErrorCode);
        Assert.False(impatient.WaitForRoom);

        // Idle weights of others still give way to it, and the busy model was not touched.
        await EndAsync(answer);
        Assert.Equal("Hello world", await AskAsync(impatient));
        Assert.Equal([ModelUnloadReason.Evicted], Unloads);
    }

    [Fact]
    public async Task The_idle_time_can_change_while_the_weights_are_in_memory()
    {
        var time = new ManualTime();
        var minute = TimeSpan.FromMinutes(1);
        var model = await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnGpu with { TimeProvider = time, IdleUnloadDelay = TimeSpan.FromMinutes(10) }));
        await AskAsync(model);
        time.Advance(minute);
        Assert.Equal(TimeSpan.FromMinutes(10), model.IdleUnloadDelay);

        await model.SetIdleUnloadDelayAsync(2 * minute, Ct);
        Assert.Equal(2 * minute, model.IdleUnloadDelay);
        time.Advance(minute - TimeSpan.FromSeconds(1));
        Assert.Equal(1, Loaded(model));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(0, Loaded(model));

        // Infinite: the weights stay, and the timer that was armed before does not unload them.
        await AskAsync(model);
        await model.SetIdleUnloadDelayAsync(Timeout.InfiniteTimeSpan, Ct);
        time.Advance(TimeSpan.FromHours(5));
        Assert.Equal(1, Loaded(model));

        // Zero: out of memory now; and a delay already over unloads at once.
        await model.SetIdleUnloadDelayAsync(TimeSpan.Zero, Ct);
        Assert.Equal(0, Loaded(model));
        await model.SetIdleUnloadDelayAsync(Timeout.InfiniteTimeSpan, Ct);
        await AskAsync(model);
        time.Advance(5 * minute);
        await model.SetIdleUnloadDelayAsync(minute, Ct);
        Assert.Equal(0, Loaded(model));
        Assert.All(Unloads, reason => Assert.Equal(ModelUnloadReason.Idle, reason));
    }

    [Fact]
    public async Task The_new_idle_time_counts_for_an_answer_that_runs_now()
    {
        var time = new ManualTime();
        var model = await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnGpu with { TimeProvider = time, IdleUnloadDelay = Timeout.InfiniteTimeSpan }));
        var answer = await BeginAsync(model);

        await model.SetIdleUnloadDelayAsync(TimeSpan.Zero, Ct);
        Assert.Equal(1, Loaded(model));
        await EndAsync(answer);

        Assert.Equal(0, Loaded(model));
    }

    [Fact]
    public async Task A_wrong_idle_time_is_refused()
    {
        var model = await AddAsync(Backend());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => model.SetIdleUnloadDelayAsync(TimeSpan.FromSeconds(-5), Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => model.SetIdleUnloadDelayAsync(TimeSpan.FromDays(60), Ct));
    }

    [Fact]
    public async Task Each_replica_says_which_card_it_is_on_and_what_it_holds()
    {
        var model = await AddAsync(Backend(Card, Second), new LlamaCppPooledModelOptions(OnGpu) { Replicas = 2 });
        Assert.All(model.ReplicaInfos, info => Assert.Equal((false, 0), (info.Status.IsLoaded, info.GpuBytes)));
        Assert.Equal([0, 1], model.ReplicaInfos.Select(info => info.Index));

        await AskAsync(model);

        var loaded = Assert.Single(model.ReplicaInfos, info => info.Status.IsLoaded);
        Assert.Equal(Whole, loaded.GpuBytes);
        Assert.NotNull(loaded.Status.Gpu);
        Assert.Equal(0, model.ReplicaInfos.Where(info => !info.Status.IsLoaded).Sum(info => info.GpuBytes));
        Assert.Same(model, Assert.Single(_pool.Models));

        await model.UnloadAsync(Ct);
        Assert.All(model.ReplicaInfos, info => Assert.Equal(0, info.GpuBytes));
    }

    [Fact]
    public async Task An_eviction_says_which_replica_on_which_card_made_room_for_whom()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        var first = await AddAsync(Backend());
        var second = await AddAsync(Backend());
        await AskAsync(first);

        await AskAsync(second);

        var eviction = Assert.Single(_evictions);
        Assert.Equal((first, 0, Card.Id, Whole), (eviction.Model, eviction.ReplicaIndex, eviction.GpuId, eviction.GpuBytes));
        Assert.Same(second, eviction.For);
        Assert.Equal(Model.Options.ModelPath, first.Options.Model.ModelPath);
    }

    [Fact]
    public async Task A_handler_that_fails_does_not_break_the_load()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        _pool.Evicted += _ => throw new InvalidOperationException("the handler of the host");
        var first = await AddAsync(Backend());
        var second = await AddAsync(Backend());
        await AskAsync(first);

        Assert.Equal("Hello world", await AskAsync(second));
    }

    [Fact]
    public async Task A_model_that_falls_back_to_a_template_of_the_host_says_so()
    {
        var plain = await AddAsync(Backend());
        var backend = Backend();
        backend.ChatTemplate = FakeBackend.ToolTemplate;
        backend.Template = _ => throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatTemplateUnsupported));

        var fallback = await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu with { FallbackChatTemplate = messages => string.Concat(messages.Select(m => m.Content)) }));

        Assert.False(plain.UsesFallbackChatTemplate);
        Assert.True(fallback.UsesFallbackChatTemplate);
        Assert.False(fallback.Info.SupportsTools);
    }

    [Fact]
    public async Task A_model_that_asks_to_stay_can_be_disposed_and_leaves_the_pool()
    {
        var kept = await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnGpu) { Keep = true });
        await AskAsync(kept);

        await kept.DisposeAsync();

        Assert.Empty(_pool.Models);
        Assert.Equal(0, _budget.GetUsage(Card).EstimatedBytes);
    }
}
