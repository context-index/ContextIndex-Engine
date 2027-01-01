// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Resources;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// A device ONNX Runtime can run a model on. Hosts implement it for execution providers the package does not know; the native library of
/// the provider comes from the host.
/// </summary>
public interface IExecutionProviderModule
{
    /// <summary>The device, for example <c>cpu</c>, <c>directml:0</c> or <c>directml:gpu-…</c>. Measured speeds are kept under it.</summary>
    string DeviceId { get; }

    /// <summary>
    /// True: texts of similar length go to the device as one padded batch. False: one text per inference, several at the same time.
    /// </summary>
    bool UsesBatches { get; }

    /// <summary>
    /// Whether one session on the device may run several inferences at the same time. False: an <see cref="OnnxEmbeddingSession"/> lets them wait
    /// for each other, and <see cref="OnnxEmbeddingProvider"/> opens one session per inference that runs at the same time. Default: true.
    /// </summary>
    bool AllowsConcurrentRuns => true;

    /// <summary>
    /// Batches and parallel inferences on this device; null, or a null value in it: the options of the provider. It is read once per load of
    /// the model. Default: null. For a device of the package, use <see cref="ExecutionProviders.WithTuning"/>.
    /// </summary>
    EmbeddingDeviceTuning? Tuning => null;

    /// <summary>
    /// What is known about the device. Its kind decides which limit of <see cref="Resources.ResourceLimits"/> applies: <c>AllowNpu</c> to
    /// <see cref="EmbeddingDeviceKind.Npu"/>, none to <see cref="EmbeddingDeviceKind.Cpu"/>, <c>AllowGpu</c> to every other one. Default: the kind is
    /// <see cref="EmbeddingDeviceKind.Unknown"/>, so <c>cpu</c> is the processor and every other id counts as a GPU. The kind must stay the same.
    /// </summary>
    EmbeddingDeviceInfo Info => new(EmbeddingDeviceKind.Unknown);

    /// <summary>
    /// The only input sizes the device can compute, for one that compiles the graph for fixed sizes, as an NPU does
    /// (<see cref="EmbeddingInputShapes.For"/>). It is read once per opening of the model. Default: null, any size.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Every shape gets a native session with its own copy of the weights. A batch goes to the shortest shape that holds it; padding and
    /// free places do not change the vectors.</item>
    /// <item>A text is never cut for a device. When the longest shape is shorter than <see cref="OnnxEmbeddingModel.MaxInputTokens"/>, or the list
    /// is empty, the device fails with <see cref="EngineMessageCodes.EmbeddingDeviceShapesTooShort"/>.</item>
    /// <item>The graph file stays as it is; ONNX Runtime sets its open sizes, which need names in the file. A graph with a key/value cache as an
    /// input, or with other fixed sizes, cannot be used, and neither can a device that gives a text another vector in another shape
    /// (cosine below 0.999): it fails with the error <see cref="NotSupportedException"/>.</item>
    /// </list>
    /// </remarks>
    IReadOnlyList<EmbeddingInputShape>? Shapes => null;

    /// <summary>Adds the execution provider to the options of a session. An exception means that the device is not available.</summary>
    void Configure(SessionOptions options);
}

/// <summary>A graphics adapter and the place DirectML opens it at, for an application that opens a DirectML device itself.</summary>
/// <param name="Adapter">The adapter.</param>
/// <param name="DxgiIndex">
/// Its place in the list of DXGI, the number <see cref="ExecutionProviders.DirectMl"/> and <c>AppendExecutionProvider_DML</c> take. Software
/// adapters have places in that list too, so it need not be the position among the listed adapters. It is valid only now and is never
/// stored: that is what <see cref="GpuAdapter.Id"/> is for.
/// </param>
public sealed record DirectMlAdapterPlace(GpuAdapter Adapter, int DxgiIndex);

/// <summary>The execution providers the package can configure.</summary>
public static class ExecutionProviders
{
    private const int NvidiaVendorId = 0x10DE;
    private const int AppleVendorId = 0x106B;

    /// <summary>The processor. It works with every native ONNX Runtime package.</summary>
    public static IExecutionProviderModule Cpu { get; } = new Module("cpu", new(EmbeddingDeviceKind.Cpu), false, static _ => { });

