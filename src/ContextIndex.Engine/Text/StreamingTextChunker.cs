// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text;

namespace ContextIndex.Engine.Text;

/// <summary>Where a line starts a new piece of the document (<see cref="ILineClassifier"/>).</summary>
/// <param name="Starts">The line starts a segment (a heading, a record): a chunk of at least the target size ends before it.</param>
/// <param name="Strong">A strong boundary (a main heading, a top-level key): a chunk of a quarter of the target size already ends before it.</param>
/// <param name="HeadingPath">The heading path from this line on (null: unchanged; empty: none).</param>
public readonly record struct LineBoundary(bool Starts, bool Strong, IReadOnlyList<string>? HeadingPath)
{
    /// <summary>A chunk always ends before the line, however small it is (a new page).</summary>
    public bool Always { get; init; }

    /// <summary>
    /// Above 0 when the line is a heading of this level (1 is the top); the last entry of <see cref="HeadingPath"/> is then its title.
    /// <see cref="SectionSplit.OnEveryHeading"/> cuts before such lines. 0 for every other line, also for one that only names what follows
    /// (a declaration, a key).
    /// </summary>
    public int HeadingLevel { get; init; }

    /// <summary>The line starts nothing new.</summary>
    public static LineBoundary None => default;
}

/// <summary>
/// The format-specific part of <see cref="StreamingTextChunker"/>: classifies each line by its beginning. A classifier keeps state and
/// serves one document.
/// </summary>
public interface ILineClassifier
{
    /// <summary>The document title, when the format has one and it was seen.</summary>
    string? Title { get; }

    /// <summary>The beginning of line <paramref name="line"/> (at most 4,096 characters, without the line break).</summary>
    LineBoundary Classify(ReadOnlySpan<char> start, int line);
}

/// <summary>
/// Chunks line-oriented text of any size while reading it, so memory stays bounded by the chunk size. A chunk ends at the boundaries the
/// <see cref="ILineClassifier"/> reports, at a line break when it reaches the maximum, and inside a line only when that line is longer
/// than the maximum. Chunks are exact, contiguous slices: their concatenation is the document. One instance serves one document.
/// </summary>
public sealed class StreamingTextChunker
{
    private const int ClassifyLength = 4096;
    private const int BlockLength = 1 << 16;

    private readonly ILineClassifier _classifier;
    private readonly ChunkerOptions _options;
    private readonly int _target;
    private readonly int _max;
    private readonly StringBuilder _current = new();
    private readonly StringBuilder _lineHead = new();
    private readonly Queue<DocumentChunk> _ready = new();
    private IReadOnlyList<string>? _heading;
    private IReadOnlyList<string>? _headingAtChunkStart;
    private int _chunkStartLine = 1;
    private int _lineAfterLastChunk = 1;
    private int _line = 1;
    private bool _lineClassified;
    private bool _started;
    private string? _contentHash;
    private readonly List<DocumentHeading> _headings = [];
    private readonly Queue<(long Offset, int Level, string Title, int Line)> _unplaced = new();
    private long _emitted;
    private bool _hasText;

    /// <summary>Creates a chunker for one document.</summary>
    public StreamingTextChunker(ILineClassifier classifier, ChunkerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(classifier);
        _classifier = classifier;
        _options = options ?? ChunkerOptions.Default;
        _target = _options.EffectiveTarget;
        _max = _options.EffectiveMax;
    }

    /// <summary>Chunks found so far.</summary>
    public int ChunkCount { get; private set; }

    /// <summary>The headings of the chunks found so far, each with the ordinal of the chunk its line begins in.</summary>
    internal IReadOnlyList<DocumentHeading> Headings => _headings;

    /// <summary>Characters read so far.</summary>
    public long Characters { get; private set; }

    /// <summary>Lines of the document, 0 for an empty one; final after the last chunk.</summary>
    public int LineCount => Characters == 0 ? 0 : _line;

    /// <summary><see cref="Engine.ContentHash"/> of the whole text. Available after the last chunk was read.</summary>
    public string ContentHash => _contentHash ?? throw new InvalidOperationException("The document has not been read to its end.");

    /// <summary>Reads the text and returns its chunks as they are complete. Can be called once.</summary>
    public IEnumerable<DocumentChunk> Read(TextReader reader, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (_started)
        {
            throw new InvalidOperationException("A streaming chunker serves one document.");
        }
        _started = true;
        return ReadCore(reader, cancellationToken);
    }

