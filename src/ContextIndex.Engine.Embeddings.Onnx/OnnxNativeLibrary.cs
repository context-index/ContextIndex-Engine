// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// Finds the native ONNX Runtime of the application and refuses one that is too old. The managed part reads the function table of its own
/// version; of an older library it reads past the end of the table: an access violation that ends the process and that no <c>catch</c>
/// sees. A newer library is fine, because the table only grows. The <c>onnxruntime.dll</c> in the system folder of Windows 11 is such an old
/// one, and where the application ships none, the name leads there; so nothing is taken from that folder.
/// </summary>
internal static class OnnxNativeLibrary
{
    /// <summary>
    /// The oldest library that can be used. The managed part 1.24.4, the lowest one of the package, reads 390 functions: the table of 1.23.
    /// Newer managed parts need more and check it themselves.
    /// </summary>
    internal static readonly Version Lowest = new(1, 23);

    private static readonly Lazy<bool> Guarded = new(Register);

    /// <summary>The version of the library that was found; null before that, and when the application has its own resolver.</summary>
    internal static Version? Found { get; private set; }

    /// <summary>
    /// Call it before the first use of ONNX Runtime. A missing or too old library is then a <see cref="DllNotFoundException"/>. It changes
    /// nothing when the application has its own resolver for ONNX Runtime or has used ONNX Runtime before.
    /// </summary>
    internal static void Guard() => _ = Guarded.Value;

    private static bool Register()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return false;
        }
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(OrtEnv).Assembly, Resolve);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        // ONNX Runtime would try to register its own resolver, which is the one that accepts the copy of Windows.
        OrtEnv.DisableDllImportResolver = true;
        return true;
    }

    /// <summary>Looks where the resolver of ONNX Runtime looks, and takes nothing from the system folder.</summary>
    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        var (system, file) = OperatingSystem.IsWindows() ? ("win-", name + ".dll")
            : OperatingSystem.IsMacOS() ? ("osx-", $"lib{name}.dylib")
            : ("linux-", $"lib{name}.so");
        var runtime = Path.Combine("runtimes", system + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(), "native", file);
        var folder = Path.GetDirectoryName(assembly.Location) ?? "";
        string[] candidates =
        [
            file,
            Path.Combine(folder, runtime),
            Path.Combine(AppContext.BaseDirectory, file),
            Path.Combine(AppContext.BaseDirectory, runtime),
        ];
        foreach (var candidate in candidates)
        {
            if (!NativeLibrary.TryLoad(candidate, assembly, searchPath, out var library))
            {
                continue;
            }
            if (OperatingSystem.IsWindows() && IsPartOfWindows(library))
            {
                NativeLibrary.Free(library);
                continue;
            }
            if (ReadVersion(library) is { } version)
            {
                Found = version;
                if (version < Lowest)
                {
                    NativeLibrary.Free(library);
                    throw new DllNotFoundException($"The native ONNX Runtime {version} is older than {Lowest}, the oldest one that can be used.");
                }
            }
            return library;
        }
        // Not IntPtr.Zero: .NET would then search by itself and find the copy of Windows again.
        throw new DllNotFoundException($"The application does not contain {file}. Add the native package, for example Microsoft.ML.OnnxRuntime.");
    }

    /// <summary>The version a library reports; null for another library (the extensions) and for a version that is not a number.</summary>
    private static Version? ReadVersion(IntPtr library)
    {
        if (!NativeLibrary.TryGetExport(library, "OrtGetApiBase", out var export))
        {
            return null;
        }
        // The first structure of the C API, unchanged in every version: GetApi, then GetVersionString.
        var api = Marshal.GetDelegateForFunctionPointer<GetPointer>(export)();
        var text = Marshal.PtrToStringUTF8(Marshal.GetDelegateForFunctionPointer<GetPointer>(Marshal.ReadIntPtr(api, IntPtr.Size))());
        return Version.TryParse(text?.Split('-', '+')[0], out var version) ? version : null;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr GetPointer();

    /// <summary>Whether a loaded library lies in the system folder of Windows.</summary>
    internal static bool IsPartOfWindows(IntPtr library)
    {
        // A longer path is cut off, and the system folder is short: the answer stays right.
        var path = new char[1_024];
        var length = GetModuleFileName(library, path, path.Length);
        return string.Equals(
            Path.GetDirectoryName(new string(path, 0, length)), Path.TrimEndingDirectorySeparator(Environment.SystemDirectory),
            StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", EntryPoint = "GetModuleFileNameW", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetModuleFileName(IntPtr module, [Out] char[] path, int size);
}