    /// <summary>
    /// A GPU through DirectML; needs <c>Microsoft.ML.OnnxRuntime.DirectML</c> and Windows. The index is a place in the current order of the
    /// adapters: it can mean another card later. To store a choice, use <see cref="DirectMlAdapter(string)"/>. A <c>DirectML.dll</c> that is too
    /// old fails with <see cref="EngineMessageCodes.EmbeddingDirectMlTooOld"/> (<see cref="DirectMlLibrary"/>).
    /// </summary>
    public static IExecutionProviderModule DirectMl(int deviceIndex = 0) =>
        new Module(
            Id("directml", deviceIndex), new(EmbeddingDeviceKind.Gpu), true, options => AppendDirectMl(options, deviceIndex),
            () => DirectMlVersions(DxgiAdapters.List().FirstOrDefault(gpu => gpu.Index == deviceIndex)?.Adapter.DriverVersion));

    /// <summary>
    /// The GPU with this id (<see cref="GpuAdapter.Id"/>) through DirectML. It is looked for whenever the model is loaded. When it is not
    /// there, the device fails with <see cref="EngineMessageCodes.GpuAdapterMissing"/> and the next one is tried, never another GPU in its place.
    /// </summary>
    /// <param name="adapterId">An id of <see cref="DirectMlAdapters"/>, possibly stored in an earlier run.</param>
    public static IExecutionProviderModule DirectMlAdapter(string adapterId) =>
        DirectMlAdapter(adapterId, DxgiAdapters.List, AppendDirectMl);

    /// <summary>
    /// The GPU the application picks, through DirectML, under a name of the application. For applications that have stored ids in a format of
    /// their own: they compute them from the values of the adapters and return the one that fits. The package never reads the name.
    /// </summary>
    /// <param name="hostId">
    /// Any name for the device. It appears as <c>directml:</c> and the name in statuses, measured speeds and hardware profiles, so it should
    /// stand for one card only; a plain number would share the measurements of <see cref="DirectMl(int)"/>.
    /// </param>
    /// <param name="pick">
    /// Gets the adapters that are there now (<see cref="DirectMlAdapters"/>) and returns one of them. It is asked whenever the model is
    /// loaded, possibly twice, and on a thread of the thread pool. When it returns null, or an adapter whose <see cref="GpuAdapter.Id"/> is
    /// not in the list, the device fails with <see cref="EngineMessageCodes.GpuAdapterMissing"/> and the next one is tried, never another GPU
    /// in its place. When it throws, the device fails and the next one is tried.
    /// </param>
    public static IExecutionProviderModule DirectMlAdapter(string hostId, Func<IReadOnlyList<GpuAdapter>, GpuAdapter?> pick) =>
        DirectMlAdapter(hostId, pick, DxgiAdapters.List, AppendDirectMl);

    /// <summary>The GPUs DirectML can use, in their current order; empty on other systems than Windows. Software adapters are left out.</summary>
    public static IReadOnlyList<GpuAdapter> DirectMlAdapters() => [.. DxgiAdapters.List().Select(gpu => gpu.Adapter)];

    /// <summary>
    /// The GPUs usable with Vulkan, found with the Vulkan loader of the system, or on macOS those usable with Metal, found with its
    /// framework. Neither loads llama.cpp or ONNX Runtime's own library for either. Windows already has
    /// <see cref="DirectMlAdapters"/> for this without a library, so this is always empty there; empty on Linux or macOS too without a
    /// usable loader or device.
    /// </summary>
    public static IReadOnlyList<GpuAdapter> VulkanOrMetalAdapters() =>
        [.. VulkanOrMetalDetected().Select(gpu => gpu.Adapter)];

    private static IReadOnlyList<DetectedGpu> VulkanOrMetalDetected() =>
        OperatingSystem.IsMacOS() ? MetalAdapters.List() : OperatingSystem.IsWindows() ? [] : VulkanAdapters.List();

