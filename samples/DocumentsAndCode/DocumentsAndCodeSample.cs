// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Text;
using ContextIndex.Engine;
using ContextIndex.Engine.Analyzers.Code;
using ContextIndex.Engine.Analyzers.Documents;
using ContextIndex.Engine.Analyzers.Pdf;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Store.Sqlite;

namespace ContextIndex.Samples.DocumentsAndCode;

/// <summary>Indexes a folder with Markdown, HTML, a PDF file and source code, and finds each of them with the place it came from.</summary>
public static class DocumentsAndCodeSample
{
    private static readonly Guid SourceId = Guid.Parse("c9d1e2f3-0a1b-4c2d-8e3f-4a5b6c7d8e9f");

    /// <summary>Runs the sample. The optional argument is the folder to index; without it the sample files are used.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken cancellationToken = default)
    {
        var work = Path.Combine(Path.GetTempPath(), "contextindex-sample-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(work, "files");
        Directory.CreateDirectory(folder);
        try
        {
            if (args.Length > 0)
            {
                folder = Path.GetFullPath(args[0]);
            }
            else
            {
                // Copy the sample files, and write a small PDF file beside them (so that the repository holds no binary file).
                foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "DocumentsAndCode-data")))
                {
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
                }
                await File.WriteAllBytesAsync(Path.Combine(folder, "report.pdf"), SamplePdf.Create(
                    "Annual report 2026. Revenue grew by twelve percent. The invoice backlog was cleared in March.",
                    "Outlook. The next year focuses on the search service and on faster invoice processing."), cancellationToken);
            }

            await using var engine = await EngineBuilder.Create()
                .UseStore(new SqliteIndexStore(Path.Combine(work, "index.db")))
                // Word, PowerPoint, Excel, HTML and Markdown.
                .AddAnalyzers(DocumentAnalyzers.Default)
                // PDF: every file is read by a short-lived helper process, so that a damaged file cannot end this program.
                .AddAnalyzers(PdfAnalyzers.Create())
                // Source code: C#, Python and other languages are cut at their declarations.
                .AddAnalyzers(CodeAnalyzers.Default)
                .OpenAsync(cancellationToken);

            // ScanPolicy.Code lists the source files; the document formats are added.
            var policy = ScanPolicy.Code with { Extensions = [.. ScanPolicy.Code.Extensions, ".html", ".pdf"] };
            engine.SetCollection(new CollectionSpec("files", [FileSource.Create(SourceId, folder, policy)]));

            var run = await engine.SyncAsync("files", cancellationToken: cancellationToken);
            var documents = run.Sources.Sum(source => source.Documents.Extracted);
            var rejected = run.Sources.SelectMany(source => source.Documents.Rejected).ToList();
            await output.WriteLineAsync($"Indexed {documents} documents, {rejected.Count} rejected.");
            foreach (var rejection in rejected)
            {
                await output.WriteLineAsync($"  rejected: {rejection.Key} ({rejection.Reason.Code})");
            }

            foreach (var text in new[] { "invoice backlog", "ReadInvoiceNumber", "maintenance windows", "release notes" })
            {
                var result = await engine.SearchAsync(new SearchQuery(text, ["files"], SearchMode.Keyword) { Limit = 3 }, cancellationToken);
                await output.WriteLineAsync($"Search \"{text}\":");
                foreach (var hit in result.Hits)
                {
                    // The location depends on the kind: a page of a PDF file, a heading of a document, a line range of code.
                    await output.WriteLineAsync($"  {hit.Citation.Passage.DocumentKey} ({hit.Citation.Kind}) [{hit.Citation.Location}]");
                }
            }
            return 0;
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

/// <summary>Writes a minimal PDF file with one line of text per page (the text must be ASCII without brackets).</summary>
internal static class SamplePdf
{
    public static byte[] Create(params string[] pages)
    {
        // Objects: 1 catalog, 2 page tree, 3 font, then a page and its content for every page.
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [" + string.Join(' ', pages.Select((_, i) => $"{4 + 2 * i} 0 R")) + $"] /Count {pages.Length} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        for (var i = 0; i < pages.Length; i++)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + 2 * i} 0 R >>");
            var stream = $"BT /F1 12 Tf 72 720 Td ({pages[i]}) Tj ET";
            objects.Add($"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream");
        }

        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append($"{offset:D10} 00000 n \n");
        }
        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
