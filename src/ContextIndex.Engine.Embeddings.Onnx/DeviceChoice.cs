// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>The kinds of devices the limits of the host allow besides the processor.</summary>
internal readonly record struct AllowedDevices(bool Gpu, bool Npu)
{
    public static AllowedDevices By(ResourceLimits limits) => new(limits.AllowGpu, limits.AllowNpu ?? limits.AllowGpu);
}

/// <summary>The devices of a provider until the application changes them.</summary>
internal sealed class DeviceChoice
{
    private readonly CancellationTokenSource _replaced = new();
    private readonly (IExecutionProviderModule Module, EmbeddingDeviceKind Kind)[] _devices;

    public DeviceChoice(IReadOnlyList<IExecutionProviderModule> devices)
    {
        _devices = [.. devices.Select(device => (device, KindOf(device)))];
        Kinds = new AllowedDevices(
            _devices.Any(device => device.Kind is not (EmbeddingDeviceKind.Cpu or EmbeddingDeviceKind.Npu)),
            _devices.Any(device => device.Kind == EmbeddingDeviceKind.Npu));
    }

    /// <summary>The kinds the devices have.</summary>
    private AllowedDevices Kinds { get; }

    /// <summary>Cancelled when other devices were chosen: a load for these is not needed any more.</summary>
    public CancellationToken Replaced => _replaced.Token;

    public static bool IsProcessor(IExecutionProviderModule device) => KindOf(device) == EmbeddingDeviceKind.Cpu;

    /// <summary>The part of the limits that matters for these devices: when it is the same, the same devices are loaded.</summary>
    public AllowedDevices Relevant(AllowedDevices allowed) => new(allowed.Gpu || !Kinds.Gpu, allowed.Npu || !Kinds.Npu);

    /// <summary>The devices to load. When none of them is allowed, the processor, also when the devices do not name it.</summary>
    public IReadOnlyList<IExecutionProviderModule> For(AllowedDevices allowed) =>
        _devices.Where(device => device.Kind switch
        {
            EmbeddingDeviceKind.Cpu => true,
            EmbeddingDeviceKind.Npu => allowed.Npu,
            _ => allowed.Gpu,
        }).Select(device => device.Module).ToArray() is { Length: > 0 } usable ? usable : [ExecutionProviders.Cpu];

    private static EmbeddingDeviceKind KindOf(IExecutionProviderModule device) => device.Info.Kind switch
    {
        EmbeddingDeviceKind.Unknown when string.Equals(device.DeviceId, "cpu", StringComparison.Ordinal) => EmbeddingDeviceKind.Cpu,
        var kind => kind,
    };

    /// <summary>Stops a load for these devices. What the load does then runs on other threads, not on that of the caller.</summary>
    public void Replace() => _ = _replaced.CancelAsync();
}

/// <summary>Whether a device still computes; its slots share it.</summary>
internal sealed class DeviceHealth
{
    private volatile bool _lost;

    /// <summary>A text and then the shortest probe text failed on the device, and nothing has worked since. Changed under the lock of the provider.</summary>
    public bool Lost
    {
        get => _lost;
        set => _lost = value;
    }
}