    /// <summary>
    /// The devices this package can name without loading a library: the processor, the GPUs of <see cref="DirectMlAdapters"/> on Windows, and
    /// those of <see cref="VulkanOrMetalAdapters"/> on Linux or macOS. On macOS, a GPU also carries the <see cref="ComputeBackends.CoreMl"/>
    /// backend: the CoreML execution provider is part of <c>Microsoft.ML.OnnxRuntime</c> itself (<see cref="CoreML"/>), so naming it needs
    /// nothing beyond the same Metal enumeration. Devices of CUDA, WebGPU and provider libraries are not listed; the application knows them
    /// from what it ships. For one list with the devices of other packages see <see cref="ComputePlacements.Merge"/>.
    /// </summary>
    public static IReadOnlyList<ComputeDevice> ListComputeDevices() => ComputePlacements.Merge(
        ListComputeDevices(DxgiAdapters.List),
        VulkanOrMetalComputeDevices(VulkanOrMetalDetected, OperatingSystem.IsMacOS()));

    internal static IReadOnlyList<ComputeDevice> ListComputeDevices(Func<IReadOnlyList<DetectedGpu>> list) =>
        ComputePlacements.Merge([.. list().Select(gpu => new ComputeDevice(gpu.Adapter, [ComputeBackends.DirectMl]))]);

    internal static IReadOnlyList<ComputeDevice> VulkanOrMetalComputeDevices(Func<IReadOnlyList<DetectedGpu>> list, bool isMacOS) =>
        [.. list().Select(gpu => new ComputeDevice(gpu.Adapter, isMacOS ? [ComputeBackends.Metal, ComputeBackends.CoreMl] : [ComputeBackends.Vulkan]))];

    /// <summary>
    /// The adapters of <see cref="DirectMlAdapters"/> with their DXGI places, both from one reading of the list. For an application that runs
    /// a model itself; a device of the package finds the place on its own (<see cref="DirectMlAdapter(string)"/>).
    /// </summary>
    public static IReadOnlyList<DirectMlAdapterPlace> DirectMlAdapterPlaces() => DirectMlAdapterPlaces(DxgiAdapters.List);

    /// <summary>An NVIDIA GPU through CUDA; needs <c>Microsoft.ML.OnnxRuntime.Gpu.*</c> and the CUDA libraries.</summary>
    public static IExecutionProviderModule Cuda(int deviceIndex = 0) =>
        new Module(Id("cuda", deviceIndex), new(EmbeddingDeviceKind.Gpu) { VendorId = NvidiaVendorId }, true, options => options.AppendExecutionProvider_CUDA(deviceIndex));

    /// <summary>
    /// The GPU or the Neural Engine through CoreML; macOS only. The native library of <c>Microsoft.ML.OnnxRuntime</c> already has it there, so
    /// no extra package is needed.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">The process does not run on macOS.</exception>
    public static IExecutionProviderModule CoreML(CoreMLFlags flags = CoreMLFlags.COREML_FLAG_USE_NONE) => OperatingSystem.IsMacOS()
        ? new Module("coreml", new(EmbeddingDeviceKind.Gpu) { VendorId = AppleVendorId }, true, options => options.AppendExecutionProvider_CoreML(flags))
        : throw new PlatformNotSupportedException("CoreML needs macOS.");

    /// <summary>
    /// A device of a provider that the package does not know, for example an NPU. The provider and its settings are data of the application; its
    /// library (<see cref="OnnxProviderTarget.LibraryPath"/>) is loaded when a model is loaded on the device for the first time. The kind of the device in
    /// <see cref="IExecutionProviderModule.Info"/> is that of the target. A device that neither uses batches nor allows concurrent runs gets a
    /// <see cref="IExecutionProviderModule.Tuning"/> of one inference at a time, because each further one needs a copy of the weights.
    /// </summary>
    /// <param name="target">The device. It is copied.</param>
    /// <param name="pick">
    /// Gets the devices that fit the target and returns one of them. It is asked whenever the model is loaded, possibly twice, and on a thread of
    /// the thread pool. Null, or a device that is not in the list, means that the device is missing. When it throws, the device fails.
    /// Without this function exactly one device must fit: of two equal cards none is chosen. A missing or ambiguous device fails with
    /// <see cref="EngineMessageCodes.EmbeddingDeviceUnavailable"/>, a library that cannot be loaded with
    /// <see cref="EngineMessageCodes.EmbeddingProviderLibraryFailed"/>; then the next device is tried.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A name in the target is empty, a path is not a full path, or the target needs a prepared model and has no shapes.
    /// </exception>
    public static IExecutionProviderModule Provider(
        OnnxProviderTarget target, Func<IReadOnlyList<OnnxProviderDevice>, OnnxProviderDevice?>? pick = null) =>
        new ProviderModule(target, pick, OnnxProviderLibraries.Registry);

