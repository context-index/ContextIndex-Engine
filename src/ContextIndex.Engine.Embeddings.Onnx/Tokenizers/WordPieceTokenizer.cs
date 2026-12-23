// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Embeddings.Onnx.Tokenizers;

/// <summary>
/// WordPiece tokenizer loaded from a Hugging Face <c>tokenizer.json</c> (BERT family: bge, MiniLM, e5 English, gte, MPNet). Pipeline as in the
/// reference (<c>tokenizers</c>): special added tokens are split off the raw text, then the BERT normalizer (clean text, spaces around CJK
/// ideographs, accent stripping, lower case), the BERT pre-tokenizer (split on whitespace, punctuation isolated), greedy longest-match-first
/// WordPiece with the continuing-subword prefix (a word that cannot be fully matched, or longer than <c>max_input_chars_per_word</c>, becomes
/// the unknown token) and the post-processor's special tokens ([CLS] … [SEP]). Verified against the reference with golden token ids.
/// </summary>
internal sealed class WordPieceTokenizer : IEmbeddingTokenizer
{
    private readonly Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> lookup;
    private readonly int unknownId;
    private readonly string prefix;
    private readonly int maxCharsPerWord;
    private readonly AddedVocabulary specialTokens;
    private readonly bool cleanText;
    private readonly bool chineseChars;
    private readonly bool stripAccents;
    private readonly bool lowercase;
    private readonly int[] head;
    private readonly int[] tail;

    private WordPieceTokenizer(Dictionary<string, int> vocab, int unknownId, string prefix, int maxCharsPerWord, AddedVocabulary specialTokens,
        bool cleanText, bool chineseChars, bool stripAccents, bool lowercase, int[] head, int[] tail, int padId)
    {
        lookup = vocab.GetAlternateLookup<ReadOnlySpan<char>>();
        this.unknownId = unknownId;
        this.prefix = prefix;
        this.maxCharsPerWord = maxCharsPerWord;
        this.specialTokens = specialTokens;
        this.cleanText = cleanText;
        this.chineseChars = chineseChars;
        this.stripAccents = stripAccents;
        this.lowercase = lowercase;
        this.head = head;
        this.tail = tail;
        PadId = padId;
    }

    public int PadId { get; }

    public static WordPieceTokenizer FromJson(JsonElement root)
    {
        var model = root.GetProperty("model");
        if (model.GetProperty("type").GetString() != "WordPiece") throw new InvalidDataException("Only WordPiece tokenizers are supported here.");
        var vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in model.GetProperty("vocab").EnumerateObject()) vocab[entry.Name] = entry.Value.GetInt32();
        var unknown = model.TryGetProperty("unk_token", out var unk) && unk.ValueKind == JsonValueKind.String ? unk.GetString() ?? "[UNK]" : "[UNK]";
        if (!vocab.TryGetValue(unknown, out var unknownId)) throw new InvalidDataException($"The unknown token '{unknown}' is not in the vocabulary.");
        var subwordPrefix = model.TryGetProperty("continuing_subword_prefix", out var cp) && cp.ValueKind == JsonValueKind.String ? cp.GetString() ?? "##" : "##";
        var maxChars = model.TryGetProperty("max_input_chars_per_word", out var mc) && mc.ValueKind == JsonValueKind.Number ? mc.GetInt32() : 100;

        // Special added tokens ([CLS], [SEP], [MASK], ...) written literally in a text are kept whole, like the reference's added-vocabulary split.
        var special = new Dictionary<string, int>(StringComparer.Ordinal);
        if (root.TryGetProperty("added_tokens", out var added) && added.ValueKind == JsonValueKind.Array)
            foreach (var token in added.EnumerateArray())
                if (token.TryGetProperty("special", out var s) && s.ValueKind == JsonValueKind.True && token.GetProperty("content").GetString() is { Length: > 0 } content)
                    special[content] = token.GetProperty("id").GetInt32();

