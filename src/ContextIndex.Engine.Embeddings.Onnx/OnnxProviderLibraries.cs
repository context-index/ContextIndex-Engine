// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>A device that a provider of ONNX Runtime can use.</summary>
/// <param name="ProviderName">The name of the provider, for <see cref="OnnxProviderTarget.ProviderName"/>.</param>
/// <param name="Kind">The kind of the hardware.</param>
/// <param name="VendorId">The PCI vendor id; 0: not known.</param>
/// <param name="HardwareId">The id of the model of the hardware. Two equal cards have the same one. 0: not known.</param>
public sealed record OnnxProviderDevice(string ProviderName, EmbeddingDeviceKind Kind, int VendorId, int HardwareId)
{
    /// <summary>A name to show to people; null: not known. It is never compared.</summary>
    public string? Name { get; init; }

    /// <summary>
    /// Finds the same card in the list of another Windows API, as <see cref="GpuAdapter.AdapterLuid"/> does. Windows assigns it anew at every
    /// start: never store it. Null: not known.
    /// </summary>
    public long? AdapterLuid { get; init; }

    /// <summary>
    /// What the hardware and the provider say about the device, unchanged. The keys belong to ONNX Runtime and the vendor. A value can be a path,
    /// so they belong in no report.
    /// </summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Libraries with further providers for ONNX Runtime, for example for an NPU. The application brings the file and vouches for it: its code runs with
/// all rights of the process. The package contains, downloads and recommends none.
/// </summary>
/// <remarks>
/// A library stays loaded until the process ends: ONNX Runtime can only let it go when no session uses it, which one part of a process
/// cannot know. Loading native code of a vendor can end the process.
/// </remarks>
public static class OnnxProviderLibraries
{
    internal static ProviderLibraryRegistry Registry { get; } = new(new ProviderRuntime());

    /// <summary>
    /// Loads a library for the whole process. A device from <see cref="ExecutionProviders.Provider"/> does it itself when it is needed; call this to see the
    /// devices before. The same name and path again does nothing, and a file that is loaded under another name is not loaded again. The
    /// telemetry switches are set first; <see cref="CheckTelemetry"/> says whether the library reads them.
    /// </summary>
    /// <param name="name">A name of the application for the library. Some libraries name their provider after it.</param>
    /// <param name="libraryPath">The full path of the file. Nobody but the application should be able to change it.</param>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingProviderLibraryFailed"/>: there is no such file, the name belongs to another file, or ONNX Runtime does not
    /// accept the library. <see cref="EngineMessageCodes.EmbeddingRuntimeMissing"/> or <see cref="EngineMessageCodes.EmbeddingRuntimeTooOld"/>:
    /// there is no native ONNX Runtime that can be used.
    /// </exception>
    /// <exception cref="ArgumentException">The name is empty, or the path is not a full path.</exception>
    public static void Register(string name, string libraryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Registry.Add(name, ProviderLibraryRegistry.FullPath(libraryPath, nameof(libraryPath)));
    }

    /// <summary>
    /// The devices of all providers that are there now: those of the registered libraries, and those of ONNX Runtime itself that say which
    /// devices they have. The processor is one of them.
    /// </summary>
    /// <exception cref="EmbeddingException">There is no native ONNX Runtime that can be used, as in <see cref="Register"/>.</exception>
    public static IReadOnlyList<OnnxProviderDevice> Devices() => [.. Registry.Devices().Select(device => device.Device)];

    /// <summary>
    /// Reads the file of a library and says whether it has telemetry of its own, and whether the switches of the package reach it. Nothing is loaded.
    /// Libraries that this one loads in turn are not looked at. <see cref="OnnxEmbeddingProvider"/> reports the same as
    /// <see cref="Events.EmbeddingLibraryChecked"/> before it opens a session; before an <see cref="OnnxEmbeddingSession"/>, call this.
    /// </summary>
    /// <param name="libraryPath">The full path of the file.</param>
    /// <exception cref="EmbeddingException"><see cref="EngineMessageCodes.EmbeddingProviderLibraryFailed"/>: the file does not exist or cannot be read.</exception>
    /// <exception cref="ArgumentException">The path is not a full path.</exception>
    public static EmbeddingLibraryTelemetry CheckTelemetry(string libraryPath) =>
        Registry.Telemetry(ProviderLibraryRegistry.FullPath(libraryPath, nameof(libraryPath)));
}