    private IEnumerable<DocumentChunk> ReadCore(TextReader reader, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var encoder = new UTF8Encoding(false).GetEncoder();
        var block = new char[BlockLength];
        var bytes = new byte[Encoding.UTF8.GetMaxByteCount(block.Length)];
        int read;
        while ((read = reader.Read(block, 0, block.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(bytes, 0, encoder.GetBytes(block, 0, read, bytes, 0, flush: false));
            Characters += read;
            Process(block.AsSpan(0, read));
            while (_ready.TryDequeue(out var chunk))
            {
                yield return chunk;
            }
        }
        hash.AppendData(bytes, 0, encoder.GetBytes([], 0, 0, bytes, 0, flush: true));
        if (!_lineClassified && _lineHead.Length > 0)
        {
            ClassifyLine();
        }
        Flush();
        _contentHash = Convert.ToHexStringLower(hash.GetHashAndReset());
        while (_ready.TryDequeue(out var chunk))
        {
            yield return chunk;
        }
    }

    private void Process(ReadOnlySpan<char> text)
    {
        while (text.Length > 0)
        {
            if (!_lineClassified)
            {
                // Collect the line up to its break or the classified length, then decide whether a chunk ends before it.
                var room = ClassifyLength - _lineHead.Length;
                var newline = text[..Math.Min(text.Length, room)].IndexOf('\n');
                var take = newline >= 0 ? newline + 1 : Math.Min(text.Length, room);
                _lineHead.Append(text[..take]);
                text = text[take..];
                if (newline >= 0)
                {
                    ClassifyLine();
                    EndLine();
                }
                else if (_lineHead.Length >= ClassifyLength)
                {
                    ClassifyLine();
                }
                continue;
            }
            // The rest of a long line.
            var end = text.IndexOf('\n');
            var piece = end >= 0 ? text[..(end + 1)] : text;
            Append(piece);
            text = text[piece.Length..];
            if (end >= 0)
            {
                EndLine();
            }
        }
    }

    private void ClassifyLine()
    {
        var head = _lineHead.ToString();
        var boundary = _classifier.Classify(head.AsSpan().TrimEnd('\n').TrimEnd('\r'), _line);
        var splits = boundary.HeadingLevel > 0 && _options.SectionSplit == SectionSplit.OnEveryHeading;
        if (boundary.Always || (splits && _hasText)
            || (boundary.Starts && (_current.Length >= _target || (boundary.Strong && _current.Length >= _target / 4))))
        {
            Flush();
        }
        if (boundary.HeadingPath is { } path)
        {
            _heading = path.Count == 0 ? null : path;
        }
        if (splits)
        {
            // Blank lines before the heading stay in its chunk, which is named by it.
            _headingAtChunkStart = _heading;
        }
        if (boundary.HeadingLevel > 0 && boundary.HeadingPath is { Count: > 0 } headings
            && _headings.Count + _unplaced.Count < HeadingList.MaxHeadings)
        {
            _unplaced.Enqueue((_emitted + _current.Length, boundary.HeadingLevel, TitleOf(headings[^1]), _line));
        }
        _lineClassified = true;
        _lineHead.Clear();
        Append(head);
    }

    private void EndLine()
    {
        _line++;
        _lineClassified = false;
    }

    private void Append(ReadOnlySpan<char> text)
    {
        if (_current.Length == 0)
        {
            _chunkStartLine = _line;
            _headingAtChunkStart = _heading;
        }
        _current.Append(text);
        _hasText = _hasText || !text.IsWhiteSpace();
        while (_options.SplitLongLines ? _current.Length > _max : _current.Length >= _max)
        {
            CutAtMaximum();
        }
    }

    /// <summary>The chunk reached the maximum: it ends at its last line break (if that keeps half the target), else inside the line.</summary>
    private void CutAtMaximum()
    {
        var length = 0;
        for (var i = _max - 1; i >= _target / 2; i--)
        {
            if (_current[i] == '\n')
            {
                length = i + 1;
                break;
            }
        }
        if (length == 0 && _options.SplitLongLines)
        {
            length = TextBreaks.Find(_current.ToString(), _max);
        }
        else if (length == 0)
        {
            length = char.IsHighSurrogate(_current[_max - 1]) ? _max - 1 : _max;
        }
        Emit(_current.ToString(0, length));
        _current.Remove(0, length);
        _hasText = false;
        foreach (var rest in _current.GetChunks())
        {
            _hasText = _hasText || !rest.Span.IsWhiteSpace();
        }
        // The rest continues on the line where the cut chunk ended.
        _chunkStartLine = _lineAfterLastChunk;
        _headingAtChunkStart = _heading;
    }

    private void Flush()
    {
        if (_current.Length > 0)
        {
            Emit(_current.ToString());
            _current.Clear();
            _hasText = false;
        }
    }

    private static string TitleOf(string title)
    {
        var line = title.ReplaceLineEndings(" ");
        return line.Length <= HeadingList.MaxTitleLength
            ? line
            : line[..(char.IsHighSurrogate(line[HeadingList.MaxTitleLength - 1]) ? HeadingList.MaxTitleLength - 1 : HeadingList.MaxTitleLength)];
    }

    private void Emit(string text)
    {
        _emitted += text.Length;
        while (_unplaced.TryPeek(out var heading) && heading.Offset < _emitted)
        {
            _unplaced.Dequeue();
            _headings.Add(new DocumentHeading(_headings.Count, heading.Level, heading.Title, ChunkCount)
            {
                Line = _options.LineNumbers ? heading.Line : 0,
            });
        }
        var breaks = text.AsSpan().Count('\n');
        var endLine = _chunkStartLine + breaks - (text.EndsWith('\n') ? 1 : 0);
        _ready.Enqueue(new DocumentChunk(ChunkCount++, text)
        {
            Lines = _options.LineNumbers ? new LineRange(_chunkStartLine, Math.Max(_chunkStartLine, endLine)) : null,
            HeadingPath = _headingAtChunkStart,
        });
        _lineAfterLastChunk = _chunkStartLine + breaks;
    }
}
