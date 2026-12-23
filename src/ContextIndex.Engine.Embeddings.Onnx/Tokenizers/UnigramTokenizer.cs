// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Embeddings.Onnx.Tokenizers;

/// <summary>
/// SentencePiece Unigram tokenizer loaded from a Hugging Face <c>tokenizer.json</c> (XLM-RoBERTa family, used by
/// multilingual-e5). Implements the "Precompiled" charsmap normalizer (Darts double-array trie, applied per grapheme
/// exactly like the reference implementation), whitespace collapsing, Metaspace pre-tokenization and Viterbi
/// segmentation. Verified against the reference tokenizer in the test suite.
/// </summary>
internal sealed partial class UnigramTokenizer : IEmbeddingTokenizer
{
    private const char Metaspace = '▁';
    private readonly Dictionary<string, (int Id, float Score)> vocab;
    private readonly Dictionary<string, (int Id, float Score)>.AlternateLookup<ReadOnlySpan<char>> lookup;
    private readonly int maxPieceLength;
    private readonly float unknownScore;
    private readonly uint[] trie;
    private readonly byte[] normalized;
    private readonly bool collapseSpaces;
    /// <summary>Special tokens written literally in the text (e.g. "&lt;pad&gt;"), longest first; matched like the reference.</summary>
    private readonly (string Content, int Id, bool LeftStrip, bool RightStrip)[] specialTokens;

    [GeneratedRegex(" {2,}")]
    private static partial Regex MultipleSpaces();

    private UnigramTokenizer(Dictionary<string, (int Id, float Score)> vocab, int unknownId, int bosId, int eosId, int padId,
        uint[] trie, byte[] normalized, bool collapseSpaces, (string Content, int Id, bool LeftStrip, bool RightStrip)[] specialTokens)
    {
        this.specialTokens = specialTokens;
        this.vocab = vocab;
        lookup = vocab.GetAlternateLookup<ReadOnlySpan<char>>();
        maxPieceLength = vocab.Keys.Max(k => k.Length);
        unknownScore = vocab.Values.Min(v => v.Score) - 10f;
        UnknownId = unknownId;
        BosId = bosId;
        EosId = eosId;
        PadId = padId;
        this.trie = trie;
        this.normalized = normalized;
        this.collapseSpaces = collapseSpaces;
    }

    public int UnknownId { get; }
    public int BosId { get; }
    public int EosId { get; }
    public int PadId { get; }

    public static UnigramTokenizer Load(string tokenizerJsonPath)
    {
        using var stream = File.OpenRead(tokenizerJsonPath);
        using var document = JsonDocument.Parse(stream);
        return FromJson(document.RootElement);
    }

    /// <summary>Creates the tokenizer from the parsed root of a <c>tokenizer.json</c>.</summary>
    public static UnigramTokenizer FromJson(JsonElement root)
    {
        var model = root.GetProperty("model");
        if (model.GetProperty("type").GetString() != "Unigram") throw new InvalidDataException("Only Unigram tokenizers are supported.");
        var unknownId = model.TryGetProperty("unk_id", out var unk) && unk.ValueKind == JsonValueKind.Number ? unk.GetInt32() : 3;
        var special = new HashSet<int>();
        var specialTokens = new List<(string Content, int Id, bool LeftStrip, bool RightStrip)>();
        int bos = 0, eos = 2, pad = 1;
        if (root.TryGetProperty("added_tokens", out var added))
        {
            foreach (var token in added.EnumerateArray())
            {
                var id = token.GetProperty("id").GetInt32();
                if (token.TryGetProperty("special", out var s) && s.GetBoolean())
                {
                    special.Add(id);
                    if (token.GetProperty("content").GetString() is { Length: > 0 } content)
                        specialTokens.Add((content, id, Flag(token, "lstrip"), Flag(token, "rstrip")));
                }
                switch (token.GetProperty("content").GetString())
                {
                    case "<s>": bos = id; break;
                    case "</s>": eos = id; break;
                    case "<pad>": pad = id; break;
                }
            }
        }
        var vocab = new Dictionary<string, (int Id, float Score)>(StringComparer.Ordinal);
        var index = 0;
        foreach (var entry in model.GetProperty("vocab").EnumerateArray())
        {
            var piece = entry[0].GetString() ?? "";
            var score = entry[1].GetSingle();
            if (!special.Contains(index) && piece.Length > 0) vocab.TryAdd(piece, (index, score));
            index++;
        }

        uint[] trie = [];
        byte[] pool = [];
        var collapse = false;
        if (root.TryGetProperty("normalizer", out var normalizer) && normalizer.ValueKind == JsonValueKind.Object)
        {
            var steps = normalizer.GetProperty("type").GetString() == "Sequence"
                ? normalizer.GetProperty("normalizers").EnumerateArray().ToList()
                : [normalizer];
            foreach (var step in steps)
            {
                switch (step.GetProperty("type").GetString())
                {
                    case "Precompiled":
                        (trie, pool) = ParseCharsMap(Convert.FromBase64String(step.GetProperty("precompiled_charsmap").GetString() ?? ""));
                        break;
                    case "Replace":
                        collapse = true;
                        break;
                }
            }
        }
        return new UnigramTokenizer(vocab, unknownId, bos, eos, pad, trie, pool, collapse,
            [.. specialTokens.OrderByDescending(t => t.Content.Length)]);
    }

