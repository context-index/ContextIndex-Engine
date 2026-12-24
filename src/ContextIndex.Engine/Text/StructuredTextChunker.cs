// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace ContextIndex.Engine.Text;

/// <summary>The formats whose records <see cref="StructuredTextChunker"/> keeps whole.</summary>
public enum StructuredFormat
{
    /// <summary>No structured format: the text chunkers apply.</summary>
    None = 0,

    /// <summary>One JSON value (also JSONC: comments and trailing commas). A text of several values on their own lines is read as JSON Lines.</summary>
    Json = 1,

    /// <summary>JSON Lines (NDJSON): one JSON value per line; blank lines are allowed.</summary>
    JsonLines = 2,

    /// <summary>Comma-separated values with an optional quoting of fields (RFC 4180); the first row names the columns.</summary>
    Csv = 3,

    /// <summary>Tab-separated values, quoted like <see cref="Csv"/>; the first row names the columns.</summary>
    Tsv = 4,
}

/// <summary>
/// Chunks JSON, JSON Lines, CSV and TSV between their records: a passage never ends inside a row, an array element or an object member
/// that fits into <see cref="ChunkerOptions.MaxCharacters"/>, and carries what it is part of in <see cref="DocumentChunk.HeadingPath"/>:
/// <c>columns: </c> and the header row for CSV and TSV, the member names and array indices that all its records share for JSON (for
/// example <c>orders</c>, <c>[17]</c>, <c>items</c>). Records are merged up to <see cref="ChunkerOptions.TargetCharacters"/>; a record
/// above the maximum is cut between its members, and a single value above it between sentences, words or characters (never inside a
/// surrogate pair). As with <see cref="StreamingTextChunker"/>, chunks are exact, contiguous slices: their concatenation is the text.
/// The result depends only on the text, the format and the sizes.
/// </summary>
/// <remarks>
/// Works on the whole text in memory; the positions of every JSON value are kept while it runs. The index pipeline uses it only for texts it
/// holds in memory anyway (up to <c>IndexPipelineOptions.MaxBufferedBytes</c>).
/// </remarks>
public static class StructuredTextChunker
{
    private const int MaxNameLength = 80;
    private const int MaxHeaderLength = 300;

    /// <summary>
    /// The format of a document kind (<c>json</c>, <c>jsonc</c>, <c>jsonl</c>, <c>ndjson</c>, <c>csv</c>, <c>tsv</c>, compared without case), else
    /// <see cref="StructuredFormat.None"/>.
    /// </summary>
    public static StructuredFormat FormatOfKind(string? kind) => kind?.ToLowerInvariant() switch
    {
        "json" or "jsonc" => StructuredFormat.Json,
        "jsonl" or "ndjson" => StructuredFormat.JsonLines,
        "csv" => StructuredFormat.Csv,
        "tsv" => StructuredFormat.Tsv,
        _ => StructuredFormat.None,
    };

    /// <summary>The format of a file name or '/'-separated path, by its extension (<c>.json</c>, <c>.jsonc</c>, <c>.jsonl</c>, <c>.ndjson</c>, <c>.csv</c>, <c>.tsv</c>).</summary>
    public static StructuredFormat FormatOfFileName(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var extension = Path.GetExtension(fileName);
        return extension.Length > 1 ? FormatOfKind(extension[1..]) : StructuredFormat.None;
    }

    /// <summary>
    /// Chunks <paramref name="text"/> by its records. A text that is not of the format (for example JSON with a syntax error, or CSV with a
    /// quote that is never closed) is chunked by <see cref="StreamingTextChunker"/> instead, with the CSV line classifier for CSV and TSV
    /// and the plain-text one otherwise. Never throws for the content of the text.
    /// </summary>
    public static IReadOnlyList<DocumentChunk> Chunk(string text, StructuredFormat format, ChunkerOptions? options = null)
    {
        if (TryChunk(text, format, options, out var chunks))
        {
            return chunks;
        }
        var classifier = format is StructuredFormat.Csv or StructuredFormat.Tsv ? LineClassifiers.Csv() : LineClassifiers.PlainText();
        return [.. new StreamingTextChunker(classifier, options).Read(new StringReader(text))];
    }

