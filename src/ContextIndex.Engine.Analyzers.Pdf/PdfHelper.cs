// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Outline;
using UglyToad.PdfPig.Tokens;

namespace ContextIndex.Engine.Analyzers.Pdf;

/// <summary>
/// The helper process: reads PDF files from its standard input, one after the other, and writes the text of each to its standard output.
/// It opens no file and no connection, and ends when its input ends.
/// </summary>
public static class PdfHelper
{
    /// <summary>The first argument of a helper process; the limits follow.</summary>
    internal const string Argument = "--contextindex-pdf-helper";

    /// <summary>What the helper writes before it takes a file: from then on a failure belongs to the file.</summary>
    internal static ReadOnlySpan<byte> Ready => "contextindex-pdf-2\n"u8;

    /// <summary>What the helper writes instead of <see cref="Ready"/> when Velopack started first; as long as <see cref="Ready"/>.</summary>
    internal static ReadOnlySpan<byte> StartedAfterVelopack => "contextindex-pdf-V\n"u8;

    internal const string VelopackStartedFirst =
        "PdfHelper.RunIfRequested was called after Velopack had started in this process. Call it first in Main, before "
        + "VelopackApp.Build().Run() and any other Velopack code: that code can apply a downloaded update and restart the app, also in a "
        + "PDF helper process.";

    /// <summary>
    /// Before every file and every answer: the number of the request (8 bytes), which the answer repeats, and the length (4 bytes), both
    /// little-endian.
    /// </summary>
    internal const int HeaderBytes = sizeof(long) + sizeof(int);

    /// <summary>
    /// The stack of the thread that reads the file, the same on every system. PdfPig follows some structures of a file with recursion, and
    /// the stack of the main thread differs: 1.5 MiB on Windows, 8 MiB on Linux and macOS. A file that ended the helper on Windows was read
    /// on Linux and macOS.
    /// </summary>
    internal const int ReaderStackBytes = 1536 * 1024;

    /// <summary>
    /// Levels of page tree nodes that the helper reads, as in PDFium. Far below the depth at which PdfPig would end the stack of the reader.
    /// </summary>
    internal const int MaxPageTreeDepth = 1024;

    /// <summary>
    /// Levels of form XObjects that a page draws inside each other. PDFium draws 40 and leaves out deeper forms; 100 levels are far below
    /// the depth at which PdfPig would end the stack of the reader, and forms that draw each other in a loop reach the limit, too.
    /// </summary>
    internal const int MaxFormDepth = 100;

    /// <summary>The library may catch the exception itself and go on with a part of the content.</summary>
    private static volatile bool s_outOfMemory;

    /// <summary>
    /// Reads PDF files when the engine started this process for them. An app that uses <see cref="PdfHelperCommand.ThisApplication"/>
    /// calls it first in <c>Main</c> and returns when the result is true.
    /// <para>
    /// A <see href="https://velopack.io">Velopack</see> app calls it before <c>VelopackApp.Build().Run()</c> and any other Velopack code,
    /// whose startup can apply a downloaded update and restart the app. The method throws when Velopack has already set its locator in the
    /// process (<c>VelopackLocator.IsCurrentSet</c>), whatever the arguments are, so the wrong order shows at the first start of the app.
    /// In a helper process it also tells the analyzer, which refuses the document as <c>DocumentReaderUnavailable</c> with this exception
    /// as the cause. It cannot help when <c>Run()</c> restarts or ends the process, because then this method is not reached.
    /// </para>
    /// </summary>
    /// <param name="args">The arguments of <c>Main</c>.</param>
    /// <returns>True when this process was a helper and is done.</returns>
    /// <exception cref="InvalidOperationException">Velopack started in this process before the call.</exception>
    public static bool RunIfRequested(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (HasVelopackStarted())
        {
            if (args is [Argument, ..])
            {
                using var refusal = Console.OpenStandardOutput();
                refusal.Write(StartedAfterVelopack);
                refusal.Flush();
            }
            throw new InvalidOperationException(VelopackStartedFirst);
        }
        if (args is not [Argument, var pages, var characters, var minLetters])
        {
            return false;
        }
        var maxPages = int.Parse(pages, CultureInfo.InvariantCulture);
        var maxCharacters = int.Parse(characters, CultureInfo.InvariantCulture);
        var minTextLettersPerPage = int.Parse(minLetters, CultureInfo.InvariantCulture);
        AppDomain.CurrentDomain.FirstChanceException += (_, e) => s_outOfMemory |= e.Exception is OutOfMemoryException;
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        output.Write(Ready);
        output.Flush();
        using var files = new BlockingCollection<(long Request, byte[]? File)>();
        new Thread(() => Receive(input, files)) { IsBackground = true }.Start();
        var header = new byte[HeaderBytes];
        foreach (var (request, file) in files.GetConsumingEnumerable())
        {
            var answer = Answer(file, maxPages, maxCharacters, minTextLettersPerPage);
            BinaryPrimitives.WriteInt64LittleEndian(header, request);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(sizeof(long)), answer.Length);
            output.Write(header);
            output.Write(answer);
            output.Flush();
            // The next file starts with the memory of an empty helper: the analyzer limits the memory of the whole process.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        return true;
    }