    private static bool Flag(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Encodes text to token ids including &lt;s&gt; and &lt;/s&gt;, truncated to <paramref name="maxTokens"/>.</summary>
    public int[] Encode(string text, int maxTokens = 512)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTokens);
        var ids = new List<int>(64) { BosId };
        foreach (var (segment, specialId) in SplitSpecialTokens(text))
        {
            if (ids.Count >= maxTokens - 1) break;
            if (specialId >= 0) ids.Add(specialId);
            else EncodeSegment(segment, ids, maxTokens);
        }
        if (ids.Count > maxTokens - 1) ids.RemoveRange(maxTokens - 1, ids.Count - (maxTokens - 1));
        ids.Add(EosId);
        return [.. ids];
    }

    private void EncodeSegment(string text, List<int> ids, int maxTokens)
    {
        var normalizedText = Normalize(text);
        // Metaspace pre-tokenizer: spaces become ▁, a ▁ prefix is added, pieces start at each ▁.
        var replaced = normalizedText.Replace(' ', Metaspace);
        if (replaced.Length > 0 && replaced[0] != Metaspace) replaced = Metaspace + replaced;
        var start = 0;
        for (var i = 1; i <= replaced.Length; i++)
        {
            if (i < replaced.Length && replaced[i] != Metaspace) continue;
            if (i > start) Segment(replaced.AsSpan(start, i - start), ids);
            start = i;
            if (ids.Count >= maxTokens - 1) break;
        }
    }

    /// <summary>
    /// Splits off special tokens written literally in the text (leftmost-longest match, like the reference added-vocabulary
    /// split); tokens marked lstrip/rstrip absorb the whitespace before/after them.
    /// </summary>
    private List<(string Text, int Id)> SplitSpecialTokens(string text)
    {
        var segments = new List<(string Text, int Id)>();
        var start = 0;
        var i = 0;
        while (i < text.Length)
        {
            var match = -1;
            for (var t = 0; t < specialTokens.Length; t++)
            {
                if (specialTokens[t].Content[0] != text[i] || !text.AsSpan(i).StartsWith(specialTokens[t].Content, StringComparison.Ordinal)) continue;
                match = t;
                break;
            }
            if (match < 0)
            {
                i++;
                continue;
            }
            var token = specialTokens[match];
            var end = i;
            if (token.LeftStrip) while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
            if (end > start) segments.Add((text[start..end], -1));
            segments.Add((token.Content, token.Id));
            i += token.Content.Length;
            if (token.RightStrip) while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            start = i;
        }
        if (start < text.Length) segments.Add((text[start..], -1));
        return segments;
    }

    internal string Normalize(string text)
    {
        if (trie.Length > 0)
        {
            var sb = new StringBuilder(text.Length);
            var enumerator = StringInfo.GetTextElementEnumerator(text);
            while (enumerator.MoveNext())
            {
                var grapheme = (string)enumerator.Current;
                if (Encoding.UTF8.GetByteCount(grapheme) < 6 && Transform(grapheme) is { } whole)
                {
                    sb.Append(whole);
                    continue;
                }
                for (var i = 0; i < grapheme.Length;)
                {
                    var length = char.IsSurrogatePair(grapheme, i) ? 2 : 1;
                    var part = grapheme.Substring(i, length);
                    sb.Append(Transform(part) ?? part);
                    i += length;
                }
            }
            text = sb.ToString();
        }
        return collapseSpaces ? MultipleSpaces().Replace(text, " ") : text;
    }

    /// <summary>Reference behavior: the shortest matching prefix replaces the whole chunk.</summary>
    private string? Transform(string chunk)
    {
        var bytes = Encoding.UTF8.GetBytes(chunk);
        var value = CommonPrefixFirst(bytes);
        if (value < 0 || value > normalized.Length) return null;
        var end = value;
        while (end < normalized.Length && normalized[end] != 0) end++;
        return Encoding.UTF8.GetString(normalized, value, end - value);
    }

    private int CommonPrefixFirst(byte[] key)
    {
        var nodePos = 0u;
        var unit = trie[0];
        nodePos ^= Offset(unit);
        foreach (var c in key)
        {
            if (c == 0) break;
            nodePos ^= c;
            if (nodePos >= trie.Length) return -1;
            unit = trie[nodePos];
            if (Label(unit) != c) return -1;
            nodePos ^= Offset(unit);
            if (HasLeaf(unit)) return nodePos < trie.Length ? (int)(trie[nodePos] & 0x7FFFFFFFu) : -1;
        }
        return -1;
    }

    private static bool HasLeaf(uint unit) => ((unit >> 8) & 1) == 1;
    private static uint Label(uint unit) => unit & (0x80000000u | 0xFFu);
    private static uint Offset(uint unit) => (unit >> 10) << (int)((unit & (1u << 9)) >> 6);

    private static (uint[] Trie, byte[] Pool) ParseCharsMap(byte[] blob)
    {
        // The size of the trie in bytes, the trie, and the texts behind it.
        if (blob.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(blob) is var size && (size is 0 || size % 4 != 0 || size > blob.Length - 4))
        {
            throw new InvalidDataException("The table of characters is damaged.");
        }
        var trieSize = (int)size;
        var units = new uint[trieSize / 4];
        for (var i = 0; i < units.Length; i++) units[i] = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(4 + i * 4));
        return (units, blob[(4 + trieSize)..]);
    }

    /// <summary>Viterbi segmentation maximizing the summed piece log-probabilities.</summary>
    private void Segment(ReadOnlySpan<char> word, List<int> output)
    {
        var n = word.Length;
        var bestScore = new float[n + 1];
        var bestStart = new int[n + 1];
        var bestId = new int[n + 1];
        Array.Fill(bestScore, float.NegativeInfinity);
        bestScore[0] = 0;
        for (var end = 1; end <= n; end++)
        {
            // Never split a surrogate pair.
            if (end < n && char.IsLowSurrogate(word[end])) continue;
            var minStart = Math.Max(0, end - maxPieceLength);
            for (var startPos = end - 1; startPos >= minStart; startPos--)
            {
                if (float.IsNegativeInfinity(bestScore[startPos])) continue;
                if (lookup.TryGetValue(word[startPos..end], out var entry))
                {
                    var score = bestScore[startPos] + entry.Score;
                    if (score > bestScore[end]) { bestScore[end] = score; bestStart[end] = startPos; bestId[end] = entry.Id; }
                }
            }
            if (float.IsNegativeInfinity(bestScore[end]))
            {
                // Unknown character: a single-character unknown token.
                var charStart = end - 1;
                if (charStart > 0 && char.IsLowSurrogate(word[charStart]) && char.IsHighSurrogate(word[charStart - 1])) charStart--;
                if (!float.IsNegativeInfinity(bestScore[charStart]))
                {
                    bestScore[end] = bestScore[charStart] + unknownScore;
                    bestStart[end] = charStart;
                    bestId[end] = UnknownId;
                }
            }
        }
        var pieces = new List<int>();
        for (var pos = n; pos > 0; pos = bestStart[pos]) pieces.Add(bestId[pos]);
        pieces.Reverse();
        // Fuse consecutive unknown tokens like the reference implementation.
        for (var i = 0; i < pieces.Count; i++)
        {
            if (pieces[i] == UnknownId && output.Count > 0 && output[^1] == UnknownId) continue;
            output.Add(pieces[i]);
        }
    }
}
