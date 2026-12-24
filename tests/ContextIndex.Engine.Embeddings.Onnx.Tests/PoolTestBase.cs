// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// What the tests of a device pool share: devices that run on the processor and can be lost, and stores and limits the test looks into. The devices
/// whose id begins with "bad" run a model with other vectors.
/// </summary>
public abstract class PoolTestBase : StoreTestBase<InMemoryStoreFactory>, IAsyncDisposable
{
    private protected static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly List<SwitchDevice> _devices = [];

    private protected PoolTestBase() => Files.WriteGraph("bad.onnx", TestGraph.Switchable, seed: 2);

    private protected TestModel Files { get; } = new(TestGraph.Switchable);

    private protected RecordingEventSink Events { get; } = new();

    private protected ProbeStore Probes { get; } = new();

    private protected SpeedStore Speeds { get; } = new();

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        _devices.ForEach(device => device.Dispose());
        Files.Dispose();
        GC.SuppressFinalize(this);
    }

    private protected SwitchDevice Device(
        string id = "gpu:0", EmbeddingDeviceKind kind = EmbeddingDeviceKind.Gpu, bool concurrent = true, bool batches = true, EmbeddingDeviceTuning? tuning = null)
    {
        var device = new SwitchDevice(id, batches, concurrent)
        {
            Info = new EmbeddingDeviceInfo(kind), Tuning = tuning, Profiles = Path.Combine(Files.Root, "profiles", string.Create(CultureInfo.InvariantCulture, $"{_devices.Count}")),
        };
        _devices.Add(device);
        return device;
    }

    private protected OnnxEmbeddingProvider Provider(OnnxEmbeddingOptions options) => new(TestModel.Definition, Files.Source, options with
    {
        Events = Events,
        OpenSession = (module, path) => OnnxEmbeddingProvider.OpenSession(
            module, module.DeviceId.StartsWith("bad", StringComparison.Ordinal) ? Path.Combine(Path.GetDirectoryName(path)!, "bad.onnx") : path),
    });

    private protected OnnxEmbeddingProvider Provider(params IExecutionProviderModule[] devices) => Provider(new OnnxEmbeddingOptions { Devices = devices });

    private protected static async Task<OnnxEmbeddingPool> OpenAsync(OnnxEmbeddingProvider provider, params string[] ids) =>
        await OpenAsync(provider, [.. ids.Select(id => new EmbeddingPoolDeviceUse(id))]);

    private protected static async Task<OnnxEmbeddingPool> OpenAsync(OnnxEmbeddingProvider provider, IReadOnlyList<EmbeddingPoolDeviceUse> uses) =>
        (OnnxEmbeddingPool)await provider.OpenPoolAsync(uses, Ct).AsTask().WaitAsync(Limit, Ct);

    /// <summary>Waits until exactly these devices work in the pool, in any order.</summary>
    private protected static async Task HasAsync(IEmbeddingPool pool, params string[] ids)
    {
        while (!pool.Executors.Select(executor => executor.DeviceId).Order().SequenceEqual(ids.Order()))
        {
            if (!await pool.WaitForChangeAsync(Ct).AsTask().WaitAsync(Limit, Ct))
            {
                Assert.Equal(ids.Order(), pool.Executors.Select(executor => executor.DeviceId).Order());
                return;
            }
        }
    }

    /// <summary>Waits until no device can join any more.</summary>
    private protected static async Task SettledAsync(IEmbeddingPool pool)
    {
        while (await pool.WaitForChangeAsync(Ct).AsTask().WaitAsync(Limit, Ct))
        {
        }
    }

    private protected static async Task UntilAsync(Func<bool> condition)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(Limit);
        while (!condition())
        {
            await Task.Delay(5, stop.Token);
        }
    }

    private protected static IEmbeddingExecutor On(IEmbeddingPool pool, string id) => pool.Executors.Single(executor => executor.DeviceId == id);

    private protected static async Task<IReadOnlyList<EmbeddingResult>> EmbedAsync(IEmbeddingExecutor executor, params string[] texts) =>
        await executor.EmbedPassagesAsync(texts, Ct).AsTask().WaitAsync(Limit, Ct);

    private protected static async Task<EmbeddingResult> QueryAsync(OnnxEmbeddingProvider provider, string text) =>
        (await provider.EmbedAsync([text], EmbeddingPurpose.Query, Ct).AsTask().WaitAsync(Limit, Ct))[0];

    private protected static async Task<EmbeddingException> LostAsync(Func<Task> call)
    {
        var failure = await Assert.ThrowsAsync<EmbeddingException>(call);
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, failure.ErrorCode);
        return failure;
    }

    /// <summary>Texts of different lengths.</summary>
    private protected static string[] Texts(int count) =>
        [.. Enumerable.Range(0, count).Select(i => string.Join(' ', Enumerable.Range(0, 1 + i * 7 % 25).Select(word => (word % 3) switch { 0 => "red", 1 => "blue", _ => "green" })))];

    private protected static void AssertComputed(IEnumerable<string> texts, IEnumerable<EmbeddingResult> results, string? device = null) =>
        Assert.All(texts.Zip(results), pair =>
        {
            Assert.Null(pair.Second.Error);
            Assert.All(TestModel.Expected(pair.First).Zip(pair.Second.Vector.ToArray()), values => Assert.Equal(values.First, values.Second, tolerance: 1e-5f));
            if (device is not null)
            {
                Assert.Equal(device, pair.Second.DeviceId);
            }
        });

    private protected static void AssertDevices(IEmbeddingPool pool, params (string Id, EmbeddingDeviceState State)[] expected) =>
        Assert.Equal(expected, pool.Devices.Select(device => (device.DeviceId, device.State)));

    /// <summary>The loads and unloads in order: the outcome of a load, the reason of an unload.</summary>
    private protected string[] Loads() =>
        [.. Events.Events.Select(e => e is ModelLoadMeasured load ? load.Outcome.ToString() : ((ModelUnloaded)e).Reason.ToString())];

    private protected sealed class ProbeStore : IProbeVectorStore, IHardwareProfileStore
    {
        public IReadOnlyList<ReadOnlyMemory<float>>? Stored { get; set; }

        public List<HardwareProfile> Profiles { get; } = [];

        /// <summary>The token of the last load. It is cancelled when the load is to stop.</summary>
        private CancellationToken Load { get; set; }

        public ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default)
        {
            Load = cancellationToken;
            return new(Stored);
        }

        /// <summary>
        /// Waits until the load that runs now knows that it is to stop. A pool tells it on another thread, which can be later than the call that ends
        /// the pool. Hold the load with <see cref="SwitchDevice.Opening"/> meanwhile.
        /// </summary>
        public async Task LoadStoppedAsync()
        {
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var registration = Load.Register(stopped.SetResult);
            await stopped.Task.WaitAsync(Limit, Ct);
        }

        public ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default)
        {
            Stored = vectors;
            return ValueTask.CompletedTask;
        }

        public ValueTask SaveAsync(HardwareProfile profile, CancellationToken cancellationToken = default)
        {
            Profiles.Add(profile);
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<HardwareProfile>> ReadAsync(CancellationToken cancellationToken = default) => new([]);
    }

    private protected sealed class SpeedStore : ISpeedSampleStore
    {
        public List<SpeedSample> Samples { get; } = [];

        public List<SpeedMeasurement> Known { get; } = [];

        public bool Fails { get; set; }

        public ValueTask RecordAsync(SpeedSample sample, CancellationToken cancellationToken = default)
        {
            Samples.Add(sample);
            return Fails ? throw new IOException() : ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<SpeedMeasurement>> ReadAsync(CancellationToken cancellationToken = default) =>
            Fails ? throw new IOException() : new(Known);
    }

    /// <summary>Limits the test changes while a pool works.</summary>
    private protected sealed class SwitchBudget : IResourceBudget
    {
        private volatile ResourceLimits _limits = ResourceLimits.None;

        public ResourceLimits Limits
        {
            get => _limits;
            set => _limits = value;
        }

        /// <summary>Runs before every inference.</summary>
        public Func<Task>? Before { get; set; }

        public ResourceLimits GetLimits(WorkKind kind) => _limits;

        public ValueTask WaitAsync(WorkKind kind, CancellationToken cancellationToken = default) =>
            Before is { } before ? new(before().WaitAsync(cancellationToken)) : ValueTask.CompletedTask;
    }
}
