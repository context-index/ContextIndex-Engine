// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Tokens;

namespace ContextIndex.Engine.Analyzers.Pdf;

/// <summary>
/// The helper process: reads one PDF file from its standard input and writes the text to its standard output. It opens no file and no
/// connection.
/// </summary>
public static class PdfHelper
{
    /// <summary>The first argument of a helper process; the limits follow.</summary>
    internal const string Argument = "--contextindex-pdf-helper";

    /// <summary>What the helper writes before it takes the file: from then on a failure belongs to the file.</summary>
    internal static ReadOnlySpan<byte> Ready => "contextindex-pdf-1\n"u8;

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

    /// <summary>
    /// Reads a PDF file when the engine started this process for it. An app that uses <see cref="PdfHelperCommand.ThisApplication"/>
    /// calls it first in <c>Main</c> and returns when the result is true.
    /// </summary>
    /// <param name="args">The arguments of <c>Main</c>.</param>
    /// <returns>True when this process was a helper and is done.</returns>
    public static bool RunIfRequested(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args is not [Argument, var pages, var characters])
        {
            return false;
        }
        var maxPages = int.Parse(pages, CultureInfo.InvariantCulture);
        var maxCharacters = int.Parse(characters, CultureInfo.InvariantCulture);
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        output.Write(Ready);
        output.Flush();
        // When the stack of the reader ends, the process ends; the analyzer refuses the file as DocumentReaderCrashed.
        byte[] answer = [];
        var reader = new Thread(() => answer = Answer(input, maxPages, maxCharacters), ReaderStackBytes) { Name = "PDF reader" };
        reader.Start();
        reader.Join();
        output.Write(answer);
        output.Flush();
        return true;
    }

    private static byte[] Answer(Stream input, int maxPages, int maxCharacters)
    {
        // The library may catch the exception itself and go on with a part of the content.
        var outOfMemory = false;
        AppDomain.CurrentDomain.FirstChanceException += (_, e) => outOfMemory |= e.Exception is OutOfMemoryException;
        PdfText result;
        try
        {
            var length = new byte[sizeof(int)];
            input.ReadExactly(length);
            var file = new byte[BinaryPrimitives.ReadInt32LittleEndian(length)];
            input.ReadExactly(file);
            EndWithTheApp(input);
            result = Read(file, maxPages, maxCharacters);
        }
        catch (PdfDocumentEncryptedException)
        {
            result = new PdfText { Failure = PdfFailure.Encrypted };
        }
        catch (Exception)
        {
            result = new PdfText { Failure = PdfFailure.Damaged };
        }
        return JsonSerializer.SerializeToUtf8Bytes(outOfMemory ? new PdfText { Failure = PdfFailure.Memory } : result, PdfText.Json);
    }

    /// <summary>The analyzer keeps the input open while it waits. When the app dies, the helper must not go on alone.</summary>
    private static void EndWithTheApp(Stream input) => new Thread(() =>
    {
        try
        {
            while (input.ReadByte() >= 0)
            {
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
        Environment.Exit(2);
    })
    { IsBackground = true }.Start();

    // Not UseActualText: the library gives the text to the first glyph, often a dot or a vowel mark beside the letter, and words fall apart.
    // RightToLeftText reads it from the marked content.
    private static PdfText Read(byte[] file, int maxPages, int maxCharacters)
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
        }
        return new PdfText { Title = document.Information?.Title is { } title ? WellFormed(title) : null, Pages = pages };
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
            ? text
            : null;

    public PdfFailure Failure { get; init; }

    public string? Title { get; init; }

    public IReadOnlyList<PdfPageText> Pages { get; init; } = [];
}
