// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>Which of the chosen devices work.</summary>
public enum EmbeddingDeviceUse
{
    /// <summary>The first device that can run the model; the others are its fallbacks.</summary>
    First,

    /// <summary>All devices that can run the model and return the same vectors as the first of them, at the same time.</summary>
    All,
}

/// <summary>
/// What happens when a device other than the processor stops working during a call (<see cref="EmbeddingDeviceState.Lost"/>).
/// </summary>
public enum EmbeddingDeviceLoss
{
    /// <summary>
    /// Fails the whole call at once on the first device error: every text that is not finished yet gets
    /// <see cref="EngineMessageCodes.EmbeddingDeviceLost"/>, and no other device is tried for them. The device is not removed: the
    /// application decides (<see cref="OnnxEmbeddingProvider.ChangeDevices"/>), and the next call tries it again. Default.
    /// </summary>
    Fail = 0,

    /// <summary>
    /// The next device of <see cref="OnnxEmbeddingOptions.Devices"/> takes over the texts that are not finished, when its vectors fit. Vectors
    /// that are finished are kept. The lost device is not tried again before <see cref="OnnxEmbeddingProvider.ChangeDevices"/> or
    /// <see cref="OnnxEmbeddingProvider.Unload"/>.
    /// </summary>
    UseNextDevice = 1,

    /// <summary>
    /// Every other device but the processor stops being tried at once, and the processor, which cannot be lost, takes over the texts that are
    /// not finished. Unlike <see cref="UseNextDevice"/> this never tries another GPU or NPU first. None of <see cref="OnnxEmbeddingOptions.Devices"/>
    /// is tried again before <see cref="OnnxEmbeddingProvider.ChangeDevices"/> or <see cref="OnnxEmbeddingProvider.Unload"/>. The processor should
    /// be in <see cref="OnnxEmbeddingOptions.Devices"/>, or there is nothing left to switch to.
    /// </summary>
    UseCpuAtOnce = 2,
}

/// <summary>Options of an <see cref="OnnxEmbeddingProvider"/>.</summary>
public sealed record OnnxEmbeddingOptions
{
    /// <summary>
    /// The devices in order of preference. Default: the processor. <see cref="OnnxEmbeddingProvider.ChangeDevices"/> replaces them later.
    /// </summary>
    public IReadOnlyList<IExecutionProviderModule> Devices { get; init; } = [ExecutionProviders.Cpu];

    /// <summary>Which of the devices work.</summary>
    public EmbeddingDeviceUse DeviceUse { get; init; } = EmbeddingDeviceUse.First;

    /// <summary>
    /// What happens to the texts of a device that is lost during a call. With <see cref="EmbeddingDeviceLoss.UseNextDevice"/> only devices of
    /// <see cref="Devices"/> take over: without the processor in the list there is no fallback to it. The next device is compared with the
    /// stored vectors of <see cref="ProbeVectors"/> or, without them, with those of the lost device, and <see cref="DeviceVectors"/> decides.
    /// Texts that no device could take over get <see cref="EngineMessageCodes.EmbeddingDeviceMismatch"/> or
    /// <see cref="EngineMessageCodes.EmbeddingDeviceLost"/>. Default: <see cref="EmbeddingDeviceLoss.Fail"/>.
    /// </summary>
    public EmbeddingDeviceLoss DeviceLoss { get; init; } = EmbeddingDeviceLoss.Fail;

    /// <summary>
    /// Inferences at the same time on a device without batches (the processor), each on one thread. Default: half of the logical
    /// processors, at most 16.
    /// </summary>
    public int Parallelism { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 16);

    /// <summary>
    /// Tokenizer threads across every call that shares <see cref="Budget"/>, whatever provider or model started them, on top of
    /// <see cref="Parallelism"/> within one call. Null, the default: not limited.
    /// </summary>
    public int? MaxProcessThreads { get; init; }

    /// <summary>
    /// Inference threads across every call and model that shares <see cref="Budget"/>, for passages only: bulk, background indexing work has
    /// no bound of its own otherwise, and could starve a query somebody is waiting for, which is never limited by this, however many of them
    /// run at once. On top of <see cref="Parallelism"/> and the slots of a device within one call, the same as <see cref="MaxProcessThreads"/>
    /// is on top of them for the tokenizer. Null, the default: not limited.
    /// </summary>
    public int? MaxPassageInferenceThreads { get; init; }

    /// <summary>
    /// Inferences at the same time on a device with batches. On a device that allows one at a time per session (DirectML,
    /// <see cref="IExecutionProviderModule.AllowsConcurrentRuns"/>) each of them gets a session of its own, and with it a copy of the weights in
    /// the memory of the device. When the memory has no room for all of them, the sessions that could be opened work.
    /// </summary>
    public int BatchesPerDevice { get; init; } = 1;

    /// <summary>
    /// The most padded tokens in one batch. A device with fixed shapes (<see cref="IExecutionProviderModule.Shapes"/>) has batches of their size.
    /// </summary>
    public int MaxBatchTokens { get; init; } = 8_192;

    /// <summary>
    /// Working memory of all inferences at one time, in bytes, by estimate; the weights of the model come on top. A text that needs more
    /// by itself still runs, but alone.
    /// </summary>
    public long MemoryBudgetBytes { get; init; } = 1L << 30;