    /// <summary>
    /// A GPU through WebGPU: on Linux without CUDA, and a second way on Windows and macOS. The library comes from the package
    /// <c>Microsoft.ML.OnnxRuntime.EP.WebGpu</c>, which the application adds; on Linux it needs the Vulkan loader of the system. It is loaded when a
    /// model is loaded on the device for the first time.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>The provider chooses the card by its kind, not by an id. With one GPU, or with one integrated and one discrete GPU, the kind says which card
    /// it is. When it does not, the device fails with <see cref="EngineMessageCodes.EmbeddingDeviceUnavailable"/> (<c>ambiguous</c>) and the next one is
    /// tried, never another card in its place.</item>
    /// <item>A process uses one card through WebGPU: while a session is open on one, a session for the other one fails.</item>
    /// <item>All sessions of the process on WebGPU take turns, so more than one inference at the same time brings nothing.</item>
    /// </list>
    /// </remarks>
    /// <param name="libraryPath">The full path of the library. Nobody but the application should be able to change it.</param>
    /// <param name="options">The name of the device and the choice of the card. Null: the defaults.</param>
    /// <exception cref="ArgumentException">The path is not a full path, the name of the device is empty, or the power class is not known.</exception>
    public static IExecutionProviderModule WebGpu(string libraryPath, WebGpuOptions? options = null) =>
        new WebGpuModule(libraryPath, options ?? new WebGpuOptions(), OnnxProviderLibraries.Registry);

    /// <summary>
    /// The same device with values of its own for batches and parallel inferences. Everything else stays, also
    /// <see cref="IExecutionProviderModule.DeviceId"/>, so measured speeds and profiles stay under one name.
    /// </summary>
    /// <param name="device">The device. A tuning it has already is replaced as a whole.</param>
    /// <param name="tuning">The values.</param>
    public static IExecutionProviderModule WithTuning(IExecutionProviderModule device, EmbeddingDeviceTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(tuning);
        return new TunedModule(device, tuning);
    }

    internal static IReadOnlyList<DirectMlAdapterPlace> DirectMlAdapterPlaces(Func<IReadOnlyList<DetectedGpu>> list) =>
        [.. list().Select(gpu => new DirectMlAdapterPlace(gpu.Adapter, gpu.Index))];

