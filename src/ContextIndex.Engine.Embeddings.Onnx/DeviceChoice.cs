// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>The devices of a provider until the application changes them.</summary>
internal sealed class DeviceChoice(IReadOnlyList<IExecutionProviderModule> devices)
{
    private readonly CancellationTokenSource _replaced = new();

    /// <summary>One of the devices is not the processor.</summary>
    public bool HasGpu { get; } = devices.Any(device => !IsProcessor(device));

    /// <summary>Cancelled when other devices were chosen: a load for these is not needed any more.</summary>
    public CancellationToken Replaced => _replaced.Token;

    public static bool IsProcessor(IExecutionProviderModule device) =>
        string.Equals(device.DeviceId, ExecutionProviders.Cpu.DeviceId, StringComparison.Ordinal);

    /// <summary>The devices to load; without a GPU the processor, also when the devices do not name it.</summary>
    public IReadOnlyList<IExecutionProviderModule> For(bool withoutGpu) =>
        !withoutGpu ? devices
        : devices.Where(IsProcessor).ToArray() is { Length: > 0 } processors ? processors
        : [ExecutionProviders.Cpu];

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
