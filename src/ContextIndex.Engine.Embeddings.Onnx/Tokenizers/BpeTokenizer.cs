// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Embeddings.Onnx.Tokenizers;

/// <summary>
/// BPE tokenizer loaded from a Hugging Face <c>tokenizer.json</c>. Covers the two BPE flavours of the catalog models:
/// SentencePiece-style BPE with byte fallback (Gemma / EmbeddingGemma: spaces become ▁, unknown characters become
/// <c>&lt;0xNN&gt;</c> byte tokens) and byte-level BPE (GPT-2 / Qwen: regex pre-tokenization, bytes mapped to printable
/// characters; <see cref="ByteLevelWords"/> finds the words of GPT-2, RoBERTa and ModernBERT). Verified against the reference
/// implementation (the <c>tokenizers</c> library) with golden token ids.
/// </summary>
/// <remarks>
/// Pipeline as in the reference: added tokens (special or not, e.g. &lt;eos&gt;, runs of newlines or tabs, HTML tags) are
/// split off first with leftmost-longest matching on the raw text; the remaining segments are normalized (NFC/NFKC/NFD/NFKD,
/// Replace, Prepend, Lowercase), split at the added tokens with <c>normalized</c>, pre-tokenized (Split by string or regex, ByteLevel,
/// Metaspace) and encoded with lowest-rank-first merges. Finally the template post-processor adds the model's special tokens
/// (e.g. &lt;bos&gt; … &lt;eos&gt; or a trailing &lt;|endoftext|&gt;). Limitation: .NET regular expressions classify characters
/// outside the Basic Multilingual Plane per UTF-16 code unit, so a Split by regex can treat such letters (rare scripts, mathematical
/// alphanumerics) differently.
/// <para>With <see cref="EmbeddingTokenizerIds.Preview4"/> three rules are those of that version, which gave other ids: all added tokens are
/// looked for in the raw text and their flags are ignored, a ByteLevel step without <c>use_regex</c> does not split, and
/// <c>add_prefix_space</c> is only for the first piece.</para>
/// </remarks>
internal sealed class BpeTokenizer : IEmbeddingTokenizer
{
    private readonly Dictionary<string, int> vocab;
    private readonly Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> vocabLookup;
    private readonly Dictionary<long, (int Rank, int NewId)> merges;
    private readonly int? unknownId;
    private readonly bool fuseUnknown;
    private readonly bool byteFallback;
    private readonly bool ignoreMerges;
    private readonly int[] byteTokens;
    private readonly AddedVocabulary addedTokens;
    /// <summary>Null with the ids of 0.1.0-preview.4: then the normalized text is not split again.</summary>
    private readonly AddedVocabulary? normalizedTokens;
    private readonly List<Func<string, string>> normalizers;
    private readonly List<Func<List<string>, List<string>>> preTokenizers;
    private readonly int[] prefix;
    private readonly int[] suffix;

    private BpeTokenizer(Dictionary<string, int> vocab, Dictionary<long, (int Rank, int NewId)> merges, int? unknownId, bool fuseUnknown, bool byteFallback,
        bool ignoreMerges, AddedVocabulary addedTokens, AddedVocabulary? normalizedTokens, List<Func<string, string>> normalizers,
        List<Func<List<string>, List<string>>> preTokenizers, int[] prefix, int[] suffix, int padId)
    {
        this.vocab = vocab;
        vocabLookup = vocab.GetAlternateLookup<ReadOnlySpan<char>>();
        this.merges = merges;
        this.unknownId = unknownId;
        this.fuseUnknown = fuseUnknown;
        this.byteFallback = byteFallback;
        this.ignoreMerges = ignoreMerges;
        this.addedTokens = addedTokens;
        this.normalizedTokens = normalizedTokens;
        this.normalizers = normalizers;
        this.preTokenizers = preTokenizers;
        this.prefix = prefix;
        this.suffix = suffix;
        PadId = padId;
        byteTokens = new int[256];
        for (var b = 0; b < 256; b++)
            byteTokens[b] = vocab.TryGetValue(string.Create(CultureInfo.InvariantCulture, $"<0x{b:X2}>"), out var id) ? id : -1;
    }

    public int PadId { get; }

    /// <summary>Number of special tokens the post-processor adds to every text.</summary>
    public int SpecialTokenCount => prefix.Length + suffix.Length;