        bool clean = true, chinese = true, lower = true;
        bool? strip = null;
        if (root.TryGetProperty("normalizer", out var normalizer) && normalizer.ValueKind == JsonValueKind.Object)
        {
            var type = normalizer.GetProperty("type").GetString();
            if (type == "BertNormalizer")
            {
                clean = Flag(normalizer, "clean_text", true);
                chinese = Flag(normalizer, "handle_chinese_chars", true);
                lower = Flag(normalizer, "lowercase", true);
                strip = normalizer.TryGetProperty("strip_accents", out var sa) && sa.ValueKind is JsonValueKind.True or JsonValueKind.False ? sa.GetBoolean() : null;
            }
            else throw new InvalidDataException($"Unsupported normalizer '{type}' for a WordPiece tokenizer.");
        }
        else
        {
            clean = chinese = lower = false;
            strip = false;
        }
        if (root.TryGetProperty("pre_tokenizer", out var pre) && pre.ValueKind == JsonValueKind.Object && pre.GetProperty("type").GetString() is { } preType
            && preType != "BertPreTokenizer")
            throw new InvalidDataException($"Unsupported pre-tokenizer '{preType}' for a WordPiece tokenizer.");
        var (headIds, tailIds) = BpeTokenizer.ParsePostProcessor(root.TryGetProperty("post_processor", out var post) ? post : default, vocab);
        var pad = root.TryGetProperty("padding", out var padding) && padding.ValueKind == JsonValueKind.Object && padding.TryGetProperty("pad_id", out var pid)
                  && pid.ValueKind == JsonValueKind.Number
            ? pid.GetInt32()
            : vocab.TryGetValue("[PAD]", out var p) ? p : vocab.TryGetValue("<pad>", out p) ? p : 0;
        var specialTokens = new AddedVocabulary(special.Select(token => new AddedToken(token.Key, token.Value)));
        return new WordPieceTokenizer(vocab, unknownId, subwordPrefix, maxChars, specialTokens, clean, chinese, strip ?? lower, lower, headIds, tailIds, pad);
    }

    public int[] Encode(string text, int maxTokens)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTokens);
        var budget = Math.Max(0, maxTokens - head.Length - tail.Length);
        var ids = new List<int>(Math.Min(budget, 256) + head.Length + tail.Length);
        ids.AddRange(head);
        var count = 0;
        foreach (var (segment, id) in specialTokens.Split(text))
        {
            if (count >= budget) break;
            if (id >= 0)
            {
                ids.Add(id);
                count++;
                continue;
            }
            foreach (var word in PreTokenize(Normalize(segment)))
            {
                foreach (var piece in WordPiece(word))
                {
                    if (count >= budget) break;
                    ids.Add(piece);
                    count++;
                }
                if (count >= budget) break;
            }
        }
        ids.AddRange(tail);
        return [.. ids];
    }

    /// <summary>The BERT normalizer: clean text, CJK spacing, accent stripping (NFD without combining marks), lower case.</summary>
    internal string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length + 8);
        foreach (var rune in text.EnumerateRunes())
        {
            if (cleanText)
            {
                if (rune.Value is 0 or 0xFFFD || IsControl(rune)) continue;
                if (IsWhitespace(rune))
                {
                    builder.Append(' ');
                    continue;
                }
            }
            if (chineseChars && IsChinese(rune.Value))
            {
                builder.Append(' ').Append(rune.ToString()).Append(' ');
                continue;
            }
            builder.Append(rune.ToString());
        }
        var result = builder.ToString();
        if (stripAccents)
        {
            var decomposed = result.Normalize(NormalizationForm.FormD);
            var stripped = new StringBuilder(decomposed.Length);
            foreach (var c in decomposed)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) stripped.Append(c);
            result = stripped.ToString();
        }
        if (lowercase) result = result.ToLowerInvariant();
        return result;
    }

    /// <summary>The BERT pre-tokenizer: words split on whitespace, every punctuation character a word of its own.</summary>
    internal static IEnumerable<string> PreTokenize(string text)
    {
        var word = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsWhitespace(rune))
            {
                if (word.Length > 0) yield return word.ToString();
                word.Clear();
            }
            else if (IsPunctuation(rune))
            {
                if (word.Length > 0) yield return word.ToString();
                word.Clear();
                yield return rune.ToString();
            }
            else word.Append(rune.ToString());
        }
        if (word.Length > 0) yield return word.ToString();
    }

    /// <summary>Greedy longest-match-first pieces of one word; the unknown token when the word cannot be matched completely.</summary>
    private IEnumerable<int> WordPiece(string word)
    {
        var length = 0;
        foreach (var _ in word.EnumerateRunes()) length++;
        if (length > maxCharsPerWord) return [unknownId];
        var pieces = new List<int>();
        var start = 0;
        while (start < word.Length)
        {
            var end = word.Length;
            var found = -1;
            while (end > start)
            {
                // Never split a surrogate pair.
                if (end < word.Length && char.IsLowSurrogate(word[end]))
                {
                    end--;
                    continue;
                }
                var candidate = start == 0 ? word.AsSpan(start, end - start) : (prefix + word[start..end]).AsSpan();
                if (lookup.TryGetValue(candidate, out var id))
                {
                    found = id;
                    break;
                }
                end--;
            }
            if (found < 0) return [unknownId];
            pieces.Add(found);
            start = end;
        }
        return pieces;
    }

    private static bool Flag(JsonElement element, string name, bool fallback) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;

    /// <summary>Whitespace as in the reference: space, tab, line breaks and the Unicode space separators.</summary>
    private static bool IsWhitespace(Rune rune) =>
        rune.Value is ' ' or '\t' or '\n' or '\r' || Rune.GetUnicodeCategory(rune) == UnicodeCategory.SpaceSeparator;

    /// <summary>Control characters (except tab and line breaks, which count as whitespace): categories Cc, Cf, Cn, Co.</summary>
    private static bool IsControl(Rune rune)
    {
        if (rune.Value is '\t' or '\n' or '\r') return false;
        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse;
    }

    /// <summary>ASCII punctuation (also $, +, &lt;, =, &gt;, ^, `, | and ~) and the Unicode punctuation categories.</summary>
    private static bool IsPunctuation(Rune rune)
    {
        var v = rune.Value;
        if (v is >= 33 and <= 47 or >= 58 and <= 64 or >= 91 and <= 96 or >= 123 and <= 126) return true;
        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation
            or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;
    }

    /// <summary>The CJK ideograph blocks the reference surrounds with spaces.</summary>
    private static bool IsChinese(int c) =>
        c is >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF or >= 0x20000 and <= 0x2A6DF or >= 0x2A700 and <= 0x2B73F or >= 0x2B740 and <= 0x2B81F
            or >= 0x2B820 and <= 0x2CEAF or >= 0xF900 and <= 0xFAFF or >= 0x2F800 and <= 0x2FA1F;
}
