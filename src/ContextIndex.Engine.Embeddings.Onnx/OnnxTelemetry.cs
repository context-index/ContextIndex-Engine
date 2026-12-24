// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// ONNX Runtime's official builds collect telemetry by default. The engine sends nothing anywhere, so it switches it off before it
/// creates a session, every time, for .NET, for the native C runtime (which keeps its own copy of the environment) and
/// for child processes. The switch differs per platform and build:
/// <list type="bullet">
/// <item>Linux and macOS: telemetry is uploaded over HTTPS by the process; <c>ORT_DISABLE_TELEMETRY=1</c> is the documented switch.</item>
/// <item>Windows, the CPU build (1.32): telemetry is ETW events that Windows may upload, and <c>ORT_DISABLE_TELEMETRY</c> has no effect.
/// <c>ORT_RUNNING_UNIT_TESTS=1</c> keeps ONNX Runtime from registering its event provider. That is an internal switch of ONNX Runtime's own
/// test runs, not a public one: in the 1.32 source it is read only by the two telemetry providers, and a later version may drop it.</item>
/// <item>Windows, version 1.24.4, the DirectML build (the default on Windows) and the CPU build: they read <b>neither variable</b>; their files
/// do not contain the names. <see cref="DisableEvents"/> stops the events after start-up, but the start-up event (runtime version, CPU, memory)
/// is emitted before that can be called, and an event trace session can switch the events on again. Telemetry is therefore <b>not fully off</b>
/// in these builds.</item>
/// </list>
/// No elevated ETW trace has been recorded for any build.
/// </summary>
internal static class OnnxTelemetry
{
    public const string Variable = "ORT_DISABLE_TELEMETRY";

    /// <summary>The Windows switch of the CPU build (ONNX Runtime's internal one, see the class summary).</summary>
    public const string WindowsVariable = "ORT_RUNNING_UNIT_TESTS";

    /// <summary>Sets the switches. They apply to the whole process; merely loading the package changes nothing.</summary>
    internal static void Disable()
    {
        Set(Variable);
        if (OperatingSystem.IsWindows()) Set(WindowsVariable);
    }

    /// <summary>
    /// <see cref="Disable"/> and the API's switch for the events. Use it instead of <see cref="OrtEnv.Instance"/> and call it before every
    /// session: an event trace session on Windows can switch the events on again. Every use of ONNX Runtime in the package starts here, so
    /// this is also where <see cref="OnnxNativeLibrary.Guard"/> runs.
    /// </summary>
    internal static OrtEnv DisableEvents()
    {
        Disable();
        OnnxNativeLibrary.Guard();
        var env = OrtEnv.Instance();
        env.DisableTelemetryEvents();
        return env;
    }

    /// <summary>With the overload and <see cref="Compile"/> the only place of the package that creates a session: the events are switched off directly before it.</summary>
    internal static InferenceSession CreateSession(string modelPath, SessionOptions options)
    {
        DisableEvents();
        return new InferenceSession(modelPath, options);
    }

    /// <summary>The same for a graph in memory.</summary>
    internal static InferenceSession CreateSession(byte[] graph, SessionOptions options)
    {
        DisableEvents();
        return new InferenceSession(graph, options);
    }

    /// <summary>
    /// Compiles a model into a file, for which ONNX Runtime opens a session too. The file is written also when the provider has compiled nothing.
    /// </summary>
    /// <param name="modelPath">The model.</param>
    /// <param name="outputPath">The file to write. The provider puts files of its own next to it.</param>
    /// <param name="weightFile">The name of a file next to it for weights that were not compiled.</param>
    /// <param name="weightBytes">The size from which on they go there.</param>
    /// <param name="options">The options with the provider.</param>
    internal static void Compile(string modelPath, string outputPath, string weightFile, ulong weightBytes, SessionOptions options)
    {
        DisableEvents();
        using var compilation = new OrtModelCompilationOptions(options);
        compilation.SetInputModelPath(modelPath);
        compilation.SetOutputModelPath(outputPath);
        compilation.SetOutputModelExternalInitializersFile(weightFile, weightBytes);
        compilation.CompileModel();
    }

    private static void Set(string name)
    {
        Environment.SetEnvironmentVariable(name, "1");
        try
        {
            if (OperatingSystem.IsWindows()) _ = WindowsPutEnv(name, "1");
            else _ = UnixSetEnv(name, "1", 1);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // The process environment is set; a C runtime without these functions reads it directly.
        }
    }

    [DllImport("ucrtbase.dll", EntryPoint = "_wputenv_s", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WindowsPutEnv(string name, string value);

    [DllImport("libc", EntryPoint = "setenv")]
    private static extern int UnixSetEnv([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int overwrite);
}
