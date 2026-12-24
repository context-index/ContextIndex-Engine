// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using System.Runtime.InteropServices;

namespace ContextIndex.Engine;

/// <summary>
/// The command that runs an assembly with an entry point as a helper process, with the .NET host of the app; compiled into the packages that
/// are their own helper.
/// </summary>
internal static class DotnetHostCommand
{
    /// <summary>
    /// The host and its arguments, with the runtime configuration and the libraries of the app. Null when the app does not run on an installed
    /// host: it is self-contained or a single file.
    /// </summary>
    public static (string FileName, IReadOnlyList<string> Arguments)? For(Assembly assembly)
    {
#pragma warning disable IL3000 // Empty in a single file, which is checked below.
        var library = assembly.Location;
#pragma warning restore IL3000
        var app = Path.Combine(AppContext.BaseDirectory, Assembly.GetEntryAssembly()?.GetName().Name ?? "");
        // <root>/shared/Microsoft.NETCore.App/<version>/ belongs to <root>/dotnet.
        var host = Path.GetFullPath(Path.Combine(
            RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        if (library.Length == 0 || !File.Exists(host) || !File.Exists(app + ".runtimeconfig.json"))
        {
            return null;
        }
        List<string> arguments = ["exec", "--runtimeconfig", app + ".runtimeconfig.json"];
        if (File.Exists(app + ".deps.json"))
        {
            arguments.AddRange(["--depsfile", app + ".deps.json"]);
        }
        return (host, [.. arguments, library]);
    }
}
