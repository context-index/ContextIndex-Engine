// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Analyzers.Pdf.Tests;

/// <summary>
/// An application that is its own helper (<see cref="PdfHelperCommand.ThisApplication"/>): a real process that reads PDF files through
/// further processes of its own executable.
/// </summary>
public sealed class HostAppTests(ITestOutputHelper output)
{
    private const string App = "ContextIndex.Engine.Analyzers.Pdf.HostApp";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The app as it was built beside the tests, with its own executable.</summary>
    private static string BuiltApp => Path.Combine(
        PackageClosure.RepositoryRoot(), "tests", App,
        Path.GetRelativePath(Path.Combine(PackageClosure.RepositoryRoot(), "tests", typeof(HostAppTests).Assembly.GetName().Name!), AppContext.BaseDirectory),
        OperatingSystem.IsWindows() ? App + ".exe" : App);

    [Fact]
    public async Task An_app_that_is_its_own_helper_reads_pdf_files()
    {
        var lines = await RunAsync(BuiltApp);
        Assert.Contains("dotnet host: available", lines);
    }

    /// <summary>
    /// The same with the app as a user gets it, which has no .NET host beside it. scripts/test-packaged-pdf-helper.sh sets the variables:
    /// the executable, and the version when it is a Velopack app.
    /// </summary>
    [Fact]
    public async Task A_packaged_app_that_is_its_own_helper_reads_pdf_files()
    {
        var app = Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_PDF_HOSTAPP");
        Assert.SkipUnless(!string.IsNullOrEmpty(app), "Set CONTEXTINDEX_ENGINE_PDF_HOSTAPP to a packaged test app (scripts/test-packaged-pdf-helper.sh).");
        var lines = await RunAsync(app);
        Assert.Contains("dotnet host: unavailable", lines);
        if (Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_PDF_HOSTAPP_VELOPACK") is { Length: > 0 } version)
        {
            Assert.Contains($"velopack: {version}", lines);
        }
    }

    /// <summary>The wrong order, with the real Velopack: the app learns it at its first start.</summary>
    [Fact]
    public async Task An_app_that_starts_velopack_first_cannot_call_the_helper()
    {
        var (exitCode, text, errors) = await StartAsync(BuiltApp, [], "app");
        Assert.NotEqual(0, exitCode);
        Assert.Contains(PdfHelper.VelopackStartedFirst, errors, StringComparison.Ordinal);
        Assert.DoesNotContain("helpers started", text, StringComparison.Ordinal);
    }

    /// <summary>The wrong order only in the helper processes: they read nothing and say why.</summary>
    [Fact]
    public async Task A_helper_that_starts_velopack_first_is_refused_with_the_reason()
    {
        var folder = Directory.CreateTempSubdirectory("pdf-host-app-").FullName;
        try
        {
            var file = Path.Combine(folder, "0.pdf");
            await File.WriteAllBytesAsync(file, PdfFile.Pages("Text"), Ct);
            var (exitCode, text, _) = await StartAsync(BuiltApp, [file], "helper");
            Assert.Equal(0, exitCode);
            var lines = text.ReplaceLineEndings("\n").Split('\n');
            Assert.Contains($"refused: {EngineMessageCodes.DocumentReaderUnavailable}", lines);
            Assert.Contains($"cause: {PdfHelper.VelopackStartedFirst}", lines);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Runs the app. <paramref name="velopackFirst"/>: "app" or "helper", the process that starts Velopack too early.</summary>
    private async Task<(int ExitCode, string Output, string Errors)> StartAsync(
        string app, IEnumerable<string> arguments, string? velopackFirst = null, string? starts = null)
    {
        var start = new ProcessStartInfo(app, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.Environment["CONTEXTINDEX_HOSTAPP_STARTS"] = starts;
        start.Environment["CONTEXTINDEX_HOSTAPP_VELOPACK_FIRST"] = velopackFirst;
        // The built app finds the .NET that runs the tests, also when it is not installed in the usual place.
        start.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(PdfHelperCommand.DotnetHost().FileName);
        using var process = Process.Start(start)!;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        string text, errors;
        try
        {
            var reading = process.StandardOutput.ReadToEndAsync(limit.Token);
            errors = await process.StandardError.ReadToEndAsync(limit.Token);
            text = await reading;
            await process.WaitForExitAsync(limit.Token);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        output.WriteLine(text);
        output.WriteLine(errors);
        return (process.ExitCode, text, errors);
    }

    /// <summary>
    /// Four files with two documents for each helper: a helper reads two, a hostile file ends a helper, and the app starts itself again.
    /// </summary>
    private async Task<string[]> RunAsync(string app)
    {
        var folder = Directory.CreateTempSubdirectory("pdf-host-app-").FullName;
        try
        {
            byte[][] files = [PdfFile.Pages("Before"), PdfFile.PageTree(50_000), PdfFile.Pages("After"), PdfFile.Pages("Last")];
            var paths = new List<string>();
            foreach (var file in files)
            {
                paths.Add(Path.Combine(folder, $"{paths.Count}.pdf"));
                await File.WriteAllBytesAsync(paths[^1], file, Ct);
            }
            var starts = Path.Combine(folder, "starts.txt");
            var (exitCode, text, _) = await StartAsync(app, paths, starts: starts);
            Assert.Equal(0, exitCode);
            var lines = text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(
                ["read: Before", $"refused: {EngineMessageCodes.DocumentReaderCrashed}", "read: After", "read: Last", "helpers started: 2"],
                lines.TakeLast(5));
            // Every helper was this executable started again, and none of them went on to the application.
            Assert.Equal(["started"], await File.ReadAllLinesAsync(starts, Ct));
            return lines;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