    /// <summary>The model leaves the memory when it was not used for this long; the next call loads it again. Null: it stays.</summary>
    public TimeSpan? UnloadAfter { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Lets a device's vectors stay all zero instead of being refused: at the load, as implausible
    /// (<see cref="EngineMessageCodes.EmbeddingDeviceImplausible"/>, only checked for a device nothing else is compared with, the usual case for
    /// the first device of a fresh load); and for every text afterwards, which otherwise gets <see cref="EngineMessageCodes.EmbeddingTextFailed"/>.
    /// For a deliberate test or stub device that computes no real vectors on purpose. A real device whose graph silently fails and returns only
    /// zeros is refusing to work, which this would hide: never set it for one. A vector that is not finite (not a number, or infinite) is
    /// always refused, whatever this says: that is never a deliberate zero vector. Default: false.
    /// </summary>
    public bool AllowZeroVectors { get; init; }

    /// <summary>Receives the speed of every call with at least 8 passages. A failing store never fails a call.</summary>
    public ISpeedSampleStore? SpeedSamples { get; init; }

    /// <summary>Receives what was found at every load of the model. A failing store never fails a call.</summary>
    public IHardwareProfileStore? HardwareProfiles { get; init; }

    /// <summary>
    /// Keeps the vectors of three short texts. <see cref="DeviceVectors"/> decides about a device whose vectors differ from the stored ones;
    /// by default (cosine below 0.99) it is refused with <see cref="EngineMessageCodes.EmbeddingDeviceMismatch"/>, and the next device is
    /// tried. The first load stores them; a failure to store never fails a call, a failure to read does. Null: devices are compared with each
    /// other only. Use <c>StoreProbeVectors</c> for an index store.
    /// </summary>
    public IProbeVectorStore? ProbeVectors { get; init; }

    /// <summary>
    /// The texts and vectors of a device check the application had before, for vectors that are already in its index. While
    /// <see cref="ProbeVectors"/> has nothing, every device computes these texts at the load and is compared with these vectors
    /// (<see cref="DeviceVectorReference.Imported"/>); <see cref="DeviceVectors"/> decides. The first device that fits stores the vectors of the
    /// engine, and from then on these are used instead. Without <see cref="ProbeVectors"/> the comparison is made at every load. Null: none.
    /// </summary>
    public EmbeddingProbeRecord? ImportedProbes { get; init; }

    /// <summary>
    /// Decides about every device that is compared with the stored vectors of <see cref="ProbeVectors"/>, with <see cref="ImportedProbes"/> or with those of a lost
    /// device it shall replace (<see cref="EmbeddingDeviceLoss.UseNextDevice"/>); not asked without any of them. A device
    /// that fits always wins over one that deviates, whatever its place in <see cref="Devices"/>. Only when none fits, the first one with
    /// <see cref="DeviceVectorDecision.QueriesOnly"/> or <see cref="DeviceVectorDecision.UseAndMark"/> works, alone, also with
    /// <see cref="EmbeddingDeviceUse.All"/>. Default: <see cref="DeviceVectorPolicies.Default"/>, which refuses a device below 0.99.
    /// </summary>
    public IDeviceVectorPolicy DeviceVectors { get; init; } = DeviceVectorPolicies.Default;

    /// <summary>
    /// Gives a device another form of the graph, from a file or the memory of the application. It is asked once per device and load. The vector space stays
    /// the same, so the graph must compute the same vectors; <see cref="ProbeVectors"/> checks that against the index. Null: every device loads
    /// the <see cref="OnnxEmbeddingModel.ModelFile"/>.
    /// </summary>
    public IModelGraphSource? Graphs { get; init; }

    /// <summary>
    /// Receives one <see cref="ModelLoadMeasured"/> per load and one <see cref="ModelUnloaded"/> when the model leaves the memory
    /// (<see cref="ModelKind.Embedding"/>). Null: none.
    /// </summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>The clock; replaced in tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// Limits and pauses the provider (<see cref="WorkKind.Embedding"/>); the limits are read at every call.
    /// <list type="bullet">
    /// <item><see cref="ResourceLimits.MaxThreads"/>: a call runs at most this many inferences at the same time, and as many threads for the
    /// tokenizer.</item>
    /// <item><see cref="ResourceLimits.MaxMemoryBytes"/>: an inference of the call starts only while the estimated working memory of all
    /// inferences stays within it as well as within <see cref="MemoryBudgetBytes"/>.</item>
    /// <item><see cref="ResourceLimits.AllowGpu"/> and <see cref="ResourceLimits.AllowNpu"/> false: GPUs or NPUs are left out
    /// (<see cref="IExecutionProviderModule.Info"/>). When no device of <see cref="Devices"/> is left, the processor works, also when they do not name
    /// it. A model loaded with other devices than the allowed ones is loaded again at the next call.</item>
    /// <item><see cref="ResourceLimits.MaxGpuTimePercent"/> (or <see cref="GpuLimit.MaxTimePercent"/> of one GPU) and, on the processor,
    /// <see cref="ResourceLimits.MaxCpuTimePercent"/>: for passages, a device computes for at most this share of the time and rests between
    /// inferences; one inference runs on it at a time then. Queries and NPUs are not limited.</item>
    /// <item><see cref="ResourceLimits.GpuLimits"/> and <see cref="ResourceLimits.MaxGpuMemoryPercent"/>: with 0 percent a GPU is left out in the same
    /// way. From 1 to 99 an inference on the GPU starts only while the estimated working memory of all inferences stays within this share of its
    /// memory, when that is known (<see cref="EmbeddingDeviceInfo.MemoryBytes"/>; the devices of
    /// <see cref="ExecutionProviders.DirectMlAdapter(string)"/> know it). The weights of the model are not counted: ONNX Runtime has no limit for them.</item>
    /// <item><see cref="ResourceLimits.GpuId"/>: the GPUs with another <see cref="EmbeddingDeviceInfo.GpuId"/> are left out. The choice, and a limit
    /// for one GPU, cannot reach a device that does not say its id, as those of <see cref="ExecutionProviders.DirectMl(int)"/> and
    /// <see cref="ExecutionProviders.Cuda(int)"/>.</item>
    /// <item><see cref="ResourceLimits.Background"/>: passages are computed at a thread priority below normal, where the operating system
    /// allows it.</item>
    /// <item>While embedding is paused, a call for passages waits before its next inference. Queries never wait.</item>
    /// </list>
    /// Default: nothing is limited or paused.
    /// </summary>
    public IResourceBudget Budget { get; init; } = UnlimitedResourceBudget.Instance;

    /// <summary>
    /// The GPU memory this provider shares with other models: every session on a GPU is counted there while it is open
    /// (<see cref="OnnxEmbeddingProvider.CheckGpuMemoryAsync"/> asks before a load). Nothing is refused or unloaded because of it. The estimate of a
    /// session is the size of the model files for each of its shapes and the working memory of one batch of the longest texts, at most
    /// <see cref="MemoryBudgetBytes"/>. Null, the default: not counted.
    /// </summary>
    public GpuMemoryBudget? GpuMemory { get; init; }

    /// <summary>How often a pool compares the limits of <see cref="Budget"/> with its devices; replaced in tests.</summary>
    internal TimeSpan PoolLimitCheck { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Opens a graph file on a device; replaced in tests.</summary>
    internal Func<IExecutionProviderModule, string, InferenceSession> OpenSession { get; init; } = OnnxEmbeddingProvider.OpenSession;
}

/// <summary>
/// Embeddings computed on this machine with ONNX Runtime. It makes no network call.
/// <list type="bullet">
/// <item>The model is loaded by the first call (or <see cref="LoadAsync"/>) and leaves the memory when it is idle.</item>
/// <item>The processor gets one text per inference: the vector of a text never depends on the other texts of the call. Devices with
/// batches are checked for that when they are loaded; one that fails the check gets single texts too.</item>
/// <item>When a batch fails, its texts are tried one by one, so only the text that causes the failure gets an error. The short probe text
/// that confirms a lost device (below) runs at most once per batch, for the first text that fails alone: once the device is marked
/// <see cref="EmbeddingDeviceState.Lost"/>, a later text of the same batch skips it. With <see cref="EmbeddingDeviceLoss.UseNextDevice"/> or
/// <see cref="EmbeddingDeviceLoss.UseCpuAtOnce"/> the device is also removed at that point, so the rest of the batch is given back to run
/// elsewhere, unread; with <see cref="EmbeddingDeviceLoss.Fail"/> the device stays attached and each of the batch's own texts still gets
/// its own, real attempt, by design: the call only stops picking up a <i>new</i> batch once it is told to abort.</item>
/// <item>When a GPU stops working during a call, <see cref="Devices"/> says <see cref="EmbeddingDeviceState.Lost"/>. Its texts get errors and the
/// application decides (<see cref="ChangeDevices"/>), or the next device takes over (<see cref="OnnxEmbeddingOptions.DeviceLoss"/>).</item>
/// <item>With a scheduler (<c>CollectionEmbedderOptions.Scheduler</c>) an index run spreads its passages over several devices
/// (<see cref="OpenPoolAsync"/>). Without one there is no pool.</item>
/// </list>
/// </summary>
public sealed partial class OnnxEmbeddingProvider : IEmbeddingProvider, IEmbeddingPoolSource, IAsyncDisposable
{
    private const double MinDeviceCosine = 0.999;
    private const double MinBatchCosine = 0.99999;

    private static readonly Func<IExecutionProviderModule, string, InferenceSession> DefaultOpen = OpenSession;

    private const int LengthStep = 16;
    private const int MinSampledTexts = 8;
    private const int MaxCharactersPerToken = 256;

    /// <summary>The setting of ONNX Runtime for the folder with the weights of a graph in memory.</summary>
    private const string WeightsFolderKey = "session.model_external_initializers_file_folder_path";

    /// <summary>The key of the shared gate of <see cref="OnnxEmbeddingOptions.MaxProcessThreads"/>, one for every model on the same budget.</summary>
    private const string ProcessThreadsKey = "embedding";

    /// <summary>
    /// The key of the shared gate of <see cref="OnnxEmbeddingOptions.MaxPassageInferenceThreads"/>, one for every model on the same budget. A
    /// different key than <see cref="ProcessThreadsKey"/>: that one gates the tokenizer, this one the inference itself, and only for passages.
    /// </summary>
    private const string PassageInferenceThreadsKey = "embedding-passages";

    private readonly OnnxEmbeddingModel _model;
    private readonly IEmbeddingModelSource _source;
    private readonly OnnxEmbeddingOptions _options;
    private readonly SemaphoreSlim _loading = new(1, 1);
    private readonly Lock _gate = new();
    private readonly ITimer? _idleTimer;
    private DeviceChoice _chosen;
    private LoadedModel? _loaded;
    private IReadOnlyList<EmbeddingDeviceStatus> _devices = [];
    private EngineMessage? _probeProblem;
    private long _lastUsed;
    private bool _disposed;

    /// <summary>Creates a provider. Nothing is loaded yet.</summary>
    public OnnxEmbeddingProvider(OnnxEmbeddingModel model, IEmbeddingModelSource source, OnnxEmbeddingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(source);
        model.Validate();
        _model = model;
        _source = source;
        _options = options ?? new OnnxEmbeddingOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.Parallelism, 1, nameof(options));
        if (_options.MaxProcessThreads is { } maxProcessThreads)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxProcessThreads, 1, nameof(options));
        }
        if (_options.MaxPassageInferenceThreads is { } maxPassageInferenceThreads)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxPassageInferenceThreads, 1, nameof(options));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.BatchesPerDevice, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxBatchTokens, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MemoryBudgetBytes, 1, nameof(options));
        ArgumentNullException.ThrowIfNull(_options.Budget, nameof(options));
        ArgumentNullException.ThrowIfNull(_options.DeviceVectors, nameof(options));
        if (!Enum.IsDefined(_options.DeviceLoss))
        {
            throw new ArgumentOutOfRangeException(nameof(options), _options.DeviceLoss, "Unknown choice for a lost device.");
        }
        if (_options.Devices.Count == 0)
        {
            throw new ArgumentException("At least one device is needed.", nameof(options));
        }
        _chosen = new DeviceChoice(_options.Devices);
        Space = model.Space;
        if (_options.ImportedProbes is { } imported && imported.Vectors[0].Length != Space.Dimensions)
        {
            throw new ArgumentException("The imported vectors have another length than the vector space.", nameof(options));
        }
        Memory = new MemoryGate(_options.MemoryBudgetBytes);
        if (_options.UnloadAfter is { } idle)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(idle, TimeSpan.Zero, nameof(options));
            _idleTimer = _options.TimeProvider.CreateTimer(_ => UnloadIdle(idle), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <inheritdoc/>
    public VectorSpace Space { get; }

    /// <inheritdoc/>
    public int MaxInputTokens => _model.MaxInputTokens;

    /// <inheritdoc/>
    public int PreferredBatchSize => Math.Clamp(_options.Parallelism * 16, 16, 256);

    /// <summary>The model is in memory, also for a pool.</summary>
    public bool IsLoaded
    {
        get
        {
            lock (_gate)
            {
                return _loaded is not null || _kept is not null || _openPools.Count > 0;
            }
        }
    }

    /// <summary>
    /// What became of the devices at the last load; empty before it. A device that stops working afterwards becomes
    /// <see cref="EmbeddingDeviceState.Lost"/>.
    /// </summary>
    public IReadOnlyList<EmbeddingDeviceStatus> Devices => Volatile.Read(ref _devices);

    /// <summary>
    /// The last load could not encode all of the short texts that devices are checked with
    /// (<see cref="EngineMessageCodes.EmbeddingProbeTextsFailed"/>); null for almost every model, and before the first load. The devices are checked
    /// with the texts that are left. When none is left to compare a device with an index, only the processor works, or a device that fits
    /// <see cref="OnnxEmbeddingOptions.ImportedProbes"/>.
    /// </summary>
    public EngineMessage? ProbeProblem => Volatile.Read(ref _probeProblem);

    /// <summary>The key of this model in <see cref="OnnxEmbeddingOptions.ProbeVectors"/>.</summary>
    public string ProbeKey => EmbeddingProbes.KeyFor(Space);

    internal MemoryGate Memory { get; }

    /// <summary>Loads the model now, for example before the first search.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default) =>
        Release(await AcquireAsync(AllowedDevices.By(_options.Budget.GetLimits(WorkKind.Embedding)), cancellationToken));

    /// <summary>
    /// Removes the model from the memory; the next call loads it again. A model in use leaves when its last call ends. Returns false when
    /// nothing was loaded. Lost devices are tried again by the next load. A pool that is open goes on, and its devices leave when it is disposed.
    /// </summary>
    public bool Unload()
    {
        bool detached, pooled, busy;
        lock (_gate)
        {
            _chosen.ForgetLost();
            detached = Detach();
            busy = _openPools.Count > 0;
            pooled = RetirePools();
        }
        PublishUnloaded(detached, ModelUnloadReason.Requested);
        PublishUnloaded(pooled, ModelUnloadReason.Requested);
        return detached || pooled || busy;
    }

    /// <summary>
    /// Replaces <see cref="OnnxEmbeddingOptions.Devices"/> for the next call, for example after a changed setting or when a device was lost.
    /// Calls that are running finish on the old devices; a load for the old devices is discarded, and the calls that wait for it get the new
    /// ones. A pool that is open keeps the devices it has. The model is loaded again also when the devices are the same. The space of the vectors does not change, and the new devices are
    /// checked as at every load: without <see cref="OnnxEmbeddingOptions.ProbeVectors"/> nothing compares them with the old ones.
    /// </summary>
    /// <param name="devices">The devices in order of preference. The list is copied.</param>
    /// <exception cref="ArgumentException">The list is empty, or a device is null.</exception>
    /// <exception cref="ObjectDisposedException">The provider was disposed.</exception>
    public void ChangeDevices(IReadOnlyList<IExecutionProviderModule> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        IExecutionProviderModule[] copy = [.. devices];
        if (copy.Length == 0)
        {
            throw new ArgumentException("At least one device is needed.", nameof(devices));
        }
        if (copy.Contains(null))
        {
            throw new ArgumentException("A device is null.", nameof(devices));
        }
        var next = new DeviceChoice(copy);
        DeviceChoice old;
        bool detached, pooled;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            old = _chosen;
            _chosen = next;
            detached = Detach();
            pooled = RetirePools();
        }
        old.Replace();
        PublishUnloaded(detached, ModelUnloadReason.Requested);
        PublishUnloaded(pooled, ModelUnloadReason.Requested);
    }

    /// <inheritdoc/>
    /// <exception cref="EmbeddingException">
    /// The model cannot be used, or the texts are passages and the device may only compute queries
    /// (<see cref="DeviceVectorDecision.QueriesOnly"/>, code <see cref="EngineMessageCodes.EmbeddingDeviceMismatch"/>).
    /// </exception>
    public async ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
        IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Any(input => input is null))
        {
            throw new ArgumentException("A text is null.", nameof(inputs));
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (inputs.Count == 0)
        {
            return [];
        }
        var limits = _options.Budget.GetLimits(WorkKind.Embedding);
        var loaded = await AcquireAsync(AllowedDevices.By(limits), cancellationToken);
        var call = new Call(purpose, limits, new int[]?[inputs.Count], new EmbeddingResult[inputs.Count]);
        int[] unfinished;
        try
        {
            if (purpose == EmbeddingPurpose.Passage && loaded.PassagesRefused is { } refused)
            {
                throw new EmbeddingException(refused);
            }
            var started = _options.TimeProvider.GetTimestamp();
            unfinished = await Task.Run(
                () =>
                {
                    Encode(loaded.Tokenizer, inputs, call, cancellationToken);
                    return ComputeAsync(loaded, [.. Enumerable.Range(0, inputs.Count).Where(i => call.Encoded[i] is not null)], call, cancellationToken);
                },
                cancellationToken);
            if (purpose == EmbeddingPurpose.Passage)
            {
                await RecordSpeedAsync(loaded, call.Results, _options.TimeProvider.GetElapsedTime(started));
            }
        }
        finally
        {
            Release(loaded);
        }
        if (unfinished.Length > 0)
        {
            await ContinueAsync(loaded, unfinished, call, cancellationToken);
        }
        return call.Results;
    }

    /// <summary>Unloads the model. Calls that are still running finish, and an open pool works until it is disposed.</summary>
    public async ValueTask DisposeAsync()
    {
        bool detached, pooled;
        lock (_gate)
        {
            _disposed = true;
            detached = Detach();
            pooled = RetirePools();
        }
        PublishUnloaded(detached, ModelUnloadReason.Disposed);
        PublishUnloaded(pooled, ModelUnloadReason.Disposed);
        if (_idleTimer is not null)
        {
            await _idleTimer.DisposeAsync();
        }
    }

    internal static InferenceSession OpenSession(IExecutionProviderModule module, string modelPath) => OpenSession(module, modelPath, CancellationToken.None);

    internal static InferenceSession OpenSession(IExecutionProviderModule module, string modelPath, CancellationToken cancellationToken) =>
        OpenSession(module, modelPath, null, cancellationToken);

    /// <param name="module">The device.</param>
    /// <param name="path">The graph file, or the folder with the weights of <paramref name="graph"/>.</param>
    /// <param name="graph">The graph in memory; null: it is in the file.</param>
    /// <param name="cancellationToken">Stops the loading.</param>
    internal static InferenceSession OpenSession(IExecutionProviderModule module, string path, byte[]? graph, CancellationToken cancellationToken)
    {
        var turn = ModelSession.TurnOf(module);
        // Before the options: they are the first use of ONNX Runtime. Every session switches the events off again.
        OnnxTelemetry.DisableEvents();
        for (var level = GraphOptimizationLevel.ORT_ENABLE_ALL; ; level = GraphOptimizationLevel.ORT_ENABLE_BASIC)
        {
            using var options = CreateOptions(level);
            module.Configure(options);
            if (graph is not null)
            {
                options.AddSessionConfigEntry(WeightsFolderKey, path);
            }
            using var registration = cancellationToken.Register(static state => ((SessionOptions)state!).SetLoadCancellationFlag(true), options);
            turn?.Wait(cancellationToken);
            try
            {
                return graph is null ? OnnxTelemetry.CreateSession(path, options) : OnnxTelemetry.CreateSession(graph, options);
            }
            catch (OnnxRuntimeException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            catch (OnnxRuntimeException) when (level == GraphOptimizationLevel.ORT_ENABLE_ALL)
            {
                // Some exports fail only in the later optimisations: try again without them.
            }
            finally
            {
                turn?.Release();
            }
        }
    }

    /// <summary>The options of every session, before the device adds its own.</summary>
    internal static SessionOptions CreateOptions(GraphOptimizationLevel level) => new()
    {
        GraphOptimizationLevel = level,
        ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
        // One thread per inference: several texts at the same time are faster than several threads for one text.
        IntraOpNumThreads = 1,
        InterOpNumThreads = 1,
        // Failures arrive as exceptions; a library does not write to the console of its host.
        LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL,
    };

    private InferenceSession Open(IExecutionProviderModule module, DeviceGraph graph, CancellationToken cancellationToken) =>
        graph.Bytes is not null ? OpenSession(module, graph.Path, graph.Bytes, cancellationToken)
        : _options.OpenSession == DefaultOpen ? OpenSession(module, graph.Path, cancellationToken)
        : _options.OpenSession(module, graph.Path);

    /// <summary>
    /// The session of a pool or, for a pool, of the provider on the same device, or a new one. The new one is registered for others. Call it in the turn
    /// of the device (<see cref="SharedSessions.EnterAsync"/>).
    /// </summary>
    private (ModelSession Session, bool IsShared) OpenOrShare(
        DeviceChoice chosen, SessionHolder holder, IExecutionProviderModule module, EmbeddingInputShape[]? shapes, DeviceGraph graph, int padId,
        long weights, CancellationToken cancellationToken)
    {
        if (chosen.Sessions.Take(holder, module) is { } shared)
        {
            return (shared, true);
        }
        // The end of a run waits for a device that is still being opened, so there the opening itself is stopped too.
        var stop = holder.IsPool ? cancellationToken : CancellationToken.None;
        var session = ModelSession.Open(
            (device, opened) => Open(device, opened, stop), module, shapes, graph, _model, padId, cancellationToken, _options.AllowZeroVectors);
        CountMemory(session, module, shapes, weights);
        return (chosen.Sessions.Add(holder, module, session), false);
    }

    /// <summary>Counts a new session in <see cref="OnnxEmbeddingOptions.GpuMemory"/>.</summary>
    private void CountMemory(ModelSession session, IExecutionProviderModule module, EmbeddingInputShape[]? shapes, long weights) =>
        GpuMemoryEstimate.Count(_options.GpuMemory, session, module, _model, () => GpuMemoryEstimate.Session(
            _model, weights, shapes?.Length ?? 1, module.AllowsConcurrentRuns ? SlotsOf(module) : 1,
            module.Tuning?.MaxBatchTokens ?? _options.MaxBatchTokens, Memory.Budget));

    private int SlotsOf(IExecutionProviderModule module) =>
        module.Tuning?.ParallelBatches ?? (module.UsesBatches ? _options.BatchesPerDevice : _options.Parallelism);

    /// <summary>
    /// For every GPU of <see cref="OnnxEmbeddingOptions.Devices"/> that the resource budget allows: whether the model, as a load would put it there,
    /// stays within <see cref="OnnxEmbeddingOptions.GpuMemory"/> beside the other resident models. Ask it before <see cref="LoadAsync"/>: it loads
    /// nothing and reserves nothing. Where a session of this provider is open already, the result says whether what is there now is within the budget
    /// (<see cref="GpuMemoryCheck.RequiredBytes"/> 0).
    /// </summary>
    /// <returns>
    /// Empty when there is no budget, or no device is a GPU that is known before the load (a DirectML device chosen by a function of the application
    /// is known only afterwards). The memory of a DirectML adapter is also known only after its first session, so before it a budget in percent
    /// gives <see cref="GpuMemoryCheck.Fits"/> null; a budget in bytes works.
    /// </returns>
    /// <exception cref="EmbeddingException">The files of the model are missing or wrong.</exception>
    /// <exception cref="ObjectDisposedException">The provider was disposed.</exception>
    public async Task<IReadOnlyList<GpuMemoryCheck>> CheckGpuMemoryAsync(CancellationToken cancellationToken = default)
    {
        DeviceChoice chosen;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            chosen = _chosen;
        }
        if (_options.GpuMemory is not { } budget)
        {
            return [];
        }
        var modules = chosen.For(chosen.Relevant(AllowedDevices.By(_options.Budget.GetLimits(WorkKind.Embedding))));
        using var lease = await _source.OpenModelAsync(_model.Id, cancellationToken)
            ?? throw new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingModelMissing));
        ModelFiles.Check(_model, lease);
        var weights = GpuMemoryEstimate.WeightsBytes(_model, lease.Folder);
        var checks = new List<GpuMemoryCheck>();
        foreach (var module in modules)
        {
            // A load leaves these out.
            if (ProblemOf(module, chosen) is not null)
            {
                continue;
            }
            if (GpuMemoryEstimate.GpuOf(module) is { } gpu)
            {
                long required = 0;
                if (!chosen.Sessions.Has(module))
                {
                    var slots = SlotsOf(module);
                    var concurrent = module.AllowsConcurrentRuns;
                    required = (concurrent ? 1 : slots) * GpuMemoryEstimate.Session(
                        _model, weights, FixedShapes.Of(module, _model)?.Length ?? 1, concurrent ? slots : 1,
                        module.Tuning?.MaxBatchTokens ?? _options.MaxBatchTokens, Memory.Budget);
                }
                checks.Add(budget.Check(gpu, required));
            }
            // With the first device that works the load ends, also when that is no GPU.
            if (_options.DeviceUse == EmbeddingDeviceUse.First)
            {
                break;
            }
        }
        return checks.AsReadOnly();
    }

    private async ValueTask<LoadedModel> AcquireAsync(AllowedDevices allowed, CancellationToken cancellationToken)
    {
        if (TryUse(allowed) is { } ready)
        {
            return ready;
        }
        await _loading.WaitAsync(cancellationToken);
        try
        {
            while (true)
            {
                if (TryUse(allowed) is { } loadedMeanwhile)
                {
                    return loadedMeanwhile;
                }
                // Null: the application changed the devices during the load.
                if (await TryLoadAsync(Volatile.Read(ref _chosen), allowed, cancellationToken) is { } loaded)
                {
                    return loaded;
                }
            }
        }
        finally
        {
            _loading.Release();
        }
    }

    /// <summary>Loads the model for one call; null when the devices were replaced meanwhile, whatever became of the load.</summary>
    private async Task<LoadedModel?> TryLoadAsync(DeviceChoice chosen, AllowedDevices allowed, CancellationToken cancellationToken)
    {
        var started = _options.TimeProvider.GetTimestamp();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, chosen.Replaced);
        LoadedModel loaded;
        try
        {
            loaded = (await Task.Run(() => LoadModelAsync(chosen, chosen.Relevant(allowed), null, stop.Token), stop.Token))!;
        }
        catch (Exception exception)
        {
            var replaced = chosen.Replaced.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
            PublishLoad(started, null, replaced ? new OperationCanceledException() : exception);
            if (replaced)
            {
                return null;
            }
            if (exception is OperationCanceledException)
            {
                // With the token of the caller, not with the linked one.
                cancellationToken.ThrowIfCancellationRequested();
            }
            throw;
        }
        bool current;
        lock (_gate)
        {
            if (_disposed)
            {
                chosen.Sessions.Remove(loaded.Holder);
                loaded.Dispose();
                throw new ObjectDisposedException(nameof(OnnxEmbeddingProvider));
            }
            current = ReferenceEquals(_chosen, chosen);
            if (current)
            {
                loaded.Users = 1;
                _loaded = loaded;
            }
        }
        if (!current)
        {
            loaded.Dispose();
            PublishLoad(started, null, new OperationCanceledException());
            return null;
        }
        PublishLoad(started, loaded.Devices, null);
        return loaded;
    }

    private void PublishLoad(long started, IReadOnlyList<PooledDevice>? loaded, Exception? failure)
    {
        if (_options.Events is not { } events)
        {
            return;
        }
        var duration = _options.TimeProvider.GetElapsedTime(started);
        events.Publish(failure switch
        {
            null => new ModelLoadMeasured(ModelKind.Embedding, ModelLoadOutcome.Loaded, duration)
            {
                Devices = loaded!.Count,
                UsesGpu = loaded.Any(device => !DeviceChoice.IsProcessor(device.Module)),
            },
            OperationCanceledException => new ModelLoadMeasured(ModelKind.Embedding, ModelLoadOutcome.Cancelled, duration),
            _ => new ModelLoadMeasured(ModelKind.Embedding, ModelLoadOutcome.Failed, duration)
            {
                ErrorCode = failure is IEngineMessageException engine ? engine.ErrorCode : failure.GetType().Name,
            },
        });
    }

    /// <summary>Says what is known about the telemetry of a provider library, before it is loaded.</summary>
    private void ReportLibrary(IExecutionProviderModule module)
    {
        if (_options.Events is { } events && (module as IProviderLibraryDevice)?.CheckLibrary() is { } telemetry)
        {
            events.Publish(new EmbeddingLibraryChecked(module.Info.Kind, telemetry));
        }
    }

    private void PublishUnloaded(bool detached, ModelUnloadReason reason)
    {
        if (detached)
        {
            _options.Events?.Publish(new ModelUnloaded(ModelKind.Embedding, reason));
        }
    }

    /// <summary>The loaded model, when it was loaded for the same devices; another one is unloaded when its last call ends.</summary>
    private LoadedModel? TryUse(AllowedDevices allowed)
    {
        var detached = false;
        LoadedModel? usable;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_loaded is not null && _loaded.Allowed != _chosen.Relevant(allowed))
            {
                detached = Detach();
            }
            if (_loaded is not null)
            {
                _loaded.Users++;
            }
            usable = _loaded;
        }
        // The host changed the limits of the budget: it asked for the other devices.
        PublishUnloaded(detached, ModelUnloadReason.Requested);
        return usable;
    }

    private void Release(LoadedModel loaded)
    {
        lock (_gate)
        {
            _lastUsed = _options.TimeProvider.GetTimestamp();
            if (--loaded.Users > 0)
            {
                return;
            }
            if (loaded.Retired)
            {
                loaded.Dispose();
            }
            else if (_options.UnloadAfter is { } idle)
            {
                _idleTimer!.Change(idle, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void UnloadIdle(TimeSpan idle)
    {
        bool detached = false, pooled = false;
        lock (_gate)
        {
            // While a pool is open the model is in use; its end starts the time again.
            if (_disposed || _loaded is { Users: > 0 } || (_loaded is null && _kept is null) || _openPools.Count > 0)
            {
                return;
            }
            var remaining = idle - _options.TimeProvider.GetElapsedTime(_lastUsed);
            if (remaining <= TimeSpan.Zero)
            {
                detached = Detach();
                pooled = RetirePools();
            }
            else
            {
                _idleTimer!.Change(remaining, Timeout.InfiniteTimeSpan);
            }
        }
        PublishUnloaded(detached, ModelUnloadReason.Idle);
        PublishUnloaded(pooled, ModelUnloadReason.Idle);
    }

    /// <summary>Call under the lock.</summary>
    private bool Detach()
    {
        if (_loaded is not { } loaded)
        {
            return false;
        }
        _loaded = null;
        Retire(loaded);
        return true;
    }

    /// <summary>The model is freed when its last call ends, and nobody else gets its sessions. Call under the lock.</summary>
    private static void Retire(LoadedModel loaded)
    {
        loaded.Choice.Sessions.Remove(loaded.Holder, loaded.Holder.IsPool ? loaded.Devices[0].Module : null);
        loaded.Retired = true;
        if (loaded.Users == 0)
        {
            loaded.Dispose();
        }
    }

    /// <param name="chosen">The devices of the provider.</param>
    /// <param name="allowed">The kinds of them that may be used.</param>
    /// <param name="pool">
    /// Opens these devices for a pool instead: all that fit, and each one goes to the pool as soon as it works. The result is then null.
    /// </param>
    /// <param name="cancellationToken">Stops between two steps.</param>
    private async Task<LoadedModel?> LoadModelAsync(DeviceChoice chosen, AllowedDevices allowed, PoolLoad? pool, CancellationToken cancellationToken)
    {
        var holder = pool?.Holder ?? new SessionHolder(isPool: false);
        var modules = pool?.Modules ?? chosen.For(allowed);
        var lost = chosen.Lost;
        var lastToTry = modules.Count - 1;
        while (lastToTry >= 0 && lost?.StatusOf(modules[lastToTry]) is not null)
        {
            lastToTry--;
        }
        if (lastToTry < 0)
        {
            throw new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost));
        }

        // Held until every device has the model in its memory: the files stay the ones that were checked.
        using var lease = await _source.OpenModelAsync(_model.Id, cancellationToken)
            ?? throw new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingModelMissing));
        var (modelPath, tokenizerPath) = ModelFiles.Check(_model, lease);
        var tokenizer = EmbeddingTokenizer.Load(tokenizerPath, _model.TokenizerIds);
        var probes = EmbeddingProbes.Encode(tokenizer, _model.MaxInputTokens);
        var weights = _options.GpuMemory is null ? 0 : GpuMemoryEstimate.WeightsBytes(_model, lease.Folder);

        var devices = new List<PooledDevice>();
        var statuses = new List<EmbeddingDeviceStatus>();
        // Devices that deviate and may work when no other one fits, as places in the list of statuses.
        // Each keeps its graph file: what is opened again is what was compared.
        var deviating = new List<(IExecutionProviderModule Module, int Place, DeviceGraph Graph)>();
        var works = false;
        float[]?[]? reference = pool?.Reference;
        float[]?[]? working = null;
        Exception? failure = null;
        EngineMessage? mismatch = null;
        EngineMessage? passagesRefused = null;
        var stored = _options.ProbeVectors is { } probeStore ? await probeStore.ReadAsync(ProbeKey, cancellationToken) : null;
        var imported = stored is null ? _options.ImportedProbes : null;
        var importedTexts = imported?.Encode(tokenizer, _model.MaxInputTokens);
        // What the devices compute at the load. The texts of the application stand in when the tokenizer cannot encode those of the engine.
        var tests = probes.Comparable ? probes.Texts : importedTexts ?? probes.Texts;
        var checkable = probes.Comparable || importedTexts is not null;
        DeviceVectorReference? comparedWith = stored is not null ? DeviceVectorReference.Stored
            : imported is not null ? DeviceVectorReference.Imported
            : lost is not null ? DeviceVectorReference.LostDevice
            : null;
        try
        {
            for (var i = 0; i < modules.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var module = modules[i];
                if (lost?.StatusOf(module) is { } lostStatus)
                {
                    statuses.Add(lostStatus);
                    continue;
                }
                using var turn = await chosen.Sessions.EnterAsync(module, cancellationToken);
                ModelSession? opened = null;
                var isShared = false;
                DeviceGraph? graph = null;
                try
                {
                    if (!checkable && !DeviceChoice.IsProcessor(module))
                    {
                        // Nothing could tell that its vectors are wrong, or that it was lost.
                        throw new EmbeddingException(probes.Problem!);
                    }
                    var shapes = FixedShapes.Of(module, _model);
                    graph = await DeviceGraph.OpenAsync(_options.Graphs, _model, lease, modelPath, module, shapes, cancellationToken);
                    ReportLibrary(module);
                    (var session, isShared) = OpenOrShare(chosen, holder, module, shapes, graph, tokenizer.PadId, weights, cancellationToken);
                    opened = session;
                    session.CheckShapes(tests, cancellationToken);
                    var vectors = RunProbes(session, tests, cancellationToken);
                    var status = new EmbeddingDeviceStatus(module.DeviceId, EmbeddingDeviceState.Active);
                    if (comparedWith is { } comparison)
                    {
                        var cosine = comparison switch
                        {
                            DeviceVectorReference.Stored => StoredCosine(stored!, probes.StoredOf(vectors, Space.Dimensions)),
                            DeviceVectorReference.Imported => importedTexts is null
                                ? 0 : StoredCosine(imported!.Vectors, RunProbes(session, importedTexts, cancellationToken)),
                            _ => MinCosine(lost!.Reference, vectors),
                        };
                        status = await CompareAsync(_options.DeviceVectors, Space.Id, status, cosine, comparison, cancellationToken);
                        if (status.Decision != DeviceVectorDecision.Use)
                        {
                            // A pool computes passages only, and one that has a device that fits takes no other kind.
                            var refused = status.Decision == DeviceVectorDecision.Refuse
                                || pool is not null && (status.Decision == DeviceVectorDecision.QueriesOnly || reference is not null);
                            // Nothing is left that could fit better: the session stays open instead of being opened a second time.
                            if (!refused && i == lastToTry && !works && deviating.Count == 0)
                            {
                                Add(module, session, graph, vectors, status);
                                break;
                            }
                            opened.Dispose();
                            if (refused)
                            {
                                mismatch ??= Mismatch(status);
                            }
                            else
                            {
                                deviating.Add((module, statuses.Count, graph));
                                graph = null;
                            }
                            statuses.Add(status with { State = EmbeddingDeviceState.Inconsistent, Error = EngineMessageCodes.EmbeddingDeviceMismatch });
                            continue;
                        }
                    }
                    status = status with { MinCosine = reference is null ? null : MinCosine(reference, vectors) };
                    // The very first device, with nothing stored, imported or lost to compare it with, still has its own vectors checked when
                    // there was something to check them with (checkable): without this, a device whose graph silently computes nothing (every
                    // number 0) or something that is not a number at all would become the reference every later device is measured against, and
                    // no device would ever be refused. Without any checkable text at all (not this device's fault), the first device, usually
                    // the processor, is trusted as before.
                    if (status.MinCosine < MinDeviceCosine || (reference is null && checkable && !IsPlausible(vectors)))
                    {
                        opened.Dispose();
                        statuses.Add(status with
                        {
                            State = EmbeddingDeviceState.Inconsistent,
                            Error = status.MinCosine is null ? EngineMessageCodes.EmbeddingDeviceImplausible : status.Error,
                        });
                        continue;
                    }
                    Add(module, session, graph, vectors, status);
                    reference ??= vectors;
                }
                catch (Exception exception)
                {
                    opened?.Dispose();
                    if (exception is OperationCanceledException)
                    {
                        throw;
                    }
                    if (isShared)
                    {
                        // It worked for the other user once, and its device may have been reset since then: a session of its own decides.
                        chosen.Sessions.Drop(opened!);
                        i--;
                        continue;
                    }
                    failure ??= exception;
                    statuses.Add(FailedDevice(module, exception));
                    continue;
                }
                finally
                {
                    graph?.Dispose();
                }
                if (pool is not null)
                {
                    // i is the last this round will ever try when it is lastToTry: every later index is already known lost and is only skipped.
                    await HandOverAsync(isLastAttempt: i == lastToTry);
                }
                else if (_options.DeviceUse == EmbeddingDeviceUse.First)
                {
                    break;
                }
            }
            if (!works)
            {
                await ReopenDeviatingAsync();
            }
            if (pool is not null && devices.Count > 0)
            {
                // Reached only when nothing joined inline above: the device here, from the main pass or from ReopenDeviatingAsync, is the only
                // and therefore the last one this round brings in.
                await HandOverAsync(isLastAttempt: true);
            }
            // Nothing of a load for replaced devices is shown or stored, above all not its probe vectors.
            chosen.Replaced.ThrowIfCancellationRequested();
            var found = statuses.AsReadOnly();
            if (pool is null)
            {
                Volatile.Write(ref _devices, found);
            }
            Volatile.Write(ref _probeProblem, probes.Problem);
            if (pool is null or { IsFirst: true })
            {
                await SaveProfileAsync(statuses, probes.Skipped);
            }
            if (!works)
            {
                throw mismatch is not null ? new EmbeddingException(mismatch)
                    : lost is not null ? new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost), failure)
                    : Unusable(failure ?? new NotSupportedException("No device computes the vectors of the first device of the pool."));
            }
            if (pool is not null)
            {
                return null;
            }
            await SaveFoundProbesAsync();
            return Model(devices, found);
        }
        catch
        {
            if (pool is null)
            {
                chosen.Sessions.Remove(holder);
            }
            foreach (var device in devices)
            {
                device.Dispose();
            }
            throw;
        }
        finally
        {
            pool?.Tried(statuses);
            foreach (var (_, _, graph) in deviating)
            {
                graph.Dispose();
            }
        }

        LoadedModel Model(IReadOnlyList<PooledDevice> loaded, IReadOnlyList<EmbeddingDeviceStatus> found) => new(tokenizer, loaded)
        {
            Allowed = allowed, PassagesRefused = passagesRefused, Statuses = found, ShortestProbe = tests.MinBy(probe => probe.Length) ?? [],
            Choice = chosen, Holder = holder, Reference = lost?.Reference ?? pool?.Reference ?? working!, ComparedWith = comparedWith,
        };

        async ValueTask SaveFoundProbesAsync()
        {
            if (stored is null)
            {
                // After a loss those of the lost device: it has made the vectors that are there. With imported vectors those of a device that
                // fits them, if there is one.
                var maker = imported is null ? lost?.Reference ?? reference : reference;
                await SaveProbesAsync(maker is null || !probes.Comparable ? [] : probes.StoredOf(maker, Space.Dimensions));
            }
        }

        // Gives the device that was added last to the pool, which owns it from then on.
        async ValueTask HandOverAsync(bool isLastAttempt)
        {
            chosen.Replaced.ThrowIfCancellationRequested();
            if (pool.Joined == 0 && pool.Reference is null)
            {
                // Before the first passage is computed: without them nothing would tell later which device has made the index.
                await SaveFoundProbesAsync();
            }
            cancellationToken.ThrowIfCancellationRequested();
            var device = devices[^1];
            devices.Clear();
            pool.Tried(statuses);
            var model = Model([device], [statuses.Last(status => status.DeviceId == device.Module.DeviceId)]);
            if (isLastAttempt)
            {
                // Reports the load, if this is its first one, before Join below can let a waiter see the round as settled.
                pool.ReportBeforeJoin(model);
            }
            pool.Join(model, reference);
        }

        // Puts a device to work. The last step for a device: nothing after it may fail.
        void Add(
            IExecutionProviderModule module, ModelSession session, DeviceGraph graph, float[]?[] vectors, EmbeddingDeviceStatus status, int? place = null)
        {
            var independent = !module.UsesBatches
                || tests.Length > 0 && MinCosine(vectors, session.RunTogether(tests, cancellationToken)) >= MinBatchCosine;
            status = status with { State = EmbeddingDeviceState.Active, Error = null, BatchIndependent = independent };
            devices.Add(Pool(
                module, session, () => OpenOrShare(chosen, holder, module, session.Shapes, graph, tokenizer.PadId, weights, cancellationToken).Session,
                module.UsesBatches && independent, pool?.ParallelBatches(module), cancellationToken) with
            {
                Deviates = status.Decision == DeviceVectorDecision.UseAndMark,
            });
            works = true;
            working ??= vectors;
            if (status.Decision == DeviceVectorDecision.QueriesOnly)
            {
                passagesRefused = Mismatch(status);
            }
            if (place is { } index)
            {
                statuses[index] = status;
            }
            else
            {
                statuses.Add(status);
            }
        }

        // The first deviating device that opens again. It was closed so that two models were never in memory for it.
        async ValueTask ReopenDeviatingAsync()
        {
            foreach (var (module, place, graph) in deviating)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var turn = await chosen.Sessions.EnterAsync(module, cancellationToken);
                ModelSession? opened = null;
                try
                {
                    var session = opened = OpenOrShare(
                        chosen, holder, module, FixedShapes.Of(module, _model), graph, tokenizer.PadId, weights, cancellationToken).Session;
                    session.CheckShapes(tests, cancellationToken);
                    Add(module, session, graph, RunProbes(session, tests, cancellationToken), statuses[place], place);
                    return;
                }
                catch (Exception exception)
                {
                    opened?.Dispose();
                    if (exception is OperationCanceledException)
                    {
                        throw;
                    }
                    failure ??= exception;
                    statuses[place] = FailedDevice(module, exception) with
                    {
                        StoredCosine = statuses[place].StoredCosine, Reference = statuses[place].Reference, Decision = statuses[place].Decision,
                    };
                }
            }
        }
    }

    private static float[]?[] RunProbes(ModelSession session, int[][] probes, CancellationToken cancellationToken) =>
        [.. probes.Select(probe => session.Run([probe], probe.Length, cancellationToken)[0])];

    private static EmbeddingDeviceStatus FailedDevice(IExecutionProviderModule module, Exception exception) =>
        new(module.DeviceId, EmbeddingDeviceState.Failed)
        {
            Error = exception is EmbeddingException engineError ? engineError.ErrorCode : exception.GetType().Name,
            SanitizedMessage = EmbeddingErrorSanitizer.Sanitize(exception.Message),
        };

    internal static EngineMessage Mismatch(EmbeddingDeviceStatus status) => EngineMessage.Create(
        EngineMessageCodes.EmbeddingDeviceMismatch, ("Device", status.DeviceId), ("Cosine", Math.Round(status.StoredCosine ?? 0, 4)));

    /// <summary>The status with the comparison of the device and the decision of the policy.</summary>
    internal static async ValueTask<EmbeddingDeviceStatus> CompareAsync(
        IDeviceVectorPolicy policy, string spaceId, EmbeddingDeviceStatus status, double cosine, DeviceVectorReference reference,
        CancellationToken cancellationToken)
    {
        DeviceVectorDecision decision;
        try
        {
            decision = await policy.DecideAsync(new DeviceVectorComparison(status.DeviceId, spaceId, cosine, reference), cancellationToken);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Without a decision the index is protected.
            decision = DeviceVectorDecision.Refuse;
        }
        return status with { StoredCosine = cosine, Reference = reference, Decision = Enum.IsDefined(decision) ? decision : DeviceVectorDecision.Refuse };
    }

    /// <summary>
    /// The device with its inference slots. Where a session runs one inference at a time, every slot gets a session of its own. A session that
    /// cannot be opened, for example because the memory of the device has no room for another copy of the weights, only costs its slot.
    /// </summary>
    /// <param name="module">The device.</param>
    /// <param name="session">Its first session.</param>
    /// <param name="openMore">Opens another one.</param>
    /// <param name="padsBatches">It gets batches.</param>
    /// <param name="parallelBatches">The slots a pool was asked for; null: the tuning or the options.</param>
    /// <param name="cancellationToken">Stops between two sessions.</param>
    private PooledDevice Pool(
        IExecutionProviderModule module, ModelSession session, Func<ModelSession> openMore, bool padsBatches, int? parallelBatches,
        CancellationToken cancellationToken)
    {
        var tuning = module.Tuning;
        var slots = parallelBatches ?? tuning?.ParallelBatches ?? (module.UsesBatches ? _options.BatchesPerDevice : _options.Parallelism);
        var maxBatchTokens = tuning?.MaxBatchTokens ?? _options.MaxBatchTokens;
        if (module.AllowsConcurrentRuns)
        {
            return new PooledDevice(module, session, slots, padsBatches) { MaxBatchTokens = maxBatchTokens };
        }
        var more = new List<ModelSession>();
        try
        {
            while (more.Count < slots - 1)
            {
                cancellationToken.ThrowIfCancellationRequested();
                more.Add(openMore());
            }
        }
        catch (Exception)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                more.ForEach(opened => opened.Dispose());
                throw;
            }
        }
        return new PooledDevice(module, session, 1 + more.Count, padsBatches) { MoreSessions = more, MaxBatchTokens = maxBatchTokens };
    }

    /// <summary>The smallest similarity with the stored vectors; 0 when they cannot be compared, also when a stored value is not a number.</summary>
    private static double StoredCosine(IReadOnlyList<ReadOnlyMemory<float>> stored, float[]?[] vectors) =>
        vectors.Contains(null) ? 0 : EmbeddingProbes.Compare(stored, [.. vectors.Select(vector => new ReadOnlyMemory<float>(vector))]);

    private ValueTask SaveProbesAsync(float[]?[] vectors) => _options.ProbeVectors is not { } store || vectors.Length == 0 || vectors.Contains(null)
        ? ValueTask.CompletedTask
        : IgnoreStoreFailureAsync(() => store.SaveAsync(ProbeKey, [.. vectors.Select(vector => new ReadOnlyMemory<float>(vector))]));

    /// <summary>The version of the managed part of ONNX Runtime, in the three numbers of its package.</summary>
    private static Version ManagedVersion { get; } =
        typeof(InferenceSession).Assembly.GetName().Version is { } version ? new Version(version.Major, version.Minor, version.Build) : new Version(0, 0);

    /// <summary>Why no device works, from the first failure (that of the preferred device).</summary>
    internal static EmbeddingException Unusable(Exception failure) => failure switch
    {
        EmbeddingException known => known,
        // A library was found, but the managed part of ONNX Runtime did not start with it.
        TypeInitializationException when OnnxNativeLibrary.Found is { } native && native < ManagedVersion =>
            new EmbeddingException(
                EngineMessage.Create(EngineMessageCodes.EmbeddingRuntimeTooOld, ("Native", native), ("Managed", ManagedVersion)), failure),
        DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException =>
            new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingRuntimeMissing), failure),
        InvalidDataException => new EmbeddingException(
            EngineMessage.Create(EngineMessageCodes.EmbeddingModelInvalid, ("Reason", "model")), failure),
        _ => new EmbeddingException(
            EngineMessage.Create(EngineMessageCodes.EmbeddingDeviceUnavailable, ("Error", failure.GetType().Name), ("Message", failure.Message)),
            failure),
    };

    /// <summary>The smallest similarity. Texts without a vector on both sides are equal; on one side only, they are not.</summary>
    private static double MinCosine(float[]?[] a, float[]?[] b) => a.Zip(b, (x, y) => (x, y) switch
    {
        (null, null) => 1,
        (null, _) or (_, null) => 0,
        _ => PoolingMath.Cosine(x, y),
    }).DefaultIfEmpty(1).Min();

    /// <summary>
    /// At least one of the probe texts has a usable vector (a vector that is all zero or not finite is null): a device
    /// nothing else is compared with still has this much checked, so a graph that silently fails on every text cannot pass as the reference
    /// every later device is measured against.
    /// </summary>
    private static bool IsPlausible(float[]?[] vectors) => Array.Exists(vectors, vector => vector is not null);

    /// <summary>One call: what was asked for, and what is known about each text by now.</summary>
    /// <param name="Purpose">Queries or passages.</param>
    /// <param name="Limits">The limits at the start of the call.</param>
    /// <param name="Encoded">The token ids of each text; null for a text that cannot be encoded.</param>
    /// <param name="Results">The result of each text; null while it is not finished.</param>
    /// <param name="Pool">What the calls of a pool share; null for any other call.</param>
    private sealed record Call(
        EmbeddingPurpose Purpose, ResourceLimits Limits, int[]?[] Encoded, EmbeddingResult[] Results, PoolWork? Pool = null);

    private void Encode(IEmbeddingTokenizer tokenizer, IReadOnlyList<string> inputs, Call call, CancellationToken cancellationToken)
    {
        var prefix = call.Purpose == EmbeddingPurpose.Query ? _model.QueryPrefix : _model.PassagePrefix;
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(_options.Parallelism, call.Limits.MaxThreads ?? int.MaxValue), CancellationToken = cancellationToken,
        };
        var gate = _options.MaxProcessThreads is { } max ? ThreadGate.Of(_options.Budget, ProcessThreadsKey, max) : null;
        Parallel.For(0, inputs.Count, parallel, i =>
        {
            using var slot = gate?.Enter(cancellationToken);
            try
            {
                call.Encoded[i] = tokenizer.Encode(prefix + Cut(inputs[i]), _model.MaxInputTokens);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
            {
                // Not valid Unicode, or a character the model has no token for.
                call.Results[i] = Failed(exception);
            }
        });
    }

    /// <summary>Computes the texts on the devices of a loaded model. Returns those that are not finished because every device was lost.</summary>
    private async Task<int[]> ComputeAsync(LoadedModel loaded, int[] texts, Call call, CancellationToken cancellationToken)
    {
        var passages = call.Purpose == EmbeddingPurpose.Passage;
        var budget = new CallBudget(
            Math.Min(loaded.Slots, call.Limits.MaxThreads ?? int.MaxValue),
            Math.Min(Memory.Budget, call.Limits.MaxMemoryBytes ?? long.MaxValue),
            Background: passages && call.Limits.Background,
            Pauses: passages,
            call.Pool)
        {
            Limits = call.Limits,
            Abort = _options.DeviceLoss == EmbeddingDeviceLoss.Fail ? new AbortOnDeviceLoss() : null,
        };
        var work = new WorkList(texts, text => call.Encoded[text]!.Length);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await Task.WhenAll(Enumerable.Range(0, Math.Min(budget.Workers, texts.Length))
            .Select(_ => Task.Run(() => WorkAsync(loaded, work, call.Encoded, call.Results, budget, stop), CancellationToken.None)));
        var rest = work.Rest();
        if (!loaded.Holder.IsPool && budget.Abort is { Triggered: true } abort && rest.Length > 0)
        {
            // EmbeddingDeviceLoss.Fail: the call ends here, the texts that were not started yet never try another device. A pool call keeps
            // reporting a lost device as "nothing finished" (null), the way every policy already does for it, and its caller throws.
            foreach (var text in rest)
            {
                call.Results[text] = EmbeddingResult.Failure(abort.Error!) with { DeviceId = abort.DeviceId };
            }
            return [];
        }
        return rest;
    }

    /// <summary>
    /// Computes the texts a call could not finish on the next devices of the list, after the last device it had was lost. Finished vectors are
    /// kept whatever happens here: a text that nothing can take over gets an error. It ends, because every turn loses at least one device.
    /// </summary>
    private async Task ContinueAsync(LoadedModel lost, int[] texts, Call call, CancellationToken cancellationToken)
    {
        while (texts.Length > 0)
        {
            var deviceId = lost.Devices.Last(device => device.Health.Removed).Module.DeviceId;
            LoadedModel next;
            try
            {
                next = await AcquireAsync(AllowedDevices.By(call.Limits), cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                Fail(exception is EmbeddingException known ? known.EngineMessage : new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost));
                return;
            }
            try
            {
                if (call.Purpose == EmbeddingPurpose.Passage && next.PassagesRefused is { } refused)
                {
                    Fail(refused);
                    return;
                }
                // A model that was loaded before the loss, or for changed devices, may never have been compared with the lost device.
                if (next.ComparedWith is null || next.ComparedWith == DeviceVectorReference.LostDevice && !ReferenceEquals(next.Choice, lost.Choice))
                {
                    Fail(new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost));
                    return;
                }
                var remaining = texts;
                texts = await Task.Run(() => ComputeAsync(next, remaining, call, cancellationToken), cancellationToken);
            }
            finally
            {
                Release(next);
            }
            lost = next;

            void Fail(EngineMessage error)
            {
                foreach (var text in texts)
                {
                    call.Results[text] = EmbeddingResult.Failure(error) with { DeviceId = deviceId };
                }
            }
        }
    }

    /// <summary>What the budget allows one call.</summary>
    /// <param name="Workers">Inferences at the same time.</param>
    /// <param name="MemoryLimit">Estimated working memory of the call.</param>
    /// <param name="Background">Inferences at a lower thread priority.</param>
    /// <param name="Pauses">The call waits before every inference while embedding is paused.</param>
    /// <param name="Pool">What the calls of a pool share; null for any other call.</param>
    private sealed record CallBudget(int Workers, long MemoryLimit, bool Background, bool Pauses, PoolWork? Pool)
    {
        /// <summary>The limits of single GPUs are in them.</summary>
        public ResourceLimits Limits { get; init; } = ResourceLimits.None;

        /// <summary>Set once a device fails, with <see cref="EmbeddingDeviceLoss.Fail"/>; null with every other choice.</summary>
        public AbortOnDeviceLoss? Abort { get; init; }

        /// <summary>The estimated working memory on a device: that of the call and, when the memory of a GPU is known, its share of it.</summary>
        public long MemoryLimitOn(IExecutionProviderModule device)
        {
            var info = device.Info;
            var percent = Limits.GetMaxGpuMemoryPercent(info.GpuId);
            return percent == 100 || info.MemoryBytes is not { } memory || memory <= 0
                || DeviceChoice.KindOf(device) is EmbeddingDeviceKind.Cpu or EmbeddingDeviceKind.Npu
                ? MemoryLimit : Math.Clamp(memory / 100 * percent, 1, MemoryLimit);
        }
    }

    /// <summary>Set under the lock of the provider once a device fails, so every worker of the call stops taking more work.</summary>
    private sealed class AbortOnDeviceLoss
    {
        public bool Triggered { get; set; }

        public EngineMessage? Error { get; set; }

        public string? DeviceId { get; set; }
    }

    private async Task WorkAsync(
        LoadedModel loaded, WorkList work, int[]?[] encoded, EmbeddingResult[] results, CallBudget call, CancellationTokenSource stop)
    {
        // Passages only (call.Pauses): never for a query, however many run at once.
        var passageGate = call.Pauses && _options.MaxPassageInferenceThreads is { } max
            ? ThreadGate.Of(_options.Budget, PassageInferenceThreadsKey, max) : null;
        try
        {
            while (work.HasMore && call.Abort is not { Triggered: true })
            {
                if (call.Pauses)
                {
                    var pause = _options.Budget.WaitAsync(WorkKind.Embedding, stop.Token);
                    if (!pause.IsCompleted)
                    {
                        call.Pool?.WasPaused();
                    }
                    await pause;
                }
                // Before renting a device, not after: a device should not sit idle while this worker waits for a process-wide slot.
                using var passageSlot = passageGate?.Enter(stop.Token);
                if (await loaded.RentAsync(stop.Token) is not { } device)
                {
                    // Every device was lost. What is left goes to the next one, after this call has left these.
                    return;
                }
                try
                {
                    using var thread = call.Pool is { } pool ? await pool.EnterAsync(stop.Token) : null;
                    var texts = work.Take(next => CountFor(device, next, encoded, call.MemoryLimitOn(device.Module)));
                    if (texts.Length > 0)
                    {
                        await RunAsync(loaded, device, work, texts, encoded, results, call, stop.Token);
                    }
                }
                finally
                {
                    loaded.Return(device);
                }
            }
        }
        catch
        {
            await stop.CancelAsync();
            throw;
        }
    }

    /// <summary>How many of the next texts (longest first) go into one inference.</summary>
    private int CountFor(PooledDevice device, ReadOnlySpan<int> next, int[]?[] encoded, long memoryLimit)
    {
        if (!device.PadsBatches)
        {
            return 1;
        }
        var longest = encoded[next[0]]!.Length;
        if (device.Session.PlacesFor(longest) is { } places)
        {
            // The device computes the whole shape in any case: fewer texts would save neither time nor memory.
            return Math.Min(places, next.Length);
        }
        var length = Padded(longest);
        var byTokens = device.MaxBatchTokens / length;
        var byMemory = memoryLimit / MemoryGate.Estimate(1, length, _model.ModelDimensions);
        return (int)Math.Clamp(Math.Min(byTokens, byMemory), 1, next.Length);
    }

    private async Task RunAsync(
        LoadedModel loaded, PooledDevice device, WorkList work, int[] texts, int[]?[] encoded, EmbeddingResult[] results, CallBudget call,
        CancellationToken cancellationToken, bool retryingAfterBatchFailure = false)
    {
        if (device.Health.Removed)
        {
            // Lost meanwhile, by another text of the same batch or by another slot.
            work.GiveBack(texts);
            return;
        }
        int[][] ids = [.. texts.Select(text => encoded[text]!)];
        var (vectors, failure) = await InferAsync(device, ids, ids.Length == 1 ? ids[0].Length : Padded(ids[0].Length), call, cancellationToken);
        if (failure is not null && texts.Length > 1)
        {
            foreach (var text in texts)
            {
                await RunAsync(loaded, device, work, [text], encoded, results, call, cancellationToken, retryingAfterBatchFailure: true);
            }
            return;
        }
        await CheckHealthAsync(loaded, device, failed: failure is not null, failure, call, cancellationToken);
        if (failure is not null && device.Health.Removed)
        {
            work.GiveBack(texts);
            return;
        }
        for (var i = 0; i < texts.Length; i++)
        {
            var result = failure is not null ? Failed(failure)
                : vectors![i] is { } vector ? EmbeddingResult.Success(vector, ids[i].Length)
                : EmbeddingResult.Failure(EngineMessage.Create(EngineMessageCodes.EmbeddingTextFailed, ("Error", "VectorNotUsable")));
            results[texts[i]] = result with
            {
                DeviceId = device.Module.DeviceId, Deviates = device.Deviates && result.Error is null,
                RecoveredFromBatchFailure = retryingAfterBatchFailure && result.Error is null,
            };
        }
    }

    /// <summary>One inference within the memory budget: its vectors, or why it failed.</summary>
    private async Task<(float[]?[]? Vectors, Exception? Failure)> InferAsync(
        PooledDevice device, int[][] ids, int length, CallBudget call, CancellationToken cancellationToken)
    {
        var (texts, tokens) = device.Session.SizeOf(ids, length);
        // Before the memory is taken: a device that rests holds none.
        using var turn = await TimeTurnAsync(device, call, cancellationToken);
        using (await Memory.EnterAsync(MemoryGate.Estimate(texts, tokens, _model.ModelDimensions), call.MemoryLimitOn(device.Module), cancellationToken))
        {
            try
            {
                float[]?[]? Run() => call.Background ? RunInBackground(device, ids, length, cancellationToken) : device.Session.Run(ids, length, cancellationToken);
                return (turn is null ? Run() : turn.Measure(Run, () => null), null);
            }
            catch (Exception exception) when (exception is OnnxRuntimeException or InvalidDataException)
            {
                return (null, exception);
            }
        }
    }

    /// <summary>
    /// With a limit of the computing time of the device, waits until it is its turn and it has rested enough; null: no limit. Queries have none, so
    /// that a search does not wait.
    /// </summary>
    private async Task<BusyTimeTurn?> TimeTurnAsync(PooledDevice device, CallBudget call, CancellationToken cancellationToken)
    {
        if (!call.Pauses)
        {
            return null;
        }
        var kind = DeviceChoice.KindOf(device.Module);
        var gpuId = device.Module.Info.GpuId;
        TimeLimit Limit()
        {
            var limits = _options.Budget.GetLimits(WorkKind.Embedding);
            var processor = kind == EmbeddingDeviceKind.Cpu;
            return new TimeLimit(
                !processor && kind != EmbeddingDeviceKind.Npu && limits.GetMaxGpuTimePercent(gpuId) is < 100 and var gpu ? gpu : null,
                processor && limits.MaxCpuTimePercent is < 100 and var share ? share : null);
        }
        var limit = Limit();
        if (limit.IsNone)
        {
            return null;
        }
        var turn = new BusyTimeTurn();
        try
        {
            if (limit.Processor is not null)
            {
                await turn.EnterProcessorAsync(_options.Budget, WorkKind.Embedding, "cpu", _options.TimeProvider, device.Slots, cancellationToken);
            }
            else
            {
                await turn.EnterGpuAsync(
                    _options.Budget, WorkKind.Embedding, gpuId ?? device.Module.DeviceId, _options.TimeProvider, device.Slots, cancellationToken);
            }
            while (turn.Rest(Limit()) is { Ticks: > 0 } rest)
            {
                await Task.Delay(rest, _options.TimeProvider, cancellationToken);
            }
            return turn;
        }
        catch
        {
            turn.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Finds out whether a device was lost. ONNX Runtime reports a removed device, a reset driver and an unsuitable text alike, so after a text
    /// that failed alone the shortest probe text runs on the same session: when that fails too, it is the device. The processor cannot be lost.
    /// A lost device that computes again is active again, unless the next device takes over: then it gets no more texts. The exception of the
    /// text that triggered this (<paramref name="failureException"/>) becomes <see cref="EmbeddingDeviceStatus.SanitizedMessage"/>, replaced
    /// with that of the probe text itself once it has run, since that one is unambiguous evidence of a lost device.
    /// </summary>
    private async Task CheckHealthAsync(
        LoadedModel loaded, PooledDevice device, bool failed, Exception? failureException, CallBudget call, CancellationToken cancellationToken)
    {
        if (failed == device.Health.Lost || device.Health.Removed || DeviceChoice.IsProcessor(device.Module))
        {
            return;
        }
        if (failed)
        {
            int[] probe = loaded.ShortestProbe;
            var probed = await InferAsync(device, [probe], probe.Length, call, cancellationToken);
            if (probed.Failure is null)
            {
                return;
            }
            // The probe text alone is unambiguous evidence of a lost device: prefer its message over the one of the text that triggered this.
            failureException = probed.Failure;
        }
        var detached = false;
        lock (_gate)
        {
            if (failed == device.Health.Lost || device.Health.Removed)
            {
                // Another slot of the device has found it out at the same time.
                return;
            }
            var (before, after, error) = failed
                ? (EmbeddingDeviceState.Active, EmbeddingDeviceState.Lost, EngineMessageCodes.EmbeddingDeviceLost)
                : (EmbeddingDeviceState.Lost, EmbeddingDeviceState.Active, (string?)null);
            var sanitized = failed ? EmbeddingErrorSanitizer.Sanitize(failureException?.Message) : null;
            // A later load has written what became of its own devices.
            var shown = ReferenceEquals(loaded.Statuses, _devices);
            loaded.Statuses = Array.AsReadOnly(loaded.Statuses.Select(status =>
                status.DeviceId == device.Module.DeviceId && status.State == before
                    ? status with { State = after, Error = error, SanitizedMessage = sanitized }
                    : status).ToArray());
            if (shown)
            {
                Volatile.Write(ref _devices, loaded.Statuses);
            }
            if (failed && _options.DeviceLoss == EmbeddingDeviceLoss.Fail && call.Abort is { } abort)
            {
                abort.Triggered = true;
                abort.Error = new EngineMessage(error!);
                abort.DeviceId = device.Module.DeviceId;
            }
            if (failed && loaded.Holder.IsPool)
            {
                // It leaves the pool whatever the option says, and the option decides whether a later load tries it again.
                if (_options.DeviceLoss is EmbeddingDeviceLoss.UseNextDevice or EmbeddingDeviceLoss.UseCpuAtOnce)
                {
                    loaded.Choice.Lose(device.Module, loaded.Statuses[0], loaded.Reference);
                    if (_options.DeviceLoss == EmbeddingDeviceLoss.UseCpuAtOnce)
                    {
                        // Every other device but the processor is left out of the next loads too, the same as for a provider that is not a pool.
                        LoseOtherDevices(loaded, device);
                    }
                }
                loaded.Remove(device);
                detached = LoseShared(loaded);
            }
            else if (failed && _options.DeviceLoss is EmbeddingDeviceLoss.UseNextDevice or EmbeddingDeviceLoss.UseCpuAtOnce)
            {
                // A model that was loaded since then has devices that work, maybe this one again.
                if (_loaded is null || ReferenceEquals(_loaded, loaded))
                {
                    loaded.Choice.Lose(
                        device.Module,
                        loaded.Statuses.First(status => status.DeviceId == device.Module.DeviceId && status.State == EmbeddingDeviceState.Lost),
                        loaded.Reference);
                    if (_options.DeviceLoss == EmbeddingDeviceLoss.UseCpuAtOnce)
                    {
                        // Every other device but the processor leaves at once too, so the texts that are not finished go straight to it.
                        LoseOtherDevices(loaded, device);
                    }
                }
                detached = loaded.Remove(device) && ReferenceEquals(_loaded, loaded) && Detach();
            }
            // Last: a slot that sees it without the lock also sees that the device was removed, and gives its text back.
            device.Health.Lost = failed;
        }
        PublishUnloaded(detached, ModelUnloadReason.DeviceLost);
    }

    /// <summary>
    /// Leaves every device of <see cref="OnnxEmbeddingOptions.Devices"/> but the processor and the one that was just lost out of the next
    /// loads too (<see cref="EmbeddingDeviceLoss.UseCpuAtOnce"/>), whether or not this load had tried it: with
    /// <see cref="EmbeddingDeviceUse.First"/> a device after the one that worked never got the chance to. The next load re-reports each of
    /// them as <see cref="EmbeddingDeviceState.Lost"/>, the way a device that failed does. Call under the lock of the provider, for a
    /// <paramref name="loaded"/> that is not a pool's.
    /// </summary>
    private static void LoseOtherDevices(LoadedModel loaded, PooledDevice justLost)
    {
        foreach (var other in loaded.Choice.Modules)
        {
            if (ReferenceEquals(other, justLost.Module) || DeviceChoice.IsProcessor(other) || loaded.Choice.Lost?.StatusOf(other) is not null)
            {
                continue;
            }
            loaded.Choice.Lose(
                other, new EmbeddingDeviceStatus(other.DeviceId, EmbeddingDeviceState.Lost) { Error = EngineMessageCodes.EmbeddingDeviceLost },
                loaded.Reference);
        }
    }

    /// <summary>One inference at a thread priority below normal; the thread of the pool gets its priority back afterwards.</summary>
    private static float[]?[] RunInBackground(PooledDevice device, int[][] ids, int length, CancellationToken cancellationToken)
    {
        var thread = Thread.CurrentThread;
        var priority = thread.Priority;
        SetPriority(thread, ThreadPriority.BelowNormal);
        try
        {
            return device.Session.Run(ids, length, cancellationToken);
        }
        finally
        {
            SetPriority(thread, priority);
        }
    }

    private static void SetPriority(Thread thread, ThreadPriority priority)
    {
        try
        {
            thread.Priority = priority;
        }
        catch (Exception exception) when (exception is ThreadStateException or PlatformNotSupportedException)
        {
            // The operating system keeps the priority; the inference runs as it would without the flag.
        }
    }

    private static EmbeddingResult Failed(Exception exception) =>
        EmbeddingResult.Failure(
            EngineMessage.Create(EngineMessageCodes.EmbeddingTextFailed, ("Error", exception.GetType().Name), ("Message", exception.Message)));

    /// <summary>The part of a text that can matter: a very long text is not normalised as a whole only to be cut afterwards.</summary>
    private string Cut(string text)
    {
        var limit = (int)Math.Min(int.MaxValue, (long)_model.MaxInputTokens * MaxCharactersPerToken);
        return text.Length <= limit ? text : text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];
    }

    /// <summary>Few different lengths, so that devices that compile a graph per shape do it rarely.</summary>
    internal static int Padded(int length) => (length + LengthStep - 1) / LengthStep * LengthStep;

    private async ValueTask RecordSpeedAsync(LoadedModel loaded, IReadOnlyList<EmbeddingResult> results, TimeSpan duration)
    {
        var embedded = results.Count(result => result is { Error: null });
        if (_options.SpeedSamples is not { } store || embedded < MinSampledTexts || loaded.Devices.Any(device => device.Health.Removed))
        {
            // With a lost device the time belongs to no combination of devices.
            return;
        }
        var sample = new SpeedSample(
            _model.Id, string.Join('+', loaded.Devices.Select(device => device.Module.DeviceId)), loaded.Slots, embedded,
            results.Sum(result => (long)result.Tokens), duration);
        await IgnoreStoreFailureAsync(() => store.RecordAsync(sample));
    }

    private ValueTask SaveProfileAsync(List<EmbeddingDeviceStatus> devices, int skippedProbeTexts) => _options.HardwareProfiles is not { } store
        ? ValueTask.CompletedTask
        : IgnoreStoreFailureAsync(() => store.SaveAsync(new HardwareProfile(_model.Id)
        {
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            InstructionSet = InstructionSet(),
            LogicalProcessors = Environment.ProcessorCount,
            OperatingSystem = RuntimeInformation.OSDescription.Trim(),
            RuntimeVersion = typeof(InferenceSession).Assembly.GetName().Version?.ToString() ?? "",
            Devices = [.. devices],
            SkippedProbeTexts = skippedProbeTexts,
            MeasuredAt = _options.TimeProvider.GetUtcNow(),
        }));

    /// <summary>Measurements are an extra: a full disk or a broken store of the host must not cost the vectors.</summary>
    private static async ValueTask IgnoreStoreFailureAsync(Func<ValueTask> write)
    {
        try
        {
            await write();
        }
        catch (Exception)
        {
            // See above.
        }
    }

    internal static string InstructionSet() =>
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64"
        : Avx512F.IsSupported ? "avx512"
        : AvxVnni.IsSupported ? "avx2-vnni"
        : Avx2.IsSupported ? "avx2"
        : "baseline";

    private delegate int BatchSize(ReadOnlySpan<int> next);

    /// <summary>
    /// The texts that still have to run, shared by the workers of one call. Longest first: batches get texts of similar length, and no long text
    /// is left for the end.
    /// </summary>
    private sealed class WorkList(int[] texts, Func<int, int> lengthOf)
    {
        private readonly Lock _workGate = new();
        private int[] _order = [.. texts.OrderByDescending(lengthOf)];
        private int _next;

        public bool HasMore
        {
            get
            {
                lock (_workGate)
                {
                    return _next < _order.Length;
                }
            }
        }

        public int[] Take(BatchSize size)
        {
            lock (_workGate)
            {
                if (_next >= _order.Length)
                {
                    return [];
                }
                var next = _order.AsSpan(_next);
                var taken = next[..size(next)].ToArray();
                _next += taken.Length;
                return taken;
            }
        }

        /// <summary>Puts texts back that a lost device has not finished. The first text of a batch must stay its longest one, so all are sorted again.</summary>
        public void GiveBack(int[] unfinished)
        {
            lock (_workGate)
            {
                _order = [.. unfinished.Concat(_order.Skip(_next)).OrderByDescending(lengthOf)];
                _next = 0;
            }
        }

        /// <summary>The texts nobody has taken.</summary>
        public int[] Rest()
        {
            lock (_workGate)
            {
                return _order[_next..];
            }
        }
    }
}
