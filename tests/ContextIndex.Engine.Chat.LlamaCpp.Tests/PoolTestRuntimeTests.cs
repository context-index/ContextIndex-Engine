// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// A host tests its use of a <see cref="LlamaCppModelPool"/> with <see cref="LlamaCppTestRuntime.CreatePool"/>, as written here: only public
/// members, no model file with a header, no native library and no graphics processor. The limits of the pool are tried the same way.
/// </summary>
public sealed class PoolTestRuntimeTests : IAsyncDisposable
{
    private static readonly GpuAdapter Card = new("gpu-card", "Card") { Kind = GpuKind.Discrete, MemoryBytes = 8L << 30 };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "pool-test-runtime-" + Guid.NewGuid().ToString("N"));
    private readonly List<LlamaCppModelPool> _pools = [];

    public PoolTestRuntimeTests() => Directory.CreateDirectory(_folder);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var pool in _pools)
        {
            await pool.DisposeAsync();
        }
        Directory.Delete(_folder, recursive: true);
    }

    private LlamaCppModelPool Pool(LlamaCppTestRuntime runtime, GpuMemoryBudget? budget = null, LlamaCppPoolLimits? limits = null)
    {
        var pool = runtime.CreatePool(budget, limits);
        _pools.Add(pool);
        return pool;
    }

    /// <summary>A model file of a size; the test runtime reads nothing of it.</summary>
    private string File(string name, long bytes)
    {
        var path = Path.Combine(_folder, name);
        using var stream = System.IO.File.Create(path);
        stream.SetLength(bytes);
        return path;
    }

    private static LlamaCppPooledModelOptions Cpu(string path, bool keep = false) => new(new LlamaCppModelOptions(path)) { Keep = keep };

    private static async Task<string> AskAsync(LlamaCppPooledModel model)
    {
        var text = string.Empty;
        await foreach (var update in model.GenerateAsync(Model.Question, Ct))
        {
            text += (update as ChatModelText)?.Text;
        }
        return text;
    }

    [Fact]
    public async Task A_pool_runs_on_the_test_runtime_without_a_file_a_library_or_a_card()
    {
        var runtime = new LlamaCppTestRuntime { Answer = prompt => prompt.Contains("Who", StringComparison.Ordinal) ? ["It", " is", " me."] : [] };
        var pool = Pool(runtime);

        var model = await pool.AddAsync(Cpu("there is no such file.gguf"), Ct);

        Assert.Equal("It is me.", await AskAsync(model));
        Assert.Equal([null], runtime.Loads);
        Assert.True(model.Replicas[0].IsLoaded);
        Assert.False(model.UsesFallbackChatTemplate);
    }

    [Fact]
    public async Task Models_share_the_memory_of_the_made_up_cards_and_the_pool_makes_room()
    {
        var runtime = new LlamaCppTestRuntime { Gpus = [Card], LayerMemoryBytes = 100L << 20 };
        var budget = new GpuMemoryBudget();
        budget.SetMaxBytes(Card.Id, 3L << 30);
        var pool = Pool(runtime, budget);
        var options = new LlamaCppPooledModelOptions(new LlamaCppModelOptions("a.gguf") { GpuLayers = LlamaCppModelOptions.AllGpuLayers });
        var first = await pool.AddAsync(options, Ct);
        var second = await pool.AddAsync(options, Ct);
        var evictions = new List<LlamaCppEviction>();
        pool.Evicted += evictions.Add;

        await AskAsync(first);
        await AskAsync(second);

        Assert.Equal((false, true), (first.Replicas[0].IsLoaded, second.Replicas[0].IsLoaded));
        Assert.Equal((Card, true), (second.ReplicaInfos[0].Status.Gpu, second.ReplicaInfos[0].GpuBytes > 0));
        var eviction = Assert.Single(evictions);
        Assert.Equal((first, second, Card.Id), (eviction.Model, eviction.For, eviction.GpuId));
        Assert.Equal(["gpu-card", "gpu-card"], runtime.Loads);
    }

    [Fact]
    public async Task The_number_of_models_in_memory_can_be_capped_and_changed()
    {
        var pool = Pool(new LlamaCppTestRuntime(), limits: new LlamaCppPoolLimits { MaxModels = 1 });
        var first = await pool.AddAsync(Cpu("a.gguf"), Ct);
        var second = await pool.AddAsync(Cpu("b.gguf"), Ct);
        await AskAsync(first);

        await AskAsync(second);
        Assert.Equal((false, true), (first.Replicas[0].IsLoaded, second.Replicas[0].IsLoaded));

        await pool.SetLimitsAsync(new LlamaCppPoolLimits { MaxModels = 2 }, Ct);
        await AskAsync(first);
        Assert.Equal((true, true), (first.Replicas[0].IsLoaded, second.Replicas[0].IsLoaded));
    }

    [Fact]
    public void A_limit_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LlamaCppModelPool(null, new LlamaCppPoolLimits { MaxModels = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LlamaCppModelPool(null, new LlamaCppPoolLimits { MaxLoadedBytes = 0 }));
    }

    [Fact]
    public async Task The_memory_of_the_computer_can_be_capped_and_the_model_used_longest_ago_leaves()
    {
        var pool = Pool(new LlamaCppTestRuntime(), limits: new LlamaCppPoolLimits { MaxLoadedBytes = 2_500 });
        var (a, b, c) = (await pool.AddAsync(Cpu(File("a.gguf", 1_000)), Ct), await pool.AddAsync(Cpu(File("b.gguf", 1_000)), Ct), await pool.AddAsync(Cpu(File("c.gguf", 1_000)), Ct));
        var evictions = new List<LlamaCppEviction>();
        pool.Evicted += evictions.Add;
        await AskAsync(a);
        await AskAsync(b);
        Assert.Equal(2_000, pool.LoadedBytes);

        await AskAsync(c);

        Assert.Equal((false, true, true), (a.Replicas[0].IsLoaded, b.Replicas[0].IsLoaded, c.Replicas[0].IsLoaded));
        Assert.Equal(2_000, pool.LoadedBytes);
        var eviction = Assert.Single(evictions);
        Assert.Equal((a, c, 1_000), (eviction.Model, eviction.For, eviction.FileBytes));
        Assert.Equal(1_000, a.ReplicaInfos[0].FileBytes);
    }

    [Fact]
    public async Task Kept_models_count_against_the_memory_and_are_never_evicted_for_it()
    {
        var pool = Pool(new LlamaCppTestRuntime(), limits: new LlamaCppPoolLimits { MaxLoadedBytes = 2_500 });
        var (a, b) = (await pool.AddAsync(Cpu(File("a.gguf", 1_000), keep: true), Ct), await pool.AddAsync(Cpu(File("b.gguf", 1_000), keep: true), Ct));
        var c = await pool.AddAsync(Cpu(File("c.gguf", 1_000)), Ct);
        await AskAsync(a);
        await AskAsync(b);

        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => AskAsync(c));

        Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, failure.ErrorCode);
        Assert.Equal((true, true, false), (a.Replicas[0].IsLoaded, b.Replicas[0].IsLoaded, c.Replicas[0].IsLoaded));
    }

    [Fact]
    public async Task A_model_larger_than_the_limit_never_loads_and_a_free_slot_is_found_after_an_unload()
    {
        var pool = Pool(new LlamaCppTestRuntime(), limits: new LlamaCppPoolLimits { MaxLoadedBytes = 1_500 });
        var large = await pool.AddAsync(Cpu(File("large.gguf", 2_000)), Ct);
        var small = await pool.AddAsync(Cpu(File("small.gguf", 1_000)), Ct);

        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => AskAsync(large));

        Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, failure.ErrorCode);
        Assert.Equal("Hello world", await AskAsync(small));
        Assert.Equal(1_000, pool.LoadedBytes);
        Assert.True(await small.UnloadAsync(Ct));
        Assert.Equal(0, pool.LoadedBytes);
    }

    [Fact]
    public async Task A_load_waits_for_an_answer_that_holds_the_memory_of_the_computer()
    {
        var pool = Pool(new LlamaCppTestRuntime { Answer = _ => Slow() }, limits: new LlamaCppPoolLimits { MaxLoadedBytes = 1_500 });
        var (busy, waiting) = (await pool.AddAsync(Cpu(File("a.gguf", 1_000)), Ct), await pool.AddAsync(Cpu(File("b.gguf", 1_000)), Ct));
        var running = busy.GenerateAsync(Model.Question, Ct).GetAsyncEnumerator(Ct);
        Assert.True(await running.MoveNextAsync());

        var asked = AskAsync(waiting);
        Assert.NotSame(asked, await Task.WhenAny(asked, Task.Delay(100, Ct)));
        Assert.True(busy.Replicas[0].IsLoaded);

        _release.Set();
        while (await running.MoveNextAsync())
        {
        }
        await running.DisposeAsync();
        Assert.Equal("Hello world", await asked);
        Assert.False(busy.Replicas[0].IsLoaded);
    }

    private readonly ManualResetEventSlim _release = new(false);

    private IEnumerable<string> Slow()
    {
        yield return "Hello";
        _release.Wait(Ct);
        yield return " ";
        yield return "world";
    }
}
