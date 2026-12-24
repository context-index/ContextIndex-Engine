// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>The devices the limits of the host allow besides the processor: the kinds, and of the GPUs which ones.</summary>
internal readonly record struct AllowedDevices(bool Gpu, bool Npu)
{
    /// <summary>Of the limits, those that say something about single GPUs; null: every GPU is allowed.</summary>
    public ResourceLimits? Gpus { get; init; }

    public static AllowedDevices By(ResourceLimits limits) => new(limits.AllowGpu, limits.AllowNpu ?? limits.AllowGpu)
    {
        Gpus = limits is { GpuId: null, MaxGpuMemoryPercent: null, GpuLimits.Count: 0 } ? null
            : new ResourceLimits { GpuId = limits.GpuId, MaxGpuMemoryPercent = limits.MaxGpuMemoryPercent, GpuLimits = limits.GpuLimits },
    };

    /// <summary>Whether a GPU is allowed besides its kind. One that does not say its id is never excluded by the choice of another one.</summary>
    public bool AllowsGpu(string? id) => Gpus is not { } gpus
        || (gpus.GetMaxGpuMemoryPercent(id) > 0 && (gpus.GpuId is not { } chosen || string.IsNullOrWhiteSpace(id) || id == chosen));
}

/// <summary>The devices of a provider until the application changes them.</summary>
internal sealed class DeviceChoice
{
    private readonly CancellationTokenSource _replaced = new();
    private volatile LostDevices? _lost;
    private readonly (IExecutionProviderModule Module, EmbeddingDeviceKind Kind)[] _devices;

    public DeviceChoice(IReadOnlyList<IExecutionProviderModule> devices)
    {
        _devices = [.. devices.Select(device => (device, KindOf(device)))];
        Kinds = new AllowedDevices(
            _devices.Any(device => device.Kind is not (EmbeddingDeviceKind.Cpu or EmbeddingDeviceKind.Npu)),
            _devices.Any(device => device.Kind == EmbeddingDeviceKind.Npu));
    }

    /// <summary>The devices that were lost while they worked and are not tried again; null when there are none.</summary>
    public LostDevices? Lost { get => _lost; private set => _lost = value; }

    /// <summary>The sessions that are open on these devices.</summary>
    public SharedSessions Sessions { get; } = new();

    /// <summary>The devices in order of preference.</summary>
    public IEnumerable<IExecutionProviderModule> Modules => _devices.Select(device => device.Module);

    /// <summary>The kinds the devices have.</summary>
    private AllowedDevices Kinds { get; }

    /// <summary>Cancelled when other devices were chosen: a load for these is not needed any more.</summary>
    public CancellationToken Replaced => _replaced.Token;

    public static bool IsProcessor(IExecutionProviderModule device) => KindOf(device) == EmbeddingDeviceKind.Cpu;

    /// <summary>The part of the limits that matters for these devices: when it is the same, the same devices are loaded.</summary>
    public AllowedDevices Relevant(AllowedDevices allowed) =>
        new(allowed.Gpu || !Kinds.Gpu, allowed.Npu || !Kinds.Npu) { Gpus = allowed.Gpu ? RelevantGpus(allowed) : null };

    /// <summary>Limits that only say yes or no to each GPU of these devices, so that another percentage does not load the model again.</summary>
    private ResourceLimits? RelevantGpus(AllowedDevices allowed)
    {
        string?[] ids = [.. _devices.Where(device => device.Kind is not (EmbeddingDeviceKind.Cpu or EmbeddingDeviceKind.Npu))
            .Select(device => string.IsNullOrWhiteSpace(device.Module.Info.GpuId) ? null : device.Module.Info.GpuId).Distinct(StringComparer.Ordinal)];
        return Array.TrueForAll(ids, allowed.AllowsGpu) ? null : new ResourceLimits
        {
            MaxGpuMemoryPercent = ids.Contains(null) && !allowed.AllowsGpu(null) ? 0 : null,
            GpuLimits = [.. ids.OfType<string>().Select(id => new GpuLimit(id, allowed.AllowsGpu(id) ? 100 : 0))],
        };
    }

    /// <summary>The devices to load. When none of them is allowed, the processor, also when the devices do not name it.</summary>
    public IReadOnlyList<IExecutionProviderModule> For(AllowedDevices allowed) =>
        _devices.Where(device => IsAllowed(device.Kind, device.Module.Info.GpuId, allowed)).Select(device => device.Module).ToArray() is { Length: > 0 } usable
            ? usable : [ExecutionProviders.Cpu];

    /// <param name="kind">The kind of the device (<see cref="KindOf"/>).</param>
    /// <param name="gpuId">Its <see cref="EmbeddingDeviceInfo.GpuId"/>.</param>
    /// <param name="allowed">What the limits allow.</param>
    public static bool IsAllowed(EmbeddingDeviceKind kind, string? gpuId, AllowedDevices allowed) => kind switch
    {
        EmbeddingDeviceKind.Cpu => true,
        EmbeddingDeviceKind.Npu => allowed.Npu,
        _ => allowed.Gpu && allowed.AllowsGpu(gpuId),
    };

    public static EmbeddingDeviceKind KindOf(IExecutionProviderModule device) => device.Info.Kind switch
    {
        EmbeddingDeviceKind.Unknown when string.Equals(device.DeviceId, "cpu", StringComparison.Ordinal) => EmbeddingDeviceKind.Cpu,
        var kind => kind,
    };

    /// <summary>
    /// Leaves a lost device out of the next loads. Call under the lock of the provider. The reference stays that of the first loss: the vectors
    /// that were finished before it, and a chain of replacements cannot drift away from them.
    /// </summary>
    public void Lose(IExecutionProviderModule device, EmbeddingDeviceStatus status, float[]?[] reference) =>
        Lost = Lost?.StatusOf(device) is not null
            // Found out twice: by the provider and by a pool.
            ? Lost
            : new LostDevices([.. Lost?.Devices ?? [], (device, status)], Lost?.Reference ?? reference);

    /// <summary>Lets the next load try the lost devices again. Call under the lock of the provider.</summary>
    public void ForgetLost() => Lost = null;

    /// <summary>Stops a load for these devices. What the load does then runs on other threads, not on that of the caller.</summary>
    public void Replace() => _ = _replaced.CancelAsync();
}

/// <summary>Whether a device still computes; its slots share it.</summary>
internal sealed class DeviceHealth
{
    private volatile bool _lost;
    private volatile bool _removed;

    /// <summary>A text and then the shortest probe text failed on the device, and nothing has worked since. Changed under the lock of the provider.</summary>
    public bool Lost
    {
        get => _lost;
        set => _lost = value;
    }

    /// <summary>
    /// The device was lost and gets no more texts of this load (<see cref="EmbeddingDeviceLoss.UseNextDevice"/>). Changed under the lock of the
    /// slots (<see cref="LoadedModel"/>).
    /// </summary>
    public bool Removed
    {
        get => _removed;
        set => _removed = value;
    }
}

/// <summary>The devices a provider has lost, and what a device that takes over is compared with.</summary>
/// <param name="Devices">Each lost device with its last status.</param>
/// <param name="Reference">The vectors of the probe texts from the load of the first lost device.</param>
internal sealed record LostDevices(IReadOnlyList<(IExecutionProviderModule Module, EmbeddingDeviceStatus Status)> Devices, float[]?[] Reference)
{
    /// <summary>The last status of a lost device; null for any other device.</summary>
    public EmbeddingDeviceStatus? StatusOf(IExecutionProviderModule device) =>
        Devices.FirstOrDefault(lost => ReferenceEquals(lost.Module, device)).Status;
}
