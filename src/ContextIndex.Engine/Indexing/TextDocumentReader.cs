// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Indexing;

/// <summary>
/// Reads the documents of one source as text and cuts them into passages. A document up to the buffer size is read once and kept in
/// memory. A larger one is read twice: first for its content hash, then, only when it has to be indexed, while the store writes it.
/// Both ways give the same passages.
/// </summary>
internal sealed class TextDocumentReader(
    ISourceConnector connector, ChunkerOptions chunking, bool keysArePaths, int bufferBytes, IndexRunContext run)
{
    /// <summary>Enough for every check of <see cref="TextDecoder.Sniff"/>.</summary>
    private const int SniffBytes = 1 << 16;

    /// <summary>Formats whose bytes are no text. Their analyzers come with their own packages.</summary>
    private static readonly HashSet<string> BinaryKinds = new(StringComparer.Ordinal)
    {
        DocumentKind.Pdf, DocumentKind.Word, DocumentKind.Presentation, DocumentKind.Spreadsheet,
        "doc", "docx", "ppt", "pptx", "xls", "xlsx", "image",
    };

    /// <summary>Everything that decides how a text is cut; the number grows when the code changes its output.</summary>
    public static string FingerprintOf(ChunkerOptions chunking, bool keysArePaths) => FormattableString.Invariant(
        $"engine-text:1:{chunking.EffectiveTarget}:{chunking.EffectiveMax}:{chunking.LineNumbers}:{chunking.SplitLongLines}:{keysArePaths}");

    /// <summary>Reads a document and cuts it into passages.</summary>
    public async ValueTask<ExtractedDocument> ReadAsync(SourceEntry entry, CancellationToken cancellationToken)
    {
        string? text;
        LargeText large = default;
        using (var parse = run.Measure(EngineStage.Parse))
        {
            parse.Count = 1;
            await using var content = await OpenAsync(entry, cancellationToken);
            text = content.Text;
            if (content.Stream is { } stream)
            {
                if (BinaryKinds.Contains(KindOf(entry, null)))
                {
                    return Refuse(EngineMessageCodes.DocumentFormatUnsupported);
                }
                var buffer = ArrayPool<byte>.Shared.Rent(bufferBytes + 1);
                try
                {
                    var length = await FillAsync(stream, buffer.AsMemory(0, bufferBytes + 1), cancellationToken);
                    DecodeOutcome outcome;
                    if (length <= bufferBytes)
                    {
                        (outcome, text, _) = TextDecoder.Decode(buffer.AsSpan(0, length));
                    }
                    else
                    {
                        outcome = TextDecoder.Sniff(buffer.AsSpan(0, Math.Min(length, SniffBytes)));
                        large = LargeText.Of(buffer.AsSpan(0, length));
                    }
                    if (outcome != DecodeOutcome.Text)
                    {
                        return Refuse(outcome == DecodeOutcome.Binary ? EngineMessageCodes.DocumentNotText : EngineMessageCodes.DocumentGenerated);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }
        return text is null ? await ScanAsync(entry, large, cancellationToken) : Chunk(entry, text, cancellationToken);
    }

    private ExtractedDocument Chunk(SourceEntry entry, string text, CancellationToken cancellationToken)
    {
        using var measured = run.Measure(EngineStage.Chunk);
        var classifier = ClassifierOf(entry);
        var chunker = new StreamingTextChunker(classifier, chunking);
        var chunks = chunker.Read(new StringReader(text), cancellationToken).ToList();
        measured.Count = chunks.Count;
        return new ExtractedDocument(
            KindOf(entry, FirstLineOf(text)), "",
            chunks.All(IsBlank) ? [] : [.. Passages(chunks, classifier.Title, entry)])
        {
            ContentHash = chunker.ContentHash,
            Title = classifier.Title,
        };
    }

    /// <summary>The first pass over a document larger than the buffer.</summary>
    private async ValueTask<ExtractedDocument> ScanAsync(SourceEntry entry, LargeText text, CancellationToken cancellationToken)
    {
        using var measured = run.Measure(EngineStage.Chunk);
        while (true)
        {
            await using var content = await OpenAsync(entry, cancellationToken);
            using var reader = await ReaderOfAsync(content, text, cancellationToken);
            var classifier = ClassifierOf(entry);
            var chunker = new StreamingTextChunker(classifier, chunking);
            var blank = true;
            try
            {
                foreach (var chunk in chunker.Read(reader, cancellationToken))
                {
                    blank = blank && IsBlank(chunk);
                }
            }
            catch (DecoderFallbackException) when (text.Encoding != TextDecoder.Fallback)
            {
                // As TextDecoder.Decode: bytes that are no UTF-8 mean another encoding.
                text = text with { Encoding = TextDecoder.Fallback };
                continue;
            }
            catch (Exception exception) when (IsReadFailure(exception))
            {
                throw Unreadable(exception);
            }
            measured.Count = chunker.ChunkCount;
            var hash = chunker.ContentHash;
            var title = classifier.Title;
            return new ExtractedDocument(KindOf(entry, text.FirstLine), "", [])
            {
                ContentHash = hash,
                Title = title,
                StreamedChunks = blank ? null : token => ReadChunksAsync(entry, text, title, hash, token),
            };
        }
    }

    /// <summary>The second pass. Fails when the document is no longer the one of the first pass; the store then keeps the old version.</summary>
    private async IAsyncEnumerable<DocumentChunk> ReadChunksAsync(
        SourceEntry entry, LargeText text, string? title, string hash, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var content = await OpenAsync(entry, cancellationToken);
        using var reader = await ReaderOfAsync(content, text, cancellationToken);
        var chunker = new StreamingTextChunker(ClassifierOf(entry), chunking);
        using var chunks = Passages(chunker.Read(reader, cancellationToken), title, entry).GetEnumerator();
        while (MoveNext(chunks))
        {
            yield return chunks.Current;
        }
        if (chunker.ContentHash != hash)
        {
            throw Changed();
        }
    }

    private IEnumerable<DocumentChunk> Passages(IEnumerable<DocumentChunk> chunks, string? title, SourceEntry entry) =>
        ChunkSearchText.Apply(WithoutFinalBreaks(chunks), title, keysArePaths ? entry.Key : null, overlap: true);

    /// <summary>
    /// The chunker returns exact slices, and a store joins the passages of a document with a line break
    /// (<see cref="Storage.IndexStoreBase.GetDocumentContentAsync"/>): every passage but the last one gives up its final one. Only a line
    /// longer than a passage gets a break where it was cut.
    /// </summary>
    private static IEnumerable<DocumentChunk> WithoutFinalBreaks(IEnumerable<DocumentChunk> chunks)
    {
        DocumentChunk? previous = null;
        foreach (var chunk in chunks)
        {
            if (previous is not null)
            {
                yield return previous.Text.EndsWith('\n')
                    ? previous with { Text = previous.Text[..^1], TextHash = ContentHash.Compute(previous.Text[..^1]) }
                    : previous;
            }
            previous = chunk;
        }
        if (previous is not null)
        {
            yield return previous;
        }
    }

    private static bool MoveNext(IEnumerator<DocumentChunk> chunks)
    {
        try
        {
            return chunks.MoveNext();
        }
        catch (DecoderFallbackException exception)
        {
            throw Changed(exception);
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            throw Unreadable(exception);
        }
    }

    private async ValueTask<SourceContent> OpenAsync(SourceEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            return await connector.ReadAsync(entry, cancellationToken);
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            throw Unreadable(exception);
        }
    }

    /// <summary>A reader behind the byte order mark.</summary>
    private static async ValueTask<StreamReader> ReaderOfAsync(SourceContent content, LargeText text, CancellationToken cancellationToken)
    {
        var stream = content.Stream ?? throw Changed();
        await FillAsync(stream, new byte[text.BomLength], cancellationToken);
        return new StreamReader(stream, text.Encoding, detectEncodingFromByteOrderMarks: false);
    }

    private static async ValueTask<int> FillAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            return await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            throw Unreadable(exception);
        }
    }

    /// <summary>An error of the source, not of the engine or the host's code: only this document fails.</summary>
    private static bool IsReadFailure(Exception exception) =>
        exception is (IOException and not SourceReadException) or UnauthorizedAccessException;

    private static SourceReadException Unreadable(Exception exception) =>
        new(new EngineMessage(EngineMessageCodes.SourceDocumentUnreadable), exception);

    private static SourceReadException Changed(Exception? exception = null) =>
        new(new EngineMessage(EngineMessageCodes.SourceDocumentChanged), exception);

    private static ExtractedDocument Refuse(string code) => new(DocumentKind.Text, "", []) { Refusal = new EngineMessage(code) };

    private static bool IsBlank(DocumentChunk chunk) => string.IsNullOrWhiteSpace(chunk.Text);

    private static string FirstLineOf(string text)
    {
        var end = text.IndexOf('\n');
        return end < 0 ? text : text[..end];
    }

    private string KindOf(SourceEntry entry, string? firstLine) => entry.Kind is { } kind && kind != FileKinds.Unknown
        ? kind
        : keysArePaths ? FileKinds.ForPath(entry.Key, firstLine) : entry.Kind ?? DocumentKind.Text;

    private ILineClassifier ClassifierOf(SourceEntry entry) =>
        keysArePaths ? LineClassifiers.ForFileName(entry.Key)
        : entry.Kind == DocumentKind.Markdown ? LineClassifiers.Markdown()
        : LineClassifiers.PlainText();

    /// <summary>What the beginning of a document larger than the buffer tells about it.</summary>
    private readonly record struct LargeText(Encoding Encoding, int BomLength, string FirstLine)
    {
        private const int FirstLineBytes = 1024;

        public static LargeText Of(ReadOnlySpan<byte> start)
        {
            // As TextDecoder.Decode: invalid UTF-16 and UTF-32 is replaced, UTF-8 is strict.
            var bom = TextDecoder.EncodingFromBom(start);
            var encoding = bom is { Encoding: not UTF8Encoding } other ? TextDecoder.Lenient(other.Encoding) : TextDecoder.Utf8Strict;
            var line = start.Slice(bom?.BomLength ?? 0, Math.Min(FirstLineBytes, start.Length - (bom?.BomLength ?? 0)));
            return new LargeText(encoding, bom?.BomLength ?? 0, FirstLineOf(TextDecoder.Lenient(encoding).GetString(line)));
        }
    }
}
