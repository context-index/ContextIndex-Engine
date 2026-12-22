// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace ContextIndex.Engine.Analyzers.Pdf.Tests;

/// <summary>
/// What a helper process costs: the parts of one document, and a folder of 200 files of 5 pages. Opt-in
/// (CONTEXTINDEX_ENGINE_PDF_BENCH=1), best in Release; the numbers also go to contextindex-engine-pdf-throughput.txt in the temporary folder.
/// </summary>
public sealed class PdfThroughputTests(ITestOutputHelper output)
{
    private const string Line = "Operations handbook paragraph about orders, refunds, shipping, invoices and the warehouse procedures";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly List<string> _lines = [];

    private void Write(string line)
    {
        output.WriteLine(line);
        _lines.Add(line);
    }

    /// <summary>The files of the throughput check of ContextIndex: 5 pages of 40 lines, a title.</summary>
    private static byte[] Manual(int number)
    {
        var builder = new PdfDocumentBuilder();
        builder.DocumentInformation.Title = $"Manual {number}";
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var p = 1; p <= 5; p++)
        {
            var page = builder.AddPage(595, 842);
            for (var l = 0; l < 40; l++)
            {
                page.AddText($"{Line} {number}-{p}-{l}", 11, new PdfPoint(40, 800 - (16 * l)), font);
            }
        }
        return builder.Build();
    }

    private static async Task<AnalyzedDocument> ReadAsync(IDocumentAnalyzer analyzer, byte[] bytes)
    {
        await using var content = SourceContent.FromStream(new MemoryStream(bytes));
        return await analyzer.AnalyzeAsync(DocumentKind.Pdf, content, Ct);
    }

    [Fact]
    public async Task A_folder_of_pdf_files_and_the_parts_of_one_document()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_PDF_BENCH") == "1", "Set CONTEXTINDEX_ENGINE_PDF_BENCH=1 to measure.");
        var files = Enumerable.Range(0, 200).Select(Manual).ToArray();
#if DEBUG
        Write($"Debug build, {Environment.ProcessorCount} logical processors, {RuntimeInformationText()}");
#else
        Write($"Release build, {Environment.ProcessorCount} logical processors, {RuntimeInformationText()}");
#endif
        await PartsAsync(files);
        foreach (var helpers in new[] { 2, 4 })
        {
            await FolderAsync(files, new PdfAnalyzerOptions { MaxHelpers = helpers }, $"one process per file, {helpers} helpers");
            await FolderAsync(
                files, new PdfAnalyzerOptions { MaxHelpers = helpers, MaxDocumentsPerHelper = 100 }, $"100 files per process, {helpers} helpers");
        }
        await File.WriteAllLinesAsync(Path.Combine(Path.GetTempPath(), "contextindex-engine-pdf-throughput.txt"), _lines, Ct);
    }

    private static string RuntimeInformationText() => System.Runtime.InteropServices.RuntimeInformation.OSDescription;

    private async Task FolderAsync(byte[][] files, PdfAnalyzerOptions options, string name)
    {
        for (var round = 1; round <= 2; round++)
        {
            var analyzer = Assert.Single(PdfAnalyzers.Create(options));
            var watch = Stopwatch.StartNew();
            var documents = await Task.WhenAll(files.Select(file => ReadAsync(analyzer, file)));
            watch.Stop();
            Assert.All(documents, document => Assert.Equal(5, document.Pages.Count));
            Write($"{files.Length} files, {name}, round {round}: {watch.Elapsed.TotalSeconds:0.00} s, "
                + $"{watch.Elapsed.TotalMilliseconds / files.Length:0.0} ms per file");
        }
    }

    /// <summary>
    /// One helper, by hand, as the analyzer starts it: start of the process, start of .NET up to Main, the first document (cold: PdfPig is
    /// loaded and compiled), then 19 more in the same process (warm), and the end.
    /// </summary>
    private async Task PartsAsync(byte[][] files)
    {
        for (var round = 1; round <= 5; round++)
        {
            var command = PdfHelperCommand.DotnetHost();
            var start = new ProcessStartInfo(command.FileName, [.. command.Arguments, PdfHelper.Argument, "10000", "8000000"])
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            start.Environment["DOTNET_GCHeapHardLimit"] = "38000000";
            start.Environment["DOTNET_gcServer"] = "0";
            start.Environment["DOTNET_gcConcurrent"] = "0";
            start.Environment["DOTNET_TieredPGO"] = "0";
            var watch = Stopwatch.StartNew();
            using var process = Process.Start(start)!;
            var started = watch.Elapsed;
            var output = process.StandardOutput.BaseStream;
            var ready = new byte[PdfHelper.Ready.Length];
            await output.ReadExactlyAsync(ready, Ct);
            var readyAt = watch.Elapsed;
            var input = process.StandardInput.BaseStream;
            var header = new byte[PdfHelper.HeaderBytes];
            var documents = new List<TimeSpan>();
            for (var i = 0; i < 20; i++)
            {
                var before = watch.Elapsed;
                var file = files[(round * 20) + i];
                BinaryPrimitives.WriteInt64LittleEndian(header, i);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(sizeof(long)), file.Length);
                await input.WriteAsync(header, Ct);
                await input.WriteAsync(file, Ct);
                await input.FlushAsync(Ct);
                await output.ReadExactlyAsync(header, Ct);
                Assert.Equal(i, BinaryPrimitives.ReadInt64LittleEndian(header));
                var answer = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(sizeof(long)))];
                await output.ReadExactlyAsync(answer, Ct);
                documents.Add(watch.Elapsed - before);
                Assert.Equal(5, PdfText.Parse(new MemoryStream(answer))!.Pages.Count);
            }
            var answered = watch.Elapsed;
            input.Close();
            await process.WaitForExitAsync(Ct);
            var ended = watch.Elapsed;
            var warm = documents.Skip(1).Order().ToList();
            Write(string.Create(CultureInfo.InvariantCulture,
                $"parts, round {round}: process start {started.TotalMilliseconds:0} ms, .NET start to Main {(readyAt - started).TotalMilliseconds:0} ms, "
                + $"first document (cold) {documents[0].TotalMilliseconds:0} ms, next 19 (warm) median {warm[warm.Count / 2].TotalMilliseconds:0.0} ms "
                + $"(min {warm[0].TotalMilliseconds:0.0}, max {warm[^1].TotalMilliseconds:0.0}), end {(ended - answered).TotalMilliseconds:0} ms"));
        }
    }
}
