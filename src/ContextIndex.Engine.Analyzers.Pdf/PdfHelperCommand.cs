// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using System.Runtime.InteropServices;

namespace ContextIndex.Engine.Analyzers.Pdf;

/// <summary>
/// A command that starts a program whose <c>Main</c> calls <see cref="PdfHelper.RunIfRequested"/> first. The analyzer appends its own
/// arguments.
/// </summary>
/// <param name="FileName">The full path of the executable.</param>
/// <param name="Arguments">Arguments before those of the analyzer.</param>
public sealed record PdfHelperCommand(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>
    /// The executable of this app, for self-contained and single-file apps. Its <c>Main</c> must call
    /// <see cref="PdfHelper.RunIfRequested"/> before anything else; otherwise a second instance of the app starts for every PDF file.
    /// </summary>
    public static PdfHelperCommand ThisApplication =>
        new(Environment.ProcessPath ?? throw new InvalidOperationException("The path of the running executable is not known."), []);

    /// <summary>This assembly, run by the .NET host of the app with the app's own runtime configuration and libraries.</summary>
    internal static PdfHelperCommand DotnetHost()
    {
#pragma warning disable IL3000 // Empty in a single file, which is checked below.
        var library = typeof(PdfHelperCommand).Assembly.Location;
#pragma warning restore IL3000
        var app = Path.Combine(AppContext.BaseDirectory, Assembly.GetEntryAssembly()?.GetName().Name ?? "");
        // <root>/shared/Microsoft.NETCore.App/<version>/ belongs to <root>/dotnet.
        var host = Path.GetFullPath(Path.Combine(
            RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        if (library.Length == 0 || !File.Exists(host) || !File.Exists(app + ".runtimeconfig.json"))
        {
            throw new InvalidOperationException(
                "The app does not run on an installed .NET host. Set PdfAnalyzerOptions.Helper to PdfHelperCommand.ThisApplication and call "
                + "PdfHelper.RunIfRequested at the beginning of Main.");
        }
        List<string> arguments = ["exec", "--runtimeconfig", app + ".runtimeconfig.json"];
        if (File.Exists(app + ".deps.json"))
        {
            arguments.AddRange(["--depsfile", app + ".deps.json"]);
        }
        return new PdfHelperCommand(host, [.. arguments, library]);
    }
}
