// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using System.Text;
using LLama.Exceptions;
using LLama.Native;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>The native library of this process, and the translation of its failures.</summary>
internal static partial class LlamaNative
{
    internal static readonly Lock Setup = new();
    private static bool _loaded;
    private static bool _configured;

    // llama.cpp reports why a load failed only in its log, on the thread that asked for the load.
    [ThreadStatic]
    private static bool _allocationFailed;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate SafeLlamaModelHandle LoadModelFromFile([MarshalAs(UnmanagedType.LPUTF8Str)] string path, LLamaModelParams parameters);

    /// <summary>Loads the native library once per process. Which build is taken is decided by the first call.</summary>
    public static void EnsureLoaded(bool gpu, bool configure)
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
                    LoadVulkanLoaderFromSystemFolder();
                    NativeLibraryConfig.All.WithLogCallback(Log).WithCuda(gpu).WithVulkan(gpu).WithAutoFallback(true)
                        .WithSearchDirectories(LlamaCppNativeLibrary.Folders);
                    _configured = true;
                }
                else if (configure && !_configured && LlamaCppNativeLibrary.Folders.Count > 0)
                {
                    // The application used LLamaSharp before, which then did not look into the folders.
                    throw LlamaCppNativeLibrary.TooLate();
                }
                _ = NativeApi.llama_max_devices();
                _loaded = true;
            }
            catch (Exception exception) when (exception is not ChatFailureException)
            {
                throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatRuntimeMissing), exception);
            }
        }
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

    // The text of the log is not kept: it contains the path of the model.
    private static void Log(LLamaLogLevel level, string message) => _allocationFailed |= IsAllocationFailure(level, message);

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

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr GetModuleHandle(string name);
}
