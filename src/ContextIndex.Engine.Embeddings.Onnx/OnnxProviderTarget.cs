// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// A device of a provider that the package does not know, as data of the application: <see cref="ExecutionProviders.Provider"/> makes a device of it.
/// The package has no tested values for any NPU; which options a provider needs is in the documentation of its vendor.
/// </summary>
/// <param name="DeviceId">
/// Any name for the device. Statuses, measured speeds and hardware profiles are kept under it, so it should stand for one device only. The package
/// never reads it, with one exception: <c>cpu</c> without a <see cref="Kind"/> is the processor.
/// </param>
/// <param name="ProviderName">
/// The name of the provider as <see cref="OnnxProviderDevice.ProviderName"/> has it, for example <c>QNNExecutionProvider</c>. For a provider that is a
/// part of ONNX Runtime and lists no devices, the name its documentation uses, for example <c>CoreML</c>.
/// </param>
public sealed record OnnxProviderTarget(string DeviceId, string ProviderName)
{
    /// <summary>
    /// The kind of the device: only hardware of this kind is used, and it decides which limit of <see cref="Resources.ResourceLimits"/> applies.
    /// <see cref="EmbeddingDeviceKind.Unknown"/>, the default, fits every kind and counts as a GPU for the limits.
    /// </summary>
    public EmbeddingDeviceKind Kind { get; init; }

    /// <summary>
    /// The full path of the provider library. It is loaded when the device is used for the first time (<see cref="OnnxProviderLibraries"/>).
    /// Null: the provider is a part of ONNX Runtime, or the application has registered its library.
    /// </summary>
    public string? LibraryPath { get; init; }

    /// <summary>Only a device of this vendor (<see cref="OnnxProviderDevice.VendorId"/>); null: any.</summary>
    public int? VendorId { get; init; }

    /// <summary>Only this model of hardware (<see cref="OnnxProviderDevice.HardwareId"/>); null: any.</summary>
    public int? HardwareId { get; init; }

    /// <summary>Options of the provider. They go to it unread and appear in no message.</summary>
    public IReadOnlyDictionary<string, string> ProviderOptions { get; init; } = new Dictionary<string, string>();

    /// <summary>Further settings of the session, with the keys of ONNX Runtime. They are passed on unread too.</summary>
    public IReadOnlyDictionary<string, string> SessionConfig { get; init; } = new Dictionary<string, string>();

    /// <summary>As <see cref="IExecutionProviderModule.UsesBatches"/>. Default: false, one text per inference.</summary>
    public bool UsesBatches { get; init; }

    /// <summary>As <see cref="IExecutionProviderModule.AllowsConcurrentRuns"/>. Default: false, which is safe for every provider.</summary>
    public bool AllowsConcurrentRuns { get; init; }

    /// <summary>
    /// As <see cref="IExecutionProviderModule.Shapes"/>: the only input sizes the device can compute, for example those of
    /// <see cref="EmbeddingInputShapes.For"/>. Default: null, any size. Without <see cref="UsesBatches"/>, a shape gets one text at a time.
    /// </summary>
    public IReadOnlyList<EmbeddingInputShape>? Shapes { get; init; }

    /// <summary>
    /// The folder in which <see cref="OnnxModelPreparation"/> has prepared models for this device (<see cref="ModelPreparationOptions.CacheFolder"/>), a
    /// full path. The device then loads only a prepared model and otherwise fails with <see cref="EngineMessageCodes.EmbeddingDeviceNotPrepared"/>, so
    /// nothing is compiled in the process of the application. It needs <see cref="Shapes"/>. Default: null, the provider gets the model as it is
    /// and may compile it whenever a session is opened, which can take minutes and end the process.
    /// </summary>
    public string? PreparedModelsFolder { get; init; }

    /// <summary>
    /// For a provider that keeps compiled models in a cache of its own instead of writing them into a file of ONNX Runtime: the name of the
    /// option in <see cref="ProviderOptions"/> that takes the folder. The preparation gives it a folder per model and shape, and only a prepared
    /// model gets it. Default: null, a compiled model is a file of ONNX Runtime (<c>EPContext</c>).
    /// </summary>
    public string? CacheFolderOption { get; init; }

    /// <summary>The device and the provider. The paths and the options are left out: they can contain the name of a user.</summary>
    public override string ToString() => $"{nameof(OnnxProviderTarget)} {{ DeviceId = {DeviceId}, ProviderName = {ProviderName}, Kind = {Kind} }}";
}

/// <summary>A device that may need a provider library.</summary>
internal interface IProviderLibraryDevice
{
    /// <summary>What the library says about its telemetry, without loading it; null for a device without a library.</summary>
    EmbeddingLibraryTelemetry? CheckLibrary();

    /// <summary>Held while a session is opened, used or closed, when all sessions of the process have to take turns on the device; null: they need not.</summary>
    SemaphoreSlim? Turn { get; }

    /// <summary>The prepared model for a graph, held until it is disposed; null for a device that needs none.</summary>
    /// <exception cref="EmbeddingException"><see cref="EngineMessageCodes.EmbeddingDeviceNotPrepared"/>.</exception>
    PreparedModel? OpenPrepared(DeviceGraph graph, EmbeddingInputShape[]? shapes, CancellationToken cancellationToken) => null;
}

/// <summary>The device of an <see cref="OnnxProviderTarget"/>.</summary>
internal sealed class ProviderModule : IExecutionProviderModule, IProviderLibraryDevice
{
    private readonly OnnxProviderTarget _target;
    private readonly Func<IReadOnlyList<OnnxProviderDevice>, OnnxProviderDevice?>? _pick;
    private readonly ProviderLibraryRegistry _libraries;

