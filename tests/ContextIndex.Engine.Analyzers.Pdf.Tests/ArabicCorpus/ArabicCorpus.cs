// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;

namespace ContextIndex.Engine.Analyzers.Pdf.Tests;

/// <summary>
/// Arabic, Persian and Urdu pages in several fonts, printed to PDF by a browser, with the text that was printed. The files of the fonts under
/// the Open Font License are in the repository (embedding a font in a document is allowed); the others are printed when the tests run.
/// </summary>
internal static class ArabicCorpus
{
    /// <summary>The fonts whose printed files are in the repository. Print them again with CONTEXTINDEX_PRINT_ARABIC_CORPUS=1.</summary>
    public static readonly string[] StoredFonts = ["Noto Naskh Arabic", "Noto Kufi Arabic", "Noto Sans Arabic", "Amiri"];

    public sealed record Page(string Name, string Language, IReadOnlyList<string> Lines)
    {
        public string[] Words { get; } = ArabicCorpus.Words(string.Join('\n', Lines.Select(l => l.Replace('|', ' '))));
    }

    /// <summary>Words of a page that were read right and in order, of all words of the page; Plain ignores the vowel marks.</summary>
    public sealed record Score(string Page, int Words, int Right, int Plain, int Read);

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "ArabicCorpus");

    public static IReadOnlyList<Page> Pages { get; } = ReadPages();

    public static string FileName(string font) => font.Replace(" ", "", StringComparison.Ordinal) + ".pdf";

    public static Task<byte[]> StoredAsync(string font) => File.ReadAllBytesAsync(Path.Combine(Folder, FileName(font)));

    private static List<Page> ReadPages()
    {
        var pages = new List<Page>();
        foreach (var line in File.ReadLines(Path.Combine(Folder, "corpus.txt")).Where(l => l.Length > 0 && l[0] != '#'))
        {
            if (line[0] == '=')
            {
                var parts = line.Split(' ');
                pages.Add(new Page(parts[1], parts[2], new List<string>()));
            }
            else
            {
                ((List<string>)pages[^1].Lines).Add(line);
            }
        }
        return [.. pages.Select(p => new Page(p.Name, p.Language, p.Lines))];
    }

    public static string Html(string font)
    {
        // Every further family is under the Open Font License too: Noto Naskh Arabic has no Latin letters.
        var html = new StringBuilder("<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>Arabic corpus</title><style>")
            .Append(CultureInfo.InvariantCulture, $"body{{font:14pt/1.9 '{font}','Noto Sans'}}section{{break-after:page}}")
            .Append("table{border-collapse:collapse}td{border:1px solid #888;padding:4pt 10pt}</style></head><body>");
        foreach (var page in Pages)
        {
            html.Append(CultureInfo.InvariantCulture, $"<section lang=\"{page.Language}\">");
            for (var i = 0; i < page.Lines.Count; i++)
            {
                var line = page.Lines[i];
                if (line[0] != '|')
                {
                    html.Append("<p dir=\"auto\">").Append(WebUtility.HtmlEncode(line)).Append("</p>");
                    continue;
                }
                if (page.Lines[i - 1][0] != '|') html.Append("<table>");
                html.Append("<tr>");
                foreach (var cell in line.Trim('|').Split('|')) html.Append("<td>").Append(WebUtility.HtmlEncode(cell.Trim())).Append("</td>");
                html.Append("</tr>");
                if (i + 1 == page.Lines.Count || page.Lines[i + 1][0] != '|') html.Append("</table>");
            }
            html.Append("</section>");
        }
        return html.Append("</body></html>").ToString();
    }

    /// <summary>True when the font is installed for all users of this Windows computer.</summary>
    public static bool HasFont(string file) =>
        OperatingSystem.IsWindows() && File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file));

    public static string? Browser { get; } = !OperatingSystem.IsWindows() ? null : new[]
    {
        Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles,
    }.Select(f => Path.Combine(Environment.GetFolderPath(f), @"Microsoft\Edge\Application\msedge.exe")).FirstOrDefault(File.Exists);

    /// <summary>Prints the corpus in a font with the headless browser; a profile of its own keeps it apart from a running one.</summary>
    public static async Task<byte[]> PrintAsync(string font, CancellationToken cancellationToken)
    {
        var folder = Directory.CreateTempSubdirectory("contextindex-arabic-").FullName;
        try
        {
            var page = Path.Combine(folder, "page.html");
            var pdf = Path.Combine(folder, "page.pdf");
            await File.WriteAllTextAsync(page, Html(font), cancellationToken);
            var start = new ProcessStartInfo(Browser!) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var argument in new[]
            {
                "--headless=new", "--disable-gpu", "--no-first-run", "--disable-extensions", "--disable-background-networking",
                "--user-data-dir=" + Path.Combine(folder, "profile"), "--no-pdf-header-footer", "--print-to-pdf=" + pdf, new Uri(page).AbsoluteUri,
            })
            {
                start.ArgumentList.Add(argument);
            }
            using var browser = Process.Start(start)!;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // Only against a browser that hangs: on a busy computer it has needed more than a minute.
            limit.CancelAfter(TimeSpan.FromMinutes(5));
            try
            {
                await Task.WhenAll(
                    browser.StandardOutput.ReadToEndAsync(limit.Token), browser.StandardError.ReadToEndAsync(limit.Token), browser.WaitForExitAsync(limit.Token));
            }
            finally
            {
                if (!browser.HasExited) browser.Kill(entireProcessTree: true);
            }
            return await File.ReadAllBytesAsync(pdf, cancellationToken);
        }
        finally
        {
            for (var attempt = 0; attempt < 20 && Directory.Exists(folder); attempt++)
            {
                // Processes of the browser can hold files of the profile for a moment.
                try { Directory.Delete(folder, recursive: true); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { await Task.Delay(250, CancellationToken.None); }
            }
        }
    }

    public static Score Measure(Page page, string text)
    {
        var read = Words(text);
        return new(page.Name, page.Words.Length, InOrder(page.Words, read), InOrder([.. page.Words.Select(WithoutMarks)], [.. read.Select(WithoutMarks)]), read.Length);
    }

    /// <summary>Presentation forms as letters, no tatweel and no invisible direction or joining characters, split at white space.</summary>
    public static string[] Words(string text) =>
        new string([.. text.Normalize(NormalizationForm.FormKC).Where(c => c is not ('\u0640' or (>= '\u200B' and <= '\u200F') or (>= '\u202A' and <= '\u202E')))])
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string WithoutMarks(string word) =>
        new([.. word.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)]);

    /// <summary>The length of the longest common subsequence: the words that are right and in order.</summary>
    private static int InOrder(string[] expected, string[] read)
    {
        var previous = new int[read.Length + 1];
        foreach (var word in expected)
        {
            var current = new int[read.Length + 1];
            for (var i = 0; i < read.Length; i++)
                current[i + 1] = word == read[i] ? previous[i] + 1 : Math.Max(previous[i + 1], current[i]);
            previous = current;
        }
        return previous[^1];
    }
}