    /// <summary>
    /// True when Velopack set its locator, as <c>VelopackApp.Build().Run()</c> does first. By name, because the package does not depend on
    /// Velopack; a trimmer keeps a type and a property that are named by constants.
    /// </summary>
    private static bool HasVelopackStarted() =>
        Type.GetType("Velopack.Locators.VelopackLocator, Velopack")?.GetProperty("IsCurrentSet")?.GetValue(null) is true;

    /// <summary>When the stack of the reader ends, the process ends; the analyzer refuses the file as DocumentReaderCrashed.</summary>
    private static byte[] Answer(byte[]? file, int maxPages, int maxCharacters, int minTextLettersPerPage)
    {
        byte[] answer = [];
        var reader = new Thread(() => answer = Read(file, maxPages, maxCharacters, minTextLettersPerPage), ReaderStackBytes) { Name = "PDF reader" };
        reader.Start();
        reader.Join();
        return answer;
    }

    /// <summary>
    /// Takes the files from the input: the number of the request, the length, then the bytes. It goes on reading while a file is read, so
    /// that the helper ends as soon as the input ends: the app is done with it, or gone. The helper must not go on alone.
    /// </summary>
    private static void Receive(Stream input, BlockingCollection<(long Request, byte[]? File)> files)
    {
        try
        {
            var header = new byte[HeaderBytes];
            while (input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length)
            {
                var request = BinaryPrimitives.ReadInt64LittleEndian(header);
                byte[] file;
                try
                {
                    file = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(sizeof(long)))];
                }
                catch (OutOfMemoryException)
                {
                    // Null: larger than the memory of the helper. The rest of the input belongs to it, so it is the last file.
                    files.Add((request, null));
                    input.CopyTo(Stream.Null);
                    break;
                }
                input.ReadExactly(file);
                files.Add((request, file));
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or EndOfStreamException or OverflowException)
        {
        }
        Environment.Exit(2);
    }

    private static byte[] Read(byte[]? file, int maxPages, int maxCharacters, int minTextLettersPerPage)
    {
        s_outOfMemory = false;
        PdfText result;
        try
        {
            result = file is null ? new PdfText { Failure = PdfFailure.Memory } : ReadText(file, maxPages, maxCharacters, minTextLettersPerPage);
        }
        catch (PdfDocumentEncryptedException)
        {
            result = new PdfText { Failure = PdfFailure.Encrypted };
        }
        catch (Exception)
        {
            result = new PdfText { Failure = PdfFailure.Damaged };
        }
        return JsonSerializer.SerializeToUtf8Bytes(s_outOfMemory ? new PdfText { Failure = PdfFailure.Memory } : result, PdfText.Json);
    }

    // Not UseActualText: the library gives the text to the first glyph, often a dot or a vowel mark beside the letter, and words fall apart.
    // RightToLeftText reads it from the marked content.
    private static PdfText ReadText(byte[] file, int maxPages, int maxCharacters, int minTextLettersPerPage)
    {
        using var document = PdfDocument.Open(file, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true, ClipPaths = false });
        if (PageTreeDepth(document.Structure, MaxPageTreeDepth) > MaxPageTreeDepth)
        {
            return new PdfText { Failure = PdfFailure.PageTreeDepth };
        }
        if (document.NumberOfPages > maxPages)
        {
            return new PdfText { Failure = PdfFailure.Pages };
        }
        document.AddPageFactory<FormNesting, FormNesting.Factory>();
        var pages = new List<PdfPageText>();
        var withoutTextLayer = new List<int>();
        long characters = 0;
        for (var number = 1; number <= document.NumberOfPages; number++)
        {
            if (document.GetPage<FormNesting>(number).Depth > MaxFormDepth)
            {
                return new PdfText { Failure = PdfFailure.FormDepth };
            }
            var page = document.GetPage(number);
            var text = ContentOrderTextExtractor.GetText(
                page, new ContentOrderTextExtractor.Options { ReplaceWhitespaceWithSpace = true, SeparateParagraphsWithDoubleNewline = true });
            text = RightToLeftText.ToLogical(text, page.Letters, page.GetMarkedContents());
            characters += text.Length;
            if (characters > maxCharacters)
            {
                return new PdfText { Failure = PdfFailure.Characters };
            }
            if (!string.IsNullOrWhiteSpace(text))
            {
                pages.Add(new PdfPageText(number, WellFormed(text)));
            }
            if (LacksTextLayer(page, text, minTextLettersPerPage))
            {
                withoutTextLayer.Add(number);
            }
        }
        return new PdfText
        {
            Title = document.Information?.Title is { } title ? WellFormed(title) : null,
            PageCount = document.NumberOfPages,
            Pages = pages,
            PagesWithoutTextLayer = withoutTextLayer,
            Headings = document.TryGetBookmarks(out var bookmarks) ? Headings(bookmarks.Roots) : [],
        };
    }

    /// <summary>
    /// Whether the page is a picture whose words are not text: it shows an image and has no text at all, or only a few characters
    /// (<paramref name="minTextLettersPerPage"/>, <see cref="PdfAnalyzerOptions.MinTextLettersPerPage"/>) beside an image that covers at
    /// least half of it. A blank page and a page of vector drawings have no image and are not reported.
    /// </summary>
    private static bool LacksTextLayer(Page page, string text, int minTextLettersPerPage)
    {
        var characters = 0;
        foreach (var c in text)
        {
            if (!char.IsWhiteSpace(c) && !char.IsControl(c) && ++characters >= minTextLettersPerPage)
            {
                return false;
            }
        }
        try
        {
            var half = page.Width * page.Height / 2;
            return page.GetImages().Any(image => characters == 0 || Math.Abs(image.BoundingBox.Width * image.BoundingBox.Height) >= half);
        }
        catch (Exception)
        {
            // An image the library cannot read says nothing, and it must not cost the text of the document.
            return false;
        }
    }

    /// <summary>Levels of bookmarks the helper reads from the outline, as far below the depth at which PdfPig would end the stack of the
    /// reader as <see cref="MaxFormDepth"/> is.</summary>
    private const int MaxBookmarkDepth = 100;

    /// <summary>Bookmarks the helper turns into headings; a larger outline is cut off, outermost first.</summary>
    private const int MaxBookmarks = 10_000;

    private const int MaxHeadingTitleLength = 300;

    /// <summary>
    /// The outline as headings, outermost first, without recursion: its level (1 at the roots), title and the page it points to. A bookmark
    /// that points outside this document (<see cref="ExternalBookmarkNode"/>, embedded in another file, or a URI) is left out, its children
    /// are still read; so is one without a title or whose page is not one of this document.
    /// </summary>
    private static List<PdfHeadingInfo> Headings(IReadOnlyList<BookmarkNode> roots)
    {
        var headings = new List<PdfHeadingInfo>();
        var stack = new Stack<(BookmarkNode Node, int Depth)>();
        for (var index = roots.Count - 1; index >= 0; index--)
        {
            stack.Push((roots[index], 0));
        }
        while (stack.Count > 0 && headings.Count < MaxBookmarks)
        {
            var (node, depth) = stack.Pop();
            // Not DocumentBookmarkNode by a type test: ExternalBookmarkNode and EmbeddedBookmarkNode derive from it too, with a page of
            // another file.
            if (node.GetType() == typeof(DocumentBookmarkNode) && node is DocumentBookmarkNode { PageNumber: > 0 } page
                && !string.IsNullOrWhiteSpace(node.Title))
            {
                var title = node.Title.Length > MaxHeadingTitleLength ? node.Title[..MaxHeadingTitleLength] : node.Title;
                headings.Add(new PdfHeadingInfo(WellFormed(title), depth + 1, page.PageNumber));
            }
            if (depth < MaxBookmarkDepth)
            {
                for (var index = node.Children.Count - 1; index >= 0; index--)
                {
                    stack.Push((node.Children[index], depth + 1));
                }
            }
        }
        return headings;
    }

    /// <summary>
    /// The levels of page tree nodes, counted without recursion; at most <paramref name="limit"/> + 1. Every node is visited once, so a
    /// node that is its own child or the child of many nodes costs nothing more.
    /// </summary>
    private static int PageTreeDepth(Structure structure, int limit)
    {
        var seen = new HashSet<IndirectReference>();
        List<DictionaryToken> level = [];
        if (structure.Catalog.CatalogDictionary.TryGet(NameToken.Pages, out var root) && Resolve(structure, root, seen) is DictionaryToken first)
        {
            level.Add(first);
        }
        var depth = 0;
        while (level.Count > 0 && depth <= limit)
        {
            depth++;
            List<DictionaryToken> next = [];
            foreach (var node in level)
            {
                if ((node.TryGet(NameToken.Type, out var type) && NameToken.Page.Equals(type))
                    || !node.TryGet(NameToken.Kids, out var kids) || Resolve(structure, kids, null) is not ArrayToken array)
                {
                    continue;
                }
                foreach (var kid in array.Data)
                {
                    if (Resolve(structure, kid, seen) is DictionaryToken child && child.ContainsKey(NameToken.Kids))
                    {
                        next.Add(child);
                    }
                }
            }
            level = next;
        }
        return depth;
    }

    /// <summary>The object behind a reference; null for a reference that was seen before or leads nowhere.</summary>
    private static IToken? Resolve(Structure structure, IToken token, HashSet<IndirectReference>? seen)
    {
        if (token is not IndirectReferenceToken reference)
        {
            return token;
        }
        return seen?.Add(reference.Data) == false ? null : structure.TokenScanner.Get(reference.Data)?.Data;
    }

    /// <summary>Half of a surrogate pair cannot be written as UTF-8.</summary>
    private static string WellFormed(string text) => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
}

