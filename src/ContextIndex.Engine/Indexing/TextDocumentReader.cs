// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Indexing;

/// <summary>
/// Reads the documents of one source and cuts them into passages. The analyzer of its kind turns a document into text; a document without
/// an analyzer is read as text. A text up to the buffer size is read once and kept in
/// memory. A larger one is read twice: first for its content hash, then, only when it has to be indexed, while the store writes it.
/// Both ways give the same passages.
/// </summary>
internal sealed class TextDocumentReader(
    ISourceConnector connector,
    CollectionSource source,
    AnalyzerSet analyzers,
    FactProducers producers,
    string collectionId,
    IndexPipelineOptions options,
    IndexRunContext run)
{
    /// <summary>Only one document above this size is analyzed at a time, over all runs of the process.</summary>
    private const long LargeDocumentBytes = 16 * 1024 * 1024;

    private static readonly SemaphoreSlim LargeDocument = new(1, 1);

    /// <summary>Enough for every check of <see cref="TextDecoder.Sniff"/>.</summary>
    private const int SniffBytes = 1 << 16;

    /// <summary>Formats whose bytes are no text. Their analyzers come with their own packages.</summary>
    private static readonly HashSet<string> BinaryKinds = new(StringComparer.Ordinal)
    {
        DocumentKind.Pdf, DocumentKind.Word, DocumentKind.Presentation, DocumentKind.Spreadsheet,
        "doc", "docx", "docm", "ppt", "pptx", "pptm", "xls", "xlsx", "xlsm", "image",
    };

    private readonly ChunkerOptions _chunking = source.Chunking;
    private readonly bool _keysArePaths = source.HasPathKeys;
    private readonly bool _skipGenerated = source.SkipsGeneratedFiles;
    private readonly int _bufferBytes = options.MaxBufferedBytes;

    /// <summary>Everything that decides whether and how a text is cut; the number grows when the code changes its output.</summary>
    /// <remarks>
    /// It did not grow when the end of the previous passage left the search text: the passages are the same, and a new number reads every
    /// document again and drops its vectors. A rebuild (<see cref="IndexEngine.RebuildAsync"/>) renews the search text and reuses them.
    /// </remarks>
    public string TextFingerprint { get; } = FormattableString.Invariant(
        $"engine-text:1:{source.Chunking.EffectiveTarget}:{source.Chunking.EffectiveMax}:{source.Chunking.LineNumbers}:{source.Chunking.SplitLongLines}:{source.HasPathKeys}:{source.SkipsGeneratedFiles}")
        // Unchanged without structured records, so existing indexes are not read again.
        + (source.Chunking.StructuredRecords ? ":records:1" : "")
        + (source.Chunking.SectionSplit == SectionSplit.OnEveryHeading ? ":headings:1" : "");

    /// <summary>The fingerprint of one document: a new version of an analyzer only concerns the documents of its kinds.</summary>
    public string FingerprintOf(SourceEntry entry) => analyzers.Find(KindOf(entry, null)) is { } found
        ? $"{TextFingerprint}|{found.Analyzer.Id}:{found.Analyzer.Version}"
        : TextFingerprint;

    /// <summary>Who makes facts of a document, before it is read.</summary>
    public IReadOnlyList<FactProducer> FactProducersOf(SourceEntry entry)
    {
        var kind = KindOf(entry, null);
        // The first line can tell the kind of a file whose name does not.
        return producers.Of(kind, isCertain: kind != FileKinds.Unknown || !_keysArePaths);
    }

    /// <summary>Reads a document and cuts it into passages.</summary>
    public async ValueTask<ExtractedDocument> ReadAsync(SourceEntry entry, CancellationToken cancellationToken)
    {
        string? text;
        AnalyzedDocument? analyzed = null;
        long? exceeded = null;
        LargeText large = default;
        // The synchronizer counts the documents, because it also knows those that are not read.
        using (var parse = run.MeasureTime(EngineStage.Parse, showsWorker: true))
        {
            parse.Count = 1;
            if (analyzers.Find(KindOf(entry, null)) is { } found)
            {
                (analyzed, var refusal, var isTooLarge) = await AnalyzeAsync(entry, found.Analyzer, found.Format, cancellationToken);
                exceeded = isTooLarge ? found.Format.MaxBytes : null;
                if (refusal is not null)
                {
                    return Refuse(refusal);
                }
            }
            if (analyzed is not null)
            {
                return Chunk(entry, analyzed, parse, cancellationToken);
            }
            await using var content = await OpenAsync(entry, cancellationToken);
            text = content.Text;
            if (content.Stream is { } stream)
            {
                if (BinaryKinds.Contains(KindOf(entry, null)))
                {
                    return Refuse(EngineMessageCodes.DocumentFormatUnsupported);
                }
                var buffer = ArrayPool<byte>.Shared.Rent(_bufferBytes + 1);
                try
                {
                    var length = await FillAsync(stream, buffer.AsMemory(0, _bufferBytes + 1), cancellationToken);
                    DecodeOutcome outcome;
                    if (length <= _bufferBytes)
                    {
                        (outcome, text, _) = TextDecoder.Decode(buffer.AsSpan(0, length), _skipGenerated);
                    }
                    else
                    {
                        outcome = TextDecoder.Sniff(buffer.AsSpan(0, Math.Min(length, SniffBytes)), _skipGenerated);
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
        return text is null ? await ScanAsync(entry, large, exceeded, cancellationToken) : Chunk(entry, text, exceeded, cancellationToken);
    }

    /// <summary>
    /// Lets an analyzer read a document. Nothing comes back when the document is to be read as text: the connector already has the text of
    /// a binary format, or a text is too large for the analyzer.
    /// </summary>
    private async ValueTask<(AnalyzedDocument? Document, string? Refusal, bool IsTooLarge)> AnalyzeAsync(
        SourceEntry entry, IDocumentAnalyzer analyzer, AnalyzerFormat format, CancellationToken cancellationToken)
    {
        await using var opened = await OpenAsync(entry, cancellationToken);
        if (opened.Text is not null && !format.IsText)
        {
            return default;
        }
        await using var buffered = opened.Stream is { } stream ? await SeekableAsync(stream, format.MaxBytes, cancellationToken) : null;
        var length = buffered?.Length ?? opened.Text!.Length;
        if (length > format.MaxBytes)
        {
            return format.ReadLargerAsText
                ? (null, null, true)
                : throw new SourceReadException(EngineMessage.Create(
                    EngineMessageCodes.DocumentTooLarge, ("Format", format.Kind), ("LimitBytes", format.MaxBytes)));
        }
        if (format.IsText && buffered is not null)
        {
            var head = new byte[Math.Min(length, SniffBytes)];
            var outcome = TextDecoder.Sniff(head.AsSpan(0, await FillAsync(buffered, head, cancellationToken)), _skipGenerated);
            buffered.Position = 0;
            if (outcome != DecodeOutcome.Text)
            {
                return (null, outcome == DecodeOutcome.Binary ? EngineMessageCodes.DocumentNotText : EngineMessageCodes.DocumentGenerated, false);
            }
        }
        var isLarge = length > LargeDocumentBytes;
        if (isLarge)
        {
            await LargeDocument.WaitAsync(cancellationToken);
        }
        try
        {
            using var timeout = new CancellationTokenSource(options.MaxAnalysisTime);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            try
            {
                var content = buffered is null ? opened : SourceContent.FromStream(buffered);
                return (await analyzer.AnalyzeAsync(format.Kind, content, linked.Token), null, false);
            }
            catch (OperationCanceledException exception) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new SourceReadException(
                    EngineMessage.Create(
                        EngineMessageCodes.DocumentTimeout, ("Format", format.Kind),
                        ("LimitSeconds", options.MaxAnalysisTime.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture))),
                    exception);
            }
            catch (Exception exception) when (exception is not EndOfStreamException && IsReadFailure(exception))
            {
                throw Unreadable(exception);
            }
            catch (Exception exception) when (exception is not SourceReadException && !cancellationToken.IsCancellationRequested)
            {
                // Whatever a parser throws, also when the memory ran out, is a property of this document.
                throw new SourceReadException(EngineMessage.Create(EngineMessageCodes.DocumentDamaged, ("Format", format.Kind)), exception);
            }
        }
        finally
        {
            if (isLarge)
            {
                LargeDocument.Release();
            }
        }
    }

    /// <summary>The stream itself when it can seek and is not small; otherwise its content in memory, at most one byte more than the limit.</summary>
    private async ValueTask<Stream> SeekableAsync(Stream stream, long maxBytes, CancellationToken cancellationToken)
    {
        if (stream.CanSeek && stream.Length > _bufferBytes)
        {
            return stream;
        }
        var copy = new MemoryStream();
        var block = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            int read;
            while (copy.Length <= maxBytes && (read = await FillAsync(stream, block, cancellationToken)) > 0)
            {
                copy.Write(block, 0, (int)Math.Min(read, maxBytes + 1 - copy.Length));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(block);
        }
        copy.Position = 0;
        return copy;
    }

    private ExtractedDocument Chunk(SourceEntry entry, AnalyzedDocument document, StageMeasurement parse, CancellationToken cancellationToken)
    {
        parse.Dispose();
        using var measured = run.Measure(EngineStage.Chunk);
        var kind = KindOf(entry, null);
        if (document.Passages is { } passages)
        {
            return ChunkPassages(entry, document, passages, kind, measured, cancellationToken);
        }
        // The headings of source code are its declarations: GetSectionsAsync lists them.
        var chunker = new StreamingTextChunker(
            new StructureClassifier(document, declarations: document.HasSourceLines && kind != DocumentKind.Markdown), _chunking with { LineNumbers = true, SplitLongLines = _chunking.SplitLongLines || !document.HasSourceLines });
        var pages = document.Pages.OrderBy(page => page.Line).ToArray();
        var next = 0;
        var lines = new List<LineRange>();
        var chunks = chunker.Read(new StringReader(document.Text), cancellationToken).Select(chunk =>
        {
            lines.Add(chunk.Lines!.Value);
            while (next < pages.Length && pages[next].Line <= chunk.Lines!.Value.Start)
            {
                next++;
            }
            return chunk with
            {
                Page = next == 0 ? null : pages[next - 1].Number,
                Lines = document.HasSourceLines && _chunking.LineNumbers ? chunk.Lines : null,
            };
        }).ToList();
        measured.Count = chunks.Count;
        var isBlank = chunks.All(IsBlank);
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (document.PagesWithoutTextLayer.Count > 0)
        {
            attributes[PageNumbers.WithoutTextLayerAttribute] = PageNumbers.Write(document.PagesWithoutTextLayer);
        }
        var headings = document.HasSourceLines && _chunking.LineNumbers
            ? chunker.Headings
            : [.. chunker.Headings.Select(heading => heading with { Line = 0 })];
        AddHeadings(attributes, headings);
        return new ExtractedDocument(kind, "", isBlank ? [] : [.. Passages(chunks, document.Title, entry)])
        {
            ContentHash = document.HasSourceLines ? chunker.ContentHash : HashOf(document),
            Title = document.Title,
            Attributes = attributes.Count == 0 ? null : attributes,
            Facts = producers.IsEmpty ? null : new DocumentFactReader(options, run, kind)
            {
                Document = new FactDocument(collectionId, source.Id, entry.Key, kind, document.Text)
                {
                    Title = document.Title, Headings = document.Headings, Pages = document.Pages,
                },
                Analyzed = document.Facts,
                Places = new PassagePlaces(isBlank ? [] : lines, pages, document.HasSourceLines && _chunking.LineNumbers),
            },
        };
    }

    /// <summary>
    /// The passages an analyzer already finished (<see cref="AnalyzedDocument.Passages"/>): stored as given, each with its own search text,
    /// without a chunker and without the document's facts or headings.
    /// </summary>
    private static ExtractedDocument ChunkPassages(
        SourceEntry entry, AnalyzedDocument document, IReadOnlyList<AnalyzedPassage> passages, string kind, StageMeasurement measured,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var chunks = passages
            .Select((passage, ordinal) => new DocumentChunk(
                ordinal, passage.Text, passage.SearchText ?? ChunkSearchText.Build(passage.Text, passage.Title ?? document.Title)))
            .ToList();
        measured.Count = chunks.Count;
        return new ExtractedDocument(kind, "", chunks.All(IsBlank) ? [] : chunks)
        {
            ContentHash = HashOfPassages(document, passages),
            Title = document.Title,
        };
    }

    /// <summary>A passage's own title changes its search text but not its text, so a title is part of the content too.</summary>
    private static string HashOfPassages(AnalyzedDocument document, IReadOnlyList<AnalyzedPassage> passages)
    {
        var content = new StringBuilder(document.Title);
        foreach (var passage in passages)
        {
            content.Append('\0').Append(passage.Title).Append('\0').Append(passage.Text);
        }
        return ContentHash.Compute(content.ToString());
    }

    /// <summary>A paragraph that became a heading changes the passages but not the text, so the structure is a part of the content.</summary>
    private static string HashOf(AnalyzedDocument document)
    {
        var content = new StringBuilder(document.Text).Append('\0').Append(document.Title);
        foreach (var heading in document.Headings)
        {
            content.Append(CultureInfo.InvariantCulture, $"\0{heading.Line}:{heading.Level}");
        }
        foreach (var page in document.Pages)
        {
            content.Append(CultureInfo.InvariantCulture, $"\0page {page.Line}:{page.Number}");
        }
        foreach (var page in document.PagesWithoutTextLayer)
        {
            content.Append(CultureInfo.InvariantCulture, $"\0no text layer {page}");
        }
        return ContentHash.Compute(content.ToString());
    }

    private ExtractedDocument Chunk(SourceEntry entry, string text, long? exceeded, CancellationToken cancellationToken)
    {
        using var measured = run.Measure(EngineStage.Chunk);
        // A fact is placed by its lines, also where the passages carry none.
        var chunking = producers.IsEmpty ? _chunking : _chunking with { LineNumbers = true };
        var format = _chunking.StructuredRecords ? StructuredTextChunker.FormatOfKind(KindOf(entry, null)) : StructuredFormat.None;
        if (format != StructuredFormat.None && StructuredTextChunker.TryChunk(text, format, chunking, out var records))
        {
            cancellationToken.ThrowIfCancellationRequested();
            measured.Count = records.Count;
            return OfText(entry, text, records, ContentHash.Compute(text), null, [], exceeded);
        }
        var classifier = ClassifierOf(entry);
        var chunker = new StreamingTextChunker(classifier, chunking);
        var chunks = chunker.Read(new StringReader(text), cancellationToken).ToList();
        measured.Count = chunks.Count;
        return OfText(entry, text, chunks, chunker.ContentHash, classifier.Title, chunker.Headings, exceeded);
    }

    private ExtractedDocument OfText(
        SourceEntry entry, string text, IReadOnlyList<DocumentChunk> chunks, string contentHash, string? title,
        IReadOnlyList<DocumentHeading> headings, long? exceeded)
    {
        var isBlank = chunks.All(IsBlank);
        var kind = KindOf(entry, FirstLineOf(text));
        DocumentFactReader? facts = null;
        if (!producers.IsEmpty)
        {
            facts = new DocumentFactReader(options, run, kind)
            {
                Document = new FactDocument(collectionId, source.Id, entry.Key, kind, text) { Title = title },
                ExceededAnalyzerBytes = exceeded,
                Places = new PassagePlaces(isBlank ? [] : [.. chunks.Select(chunk => chunk.Lines!.Value)], [], _chunking.LineNumbers),
            };
            if (!_chunking.LineNumbers)
            {
                chunks = [.. chunks.Select(chunk => chunk with { Lines = null })];
            }
        }
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        AddHeadings(attributes, _chunking.LineNumbers ? headings : [.. headings.Select(heading => heading with { Line = 0 })]);
        return new ExtractedDocument(kind, "", isBlank ? [] : [.. Passages(chunks, title, entry)])
        {
            ContentHash = contentHash,
            Title = title,
            Attributes = attributes.Count == 0 ? null : attributes,
            Facts = facts,
        };
    }

    private static void AddHeadings(Dictionary<string, string> attributes, IReadOnlyList<DocumentHeading> headings)
    {
        if (headings.Count > 0)
        {
            attributes[HeadingList.Attribute] = HeadingList.Write(headings);
        }
    }

    /// <summary>The first pass over a document larger than the buffer.</summary>
    private async ValueTask<ExtractedDocument> ScanAsync(SourceEntry entry, LargeText text, long? exceeded, CancellationToken cancellationToken)
    {
        using var measured = run.Measure(EngineStage.Chunk);
        while (true)
        {
            await using var content = await OpenAsync(entry, cancellationToken);
            using var reader = await ReaderOfAsync(content, text, cancellationToken);
            var classifier = ClassifierOf(entry);
            var chunker = new StreamingTextChunker(classifier, _chunking);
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
            var kind = KindOf(entry, text.FirstLine);
            var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
            AddHeadings(attributes, chunker.Headings);
            return new ExtractedDocument(kind, "", [])
            {
                Attributes = attributes.Count == 0 ? null : attributes,
                Facts = producers.IsEmpty ? null : new DocumentFactReader(options, run, kind) { ExceededAnalyzerBytes = exceeded },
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
        var chunker = new StreamingTextChunker(ClassifierOf(entry), _chunking);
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

    /// <summary>
    /// A passage is found by its own words, its headings, the title and the path, never by the words of the passage before it: a hit is
    /// cited with its page and lines, and the word has to be there.
    /// </summary>
    private IEnumerable<DocumentChunk> Passages(IEnumerable<DocumentChunk> chunks, string? title, SourceEntry entry) =>
        ChunkSearchText.Apply(WithoutFinalBreaks(chunks), title, _keysArePaths ? entry.Key : null);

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
        : _keysArePaths ? FileKinds.ForPath(entry.Key, firstLine) : entry.Kind ?? DocumentKind.Text;

    private ILineClassifier ClassifierOf(SourceEntry entry) =>
        _keysArePaths ? LineClassifiers.ForFileName(entry.Key)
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
