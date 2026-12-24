// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>What the provider libraries need of ONNX Runtime; the tests have one without native code.</summary>
internal interface IProviderRuntime
{
    /// <summary>Registers a library. The telemetry is switched off first.</summary>
    void Load(string name, string path);

    IReadOnlyList<ProviderDevice> Devices();

    /// <summary>The version of the native ONNX Runtime. It is also that of the providers that are a part of it.</summary>
    string Version => OnnxTelemetry.DisableEvents().GetVersionString();

    /// <summary>Adds a provider that is a part of ONNX Runtime and lists no devices.</summary>
    void AppendBuiltIn(SessionOptions options, string providerName, IReadOnlyDictionary<string, string> providerOptions);
}

/// <summary>A device with the way to add it to a session.</summary>
internal sealed record ProviderDevice(OnnxProviderDevice Device, Action<SessionOptions, IReadOnlyDictionary<string, string>> Append);

/// <summary>The ONNX Runtime of the process.</summary>
internal sealed class ProviderRuntime : IProviderRuntime
{
    /// <summary>The only place of the package that loads a provider library: the switches are set directly before it.</summary>
    public void Load(string name, string path) => OnnxTelemetry.DisableEvents().RegisterExecutionProviderLibrary(name, path);

    public IReadOnlyList<ProviderDevice> Devices()
    {
        var env = OnnxTelemetry.DisableEvents();
        return [.. env.GetEpDevices().Select(device => new ProviderDevice(
            Describe(device), (options, providerOptions) => options.AppendExecutionProvider(env, [device], providerOptions)))];
    }

    public void AppendBuiltIn(SessionOptions options, string providerName, IReadOnlyDictionary<string, string> providerOptions) =>
        options.AppendExecutionProvider(providerName, new Dictionary<string, string>(providerOptions));

    private static OnnxProviderDevice Describe(OrtEpDevice device)
    {
        var hardware = device.HardwareDevice;
        return Describe(
            device.EpName, hardware.Type, hardware.VendorId, hardware.DeviceId, hardware.Metadata.Entries, device.EpMetadata.Entries);
    }

    /// <summary>The values of ONNX Runtime as the package shows them.</summary>
    internal static OnnxProviderDevice Describe(
        string provider, OrtHardwareDeviceType type, uint vendor, uint hardware,
        IReadOnlyDictionary<string, string> hardwareMetadata, IReadOnlyDictionary<string, string> providerMetadata)
    {
        var metadata = new Dictionary<string, string>(hardwareMetadata, StringComparer.Ordinal);
        foreach (var (key, value) in providerMetadata)
        {
            metadata[key] = value;
        }
        var kind = type switch
        {
            OrtHardwareDeviceType.CPU => EmbeddingDeviceKind.Cpu,
            OrtHardwareDeviceType.GPU => EmbeddingDeviceKind.Gpu,
            OrtHardwareDeviceType.NPU => EmbeddingDeviceKind.Npu,
            _ => EmbeddingDeviceKind.Unknown,
        };
        return new OnnxProviderDevice(provider, kind, unchecked((int)vendor), unchecked((int)hardware))
        {
            Name = hardwareMetadata.TryGetValue("Description", out var name) && !string.IsNullOrWhiteSpace(name) ? name : null,
            // ONNX Runtime writes the 64 bits as a number without a sign.
            AdapterLuid = hardwareMetadata.TryGetValue("LUID", out var luid)
                && ulong.TryParse(luid, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bits)
                ? unchecked((long)bits)
                : null,
            Metadata = metadata.AsReadOnly(),
        };
    }
}

/// <summary>The provider libraries of a process: each file is loaded once and stays, whatever names it gets.</summary>
internal sealed class ProviderLibraryRegistry(IProviderRuntime runtime)
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // Also held while ONNX Runtime lists its devices: it hands out its own list, which a registration changes.
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _pathByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EmbeddingLibraryTelemetry> _loaded = new(Paths);

    public IProviderRuntime Runtime => runtime;

    /// <param name="name">The name to register the file under.</param>
    /// <param name="path">A path from <see cref="FullPath"/>.</param>
    public void Add(string name, string path)
    {
        lock (_gate)
        {
            if (_pathByName.TryGetValue(name, out var known) && !Paths.Equals(known, path))
            {
                throw Failed("name");
            }
            if (!_loaded.ContainsKey(path))
            {
                // Held open, so on Windows nobody can change the file between the check and the load.
                using var file = Open(path);
                var telemetry = Check(file);
                Load(name, path);
                _loaded.Add(path, telemetry);
            }
            // Loaded under another name already: registered twice, each of its devices would be there twice.
            _pathByName[name] = path;
        }
    }

    public IReadOnlyList<ProviderDevice> Devices()
    {
        lock (_gate)
        {
            return Use(runtime.Devices);
        }
    }

    public string RuntimeVersion() => Use(() => runtime.Version);

    /// <summary>What the file says about telemetry. Nothing is loaded.</summary>
    public EmbeddingLibraryTelemetry Telemetry(string path)
    {
        lock (_gate)
        {
            if (_loaded.TryGetValue(path, out var known))
            {
                return known;
            }
        }
        using var file = Open(path);
        return Check(file);
    }

    /// <summary>A path that does not depend on the working directory.</summary>
    public static string FullPath(string path, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameter);
        return Path.IsPathFullyQualified(path)
            ? Path.GetFullPath(path)
            : throw new ArgumentException("A full path to the library is needed.", parameter);
    }

    private void Load(string name, string path)
    {
        try
        {
            Use(() =>
            {
                runtime.Load(name, path);
                return true;
            });
        }
        catch (OnnxRuntimeException exception)
        {
            throw Failed("load", exception);
        }
    }

    /// <summary>Without a usable ONNX Runtime the errors have the codes of the provider.</summary>
    private static T Use<T>(Func<T> call)
    {
        try
        {
            return call();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException)
        {
            throw OnnxEmbeddingProvider.Unusable(exception);
        }
    }

    internal static FileStream Open(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw Failed("missing", exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Failed("load", exception);
        }
    }

    private static EmbeddingLibraryTelemetry Check(FileStream file)
    {
        try
        {
            return LibraryTelemetry.Check(file, OperatingSystem.IsWindows());
        }
        catch (IOException exception)
        {
            throw Failed("load", exception);
        }
    }

    private static EmbeddingException Failed(string reason, Exception? inner = null) =>
        new(EngineMessage.Create(EngineMessageCodes.EmbeddingProviderLibraryFailed, ("Reason", reason)), inner);
}
