// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// The telemetry of ONNX Runtime is off before every session. ONNX Runtime does not tell whether its events are on, so the code of the
/// package is read instead: a new place that creates a session without the switch fails here.
/// </summary>
public sealed class OnnxTelemetryTests
{
    private static readonly IReadOnlyDictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static).Select(field => (OpCode)field.GetValue(null)!).ToDictionary(code => code.Value);

    [Fact]
    public void Nothing_runs_between_the_switch_and_the_creation_of_a_session()
    {
        var creations = 0;
        foreach (var calls in PackageMethods().Select(Calls))
        {
            for (var i = 0; i < calls.Count; i++)
            {
                if (calls[i] is ConstructorInfo constructor && constructor.DeclaringType == typeof(InferenceSession))
                {
                    creations++;
                    Assert.Equal(nameof(OnnxTelemetry.DisableEvents), i == 0 ? null : calls[i - 1].Name);
                }
            }
        }
        Assert.Equal(2, creations); // a model on disk and a graph in memory: both places have the switch directly before them
    }

    [Fact]
    public void The_environment_is_created_only_by_the_switch()
    {
        var users = PackageMethods()
            .Where(method => Calls(method).Any(call => call.DeclaringType == typeof(OrtEnv) && call.IsStatic && call.Name.Contains("Instance", StringComparison.Ordinal)))
            .Select(method => method.Name);
        Assert.Equal([nameof(OnnxTelemetry.DisableEvents)], users);
    }

    /// <summary>A provider library has telemetry of its own, which it can start as soon as it is loaded.</summary>
    [Fact]
    public void Telemetry_is_off_before_a_library_is_registered()
    {
        var registrations = PackageMethods().Select(Calls)
            .SelectMany(calls => calls.Select((call, i) => (call, before: i == 0 ? null : calls[i - 1].Name)))
            .Where(entry => entry.call.Name == nameof(OrtEnv.RegisterExecutionProviderLibrary));
        Assert.Equal(nameof(OnnxTelemetry.DisableEvents), Assert.Single(registrations).before);
    }

    /// <summary>With the real ONNX Runtime, which refuses the file after the switches were set.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public void The_registration_of_a_library_sets_the_variables()
    {
        SetNativeVariable(OnnxTelemetry.Variable, "0");
        SetNativeVariable(OnnxTelemetry.WindowsVariable, "0");
        using var files = new TestModel();
        var file = Path.Combine(files.Root, "made-up.dll");
        File.WriteAllText(file, "no library");
        Assert.Throws<EmbeddingException>(() => OnnxProviderLibraries.Register("made-up", file));
        Assert.Equal("1", NativeVariable(OnnxTelemetry.Variable));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("1", NativeVariable(OnnxTelemetry.WindowsVariable));
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_variables_are_set_for_native_code_after_a_model_was_loaded()
    {
        using var files = new TestModel();
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, files.Source);
        await provider.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("1", NativeVariable(OnnxTelemetry.Variable));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("1", NativeVariable(OnnxTelemetry.WindowsVariable));
        }
    }

    /// <summary>The entry points besides the provider. The variables are cleared first: another test may have set them already.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_session_and_the_setup_of_the_application_set_the_variables_too(bool session)
    {
        SetNativeVariable(OnnxTelemetry.Variable, "0");
        SetNativeVariable(OnnxTelemetry.WindowsVariable, "0");
        if (session)
        {
            using var files = new TestModel();
            using var opened = await OnnxEmbeddingSession.OpenAsync(
                TestModel.Definition, new ModelFolderLease(files.Folder), ExecutionProviders.Cpu,
                EmbeddingTokenizer.Load(Path.Combine(files.Folder, "tokenizer.json")), TestContext.Current.CancellationToken);
        }
        else
        {
            OnnxRuntimeSetup.Prepare();
        }
        Assert.Equal("1", NativeVariable(OnnxTelemetry.Variable));
        Assert.Equal("1", Environment.GetEnvironmentVariable(OnnxTelemetry.Variable));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("1", NativeVariable(OnnxTelemetry.WindowsVariable));
        }
    }

    /// <summary>The variables alone do not stop the events of every build: the call of ONNX Runtime belongs to it.</summary>
    [Fact]
    public void The_setup_of_the_application_uses_the_switch_of_the_package() =>
        Assert.Contains(
            typeof(OnnxTelemetry).GetMethod(nameof(OnnxTelemetry.DisableEvents), BindingFlags.Static | BindingFlags.NonPublic)!,
            Calls(typeof(OnnxRuntimeSetup).GetMethod(nameof(OnnxRuntimeSetup.Prepare))!));

    private static IEnumerable<MethodBase> PackageMethods()
    {
        const BindingFlags all = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        return typeof(OnnxEmbeddingProvider).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(all).Concat<MethodBase>(type.GetConstructors(all)))
            .Where(method => method.GetMethodBody() is not null);
    }

    /// <summary>The methods and constructors a method calls, in the order of its code.</summary>
    private static List<MethodBase> Calls(MethodBase method)
    {
        var code = method.GetMethodBody()!.GetILAsByteArray()!;
        Type[]? ofType = method.DeclaringType!.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
        Type[]? ofMethod = method.IsGenericMethod ? method.GetGenericArguments() : null;
        var calls = new List<MethodBase>();
        for (var at = 0; at < code.Length;)
        {
            var value = code[at] == 0xFE ? (short)(0xFE00 | code[at + 1]) : code[at];
            var operation = OpCodesByValue[value];
            at += operation.Size;
            switch (operation.OperandType)
            {
                case OperandType.InlineMethod:
                    calls.Add(method.Module.ResolveMethod(BitConverter.ToInt32(code, at), ofType, ofMethod)!);
                    at += 4;
                    break;
                case OperandType.InlineSwitch:
                    at += 4 + 4 * BitConverter.ToInt32(code, at);
                    break;
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar:
                    at += 1;
                    break;
                case OperandType.InlineVar:
                    at += 2;
                    break;
                case OperandType.InlineI8 or OperandType.InlineR:
                    at += 8;
                    break;
                default:
                    at += 4;
                    break;
            }
        }
        return calls;
    }

    private static void SetNativeVariable(string name, string value)
    {
        if (OperatingSystem.IsWindows()) _ = WindowsPutEnv(name, value);
        else _ = UnixSetEnv(name, value, 1);
    }

    /// <summary>
    /// On Windows a copy made under the lock of the C runtime. <c>_wgetenv</c> returns a pointer into the runtime's own string, which
    /// <c>_wputenv_s</c> frees when it replaces the variable; other test classes load models in parallel and do that all the time, so the
    /// string could be read after it was freed and come back empty. glibc never frees a replaced string, so <c>getenv</c> is safe there.
    /// </summary>
    private static string? NativeVariable(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Marshal.PtrToStringUTF8(UnixGetEnv(name));
        }
        Assert.Equal(0, WindowsDupEnv(out var copy, out _, name));
        try
        {
            return Marshal.PtrToStringUni(copy);
        }
        finally
        {
            WindowsFree(copy);
        }
    }

    [DllImport("ucrtbase.dll", EntryPoint = "_wdupenv_s", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WindowsDupEnv(out IntPtr copy, out nuint length, string name);

    [DllImport("ucrtbase.dll", EntryPoint = "free")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WindowsFree(IntPtr memory);

    [DllImport("ucrtbase.dll", EntryPoint = "_wputenv_s", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WindowsPutEnv(string name, string value);

    [DllImport("libc", EntryPoint = "setenv")]
    private static extern int UnixSetEnv([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int overwrite);

    [DllImport("libc", EntryPoint = "getenv")]
    private static extern IntPtr UnixGetEnv([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
}
