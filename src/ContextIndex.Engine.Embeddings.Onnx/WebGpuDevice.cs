// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>Which GPU WebGPU uses when a computer has an integrated and a discrete one.</summary>
public enum WebGpuPower
{
    /// <summary>The discrete GPU, a card of its own.</summary>
    HighPerformance = 0,

    /// <summary>The integrated GPU, a part of the processor.</summary>
    LowPower = 1,
}

/// <summary>Options of <see cref="ExecutionProviders.WebGpu"/>.</summary>
public sealed record WebGpuOptions
{
    /// <summary>
    /// Any name for the device. Statuses, measured speeds and hardware profiles are kept under it, so it should stand for one card only: give the two
    /// cards of a computer different names. The package never reads it.
    /// </summary>
    public string DeviceId { get; init; } = "webgpu:0";

    /// <summary>The GPU to use when there are several. It does not matter with one GPU, and is not read when there is a <see cref="Pick"/>.</summary>
    public WebGpuPower Power { get; init; } = WebGpuPower.HighPerformance;

    /// <summary>
    /// Gets the GPUs and returns one of them, for an application that has stored which card it wants. It is asked whenever the model is loaded,
    /// possibly twice, and on a thread of the thread pool. Null, or a device that is not in the list, means that the card is missing. When it throws,
    /// the device fails. It cannot make a difference between two cards of one kind: WebGPU has no way to name one of them, so that stays ambiguous.
    /// </summary>
    public Func<IReadOnlyList<OnnxProviderDevice>, OnnxProviderDevice?>? Pick { get; init; }
}

/// <summary>A GPU through the WebGPU provider library of ONNX Runtime.</summary>
internal sealed class WebGpuModule : IExecutionProviderModule, IProviderLibraryDevice
{
    /// <summary>The name of the provider in the list of ONNX Runtime.</summary>
    internal const string ProviderName = "WebGpuExecutionProvider";

    private readonly string _libraryPath;
    private readonly WebGpuOptions _options;
    private readonly ProviderLibraryRegistry _libraries;

    public WebGpuModule(string libraryPath, WebGpuOptions options, ProviderLibraryRegistry libraries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DeviceId, nameof(options));
        if (!Enum.IsDefined(options.Power))
        {
            throw new ArgumentException("The power class is not known.", nameof(options));
        }
        _libraryPath = ProviderLibraryRegistry.FullPath(libraryPath, nameof(libraryPath));
        _options = options;
        _libraries = libraries;
    }

    /// <summary>
    /// Held by whatever a session on WebGPU does. All sessions of a process share one device of the provider, and with ONNX Runtime before 1.31
    /// (except 1.28.3 and 1.30.1) the provider leaves it to its caller that they do not use it at the same time.
    /// </summary>
    internal static SemaphoreSlim SharedTurn { get; } = new(1, 1);

    public string DeviceId => _options.DeviceId;

    public EmbeddingDeviceInfo Info { get; } = new(EmbeddingDeviceKind.Gpu);

    public bool UsesBatches => true;

    public bool AllowsConcurrentRuns => false;

    // The sessions take turns: a second one would cost a copy of the weights and bring nothing.
    public EmbeddingDeviceTuning? Tuning { get; } = new() { ParallelBatches = 1 };

    public SemaphoreSlim? Turn => SharedTurn;

    public EmbeddingLibraryTelemetry? CheckLibrary() => _libraries.Telemetry(_libraryPath);

    public void Configure(SessionOptions options)
    {
        _libraries.Add(ProviderName, _libraryPath);
        var (device, power) = Choose([.. _libraries.Devices().Where(device => device.Device.ProviderName == ProviderName)]);
        device.Append(options, new Dictionary<string, string>
        {
            ["powerPreference"] = power == WebGpuPower.LowPower ? "low-power" : "high-performance",
            // The first card of the class. Without it the provider would silently compute on the card that another session of the process has chosen;
            // with it, a session for another card fails.
            ["adapterIndex"] = "0",
        });
    }

    /// <summary>
    /// The card and the class that leads the provider to it. The provider only takes the class, never the card: when the class does not say which one
    /// it is, the measurements and a stored choice would belong to another card.
    /// </summary>
    private (ProviderDevice Device, WebGpuPower Power) Choose(ProviderDevice[] found)
    {
        if (found.Length == 0)
        {
            throw ProviderModule.Unavailable("missing");
        }
        ProviderDevice? picked = null;
        if (_options.Pick is { } pick)
        {
            var wanted = ExecutionProviders.Pick(pick, [.. found.Select(device => device.Device)]);
            picked = found.FirstOrDefault(device => device.Device == wanted) ?? throw ProviderModule.Unavailable("missing");
        }
        if (found.Length == 1)
        {
            // Always the same class: the sessions of a process must ask for the same one.
            return (found[0], WebGpuPower.HighPerformance);
        }
        var power = picked is null ? _options.Power : PowerOf(picked);
        var ofClass = found.Where(device => PowerOf(device) == power).ToArray();
        return power is { } known && ofClass.Length == 1 && found.All(device => PowerOf(device) is not null)
            ? (ofClass[0], known)
            : throw ProviderModule.Unavailable("ambiguous");
    }

    /// <summary>The class of a card; null when ONNX Runtime does not know it.</summary>
    private static WebGpuPower? PowerOf(ProviderDevice device) => device.Device.Metadata.GetValueOrDefault("Discrete") switch
    {
        "1" => WebGpuPower.HighPerformance,
        "0" => WebGpuPower.LowPower,
        _ => null,
    };
}
