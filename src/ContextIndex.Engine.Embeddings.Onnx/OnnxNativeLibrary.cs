// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// Keeps ONNX Runtime away from the <c>onnxruntime.dll</c> of Windows. Windows 11 has its own, older copy in the system folder. Where the
/// application ships none, the name leads there, and the managed part then reads functions the old copy does not have: an access
/// violation that ends the process and that no <c>catch</c> sees.
/// </summary>
internal static class OnnxNativeLibrary
{
    private static readonly Lazy<bool> Guarded = new(Register);

    /// <summary>
    /// Call it before the first use of ONNX Runtime. A missing library is then a <see cref="DllNotFoundException"/>. It changes nothing when
    /// the application has its own resolver for ONNX Runtime or has used ONNX Runtime before.
    /// </summary>
    internal static void Guard() => _ = Guarded.Value;

    private static bool Register()
    {
        if (!OperatingSystem.IsWindows())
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
        var file = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll";
        var runtime = Path.Combine("runtimes", "win-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(), "native", file);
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
            if (!IsPartOfWindows(library))
            {
                return library;
            }
            NativeLibrary.Free(library);
        }
        // Not IntPtr.Zero: .NET would then search by itself and find the copy of Windows again.
        throw new DllNotFoundException($"The application does not contain {file}. Add the native package, for example Microsoft.ML.OnnxRuntime.");
    }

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