    /// <summary>
    /// Chunks <paramref name="text"/> by its records; false, without chunks, when the text is not of the format or the format is
    /// <see cref="StructuredFormat.None"/>. An empty text has no chunks.
    /// </summary>
    public static bool TryChunk(
        string text, StructuredFormat format, ChunkerOptions? options, [NotNullWhen(true)] out IReadOnlyList<DocumentChunk>? chunks)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TryChunkCore(text, format, options ?? ChunkerOptions.Default, null, out chunks);
    }

    /// <summary>
    /// Chunks a JSON or JSON Lines text as <see cref="TryChunk"/> does and says for each passage which elements it holds, as JSON Pointers
    /// (RFC 6901). False, without passages, when the text is not of the format or the format is another one. An empty text has no passages.
    /// </summary>
    /// <remarks>
    /// With <see cref="StructuredFormat.Json"/>, a text of several values on their own lines is read as JSON Lines here too; its pointers then begin
    /// with the index of the record. The pointers are not part of <see cref="DocumentChunk"/> and no store keeps them.
    /// </remarks>
    public static bool TryChunkJson(
        string text, StructuredFormat format, ChunkerOptions? options, [NotNullWhen(true)] out IReadOnlyList<JsonPassage>? passages)
    {
        ArgumentNullException.ThrowIfNull(text);
        var found = new List<JsonPassage>();
        var read = format is StructuredFormat.Json or StructuredFormat.JsonLines
            && TryChunkCore(text, format, options ?? ChunkerOptions.Default, found, out _);
        passages = read ? found : null;
        return read;
    }

    /// <summary>The chunks and, when <paramref name="passages"/> is a list (only for JSON), the same chunks with their pointers.</summary>
    private static bool TryChunkCore(
        string text, StructuredFormat format, ChunkerOptions options, List<JsonPassage>? passages,
        [NotNullWhen(true)] out IReadOnlyList<DocumentChunk>? chunks)
    {
        chunks = null;
        if (text.Length == 0 && format != StructuredFormat.None)
        {
            chunks = [];
            return true;
        }
        var atoms = new List<Atom>();
        string? header = null;
        var root = passages is null ? null : JsonElementPath.Root();
        var read = format switch
        {
            StructuredFormat.Json => ReadJson(text, options, root, atoms) || (Lines(text) > 1 && ReadJsonLines(text, options, root, atoms)),
            StructuredFormat.JsonLines => ReadJsonLines(text, options, root, atoms),
            StructuredFormat.Csv => ReadRows(text, ',', options, atoms, out header),
            StructuredFormat.Tsv => ReadRows(text, '\t', options, atoms, out header),
            _ => false,
        };
        if (!read)
        {
            return false;
        }
        chunks = Pack(text, atoms, options, header is null ? null : ["columns: " + header], passages);
        return true;
    }

    // --- JSON ---------------------------------------------------------------------------------------------------------------------------

    private static bool ReadJson(string text, ChunkerOptions options, JsonElementPath? root, List<Atom> atoms)
    {
        atoms.Clear();
        var nodes = new List<JsonNode>();
        if (!JsonOutline.TryRead(text, 0, text.Length, nodes))
        {
            return false;
        }
        // The document is cut into its records once it is larger than a passage should be; a record only once it does not fit into one.
        Decompose(text, nodes, 0, 0, text.Length, [], root, options.EffectiveTarget, options.EffectiveMax, atoms);
        return true;
    }

    private static bool ReadJsonLines(string text, ChunkerOptions options, JsonElementPath? root, List<Atom> atoms)
    {
        atoms.Clear();
        var nodes = new List<JsonNode>();
        var records = new List<(int Start, int ValueStart, int ValueEnd)>();
        var position = 0;
        while (position < text.Length)
        {
            var newline = text.IndexOf('\n', position);
            var lineEnd = newline < 0 ? text.Length : newline;
            if (!text.AsSpan(position, lineEnd - position).Trim().IsEmpty)
            {
                // Blank lines before the first record belong to it, blank lines after a record to that record.
                records.Add((records.Count == 0 ? 0 : position, position, lineEnd));
            }
            position = newline < 0 ? text.Length : newline + 1;
        }
        if (records.Count == 0)
        {
            return false;
        }
        for (var i = 0; i < records.Count; i++)
        {
            var (start, valueStart, valueEnd) = records[i];
            var end = i + 1 < records.Count ? records[i + 1].Start : text.Length;
            if (!JsonOutline.TryRead(text, valueStart, valueEnd, nodes))
            {
                atoms.Clear();
                return false;
            }
            Decompose(text, nodes, 0, start, end, [Index(i)], root?.Item(i), options.EffectiveMax, options.EffectiveMax, atoms);
        }
        return true;
    }

    /// <summary>
    /// The atoms of <c>text[from..to)</c>, which holds the value <paramref name="index"/>: one record when it is at most
    /// <paramref name="whole"/> long, else the opening of the container, its children and its closing. <paramref name="element"/> is null
    /// when nobody asks for pointers.
    /// </summary>
    private static void Decompose(
        string text, List<JsonNode> nodes, int index, int from, int to, string[] path, JsonElementPath? element, int whole, int max, List<Atom> atoms)
    {
        if (to - from <= whole)
        {
            atoms.Add(new Atom(from, to, AtomRole.Record, path, element));
            return;
        }
        var node = nodes[index];
        var children = node.Kind == JsonValueKind.Scalar ? [] : JsonOutline.Children(nodes, index);
        if (children.Count == 0)
        {
            AddPieces(text, from, to, AtomRole.Record, path, element, max, atoms);
            return;
        }
        var boundaries = new int[children.Count];
        var lowest = node.Start + 1;
        for (var i = 0; i < children.Count; i++)
        {
            var child = nodes[children[i]];
            boundaries[i] = LineStart(text, child.KeyStart >= 0 ? child.KeyStart : child.Start, lowest);
            lowest = child.End;
        }
        var closing = LineStart(text, node.End - 1, lowest);
        AddPieces(text, from, boundaries[0], AtomRole.Opening, path, element, max, atoms);
        for (var i = 0; i < children.Count; i++)
        {
            var child = nodes[children[i]];
            var name = child.KeyStart >= 0 ? Clip(text.AsSpan(child.KeyStart + 1, child.KeyEnd - child.KeyStart - 2), MaxNameLength) : Index(i);
            var place = child.KeyStart >= 0 ? element?.Member(child.KeyStart, child.KeyEnd) : element?.Item(i);
            Decompose(text, nodes, children[i], boundaries[i], i + 1 < children.Count ? boundaries[i + 1] : closing, [.. path, name], place, max, max, atoms);
        }
        AddPieces(text, closing, to, AtomRole.Closing, path, element, max, atoms);
    }

    /// <summary>The start of the line of <paramref name="position"/> when only spaces and tabs come before it there, else the position.</summary>
    private static int LineStart(string text, int position, int lowest)
    {
        var start = position;
        while (start > lowest && text[start - 1] is ' ' or '\t')
        {
            start--;
        }
        return start > lowest && text[start - 1] == '\n' ? start : position;
    }

    private static string Index(int index) => "[" + index.ToString(CultureInfo.InvariantCulture) + "]";

    // --- CSV and TSV --------------------------------------------------------------------------------------------------------------------

    /// <summary>The rows of a delimited text; false when a quoted field is never closed.</summary>
    private static bool ReadRows(string text, char delimiter, ChunkerOptions options, List<Atom> atoms, out string? header)
    {
        header = null;
        string? columns = null;
        var rowStart = 0;
        var quoted = false;
        var fieldStart = true;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                continue;
            }
            if (c == '\n')
            {
                AddRow(i + 1);
                fieldStart = true;
            }
            else if (c == delimiter)
            {
                fieldStart = true;
            }
            else if (c == '"' && fieldStart)
            {
                quoted = true;
                fieldStart = false;
            }
            else if (c != '\r')
            {
                fieldStart = false;
            }
        }
        if (quoted)
        {
            atoms.Clear();
            return false;
        }
        if (rowStart < text.Length)
        {
            AddRow(text.Length);
        }
        header = columns;
        return true;

        void AddRow(int end)
        {
            if (columns is null)
            {
                var row = text.AsSpan(rowStart, end - rowStart).Trim().ToString().Replace("\r\n", " ").Replace('\n', ' ');
                columns = Clip(row, MaxHeaderLength);
            }
            AddPieces(text, rowStart, end, atoms.Count == 0 ? AtomRole.Opening : AtomRole.Record, [], null, options.EffectiveMax, atoms);
            rowStart = end;
        }
    }

    // --- Atoms and passages -------------------------------------------------------------------------------------------------------------

    /// <summary>One atom, or pieces of at most <paramref name="max"/> characters when the slice is longer.</summary>
    private static void AddPieces(string text, int from, int to, AtomRole role, string[] path, JsonElementPath? element, int max, List<Atom> atoms)
    {
        if (to - from <= max)
        {
            atoms.Add(new Atom(from, to, role, path, element));
            return;
        }
        var start = from;
        while (to - start > max)
        {
            var length = TextBreaks.Find(text.AsSpan(start, to - start), max);
            atoms.Add(new Atom(start, start + length, AtomRole.Piece, path, element));
            start += length;
        }
        atoms.Add(new Atom(start, to, AtomRole.Piece, path, element));
    }

    /// <summary>
    /// Merges atoms into passages of at most the maximum: an opening joins what follows it and a closing what comes before it; records are
    /// added while the passage is below the target, and a passage of a quarter of the target already ends where another container starts.
    /// </summary>
    private static List<DocumentChunk> Pack(
        string text, List<Atom> atoms, ChunkerOptions options, IReadOnlyList<string>? fixedHeading, List<JsonPassage>? passages)
    {
        var target = options.EffectiveTarget;
        var max = options.EffectiveMax;
        var chunks = new List<DocumentChunk>();
        var line = 1;
        var start = -1;
        var end = 0;
        var paths = new List<string[]>();
        var recordPaths = new List<string[]>();
        var elements = new Elements();
        var recordElements = new Elements();
        string[]? group = null;
        var previous = AtomRole.Record;
        foreach (var atom in atoms)
        {
            var length = atom.End - atom.Start;
            if (start >= 0)
            {
                var size = end - start;
                var fits = size + length <= max;
                var strong = atom.Role != AtomRole.Closing && group is not null && !Same(group, GroupOf(atom)) && size >= target / 4;
                var joins = fits && (atom.Role == AtomRole.Closing || previous == AtomRole.Opening || (size < target && !strong));
                if (!joins)
                {
                    Emit();
                }
            }
            if (start < 0)
            {
                start = atom.Start;
                paths.Clear();
                recordPaths.Clear();
                elements = default;
                recordElements = default;
            }
            end = atom.End;
            previous = atom.Role;
            if (atom.Role != AtomRole.Closing)
            {
                group = GroupOf(atom);
            }
            // Openings and closings only name their container; the records say what the passage is about.
            var isRecord = atom.Role is AtomRole.Record or AtomRole.Piece;
            (isRecord ? recordPaths : paths).Add(atom.Path);
            if (atom.Element is { } element)
            {
                (isRecord ? ref recordElements : ref elements).Add(element);
            }
        }
        if (start >= 0)
        {
            Emit();
        }
        return chunks;

        void Emit()
        {
            var chunk = text[start..end];
            var breaks = chunk.AsSpan().Count('\n');
            var last = line + breaks - (chunk.EndsWith('\n') ? 1 : 0);
            chunks.Add(new DocumentChunk(chunks.Count, chunk)
            {
                Lines = options.LineNumbers ? new LineRange(line, Math.Max(line, last)) : null,
                HeadingPath = fixedHeading ?? CommonPath(recordPaths.Count > 0 ? recordPaths : paths),
            });
            if (passages is not null && (recordElements.First is null ? elements : recordElements) is { First: { } first, Last: { } final })
            {
                passages.Add(new JsonPassage
                {
                    Chunk = chunks[^1],
                    // The atoms are in the order of the text, so what contains the first and the last contains all between them.
                    Pointer = JsonElementPath.Common(first, final).Pointer(text),
                    FirstPointer = first.Pointer(text),
                    LastPointer = final.Pointer(text),
                });
            }
            line += breaks;
            start = -1;
        }
    }

    /// <summary>The container a record belongs to; the one an opening or a closing belongs to itself.</summary>
    private static string[] GroupOf(Atom atom) =>
        atom.Role is AtomRole.Record or AtomRole.Piece && atom.Path.Length > 0 ? atom.Path[..^1] : atom.Path;

    private static bool Same(string[] a, string[] b) => a.AsSpan().SequenceEqual(b);

    /// <summary>The names all atoms of a passage share, or null when they share none.</summary>
    private static string[]? CommonPath(List<string[]> paths)
    {
        if (paths.Count == 0)
        {
            return null;
        }
        var length = paths.Min(path => path.Length);
        for (var i = 0; i < length; i++)
        {
            var name = paths[0][i];
            if (paths.Any(path => path[i] != name))
            {
                length = i;
                break;
            }
        }
        return length == 0 ? null : paths[0][..length];
    }

    private static int Lines(string text) => text.AsSpan().TrimEnd().Count('\n') + 1;

    private static string Clip(ReadOnlySpan<char> text, int length)
    {
        var trimmed = text.Trim();
        if (trimmed.Length <= length)
        {
            return trimmed.ToString();
        }
        return trimmed[..(char.IsHighSurrogate(trimmed[length - 1]) ? length - 1 : length)].ToString();
    }

    private enum AtomRole : byte
    {
        /// <summary>A whole record: a row, an array element, an object member.</summary>
        Record,
        /// <summary>The header row, or the beginning of a container up to its first child.</summary>
        Opening,
        /// <summary>The end of a container after its last child.</summary>
        Closing,
        /// <summary>A part of a record too large for a passage.</summary>
        Piece,
    }

    /// <summary>A slice <c>[Start, End)</c> of the text that is not cut.</summary>
    private readonly record struct Atom(int Start, int End, AtomRole Role, string[] Path, JsonElementPath? Element);

    /// <summary>The first and the last element of a passage.</summary>
    private struct Elements
    {
        public JsonElementPath? First { get; private set; }

        public JsonElementPath? Last { get; private set; }

        public void Add(JsonElementPath element)
        {
            First ??= element;
            Last = element;
        }
    }
}
