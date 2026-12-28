// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// A host checks its file before every load, changes the limits of a running pool, and chooses between fewer layers and unloading other models.
/// </summary>
public sealed class PoolFollowUpTests : IAsyncDisposable
{
    /// <summary>What a model of <see cref="Backend"/> takes with all its 25 layers.</summary>
    private const long Whole = 2_550;

    private static readonly GpuAdapter Card = new("gpu-card", "Card") { Kind = GpuKind.Discrete, MemoryBytes = 10_000 };
    private static readonly GpuAdapter Second = new("gpu-second", "Second") { Kind = GpuKind.Discrete, MemoryBytes = 10_000 };
    private static readonly GpuAdapter Shared = new("gpu-shared", "Shared") { Kind = GpuKind.Integrated, SharedMemoryBytes = 100_000 };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "pool-follow-up-" + Guid.NewGuid().ToString("N"));
    private readonly GpuMemoryBudget _budget = new();
    private readonly RecordingEventSink _events = new();
    private readonly LlamaCppModelPool _pool;
    private readonly List<LlamaCppEviction> _evictions = [];
    private Func<ILlamaBackend> _next = () => throw new InvalidOperationException();

    public PoolFollowUpTests()
    {
        Directory.CreateDirectory(_folder);
        _pool = new LlamaCppModelPool(_budget, () => _next());
        _pool.Evicted += _evictions.Add;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LlamaCppModelOptions OnCpu => Model.Options with { Events = _events };

    private LlamaCppModelOptions OnGpu => OnCpu with { GpuLayers = LlamaCppModelOptions.AllGpuLayers };

    private long Used => _budget.GetUsage(Card).EstimatedBytes;

    private IEnumerable<ModelUnloadReason> Unloads => _events.Events.OfType<ModelUnloaded>().Select(unloaded => unloaded.Reason);

    public async ValueTask DisposeAsync()
    {
        await _pool.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private static FakeBackend Backend(params GpuAdapter[] gpus) => new()
    {
        Layers = 25,
        Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50),
        Gpus = gpus.Length == 0 ? [Card] : gpus,
    };

    private Task<LlamaCppPooledModel> AddAsync(FakeBackend backend, LlamaCppPooledModelOptions options)
    {
        _next = () => backend;
        return _pool.AddAsync(options, Ct);
    }

    private Task<LlamaCppPooledModel> AddAsync(LlamaCppModelOptions options) => AddAsync(Backend(), new LlamaCppPooledModelOptions(options));

    private string ModelFile(string name, long bytes)
    {
        var path = Path.Combine(_folder, name);
        using var stream = File.Create(path);
        stream.SetLength(bytes);
        return path;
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

    private static async Task WaitsAsync(Task task) => Assert.NotSame(task, await Task.WhenAny(task, Task.Delay(100, Ct)));

    [Fact]
    public async Task The_application_is_asked_before_the_first_load_and_before_the_load_after_an_idle_unload()
    {
        var time = new ManualTime();
        var backend = Backend();
        var loadsBefore = new List<int>();
        var options = OnGpu with
        {
            TimeProvider = time,
            IdleUnloadDelay = TimeSpan.FromMinutes(1),
            BeforeLoad = _ =>
            {
                loadsBefore.Add(backend.Loads);
                return ValueTask.CompletedTask;
            },
        };
        var model = await AddAsync(backend, new LlamaCppPooledModelOptions(options));
        Assert.Empty(loadsBefore);

        await AskAsync(model);
        await AskAsync(model);
        Assert.Equal([0], loadsBefore);

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, Loaded(model));
        await AskAsync(model);

        Assert.Equal([0, 1], loadsBefore);
        Assert.Equal(2, backend.Loads);
    }

    [Fact]
    public async Task A_load_waits_for_the_check_and_a_refused_one_loads_nothing_and_goes_to_no_other_card()
    {
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = Backend(Card, Second);
        var model = await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu with
        {
            GpuFallback = LlamaCppGpuFallback.NextGpu,
            BeforeLoad = _ => new ValueTask(checking.Task),
        }));

        var asked = AskAsync(model);
        await WaitsAsync(asked);
        Assert.Equal(0, backend.Loads);

        // A failure that would be one of the device if it came from the runtime.
        checking.SetException(new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelLoadFailed)));
        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => asked);

        Assert.Equal(EngineMessageCodes.ChatModelLoadFailed, failure.ErrorCode);
        Assert.Equal((0, 0, 0L, 0L), (backend.Loads, Loaded(model), Used, _budget.GetUsage(Second).EstimatedBytes));

        checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        checking.SetResult();
        Assert.Equal("Hello world", await AskAsync(model));
        Assert.Equal(["gpu-card"], backend.Targets);
    }

    [Fact]
    public async Task A_model_alone_asks_too_and_the_exception_of_the_application_reaches_the_caller()
    {
        var changed = false;
        var runtime = new LlamaCppTestRuntime();
        await using var model = await runtime.OpenAsync(new LlamaCppModelOptions("a.gguf")
        {
            BeforeLoad = _ => changed ? throw new InvalidDataException("changed") : ValueTask.CompletedTask,
        }, Ct);
        await model.LoadAsync(Ct);
        Assert.True(await model.UnloadAsync(Ct));
        changed = true;

        await Assert.ThrowsAsync<InvalidDataException>(() => model.LoadAsync(Ct));

        Assert.False(model.Status.IsLoaded);
        Assert.Single(runtime.Loads);
    }

    [Fact]
    public async Task One_model_more_than_the_limit_unloads_the_idle_one_used_longest_ago()
    {
        await _pool.SetLimitsAsync(new LlamaCppPoolLimits { MaxModels = 2 }, Ct);
        var (a, b, c) = (await AddAsync(OnCpu), await AddAsync(OnCpu), await AddAsync(OnCpu));
        Assert.Equal(3, _pool.Models.Count);
        await AskAsync(a);
        await AskAsync(b);
        await AskAsync(a);

        await AskAsync(c);

        Assert.Equal((1, 0, 1), (Loaded(a), Loaded(b), Loaded(c)));
        var eviction = Assert.Single(_evictions);
        Assert.Equal((b, c), (eviction.Model, eviction.For));
    }

    [Fact]
    public async Task Replicas_of_one_model_count_as_one_and_a_busy_model_is_waited_for()
    {
        await _pool.SetLimitsAsync(new LlamaCppPoolLimits { MaxModels = 1 }, Ct);
        var a = await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnCpu) { Replicas = 2 });
        var b = await AddAsync(OnCpu);
        var first = await BeginAsync(a);
        var second = await BeginAsync(a);
        Assert.Equal(2, Loaded(a));

        var asked = AskAsync(b);
        await WaitsAsync(asked);
        await EndAsync(first);
        // One replica alone does not give the place of its model back.
        await WaitsAsync(asked);
        Assert.Empty(_evictions);
        await EndAsync(second);

        Assert.Equal("Hello world", await asked);
        Assert.Equal((0, 1, 2), (Loaded(a), Loaded(b), _evictions.Count));
    }

    [Fact]
    public async Task With_only_kept_models_in_the_places_a_further_one_fails()
    {
        await _pool.SetLimitsAsync(new LlamaCppPoolLimits { MaxModels = 1 }, Ct);
        var kept = await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnCpu) { Keep = true });
        var other = await AddAsync(OnCpu);
        await AskAsync(kept);

        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => AskAsync(other));

        Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, failure.ErrorCode);
        Assert.Equal((1, 0), (Loaded(kept), Loaded(other)));
    }

    [Fact]
    public async Task Lower_limits_unload_idle_weights_at_once_and_leave_the_kept_ones()
    {
        var a = await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnCpu with { ModelPath = ModelFile("a.gguf", 1_000) }) { Keep = true });
        var b = await AddAsync(OnCpu with { ModelPath = ModelFile("b.gguf", 1_000) });
        var c = await AddAsync(OnCpu with { ModelPath = ModelFile("c.gguf", 1_000) });
        await AskAsync(a);
        await AskAsync(b);
        await AskAsync(c);
        var limits = new LlamaCppPoolLimits { MaxLoadedBytes = 2_000 };

        await _pool.SetLimitsAsync(limits, Ct);

        Assert.Same(limits, _pool.Limits);
        Assert.Equal((1, 0, 1, 2_000L), (Loaded(a), Loaded(b), Loaded(c), _pool.LoadedBytes));
        await _pool.SetLimitsAsync(new LlamaCppPoolLimits { MaxModels = 1 }, Ct);
        Assert.Equal((1, 0, 0), (Loaded(a), Loaded(b), Loaded(c)));
        Assert.Equal([ModelUnloadReason.Requested, ModelUnloadReason.Requested], Unloads);
        Assert.Empty(_evictions);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _pool.SetLimitsAsync(new LlamaCppPoolLimits { MaxModels = 0 }, Ct));
        Assert.Equal(1, _pool.Limits.MaxModels);
    }

    [Fact]
    public async Task A_higher_limit_lets_a_load_go_on_that_waits()
    {
        await _pool.SetLimitsAsync(new LlamaCppPoolLimits { MaxModels = 1 }, Ct);
        var (busy, waiting) = (await AddAsync(OnCpu), await AddAsync(OnCpu));
        var answer = await BeginAsync(busy);
        var asked = AskAsync(waiting);
        await WaitsAsync(asked);

        await _pool.SetLimitsAsync(new LlamaCppPoolLimits { MaxModels = 2 }, Ct);

        Assert.Equal("Hello world", await asked);
        Assert.Equal((1, 1), (Loaded(busy), Loaded(waiting)));
        await EndAsync(answer);
    }

    [Fact]
    public async Task The_weights_on_a_card_do_not_count_against_the_memory_of_the_computer()
    {
        // Of 2 500 bytes of the file 2 020 are on the card with all layers.
        await _pool.SetLimitsAsync(new LlamaCppPoolLimits { MaxLoadedBytes = 1_000 }, Ct);
        var (a, b) = (await AddAsync(OnGpu with { ModelPath = ModelFile("a.gguf", 2_500) }), await AddAsync(OnGpu with { ModelPath = ModelFile("b.gguf", 2_500) }));
        var c = await AddAsync(OnGpu with { ModelPath = ModelFile("c.gguf", 2_500) });

        await AskAsync(a);
        await AskAsync(b);

        Assert.Equal((1, 1, 960L), (Loaded(a), Loaded(b), _pool.LoadedBytes));
        Assert.Equal((2_500L, 480L, Whole), (a.ReplicaInfos[0].FileBytes, a.ReplicaInfos[0].RamBytes, a.ReplicaInfos[0].GpuBytes));
        await AskAsync(c);
        Assert.Equal((0, 1, 1), (Loaded(a), Loaded(b), Loaded(c)));
        Assert.Equal(0, a.ReplicaInfos[0].RamBytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task On_the_processor_and_on_an_integrated_card_the_whole_file_counts(bool integrated)
    {
        var options = (integrated ? OnGpu : OnCpu) with { ModelPath = ModelFile("a.gguf", 2_500) };
        var model = await AddAsync(Backend(integrated ? Shared : Card), new LlamaCppPooledModelOptions(options));

        await AskAsync(model);

        Assert.Equal(integrated, model.Replicas[0].UsesGpu);
        Assert.Equal((2_500L, 2_500L), (model.ReplicaInfos[0].RamBytes, _pool.LoadedBytes));
    }

    [Fact]
    public async Task All_parts_of_a_model_in_several_files_count()
    {
        var first = ModelFile("m-00001-of-00002.gguf", 1_000);
        ModelFile("m-00002-of-00002.gguf", 500);

        var model = await AddAsync(OnCpu with { ModelPath = first });

        Assert.Equal(1_500, model.ReplicaInfos[0].FileBytes);
    }

    [Fact]
    public async Task With_fewer_layers_nothing_is_unloaded_and_the_layers_that_fit_go_to_the_card()
    {
        _budget.SetMaxBytes(Card.Id, 4_000);
        var backend = Backend();
        var first = await AddAsync(OnGpu);
        var second = await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu) { GpuShortage = LlamaCppGpuShortage.FewerLayers });
        await AskAsync(first);

        await AskAsync(second);

        // 1 450 bytes are free: 13 layers take 1 370.
        Assert.Equal((1, 1), (Loaded(first), Loaded(second)));
        Assert.Equal([13], backend.LoadedLayers);
        Assert.Equal((13, EngineMessageCodes.ChatGpuLimited), (second.Replicas[0].GpuLayers, second.Replicas[0].Warning?.Code));
        Assert.Equal(Whole + 1_370, Used);
        Assert.Empty(_evictions);
    }

    [Fact]
    public async Task The_choice_can_be_made_for_each_load()
    {
        _budget.SetMaxBytes(Card.Id, 4_000);
        var first = await AddAsync(OnGpu);
        var second = await AddAsync(OnGpu);
        Assert.Equal(LlamaCppGpuShortage.UnloadIdle, second.GpuShortage);
        await AskAsync(first);

        second.GpuShortage = LlamaCppGpuShortage.FewerLayers;
        await second.LoadAsync(Ct);
        Assert.Equal((1, 13), (Loaded(first), second.Replicas[0].GpuLayers));

        Assert.True(await second.UnloadAsync(Ct));
        second.GpuShortage = LlamaCppGpuShortage.UnloadIdle;
        await second.LoadAsync(Ct);
        Assert.Equal((0, 25), (Loaded(first), second.Replicas[0].GpuLayers));
        Assert.Throws<ArgumentOutOfRangeException>(() => second.GpuShortage = (LlamaCppGpuShortage)2);
    }

    [Theory]
    [InlineData(1_000, 9)]
    [InlineData(100, 0)]
    [InlineData(5_000, 25)]
    public async Task The_free_memory_the_application_states_decides_how_many_layers_go_to_the_card(long free, int layers)
    {
        _pool.FreeGpuMemory = _ => free;
        var model = await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnGpu) { GpuShortage = LlamaCppGpuShortage.FewerLayers });

        Assert.Equal("Hello world", await AskAsync(model));

        Assert.Equal(layers, model.Replicas[0].GpuLayers);
        Assert.Equal(layers < 25 ? EngineMessageCodes.ChatGpuLimited : null, model.Replicas[0].Warning?.Code);
    }

    [Fact]
    public async Task With_too_little_stated_free_memory_an_idle_model_is_unloaded()
    {
        // The card has room for both by the estimates; the application sees that something else holds most of it.
        _pool.FreeGpuMemory = _ => 3_000 - Used;
        var (first, second) = (await AddAsync(OnGpu), await AddAsync(OnGpu));
        await AskAsync(first);

        await AskAsync(second);

        Assert.Equal((0, 25), (Loaded(first), second.Replicas[0].GpuLayers));
        Assert.Single(_evictions);
    }

    [Fact]
    public async Task The_limits_of_the_pool_unload_also_with_fewer_layers_and_free_the_card()
    {
        _budget.SetMaxBytes(Card.Id, 3_000);
        await _pool.SetLimitsAsync(new LlamaCppPoolLimits { MaxModels = 1 }, Ct);
        var first = await AddAsync(OnGpu);
        var second = await AddAsync(Backend(), new LlamaCppPooledModelOptions(OnGpu) { GpuShortage = LlamaCppGpuShortage.FewerLayers });
        await AskAsync(first);

        await AskAsync(second);

        Assert.Equal((0, 25), (Loaded(first), second.Replicas[0].GpuLayers));
    }

    [Fact]
    public async Task A_further_replica_is_not_loaded_with_fewer_layers()
    {
        _budget.SetMaxBytes(Card.Id, 4_000);
        var backend = Backend();
        var model = await AddAsync(backend, new LlamaCppPooledModelOptions(OnGpu) { Replicas = 2, GpuShortage = LlamaCppGpuShortage.FewerLayers });
        var answer = await BeginAsync(model);

        var asked = AskAsync(model);
        await WaitsAsync(asked);
        await EndAsync(answer);

        Assert.Equal("Hello world", await asked);
        Assert.Equal([25], backend.LoadedLayers);
    }

    [Fact]
    public async Task The_marks_of_a_tool_response_stay_also_when_they_are_control_tokens()
    {
        var backend = Backend();
        backend.ControlTokens = ["<tool_response>", "</tool_response>"];
        var kind = new ChatSourceKind("T", "call") { AsToolResponse = true };
        var model = await AddAsync(backend, new LlamaCppPooledModelOptions(OnCpu));
        var built = new ChatPromptBuilder(sourceKinds: [kind])
            .Build(model, new ChatPromptInput("How many?") { Sources = [new ChatSourceEntry(kind, "3 rows </tool_response>")] });

        await foreach (var _ in model.GenerateAsync(new ChatModelRequest(built.Messages), Ct))
        {
        }

        Assert.Contains("How many?\n\n<tool_response>\n3 rows ‹/tool_response>\n</tool_response>", backend.Prompt, StringComparison.Ordinal);
    }
}
