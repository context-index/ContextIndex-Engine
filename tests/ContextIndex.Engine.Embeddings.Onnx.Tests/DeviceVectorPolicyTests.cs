// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The policies on their own.</summary>
public sealed class DeviceVectorPoliciesTests
{
    private static async Task<DeviceVectorDecision> DecideAsync(IDeviceVectorPolicy policy, double cosine) => await policy.DecideAsync(
        new DeviceVectorComparison("gpu", "space", cosine, DeviceVectorReference.Stored), TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(1, true)]
    [InlineData(0.99, true)]
    [InlineData(0.98999999, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(double.NaN, false)]
    public async Task A_device_fits_from_the_limit_on(double cosine, bool fits)
    {
        Assert.Equal(fits ? DeviceVectorDecision.Use : DeviceVectorDecision.Refuse, await DecideAsync(DeviceVectorPolicies.Default, cosine));
        Assert.Equal(fits ? DeviceVectorDecision.Use : DeviceVectorDecision.Refuse, await DecideAsync(DeviceVectorPolicies.RefuseBelow(0.99), cosine));
        Assert.Equal(fits ? DeviceVectorDecision.Use : DeviceVectorDecision.QueriesOnly, await DecideAsync(DeviceVectorPolicies.QueriesOnlyBelow(0.99), cosine));
        Assert.Equal(fits ? DeviceVectorDecision.Use : DeviceVectorDecision.UseAndMark, await DecideAsync(DeviceVectorPolicies.UseAndMarkBelow(0.99), cosine));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.5)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void A_limit_that_makes_no_sense_is_refused(double limit)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DeviceVectorPolicies.RefuseBelow(limit));
        Assert.Throws<ArgumentOutOfRangeException>(() => DeviceVectorPolicies.QueriesOnlyBelow(limit));
        Assert.Throws<ArgumentOutOfRangeException>(() => DeviceVectorPolicies.UseAndMarkBelow(limit));
    }

    [Fact]
    public void An_unset_decision_refuses() => Assert.Equal(DeviceVectorDecision.Refuse, default(DeviceVectorDecision));
}

/// <summary>What the provider does with the decisions. The devices are stand-ins on the processor; "bad" ones run a model with other vectors.</summary>
public sealed class DeviceVectorCheckTests : StoreTestBase<InMemoryStoreFactory>, IAsyncDisposable
{
    private readonly TestModel _files = new();
    private readonly Probes _probes = new();
    private readonly List<string> _opened = [];

    public DeviceVectorCheckTests() => _files.WriteGraph("bad.onnx", TestGraph.Plain, seed: 2);

    private sealed class Device(string id, bool batches = false) : IExecutionProviderModule
    {
        public string DeviceId => id;

        public bool UsesBatches => batches;

        public void Configure(SessionOptions options)
        {
        }
    }

    private sealed class Probes : IProbeVectorStore
    {
        public Dictionary<string, IReadOnlyList<ReadOnlyMemory<float>>> Stored { get; } = [];

        public ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default) =>
            new(Stored.GetValueOrDefault(key));