    public static BpeTokenizer Load(string tokenizerJsonPath)
    {
        using var stream = File.OpenRead(tokenizerJsonPath);
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 256 });
        return FromJson(document.RootElement);
    }

    /// <summary>Creates the tokenizer from the parsed root of a <c>tokenizer.json</c>.</summary>
    /// <param name="root">The root of the file.</param>
    /// <param name="ids">
    /// <see cref="EmbeddingTokenizerIds.Preview4"/> has no effect on a file which that version refused: no vectors were made with it.
    /// </param>
    public static BpeTokenizer FromJson(JsonElement root, EmbeddingTokenizerIds ids = EmbeddingTokenizerIds.Reference)
    {
        var preview4 = ids == EmbeddingTokenizerIds.Preview4 && WasReadByPreview4(root);
        var model = root.GetProperty("model");
        if (EmbeddingTokenizer.ModelType(root) != "BPE") throw new InvalidDataException("Not a BPE tokenizer.");
        if (Text(model, "continuing_subword_prefix") is { Length: > 0 } || Text(model, "end_of_word_suffix") is { Length: > 0 })
            throw new InvalidDataException("BPE tokenizers with subword prefixes or word suffixes are not supported.");

        var vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in model.GetProperty("vocab").EnumerateObject()) vocab[entry.Name] = entry.Value.GetInt32();
        var added = new Dictionary<string, int>(StringComparer.Ordinal);
        var raw = new Dictionary<string, AddedToken>(StringComparer.Ordinal);
        var normalized = new Dictionary<string, AddedToken>(StringComparer.Ordinal);
        if (root.TryGetProperty("added_tokens", out var addedTokens))
        {
            foreach (var token in addedTokens.EnumerateArray())
            {
                var content = token.GetProperty("content").GetString() ?? "";
                if (content.Length == 0) continue;
                var id = token.GetProperty("id").GetInt32();
                added[content] = id;
                if (preview4) raw[content] = new AddedToken(content, id);
                else (Flag(token, "normalized") ? normalized : raw)[content] =
                    new AddedToken(content, id, Flag(token, "lstrip"), Flag(token, "rstrip"), Flag(token, "single_word"));
                vocab.TryAdd(content, id);
            }
        }

        var merges = new Dictionary<long, (int Rank, int NewId)>();
        var rank = 0;
        foreach (var merge in model.GetProperty("merges").EnumerateArray())
        {
            string left, right;
            if (merge.ValueKind == JsonValueKind.Array)
            {
                left = merge[0].GetString() ?? "";
                right = merge[1].GetString() ?? "";
            }
            else
            {
                var text = merge.GetString() ?? "";
                var space = text.IndexOf(' ', 1);
                if (space < 0) throw new InvalidDataException($"Invalid merge '{text}'.");
                left = text[..space];
                right = text[(space + 1)..];
            }
            if (vocab.TryGetValue(left, out var a) && vocab.TryGetValue(right, out var b) && vocab.TryGetValue(left + right, out var merged))
                merges.TryAdd(Key(a, b), (rank, merged));
            rank++;
        }

        int? unknownId = Text(model, "unk_token") is { } unk && vocab.TryGetValue(unk, out var unkId) ? unkId : null;
        var (prefix, suffix) = ParsePostProcessor(root.TryGetProperty("post_processor", out var post) ? post : default, vocab);
        var pad = added.TryGetValue("<pad>", out var p) ? p
            : added.TryGetValue("[PAD]", out p) ? p
            : added.TryGetValue("<|endoftext|>", out p) ? p
            : 0;
        var normalizers = ParseNormalizers(root.TryGetProperty("normalizer", out var normalizer) ? normalizer : default);
        return new BpeTokenizer(vocab, merges, unknownId,
            Flag(model, "fuse_unk"), Flag(model, "byte_fallback"), Flag(model, "ignore_merges"),
            new AddedVocabulary(raw.Values), preview4 ? null : new AddedVocabulary(Normalize(normalized.Values, normalizers)), normalizers,
            ParsePreTokenizers(root.TryGetProperty("pre_tokenizer", out var preTokenizer) ? preTokenizer : default, preview4),
            prefix, suffix, pad);
    }

    /// <summary>0.1.0-preview.4 refused a file that does not name the type of the model, and a ByteLevel step with <c>use_regex</c>.</summary>
    private static bool WasReadByPreview4(JsonElement root) =>
        Text(root.GetProperty("model"), "type") == "BPE"
        && !Steps(root.TryGetProperty("pre_tokenizer", out var preTokenizer) ? preTokenizer : default, "pretokenizers")
            .Any(step => step.GetProperty("type").GetString() == "ByteLevel" && Flag(step, "use_regex"));

    /// <summary>
    /// Whether <see cref="EmbeddingTokenizerIds.Reference"/> and <see cref="EmbeddingTokenizerIds.Preview4"/> can give other ids for a file: one of
    /// the rules of <see cref="EmbeddingTokenizerIds.Preview4"/> applies to it. A file that 0.1.0-preview.4 refused has no old vectors and gives
    /// one set of ids.
    /// </summary>
    /// <param name="root">The root of the file, which has a BPE model.</param>
    public static bool DiffersFromPreview4(JsonElement root)
    {
        if (!WasReadByPreview4(root)) return false;
        var normalizerSteps = Steps(root.TryGetProperty("normalizer", out var normalizer) ? normalizer : default, "normalizers");
        if (AddedTokensDiffer(root, hasNormalizer: normalizerSteps.Count > 0)) return true;
        // A normalizer that can leave nothing of a text: the old version still gave it a space in front.
        var canEmpty = normalizerSteps.Any(step => step.GetProperty("type").GetString() == "Replace");
        var splitsBefore = false;
        foreach (var step in Steps(root.TryGetProperty("pre_tokenizer", out var preTokenizer) ? preTokenizer : default, "pretokenizers"))
        {
            switch (step.GetProperty("type").GetString())
            {
                case "ByteLevel":
                    var splitsWords = !step.TryGetProperty("use_regex", out var useRegex) || useRegex.ValueKind != JsonValueKind.False;
                    if (splitsWords || (Flag(step, "add_prefix_space") && (splitsBefore || canEmpty))) return true;
                    break;
                case "Split":
                    splitsBefore = true;
                    break;
                case "Metaspace":
                    splitsBefore |= !step.TryGetProperty("split", out var split) || split.ValueKind != JsonValueKind.False;
                    break;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether the added tokens are found in other places with the flags of the reference. <c>lstrip</c>, <c>rstrip</c> and <c>single_word</c> always
    /// change that. <c>normalized</c> only when the text is normalized (the old version looked for the token before that), or when a token
    /// with it overlaps one without it, because the two groups are then looked for one after the other.
    /// </summary>
    private static bool AddedTokensDiffer(JsonElement root, bool hasNormalizer)
    {
        if (!root.TryGetProperty("added_tokens", out var added)) return false;
        var plain = new List<string>();
        var normalized = new List<string>();
        foreach (var token in added.EnumerateArray())
        {
            var content = Text(token, "content") ?? "";
            if (content.Length == 0) continue;
            if (Flag(token, "lstrip") || Flag(token, "rstrip") || Flag(token, "single_word")) return true;
            (Flag(token, "normalized") ? normalized : plain).Add(content);
        }
        if (normalized.Count == 0) return false;
        return hasNormalizer || normalized.Any(one => plain.Any(other => Overlap(one, other) || Overlap(other, one)));
    }

    /// <summary>Whether <paramref name="first"/> contains <paramref name="second"/>, or ends with the start of it.</summary>
    private static bool Overlap(string first, string second)
    {
        if (first.Contains(second, StringComparison.Ordinal)) return true;
        for (var length = Math.Min(first.Length, second.Length) - 1; length > 0; length--)
            if (first.EndsWith(second[..length], StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Tokens with <c>normalized</c> are looked for in the normalized text, so their own text is normalized, too.</summary>
    private static List<AddedToken> Normalize(IEnumerable<AddedToken> tokens, List<Func<string, string>> normalizers)
    {
        var result = new Dictionary<string, AddedToken>(StringComparer.Ordinal);
        var started = Stopwatch.GetTimestamp();
        try
        {
            foreach (var token in tokens)
            {
                var content = normalizers.Aggregate(token.Content, (text, normalize) => normalize(text));
                result.TryAdd(content, token with { Content = content });
                if (Stopwatch.GetElapsedTime(started) > PatternTimeout)
                    throw new InvalidDataException("The patterns of the tokenizer take too long on its added tokens.");
            }
        }
        catch (RegexMatchTimeoutException exception)
        {
            throw new InvalidDataException("A pattern of the tokenizer takes too long on an added token.", exception);
        }
        return [.. result.Values];
    }

    public int[] Encode(string text, int maxTokens)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTokens);
        try
        {
            return EncodeText(text, maxTokens);
        }
        catch (RegexMatchTimeoutException exception)
        {
            throw new InvalidDataException("A pattern of the tokenizer takes too long on this text.", exception);
        }
    }

    private int[] EncodeText(string text, int maxTokens)
    {
        var budget = Math.Max(0, maxTokens - prefix.Length - suffix.Length);
        var ids = new List<int>(Math.Min(budget, 256) + prefix.Length + suffix.Length);
        ids.AddRange(prefix);
        var limit = prefix.Length + budget;
        foreach (var (segment, addedId) in addedTokens.Split(text))
        {
            if (ids.Count >= limit) break;
            if (addedId >= 0)
            {
                ids.Add(addedId);
                continue;
            }
            var normalized = segment;
            foreach (var normalize in normalizers) normalized = normalize(normalized);
            // The whole text also when nothing is left of it: up to 0.1.0-preview.4 it could still get a space in front, and so a token.
            foreach (var (part, normalizedId) in normalizedTokens?.Split(normalized) ?? [(normalized, -1)])
            {
                if (ids.Count >= limit) break;
                if (normalizedId >= 0)
                {
                    ids.Add(normalizedId);
                    continue;
                }
                var pieces = new List<string> { part };
                foreach (var preTokenize in preTokenizers) pieces = preTokenize(pieces);
                foreach (var piece in pieces)
                {
                    if (piece.Length == 0) continue;
                    EncodeWord(piece, ids);
                    if (ids.Count >= limit) break;
                }
            }
        }
        if (ids.Count > limit) ids.RemoveRange(limit, ids.Count - limit);
        ids.AddRange(suffix);
        return [.. ids];
    }

    /// <summary>BPE of one pre-tokenized word: characters (or byte tokens) merged by ascending merge rank, leftmost first.</summary>
    private void EncodeWord(string word, List<int> output)
    {
        if (ignoreMerges && vocabLookup.TryGetValue(word.AsSpan(), out var whole))
        {
            output.Add(whole);
            return;
        }

        // Initial symbols: one per Unicode scalar value; characters outside the vocabulary become byte tokens or <unk>.
        var ids = new List<int>(word.Length);
        var unknownRun = false;
        Span<byte> bytes = stackalloc byte[4];
        for (var i = 0; i < word.Length;)
        {
            var length = char.IsHighSurrogate(word[i]) && i + 1 < word.Length && char.IsLowSurrogate(word[i + 1]) ? 2 : 1;
            var character = word.AsSpan(i, length);
            i += length;
            if (vocabLookup.TryGetValue(character, out var id))
            {
                ids.Add(id);
                unknownRun = false;
                continue;
            }
            if (byteFallback)
            {
                var count = Encoding.UTF8.GetBytes(character, bytes);
                var all = true;
                for (var b = 0; b < count; b++) all &= byteTokens[bytes[b]] >= 0;
                if (all)
                {
                    for (var b = 0; b < count; b++) ids.Add(byteTokens[bytes[b]]);
                    unknownRun = false;
                    continue;
                }
            }
            if (unknownId is not { } unk) throw new InvalidDataException("Character not in the vocabulary and no unknown token defined.");
            if (!(fuseUnknown && unknownRun)) ids.Add(unk);
            unknownRun = true;
        }
        if (ids.Count < 2)
        {
            output.AddRange(ids);
            return;
        }

        // Doubly linked list of symbols plus a priority queue of candidate merges (rank, position).
        var count2 = ids.Count;
        var symbols = ids.ToArray();
        var next = new int[count2];
        var previous = new int[count2];
        var alive = new bool[count2];
        for (var i = 0; i < count2; i++)
        {
            next[i] = i + 1 < count2 ? i + 1 : -1;
            previous[i] = i - 1;
            alive[i] = true;
        }
        var queue = new PriorityQueue<(int Position, int NewId), (int Rank, int Position)>();
        for (var i = 0; i + 1 < count2; i++)
            if (merges.TryGetValue(Key(symbols[i], symbols[i + 1]), out var m)) queue.Enqueue((i, m.NewId), (m.Rank, i));
        while (queue.TryDequeue(out var candidate, out _))
        {
            var position = candidate.Position;
            if (!alive[position] || next[position] < 0) continue;
            var right = next[position];
            if (!merges.TryGetValue(Key(symbols[position], symbols[right]), out var current) || current.NewId != candidate.NewId) continue;
            symbols[position] = current.NewId;
            alive[right] = false;
            next[position] = next[right];
            if (next[right] >= 0) previous[next[right]] = position;
            if (previous[position] >= 0 && merges.TryGetValue(Key(symbols[previous[position]], symbols[position]), out var left))
                queue.Enqueue((previous[position], left.NewId), (left.Rank, previous[position]));
            if (next[position] >= 0 && merges.TryGetValue(Key(symbols[position], symbols[next[position]]), out var after))
                queue.Enqueue((position, after.NewId), (after.Rank, position));
        }
        for (var i = 0; i >= 0; i = next[i]) output.Add(symbols[i]);
    }

    private static long Key(int left, int right) => ((long)left << 32) | (uint)right;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static List<JsonElement> Steps(JsonElement element, string sequenceProperty)
    {
        if (element.ValueKind != JsonValueKind.Object) return [];
        return element.GetProperty("type").GetString() == "Sequence"
            ? element.GetProperty(sequenceProperty).EnumerateArray().SelectMany(e => Steps(e, sequenceProperty)).ToList()
            : [element];
    }

    /// <summary>A pattern of the model file runs no longer than this on one text: a bad one could otherwise take years.</summary>
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromSeconds(5);

    private static Regex Pattern(JsonElement pattern) =>
        pattern.TryGetProperty("Regex", out var regex)
            ? new Regex(regex.GetString() ?? "", RegexOptions.CultureInvariant | RegexOptions.Compiled, PatternTimeout)
            : new Regex(Regex.Escape(pattern.GetProperty("String").GetString() ?? ""), RegexOptions.CultureInvariant | RegexOptions.Compiled, PatternTimeout);

    private static List<Func<string, string>> ParseNormalizers(JsonElement normalizer)
    {
        var result = new List<Func<string, string>>();
        foreach (var step in Steps(normalizer, "normalizers"))
        {
            switch (step.GetProperty("type").GetString())
            {
                case "NFC": result.Add(s => s.Normalize(NormalizationForm.FormC)); break;
                case "NFKC": result.Add(s => s.Normalize(NormalizationForm.FormKC)); break;
                case "NFD": result.Add(s => s.Normalize(NormalizationForm.FormD)); break;
                case "NFKD": result.Add(s => s.Normalize(NormalizationForm.FormKD)); break;
                case "Lowercase": result.Add(s => s.ToLowerInvariant()); break;
                case "Prepend":
                    var prepend = Text(step, "prepend") ?? "";
                    result.Add(s => s.Length == 0 ? s : prepend + s);
                    break;
                case "Replace":
                    var regex = Pattern(step.GetProperty("pattern"));
                    var content = Text(step, "content") ?? "";
                    result.Add(s => regex.Replace(s, content.Replace("$", "$$", StringComparison.Ordinal)));
                    break;
                case var other:
                    throw new InvalidDataException($"Unsupported normalizer '{other}'.");
            }
        }
        return result;
    }

    private static List<Func<List<string>, List<string>>> ParsePreTokenizers(JsonElement preTokenizer, bool preview4)
    {
        var result = new List<Func<List<string>, List<string>>>();
        foreach (var step in Steps(preTokenizer, "pretokenizers"))
        {
            switch (step.GetProperty("type").GetString())
            {
                case "Split":
                    if (Flag(step, "invert")) throw new InvalidDataException("Inverted Split pre-tokenizers are not supported.");
                    var regex = Pattern(step.GetProperty("pattern"));
                    var behavior = Text(step, "behavior") ?? "Isolated";
                    result.Add(pieces => pieces.SelectMany(p => Split(p, regex, behavior)).ToList());
                    break;
                case "ByteLevel":
                    var addPrefixSpace = Flag(step, "add_prefix_space");
                    // Files from before the option was introduced, such as those of GPT-2 and RoBERTa, do not name it: then the pattern is used.
                    var useWords = !preview4 && (!step.TryGetProperty("use_regex", out var useRegex) || useRegex.ValueKind != JsonValueKind.False);
                    result.Add(pieces => pieces.SelectMany((p, i) =>
                    {
                        var spaced = addPrefixSpace && (i == 0 || !preview4) && !p.StartsWith(' ') ? " " + p : p;
                        return useWords ? ByteLevelWords.Split(spaced).Select(ByteLevel) : [ByteLevel(spaced)];
                    }).ToList());
                    break;
                case "Metaspace":
                    var replacement = Text(step, "replacement") ?? "▁";
                    var scheme = Text(step, "prepend_scheme") ?? "always";
                    var split = !step.TryGetProperty("split", out var s) || s.ValueKind != JsonValueKind.False;
                    result.Add(pieces => pieces.SelectMany((p, i) =>
                    {
                        var replaced = p.Replace(" ", replacement, StringComparison.Ordinal);
                        if ((scheme == "always" || (scheme == "first" && i == 0)) && !replaced.StartsWith(replacement, StringComparison.Ordinal)) replaced = replacement + replaced;
                        return split ? SplitBefore(replaced, replacement) : [replaced];
                    }).ToList());
                    break;
                case var other:
                    throw new InvalidDataException($"Unsupported pre-tokenizer '{other}'.");
            }
        }
        return result;
    }

    private static IEnumerable<string> Split(string text, Regex regex, string behavior)
    {
        var pieces = new List<string>();
        var last = 0;
        var pendingMergeNext = (string?)null;
        foreach (Match match in regex.Matches(text))
        {
            if (match.Length == 0) continue;
            var gap = text[last..match.Index];
            switch (behavior)
            {
                case "Isolated":
                    if (gap.Length > 0) pieces.Add(gap);
                    pieces.Add(match.Value);
                    break;
                case "Removed":
                    if (gap.Length > 0) pieces.Add(gap);
                    break;
                case "MergedWithPrevious":
                    pieces.Add(gap + match.Value);
                    break;
                case "MergedWithNext":
                    if (pendingMergeNext is not null || gap.Length > 0) pieces.Add((pendingMergeNext ?? "") + gap);
                    pendingMergeNext = match.Value;
                    break;
                default:
                    throw new InvalidDataException($"Unsupported split behavior '{behavior}'.");
            }
            last = match.Index + match.Length;
        }
        var rest = text[last..];
        if (behavior == "MergedWithNext") rest = (pendingMergeNext ?? "") + rest;
        if (rest.Length > 0) pieces.Add(rest);
        return pieces.Where(p => p.Length > 0);
    }

    private static IEnumerable<string> SplitBefore(string text, string marker)
    {
        var start = 0;
        for (var i = text.IndexOf(marker, 1, StringComparison.Ordinal); i > 0; i = text.IndexOf(marker, i + 1, StringComparison.Ordinal))
        {
            yield return text[start..i];
            start = i;
        }
        if (start < text.Length) yield return text[start..];
    }

    /// <summary>GPT-2 byte-to-unicode table: every UTF-8 byte becomes one printable character.</summary>
    private static readonly char[] ByteToChar = BuildByteTable();

    private static char[] BuildByteTable()
    {
        var table = new char[256];
        var printable = new bool[256];
        for (var b = '!'; b <= '~'; b++) printable[b] = true;
        for (var b = '¡'; b <= '¬'; b++) printable[b] = true;
        for (var b = '®'; b <= 'ÿ'; b++) printable[b] = true;
        var extra = 0;
        for (var b = 0; b < 256; b++) table[b] = printable[b] ? (char)b : (char)(256 + extra++);
        return table;
    }

    private static string ByteLevel(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return string.Create(bytes.Length, bytes, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++) span[i] = ByteToChar[source[i]];
        });
    }

    internal static (int[] Prefix, int[] Suffix) ParsePostProcessor(JsonElement post, Dictionary<string, int> vocab)
    {
        foreach (var step in Steps(post, "processors"))
        {
            switch (step.GetProperty("type").GetString())
            {
                case "TemplateProcessing":
                    var prefix = new List<int>();
                    var suffix = new List<int>();
                    var seenSequence = false;
                    foreach (var item in step.GetProperty("single").EnumerateArray())
                    {
                        if (item.TryGetProperty("Sequence", out _))
                        {
                            seenSequence = true;
                            continue;
                        }
                        var name = item.GetProperty("SpecialToken").GetProperty("id").GetString() ?? "";
                        var ids = step.GetProperty("special_tokens").TryGetProperty(name, out var special)
                            ? special.GetProperty("ids").EnumerateArray().Select(i => i.GetInt32())
                            : [vocab[name]];
                        (seenSequence ? suffix : prefix).AddRange(ids);
                    }
                    return ([.. prefix], [.. suffix]);
                case "RobertaProcessing":
                case "BertProcessing":
                    var cls = step.GetProperty("cls")[1].GetInt32();
                    var sep = step.GetProperty("sep")[1].GetInt32();
                    return ([cls], [sep]);
                case "ByteLevel":
                    break;
                case var other:
                    throw new InvalidDataException($"Unsupported post-processor '{other}'.");
            }
        }
        return ([], []);
    }
}
