// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using LLama.Exceptions;
using LLama.Native;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>The native library of this process, and the translation of its failures.</summary>
internal static partial class LlamaNative
{
    private const string WaitPolicy = "OMP_WAIT_POLICY";

    /// <summary>The native library's own variable of <see cref="LlamaCppModelOptions.DisableVulkanF16"/> and <see cref="LlamaCppNativeLibrary.DisableVulkanF16"/>.</summary>
    internal const string VulkanDisableF16 = "GGML_VK_DISABLE_F16";

    internal static readonly Lock Setup = new();
    private static bool _loaded;
    private static bool _configured;
    private static bool _loadedProcessorOnly;

    // llama.cpp reports why a load failed only in its log, on the thread that asked for the load.
    [ThreadStatic]
    private static bool _allocationFailed;

    // So is what the weights take of a device: its name in llama.cpp, and the bytes counted for it so far.
    [ThreadStatic]
    private static string? _measuredDevice;

    [ThreadStatic]
    private static long? _measuredBytes;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate SafeLlamaModelHandle LoadModelFromFile([MarshalAs(UnmanagedType.LPUTF8Str)] string path, LLamaModelParams parameters);

    /// <summary>Loads the native library once per process. Which build is taken is decided by the first call.</summary>
    /// <param name="gpu">Builds for graphics processors are looked for.</param>
    /// <param name="configure">See <see cref="LlamaCppModelOptions.ConfigureNativeLibrary"/>.</param>
    /// <param name="processorRests">
    /// The processor has a limit of its computing time. OpenMP reads only when it is loaded whether its threads sleep or go on running while they wait.
    /// Other systems than Windows would not see a variable that is set here.
    /// </param>
    /// <param name="disableVulkanF16">See <see cref="LlamaCppModelOptions.DisableVulkanF16"/>.</param>
    public static void EnsureLoaded(bool gpu, bool configure, bool processorRests = false, bool disableVulkanF16 = false)
    {
        lock (Setup)
        {
            if (_loaded)
            {
                return;
            }
            try
            {
                if (configure && !NativeLibraryConfig.LLama.LibraryHasLoaded)
                {
                    // First, because it can fail: nothing is set up then.
                    var named = LlamaCppNativeLibrary.Library;
                    var chosen = gpu && named is null ? LlamaCppNativeLibrary.ChosenGpuBuilds() : null;
                    LoadVulkanLoaderFromSystemFolder();
                    if (processorRests && OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable(WaitPolicy) is null)
                    {
                        Environment.SetEnvironmentVariable(WaitPolicy, "PASSIVE");
                    }
                    if (gpu && disableVulkanF16 && Environment.GetEnvironmentVariable(VulkanDisableF16) is null)
                    {
                        Environment.SetEnvironmentVariable(VulkanDisableF16, "1");
                    }
                    var config = NativeLibraryConfig.All.WithLogCallback(Log).WithCuda(gpu).WithVulkan(gpu).WithAutoFallback(named is null)
                        .WithSearchDirectories(LlamaCppNativeLibrary.Folders);
                    if (named is not null)
                    {
                        config.WithSelectingPolicy(new NamedLibrary(named));
                    }
                    else if (chosen is not null)
                    {
                        config.WithSelectingPolicy(new ChosenBuilds(chosen));
                    }
                    _configured = true;
                }
                else if (configure && !_configured && (LlamaCppNativeLibrary.Library is not null || LlamaCppNativeLibrary.Folders.Count > 0))
                {
                    // The application used LLamaSharp before, which then did not look where it was told to.
                    throw LlamaCppNativeLibrary.TooLate();
                }
                _ = NativeApi.llama_max_devices();
                _loadedProcessorOnly = !gpu && LlamaCppNativeLibrary.Library is null;
                _loaded = true;
            }
            catch (Exception exception) when (exception is not ChatFailureException)
            {
                throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatRuntimeMissing), exception);
            }
        }
    }

    /// <summary>Whether <see cref="EnsureLoaded"/> has loaded llama.cpp in this process, with any build.</summary>
    public static bool HasLoaded()
    {
        lock (Setup)
        {
            return _loaded;
        }
    }

    /// <summary>
    /// Whether the call to <see cref="EnsureLoaded"/> that decided the build of this process asked for the processor, with no library named by
    /// <see cref="LlamaCppNativeLibrary.UseLibrary"/>. On macOS that build has Metal compiled in too, like every other: <c>llama_supports_gpu_offload</c>
    /// cannot tell it apart from one started for graphics processors, so <see cref="LlamaCppNativeLibrary.StartProcessorBuild"/> asks this instead.
    /// </summary>
    public static bool LoadedProcessorOnly()
    {
        lock (Setup)
        {
            return _loaded && _loadedProcessorOnly;
        }
    }

    /// <summary>
    /// The build for graphics processors in this process, by the library that only such a build has. LLamaSharp loads that one first and leaves it in
    /// the process when the rest of the build cannot be loaded: only a build whose <c>llama</c> library is there too is used.
    /// </summary>
    public static LlamaCppBuild? LoadedGpuBuild()
    {
        lock (Setup)
        {
            if (!_loaded || OperatingSystem.IsMacOS())
            {
                return null;
            }
        }
        var libraries = Libraries();
        foreach (var file in libraries)
        {
            var name = Path.GetFileName(file);
            LlamaCppBuildKind? kind = name.Contains("ggml-cuda", StringComparison.OrdinalIgnoreCase) ? LlamaCppBuildKind.Cuda
                : name.Contains("ggml-vulkan", StringComparison.OrdinalIgnoreCase) ? LlamaCppBuildKind.Vulkan : null;
            if (kind is { } found && Path.GetDirectoryName(file) is { } folder
                && libraries.Contains(Path.Combine(folder, LlamaCppNativeLibrary.FileName("llama")), StringComparer.OrdinalIgnoreCase))
            {
                return new LlamaCppBuild(found, folder);
            }
        }
        return null;
    }

    /// <summary>The devices of the loaded library. LLamaSharp knows only their names; the rest is asked from the library itself.</summary>
    public static IReadOnlyList<LlamaDevice> Devices()
    {
        if (BaseLibrary() is not { } library || !NativeLibrary.TryGetExport(library, "ggml_backend_dev_get_props", out var function))
        {
            return [];
        }
        var devices = new List<LlamaDevice>();
        for (nuint index = 0; index < NativeApi.ggml_backend_dev_count(); index++)
        {
            devices.Add(Describe(function, NativeApi.ggml_backend_dev_get(index)));
        }
        return devices;
    }

    private static unsafe LlamaDevice Describe(IntPtr function, IntPtr device)
    {
        DeviceProperties properties = default;
        ((delegate* unmanaged[Cdecl]<IntPtr, DeviceProperties*, void>)function)(device, &properties);
        return new LlamaDevice(
            Marshal.PtrToStringUTF8(properties.Name) ?? "", Marshal.PtrToStringUTF8(properties.Description) ?? "", (LlamaDeviceKind)properties.Kind,
            Marshal.PtrToStringUTF8(properties.PciAddress), (long)properties.TotalMemory)
        {
            FreeMemoryBytes = (long)properties.FreeMemory,
        };
    }

    /// <summary>LLamaSharp loaded it from a folder it chose; opening the same file again gives the same library.</summary>
    private static IntPtr? BaseLibrary()
    {
        foreach (var file in OperatingSystem.IsMacOS() ? MacLibraries() : Libraries())
        {
            if (Path.GetFileName(file).Contains("ggml-base", StringComparison.OrdinalIgnoreCase) && NativeLibrary.TryLoad(file, out var library))
            {
                return library;
            }
        }
        return null;
    }

    private static List<string> Libraries()
    {
        using var process = Process.GetCurrentProcess();
        return [.. process.Modules.Cast<ProcessModule>().Select(module => module.FileName)];
    }

    /// <summary>.NET does not list the libraries of a process on macOS; the loader of the system does.</summary>
    private static List<string> MacLibraries()
    {
        var files = new List<string>();
        for (uint index = 0; index < MacImageCount(); index++)
        {
            if (Marshal.PtrToStringUTF8(MacImageName(index)) is { } file)
            {
                files.Add(file);
            }
        }
        return files;
    }

    /// <summary>Runs a native call and translates its failure.</summary>
    /// <param name="call">The call.</param>
    /// <param name="code">The code of a failure that has no code of its own; its message takes the argument <c>Error</c>.</param>
    /// <param name="cancellationToken">A failure after its cancellation is a cancellation.</param>
    public static T Run<T>(Func<T> call, string code, CancellationToken cancellationToken = default)
    {
        _allocationFailed = false;
        try
        {
            return call();
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not ChatFailureException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new ChatFailureException(Describe(exception, _allocationFailed, code), exception);
        }
    }

    /// <summary>
    /// Loads a model. LLamaSharp hands the path to llama.cpp in the code page of Windows, llama.cpp expects UTF-8: a path with other letters than
    /// ASCII would not be found. For such a path the function is called directly.
    /// </summary>
    public static SafeLlamaModelHandle LoadModel(string path, LLamaModelParams parameters)
    {
        if (!OperatingSystem.IsWindows() || Ascii.IsValid(path))
        {
            return SafeLlamaModelHandle.LoadFromFile(path, parameters);
        }
        // Fails with the reason when the file cannot be read; llama.cpp would not give one.
        File.OpenRead(path).Dispose();
        var load = Marshal.GetDelegateForFunctionPointer<LoadModelFromFile>(
            NativeLibrary.GetExport(GetModuleHandle("llama.dll"), "llama_model_load_from_file"));
        var model = load(path, parameters);
        if (model.IsInvalid)
        {
            Exception failure = new LoadWeightsFailedException(path);
            throw failure;
        }
        return model;
    }

    internal static EngineMessage Describe(Exception exception, bool allocationFailed, string code) => exception switch
    {
        FileNotFoundException or DirectoryNotFoundException => new EngineMessage(EngineMessageCodes.ChatModelNotFound),
        OutOfMemoryException or LLamaDecodeError { ReturnCode: DecodeResult.AllocationFailed } => new EngineMessage(EngineMessageCodes.ChatModelOutOfMemory),
        TemplateNotFoundException or MissingTemplateException => new EngineMessage(EngineMessageCodes.ChatTemplateUnsupported),
        _ when allocationFailed => new EngineMessage(EngineMessageCodes.ChatModelOutOfMemory),
        _ => EngineMessage.Create(code, ("Error", exception.GetType().Name)),
    };

    /// <summary>Whether a line of the native log reports that memory could not be reserved.</summary>
    internal static bool IsAllocationFailure(LLamaLogLevel level, string line) =>
        level is LLamaLogLevel.Error or LLamaLogLevel.Warning
        && (line.Contains("failed to allocate", StringComparison.OrdinalIgnoreCase)
            || line.Contains("unable to allocate", StringComparison.OrdinalIgnoreCase)
            || line.Contains("out of memory", StringComparison.OrdinalIgnoreCase)
            || line.Contains("OutOfDeviceMemory", StringComparison.OrdinalIgnoreCase)
            || line.Contains("OutOfHostMemory", StringComparison.OrdinalIgnoreCase));

    // The text of the log is not kept: it contains the path of the model. It goes only to a receiver the application named.
    internal static void Log(LLamaLogLevel level, string message)
    {
        _allocationFailed |= IsAllocationFailure(level, message);
        if (_measuredDevice is { } device && ModelBufferBytes(message, device) is { } bytes)
        {
            _measuredBytes = (_measuredBytes ?? 0) + bytes;
        }
        if (LlamaCppNativeLibrary.Log is { } receiver)
        {
            try
            {
                receiver(new LlamaCppLogMessage(LevelOf(level), message));
            }
            catch (Exception)
            {
                // llama.cpp calls this: no exception may go through native code.
            }
        }
    }

    private static LlamaCppLogLevel LevelOf(LLamaLogLevel level) => level switch
    {
        LLamaLogLevel.Debug => LlamaCppLogLevel.Debug,
        LLamaLogLevel.Info => LlamaCppLogLevel.Info,
        LLamaLogLevel.Warning => LlamaCppLogLevel.Warning,
        LLamaLogLevel.Error => LlamaCppLogLevel.Error,
        LLamaLogLevel.Continue => LlamaCppLogLevel.Continuation,
        _ => LlamaCppLogLevel.None,
    };

    /// <summary>Runs a load and returns with its result what the weights take of the memory of the device; null: the log does not say it.</summary>
    /// <param name="load">The load.</param>
    /// <param name="device">The name of the device in llama.cpp; null: nothing is measured.</param>
    public static (T Result, long? Bytes) MeasureBuffers<T>(Func<T> load, string? device)
    {
        (_measuredDevice, _measuredBytes) = (device, null);
        try
        {
            return (load(), _measuredBytes);
        }
        finally
        {
            _measuredDevice = null;
        }
    }

    /// <summary>
    /// The bytes of a line such as <c>load_tensors:      Vulkan0 model buffer size =   373.71 MiB</c>, when it is about the device; otherwise null.
    /// Buffers in the memory of the computer have other names (<c>CPU_Mapped</c>, <c>Vulkan_Host</c>).
    /// </summary>
    internal static long? ModelBufferBytes(string line, string device)
    {
        const string mark = " model buffer size =";
        var at = line.IndexOf(mark, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }
        var name = line.AsSpan(0, at);
        name = name[(name.LastIndexOf(' ') + 1)..];
        var value = line.AsSpan(at + mark.Length).Trim();
        return (name.SequenceEqual(device) || (name.StartsWith(device, StringComparison.Ordinal) && name[device.Length] == '_'))
            && value.EndsWith(" MiB", StringComparison.Ordinal)
            && double.TryParse(value[..^4], NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var size)
            && size < 1L << 30
                ? (long)(size * 1024 * 1024)
                : null;
    }

    /// <summary>
    /// LLamaSharp looks for the Vulkan loader by its bare name, also when no graphics processor is asked for, and so does ggml-vulkan. Once the
    /// loader of the system is in the process, Windows does not search the PATH for another one.
    /// </summary>
    private static void LoadVulkanLoaderFromSystemFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll"), out _);
        }
    }

    /// <summary>ggml_backend_dev_props of the llama.cpp version that LLamaSharp 0.30.0 contains. A new version needs a look at ggml-backend.h.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceProperties
    {
        public IntPtr Name;
        public IntPtr Description;
        public nuint FreeMemory;
        public nuint TotalMemory;
        public int Kind;
        public IntPtr PciAddress;
        public int Capabilities;
    }

    [LibraryImport("/usr/lib/libSystem.dylib", EntryPoint = "_dyld_image_count")]
    private static partial uint MacImageCount();

    [LibraryImport("/usr/lib/libSystem.dylib", EntryPoint = "_dyld_get_image_name")]
    private static partial IntPtr MacImageName(uint index);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr GetModuleHandle(string name);
}