    public ProviderModule(
        OnnxProviderTarget target, Func<IReadOnlyList<OnnxProviderDevice>, OnnxProviderDevice?>? pick, ProviderLibraryRegistry libraries)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.DeviceId, nameof(target));
        ArgumentException.ThrowIfNullOrWhiteSpace(target.ProviderName, nameof(target));
        ArgumentNullException.ThrowIfNull(target.ProviderOptions, nameof(target));
        ArgumentNullException.ThrowIfNull(target.SessionConfig, nameof(target));
        if (target.PreparedModelsFolder is not null && target.Shapes is null)
        {
            throw new ArgumentException("A prepared model has fixed shapes; the target names none.", nameof(target));
        }
        if (target.CacheFolderOption is { } option && (string.IsNullOrWhiteSpace(option) || target.ProviderOptions.ContainsKey(option)))
        {
            throw new ArgumentException("The option for the cache folder is empty, or has a value already.", nameof(target));
        }
        // Copies: the application may go on using its collections, and the model is loaded on another thread.
        _target = target with
        {
            LibraryPath = target.LibraryPath is { } path ? ProviderLibraryRegistry.FullPath(path, nameof(target)) : null,
            PreparedModelsFolder = target.PreparedModelsFolder is { } prepared ? PreparedModelCache.FullPath(prepared, nameof(target)) : null,
            ProviderOptions = new Dictionary<string, string>(target.ProviderOptions),
            SessionConfig = new Dictionary<string, string>(target.SessionConfig),
            Shapes = target.Shapes is { } shapes ? [.. shapes] : null,
        };
        _pick = pick;
        _libraries = libraries;
        Info = new EmbeddingDeviceInfo(target.Kind) { VendorId = target.VendorId, SharesSystemMemory = target.Kind == EmbeddingDeviceKind.Npu };
        // Otherwise the provider would open one session, each with the weights, for every thread of OnnxEmbeddingOptions.Parallelism.
        Tuning = target.UsesBatches || target.AllowsConcurrentRuns ? null : new EmbeddingDeviceTuning { ParallelBatches = 1 };
    }

    public string DeviceId => _target.DeviceId;

    public bool UsesBatches => _target.UsesBatches;

    public bool AllowsConcurrentRuns => _target.AllowsConcurrentRuns;

    public EmbeddingDeviceTuning? Tuning { get; }

    public EmbeddingDeviceInfo Info { get; }

    public IReadOnlyList<EmbeddingInputShape>? Shapes => _target.Shapes;

    public SemaphoreSlim? Turn => _target.ProviderName == WebGpuModule.ProviderName ? WebGpuModule.SharedTurn : null;

    public EmbeddingLibraryTelemetry? CheckLibrary() => _target.LibraryPath is { } path ? _libraries.Telemetry(path) : null;

    public PreparedModel? OpenPrepared(DeviceGraph graph, EmbeddingInputShape[]? shapes, CancellationToken cancellationToken)
    {
        if (_target.PreparedModelsFolder is not { } folder)
        {
            return null;
        }
        var found = graph.Bytes is null ? new PreparedModelCache(folder).Find(_target, _libraries, graph.Path, shapes!, cancellationToken) : new("missing");
        if (found.Files is not { } files)
        {
            throw new EmbeddingException(EngineMessage.Create(
                EngineMessageCodes.EmbeddingDeviceNotPrepared, ("Device", DeviceId), ("Reason", found.Missing!)));
        }
        return new PreparedModel(files, shapes!, _target.CacheFolderOption is null
            ? null : shapeFolder => new ProviderModule(PreparedModel.ForFolder(_target, shapeFolder), _pick, _libraries), this);
    }

    public void Configure(Microsoft.ML.OnnxRuntime.SessionOptions options)
    {
        if (_target.LibraryPath is { } path)
        {
            _libraries.Add(_target.ProviderName, path);
        }
        var ofProvider = _libraries.Devices().Where(device => device.Device.ProviderName == _target.ProviderName).ToArray();
        if (ofProvider.Length == 0 && _target is { LibraryPath: null, VendorId: null, HardwareId: null } && _pick is null)
        {
            _libraries.Runtime.AppendBuiltIn(options, _target.ProviderName, _target.ProviderOptions);
        }
        else
        {
            Choose([.. ofProvider.Where(Fits)]).Append(options, _target.ProviderOptions);
        }
        foreach (var (key, value) in _target.SessionConfig)
        {
            options.AddSessionConfigEntry(key, value);
        }
    }

    private bool Fits(ProviderDevice candidate) =>
        (_target.Kind == EmbeddingDeviceKind.Unknown || candidate.Device.Kind == _target.Kind)
        && (_target.VendorId ?? candidate.Device.VendorId) == candidate.Device.VendorId
        && (_target.HardwareId ?? candidate.Device.HardwareId) == candidate.Device.HardwareId;

    private ProviderDevice Choose(ProviderDevice[] fitting)
    {
        if (_pick is null)
        {
            return fitting.Length switch
            {
                0 => throw Unavailable("missing"),
                1 => fitting[0],
                // Never the first of them: measurements and a stored choice would belong to another card.
                _ => throw Unavailable("ambiguous"),
            };
        }
        var picked = ExecutionProviders.Pick(_pick, [.. fitting.Select(device => device.Device)]);
        return fitting.FirstOrDefault(device => device.Device == picked) ?? throw Unavailable("missing");
    }

    internal static EmbeddingException Unavailable(string reason) =>
        new(EngineMessage.Create(EngineMessageCodes.EmbeddingDeviceUnavailable, ("Error", reason)));
}