    internal static IExecutionProviderModule DirectMlAdapter(string adapterId, Func<IReadOnlyList<DetectedGpu>> list, Action<SessionOptions, int> append)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(adapterId);
        return Adapter(adapterId, adapterId, _ => adapterId, list, append);
    }

    internal static IExecutionProviderModule DirectMlAdapter(
        string hostId, Func<IReadOnlyList<GpuAdapter>, GpuAdapter?> pick, Func<IReadOnlyList<DetectedGpu>> list, Action<SessionOptions, int> append)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(pick);
        return Adapter(hostId, null, gpus => Pick(pick, [.. gpus.Select(gpu => gpu.Adapter)])?.Id, list, append);
    }

    /// <param name="name">The name of the device after <c>directml:</c>.</param>
    /// <param name="gpuId">The <see cref="GpuAdapter.Id"/> when it is known before the adapters are listed.</param>
    /// <param name="find">The <see cref="GpuAdapter.Id"/> to use from the list, or null.</param>
    /// <param name="list">The adapters that are there now.</param>
    /// <param name="append">Adds the adapter at a place of the list to the options.</param>
    private static Module Adapter(
        string name, string? gpuId, Func<IReadOnlyList<DetectedGpu>, string?> find, Func<IReadOnlyList<DetectedGpu>> list,
        Action<SessionOptions, int> append)
    {
        Module? module = null;
        // That of the adapter that was used, not of one the list or the application would give later.
        string? driver = null;
        module = new Module("directml:" + name, new(EmbeddingDeviceKind.Gpu) { GpuId = gpuId }, true, options =>
        {
            // One list for the choice and for the place: the order can be another one a moment later.
            var gpus = list();
            var id = find(gpus);
            var gpu = gpus.FirstOrDefault(gpu => gpu.Adapter.Id == id)
                ?? throw new EmbeddingException(new EngineMessage(EngineMessageCodes.GpuAdapterMissing));
            append(options, gpu.Index);
            module!.HasMemoryOf(gpu.Adapter);
            Volatile.Write(ref driver, gpu.Adapter.DriverVersion);
        }, () => DirectMlVersions(Volatile.Read(ref driver)));
        return module;
    }

    private static DeviceVersions DirectMlVersions(string? driver) => new(driver, DirectMlLibrary.Current().Version?.ToString());

    internal static T? Pick<T>(Func<IReadOnlyList<T>, T?> pick, IReadOnlyList<T> devices)
        where T : class
    {
        try
        {
            return pick(devices);
        }
        catch (OperationCanceledException exception)
        {
            // For example a timeout of the application. Passed on, it would look as if the caller had cancelled the load.
            throw new InvalidOperationException("The choice of the device was cancelled.", exception);
        }
    }

    private static void AppendDirectMl(SessionOptions options, int deviceIndex)
    {
        // Before ONNX Runtime loads it: afterwards the application would have to restart to use a newer one.
        DirectMlLibrary.RefuseTooOld();
        // DirectML supports neither memory patterns nor parallel execution.
        options.EnableMemoryPattern = false;
        options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
        options.AppendExecutionProvider_DML(deviceIndex);
        // The library that is loaded now, also when it came from a place that was not looked at before.
        DirectMlLibrary.RefuseTooOld();
    }

    private static string Id(string name, int deviceIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(deviceIndex);
        return string.Create(CultureInfo.InvariantCulture, $"{name}:{deviceIndex}");
    }

    private sealed class Module(
        string deviceId, EmbeddingDeviceInfo info, bool usesBatches, Action<SessionOptions> configure, Func<DeviceVersions>? versions = null)
        : IExecutionProviderModule, IVersionedDevice, IAdapterDevice
    {
        /// <summary>The adapter of the last session; null before it.</summary>
        public GpuAdapter? Adapter { get; private set; }

        private volatile EmbeddingDeviceInfo _info = info;

        public string DeviceId => deviceId;

        public EmbeddingDeviceInfo Info => _info;

        public bool UsesBatches => usesBatches;

        // The DirectML execution provider does not support several calls of Run on one session at the same time:
        // https://onnxruntime.ai/docs/execution-providers/DirectML-ExecutionProvider.html
        public bool AllowsConcurrentRuns { get; } = !deviceId.StartsWith("directml:", StringComparison.Ordinal);

        public void Configure(SessionOptions options) => configure(options);

        public DeviceVersions? Versions => versions?.Invoke();

        /// <summary>The adapter was found: limits in percent need its memory.</summary>
        public void HasMemoryOf(GpuAdapter adapter)
        {
            var shares = adapter.Kind == GpuKind.Integrated;
            var memory = shares && adapter.SharedMemoryBytes > 0 ? adapter.SharedMemoryBytes : adapter.MemoryBytes;
            _info = _info with { SharesSystemMemory = shares, MemoryBytes = memory > 0 ? memory : null };
            Adapter = adapter;
        }
    }

    /// <summary>Passes every member on but the tuning, also those the interface has a default for.</summary>
    private sealed class TunedModule(IExecutionProviderModule device, EmbeddingDeviceTuning tuning)
        : IExecutionProviderModule, IProviderLibraryDevice, IVersionedDevice, IAdapterDevice
    {
        public GpuAdapter? Adapter => (device as IAdapterDevice)?.Adapter;

        public string DeviceId => device.DeviceId;

        public EmbeddingDeviceInfo Info => device.Info;

        public bool UsesBatches => device.UsesBatches;

        public bool AllowsConcurrentRuns => device.AllowsConcurrentRuns;

        public EmbeddingDeviceTuning? Tuning => tuning;

        public IReadOnlyList<EmbeddingInputShape>? Shapes => device.Shapes;

        public void Configure(SessionOptions options) => device.Configure(options);

        public EmbeddingLibraryTelemetry? CheckLibrary() => (device as IProviderLibraryDevice)?.CheckLibrary();

        public SemaphoreSlim? Turn => (device as IProviderLibraryDevice)?.Turn;

        public DeviceVersions? Versions => (device as IVersionedDevice)?.Versions;

        public PreparedModel? OpenPrepared(DeviceGraph graph, EmbeddingInputShape[]? shapes, CancellationToken cancellationToken) =>
            (device as IProviderLibraryDevice)?.OpenPrepared(graph, shapes, cancellationToken);
    }
}