/// <summary>Why the helper gives no text.</summary>
internal enum PdfFailure
{
    None,
    Damaged,
    Encrypted,
    Memory,
    Pages,
    Characters,
    PageTreeDepth,
    FormDepth,
}

/// <summary>A page with text.</summary>
internal sealed record PdfPageText(int Number, string Text);

/// <summary>The answer of the helper.</summary>
internal sealed record PdfText
{
    /// <summary>Fewer escapes than the default, so that the size of an answer follows from its characters.</summary>
    public static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Reads an answer; null when a part is missing. The helper has read a hostile file, so its answer is checked like other foreign data.
    /// </summary>
    public static PdfText? Parse(Stream answer) =>
        JsonSerializer.Deserialize<PdfText>(answer, Json) is { Pages: { } pages } text && pages.All(page => page is { Text: not null })
            && text.PagesWithoutTextLayer is not null && text.Headings is not null
            ? text
            : null;

    public PdfFailure Failure { get; init; }

    public string? Title { get; init; }

    public int PageCount { get; init; }

    public IReadOnlyList<PdfPageText> Pages { get; init; } = [];

    public IReadOnlyList<int> PagesWithoutTextLayer { get; init; } = [];

    public IReadOnlyList<PdfHeadingInfo> Headings { get; init; } = [];
}

/// <summary>A heading of the outline (its bookmarks), with the page it points to within this document.</summary>
internal sealed record PdfHeadingInfo(string Title, int Level, int PageNumber);