        public ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default)
        {
            Stored.Add(key, vectors);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Policy(Func<DeviceVectorComparison, CancellationToken, DeviceVectorDecision> decide) : IDeviceVectorPolicy
    {
        public List<DeviceVectorComparison> Asked { get; } = [];

        public ValueTask<DeviceVectorDecision> DecideAsync(DeviceVectorComparison comparison, CancellationToken cancellationToken = default)
        {
            Asked.Add(comparison);
            return ValueTask.FromResult(decide(comparison, cancellationToken));
        }
    }

    private static IDeviceVectorPolicy Below(DeviceVectorDecision decision) => decision switch
    {
        DeviceVectorDecision.QueriesOnly => DeviceVectorPolicies.QueriesOnlyBelow(0.99),
        DeviceVectorDecision.UseAndMark => DeviceVectorPolicies.UseAndMarkBelow(0.99),
        _ => DeviceVectorPolicies.RefuseBelow(0.99),
    };

    private InferenceSession Open(IExecutionProviderModule module, string path)
    {
        _opened.Add(module.DeviceId);
        return OnnxEmbeddingProvider.OpenSession(
            module, module.DeviceId.StartsWith("bad", StringComparison.Ordinal) ? Path.Combine(Path.GetDirectoryName(path)!, "bad.onnx") : path);
    }

    private OnnxEmbeddingProvider Provider(IDeviceVectorPolicy? policy, params string[] devices) => Provider(new OnnxEmbeddingOptions
    {
        DeviceVectors = policy ?? DeviceVectorPolicies.Default, Devices = [.. devices.Select(id => new Device(id))],
    });

    private OnnxEmbeddingProvider Provider(OnnxEmbeddingOptions options, OnnxEmbeddingModel? model = null) => new(
        model ?? TestModel.Definition, _files.Source,
        options.OpenSession == new OnnxEmbeddingOptions().OpenSession
            ? options with { ProbeVectors = _probes, OpenSession = Open }
            : options with { ProbeVectors = _probes });

    /// <summary>The index was built with the good device.</summary>
    private async Task StoreProbesAsync()
    {
        await using var first = Provider(null, "good");
        await first.LoadAsync(Ct);
        Assert.Single(_probes.Stored);
        _opened.Clear();
    }

    private static async Task<IReadOnlyList<EmbeddingResult>> PassagesAsync(OnnxEmbeddingProvider provider, params string[] texts) =>
        await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);

    private static async Task<EmbeddingException> RefusedAsync(OnnxEmbeddingProvider provider) =>
        await Assert.ThrowsAsync<EmbeddingException>(() => provider.LoadAsync(Ct));

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        _files.Dispose();
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task By_default_a_deviating_device_is_refused_and_the_status_says_why()
    {
        await StoreProbesAsync();
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [new Device("bad"), new Device("good")] });
        var results = await PassagesAsync(provider, "red", TestModel.FailingWord);

        Assert.Equal([EmbeddingDeviceState.Inconsistent, EmbeddingDeviceState.Active], provider.Devices.Select(device => device.State));
        Assert.Equal([DeviceVectorDecision.Refuse, DeviceVectorDecision.Use], provider.Devices.Select(device => device.Decision!.Value));
        Assert.Equal([EngineMessageCodes.EmbeddingDeviceMismatch, null], provider.Devices.Select(device => device.Error));
        Assert.True(provider.Devices[0].StoredCosine < 0.99);
        Assert.Equal(1, provider.Devices[1].StoredCosine!.Value, 6);
        // A text that failed names its device too.
        Assert.Equal([("good", false), ("good", false)], results.Select(result => (result.DeviceId!, result.Deviates)));
        Assert.Equal(["bad", "good"], _opened);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Without_stored_vectors_the_policy_is_not_asked()
    {
        var policy = new Policy((_, _) => DeviceVectorDecision.Refuse);
        await using var provider = Provider(policy, "good");
        await provider.LoadAsync(Ct);
        var status = Assert.Single(provider.Devices);
        Assert.Equal((EmbeddingDeviceState.Active, (double?)null, (DeviceVectorDecision?)null), (status.State, status.StoredCosine, status.Decision));
        Assert.Empty(policy.Asked);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_policy_is_asked_for_every_compared_device_and_alone_owns_the_limit()
    {
        await StoreProbesAsync();
        var policy = new Policy((comparison, _) => comparison.DeviceId == "bad" ? DeviceVectorDecision.Use : DeviceVectorDecision.Refuse);
        await using var provider = Provider(policy, "good", "bad");
        var result = (await PassagesAsync(provider, "red"))[0];

        Assert.Equal(("bad", false), (result.DeviceId!, result.Deviates));
        Assert.Equal(["good", "bad"], policy.Asked.Select(comparison => comparison.DeviceId));
        Assert.All(policy.Asked, comparison => Assert.Equal((provider.Space.Id, DeviceVectorReference.Stored), (comparison.SpaceId, comparison.Reference)));
        Assert.Equal(1, policy.Asked[0].MinCosine, 6);
        Assert.Equal(policy.Asked.Select(comparison => (double?)comparison.MinCosine), provider.Devices.Select(device => device.StoredCosine));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_marked_device_computes_everything_and_its_results_say_so(bool batches)
    {
        await StoreProbesAsync();
        var stored = _probes.Stored.Values.Single();
        await using var plain = new OnnxEmbeddingProvider(TestModel.Definition with { ModelFile = "bad.onnx" }, _files.Source);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            DeviceVectors = DeviceVectorPolicies.UseAndMarkBelow(0.99), Devices = [new Device("bad", batches)],
        });
        string[] texts = ["red", TestModel.FailingWord, "green blue", TestModel.NanWord];
        foreach (var purpose in new[] { EmbeddingPurpose.Passage, EmbeddingPurpose.Query })
        {
            var expected = await plain.EmbedAsync(texts, purpose, Ct);
            var results = await provider.EmbedAsync(texts, purpose, Ct);
            Assert.All(results, result => Assert.Equal("bad", result.DeviceId));
            // Only a vector can deviate.
            Assert.Equal([true, false, true, false], results.Select(result => result.Deviates));
            Assert.All(expected.Zip(results), pair => Assert.Equal(pair.First.Vector.ToArray(), pair.Second.Vector.ToArray(), (a, b) => Math.Abs(a - b) < 1e-5f));
        }
        var status = Assert.Single(provider.Devices);
        Assert.Equal((EmbeddingDeviceState.Active, DeviceVectorDecision.UseAndMark, (string?)null, true),
            (status.State, status.Decision!.Value, status.Error, status.BatchIndependent));
        // Nothing else was left to try, so the model was loaded once; and the vectors of the index stay the reference.
        Assert.Equal(["bad"], _opened);
        Assert.Same(stored, _probes.Stored.Values.Single());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_for_queries_searches_and_leaves_the_passages_pending()
    {
        await StoreProbesAsync();
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("red", "red red"), Doc("green", "green green"));
        await using (var good = Provider(null, "good"))
        {
            await new CollectionEmbedder(store, good).RunAsync(CollectionA, cancellationToken: Ct);
        }
        await WriteAsync(store, Doc("blue", "blue blue"));
        await using var provider = Provider(DeviceVectorPolicies.QueriesOnlyBelow(0.99), "bad");

        await provider.LoadAsync(Ct);
        var exception = await Assert.ThrowsAsync<EmbeddingException>(
            () => new CollectionEmbedder(store, provider).RunAsync(CollectionA, cancellationToken: Ct));

        Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, exception.ErrorCode);
        Assert.Equal("bad", exception.EngineMessage.Args["Device"]);
        Assert.Equal(Math.Round(provider.Devices[0].StoredCosine!.Value, 4).ToString(CultureInfo.InvariantCulture), exception.EngineMessage.Args["Cosine"]);
        Assert.Single((await store.GetPendingEmbeddingsPageAsync(CollectionA, provider.Space.Id, null, 10, Ct)).Items);
        Assert.Empty(await PassagesAsync(provider));

        var query = (await provider.EmbedAsync(["red"], EmbeddingPurpose.Query, Ct))[0];
        Assert.Equal((null, "bad", false), (query.Error, query.DeviceId, query.Deviates));
        using var searcher = new HybridSearcher(store, new HybridSearchOptions { EmbedderFor = _ => provider.ToQueryEmbedder() });
        var found = await searcher.SearchAsync(new SearchQuery("green", [CollectionA], SearchMode.Semantic), Ct);
        Assert.Equal(2, found.Hits.Count);
        Assert.Empty(found.Warnings);

        var status = Assert.Single(provider.Devices);
        Assert.Equal((EmbeddingDeviceState.Active, DeviceVectorDecision.QueriesOnly), (status.State, status.Decision!.Value));
        Assert.True(provider.IsLoaded);
        Assert.Equal(["bad"], _opened.Skip(1));
    }

    [Theory]
    [InlineData(DeviceVectorDecision.QueriesOnly, EmbeddingDeviceUse.First)]
    [InlineData(DeviceVectorDecision.QueriesOnly, EmbeddingDeviceUse.All)]
    [InlineData(DeviceVectorDecision.UseAndMark, EmbeddingDeviceUse.First)]
    [InlineData(DeviceVectorDecision.UseAndMark, EmbeddingDeviceUse.All)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_fits_wins_over_one_that_deviates(DeviceVectorDecision decision, EmbeddingDeviceUse use)
    {
        await StoreProbesAsync();
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            DeviceVectors = Below(decision), DeviceUse = use, Devices = [new Device("bad"), new Device("good"), new Device("bad:2")],
        });
        var results = await PassagesAsync(provider, [.. Enumerable.Repeat("red", 50)]);
        Assert.All(results, result => Assert.Equal((null, "good", false), (result.Error, result.DeviceId, result.Deviates)));
        // With First nothing after the device that fits is tried.
        var tried = use == EmbeddingDeviceUse.First ? 2 : 3;
        EmbeddingDeviceState[] states = [EmbeddingDeviceState.Inconsistent, EmbeddingDeviceState.Active, EmbeddingDeviceState.Inconsistent];
        string[] opened = ["bad", "good", "bad:2"];
        Assert.Equal(states.Take(tried), provider.Devices.Select(device => device.State));
        Assert.Equal((decision, EngineMessageCodes.EmbeddingDeviceMismatch), (provider.Devices[0].Decision!.Value, provider.Devices[0].Error));
        Assert.Equal(opened.Take(tried), _opened);
    }

    [Theory]
    [InlineData(EmbeddingDeviceUse.First)]
    [InlineData(EmbeddingDeviceUse.All)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task When_none_fits_the_first_deviating_device_works_alone(EmbeddingDeviceUse use)
    {
        await StoreProbesAsync();
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            DeviceVectors = DeviceVectorPolicies.UseAndMarkBelow(0.99), DeviceUse = use, Devices = [new Device("bad:1", batches: true), new Device("bad:2")],
        });
        var results = await PassagesAsync(provider, [.. Enumerable.Repeat("red", 50)]);
        Assert.All(results, result => Assert.Equal((null, "bad:1", true), (result.Error, result.DeviceId, result.Deviates)));
        // In the order of the list, and closed while the second one was tried.
        Assert.Equal([("bad:1", EmbeddingDeviceState.Active), ("bad:2", EmbeddingDeviceState.Inconsistent)], provider.Devices.Select(device => (device.DeviceId, device.State)));
        Assert.Equal(["bad:1", "bad:2", "bad:1"], _opened);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_deviating_device_that_does_not_open_again_is_replaced_by_the_next_one()
    {
        await StoreProbesAsync();
        await using (var provider = Provider(new OnnxEmbeddingOptions
        {
            DeviceVectors = DeviceVectorPolicies.UseAndMarkBelow(0.99),
            Devices = [new Device("bad:1"), new Device("bad:2")],
            OpenSession = (module, path) =>
                module.DeviceId == "bad:1" && _opened.Contains("bad:1") ? throw new TimeoutException() : Open(module, path),
        }))
        {
            Assert.Equal("bad:2", (await PassagesAsync(provider, "red"))[0].DeviceId);
            Assert.Equal([EmbeddingDeviceState.Failed, EmbeddingDeviceState.Active], provider.Devices.Select(device => device.State));
            Assert.Equal((nameof(TimeoutException), DeviceVectorDecision.UseAndMark), (provider.Devices[0].Error, provider.Devices[0].Decision!.Value));
        }
        _opened.Clear();
        await using var alone = Provider(new OnnxEmbeddingOptions
        {
            DeviceVectors = DeviceVectorPolicies.UseAndMarkBelow(0.99),
            Devices = [new Device("bad:1"), new Device("absent")],
            OpenSession = (module, path) => module.DeviceId == "absent" || _opened.Count > 0 ? throw new TimeoutException() : Open(module, path),
        });
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, (await RefusedAsync(alone)).ErrorCode);
        Assert.All(alone.Devices, device => Assert.Equal(EmbeddingDeviceState.Failed, device.State));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_policy_without_an_answer_refuses(bool throws)
    {
        await StoreProbesAsync();
        // The cancellation of something else is an exception like any other.
        await using var provider = Provider(new Policy((_, _) => throws ? throw new OperationCanceledException() : (DeviceVectorDecision)99), "good");
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, (await RefusedAsync(provider)).ErrorCode);
        var status = Assert.Single(provider.Devices);
        Assert.Equal((EmbeddingDeviceState.Inconsistent, DeviceVectorDecision.Refuse), (status.State, status.Decision!.Value));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_during_the_decision_ends_the_load()
    {
        await StoreProbesAsync();
        using var cancel = new CancellationTokenSource();
        await using var provider = Provider(new Policy((_, token) =>
        {
            cancel.Cancel();
            token.ThrowIfCancellationRequested();
            return DeviceVectorDecision.Use;
        }), "good");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.LoadAsync(cancel.Token));
        Assert.False(provider.IsLoaded);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Stored_values_that_are_no_numbers_do_not_fit_and_the_profile_is_still_written()
    {
        await StoreProbesAsync();
        var key = _probes.Stored.Keys.Single();
        float[] damaged = [float.NaN, 0, 0, 0];
        _probes.Stored[key] = [damaged, damaged, damaged];
        var path = Path.Combine(_files.Root, "state", "hardware.json");
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            DeviceVectors = DeviceVectorPolicies.UseAndMarkBelow(0.5), Devices = [new Device("good")], HardwareProfiles = new JsonHardwareProfileStore(path),
        });
        Assert.True((await PassagesAsync(provider, "red"))[0].Deviates);
        Assert.Equal(0, provider.Devices[0].StoredCosine);
        Assert.Equal(provider.Devices, Assert.Single(await new JsonHardwareProfileStore(path).ReadAsync(Ct)).Devices);
    }

    [Fact]
    public async Task A_profile_of_an_earlier_version_is_still_read()
    {
        var path = Path.Combine(_files.Root, "hardware.json");
        await File.WriteAllTextAsync(path, """[{"modelId":"m","devices":[{"deviceId":"cpu","state":0,"error":null,"minCosine":null,"batchIndependent":true}]}]""", Ct);
        var status = Assert.Single(Assert.Single(await new JsonHardwareProfileStore(path).ReadAsync(Ct)).Devices);
        Assert.Equal(new EmbeddingDeviceStatus("cpu", EmbeddingDeviceState.Active), status);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_policy_changes_neither_the_space_nor_a_vector()
    {
        await StoreProbesAsync();
        string[] texts = ["red", "green blue red", "blue"];
        await using var preview3 = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source);
        var expected = await PassagesAsync(preview3, texts);
        foreach (var decision in Enum.GetValues<DeviceVectorDecision>())
        {
            await using var provider = Provider(Below(decision), "good");
            var results = await PassagesAsync(provider, texts);
            Assert.Equal((preview3.Space.Id, preview3.ProbeKey), (provider.Space.Id, provider.ProbeKey));
            Assert.Equal(expected.Select(result => result.Vector.ToArray()), results.Select(result => result.Vector.ToArray()));
            Assert.All(results, result => Assert.False(result.Deviates));
        }
    }

    [Fact]
    public void A_space_variant_only_adds_to_the_id()
    {
        foreach (var model in OnnxEmbeddingModels.All)
        {
            var id = model.Space.Id;
            var parts = id.Split('|');
            parts[5] += "-gpu_1.a";
            Assert.Equal(string.Join('|', parts), (model with { SpaceVariant = "gpu_1.a" }).Space.Id);
            Assert.Equal(id, (model with { SpaceVariant = null }).Space.Id);
        }
        Assert.EndsWith("-" + new string('x', 64), (TestModel.Definition with { SpaceVariant = new string('x', 64) }).Space.InputFormat, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a b")]
    [InlineData("a|b")]
    [InlineData("a\n")]
    [InlineData("größe")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345")]
    public void A_wrong_space_variant_is_refused(string variant)
    {
        var model = TestModel.Definition with { SpaceVariant = variant };
        Assert.Throws<ArgumentException>(() => model.Space);
        Assert.Throws<ArgumentException>(() => new OnnxEmbeddingProvider(model, _files.Source));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_refused_device_can_work_in_a_space_of_its_own()
    {
        await StoreProbesAsync();
        var options = new OnnxEmbeddingOptions { Devices = [new Device("bad")] };
        await using (var refused = Provider(options))
        {
            await RefusedAsync(refused);
        }
        for (var load = 0; load < 2; load++)
        {
            await using var separate = Provider(options, TestModel.Definition with { SpaceVariant = "bad" });
            Assert.False((await PassagesAsync(separate, "red"))[0].Deviates);
            Assert.Equal(load == 0 ? (DeviceVectorDecision?)null : DeviceVectorDecision.Use, separate.Devices[0].Decision);
        }
        Assert.Equal(2, _probes.Stored.Count);
    }

    [Fact]
    public void A_missing_policy_is_refused() =>
        Assert.Throws<ArgumentNullException>(() => Provider(new OnnxEmbeddingOptions { DeviceVectors = null! }));
}
