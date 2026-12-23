// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EmbeddingReferenceData;

/// <summary>The four tokenizer files, with small vocabularies learned from <see cref="Corpus"/>.</summary>
internal static class Tokenizers
{
    private const string Qwen =
        @"(?i:'s|'t|'re|'ve|'m|'ll|'d)|[^\r\n\p{L}\p{N}]?\p{L}+|\p{N}| ?[^\s\p{L}\p{N}]+[\r\n]*|\s*[\r\n]+|\s+(?!\S)|\s+";

    private static readonly string[] Corpus =
    [
        "The order is shipped after the payment is confirmed. Orders that are not paid are cancelled after thirty days.",
        "How is an order placed? The customer places the order and the shop confirms the order.",
        "Die Bestellung wird nach der Zahlung versendet. Bestellungen ohne Zahlung werden nach dreißig Tagen storniert; die Rückgabe ist möglich.",
        "La commande est expédiée après le paiement. Les commandes non payées sont annulées après trente jours.",
        "Заказ отправляется после оплаты. Заказы без оплаты отменяются через тридцать дней.",
        "Η παραγγελία αποστέλλεται μετά την πληρωμή. Οι παραγγελίες χωρίς πληρωμή ακυρώνονται.",
        "تشحن الطلبات بعد تأكيد الدفع. تلغى الطلبات غير المدفوعة بعد ثلاثين يوما.",
        "订单在付款后发货。未付款的订单在三十天后取消。",
        "SELECT o.id, o.total FROM orders o WHERE o.total > 100 ORDER BY o.total DESC; public int Total(int order) { return order; }",
    ];

    public static object WordPiece()
    {
        var text = string.Concat(string.Join(' ', Corpus).ToLowerInvariant().Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
        var words = Regex.Matches(text, @"[\u4E00-\u9FFF]|[^\W\u4E00-\u9FFF]+|[^\w\s]").Select(match => match.Value).ToList();
        var pieces = words.SelectMany(Symbols).Distinct().Order(StringComparer.Ordinal).Concat(Learn(words, 220).Pieces).Distinct().ToList();
        string[] special = ["[PAD]", "[UNK]", "[CLS]", "[SEP]", "[MASK]"];
        List<string> vocabulary =
        [
            .. special,
            .. pieces.Where(piece => words.Any(word => word.StartsWith(piece, StringComparison.Ordinal))),
            .. pieces.Where(piece => words.Any(word => word.IndexOf(piece, 1, StringComparison.Ordinal) > 0)).Select(piece => "##" + piece),
        ];
        return new
        {
            version = "1.0",
            added_tokens = Added(0, special),
            normalizer = new { type = "BertNormalizer", clean_text = true, handle_chinese_chars = true, strip_accents = (bool?)null, lowercase = true },
            pre_tokenizer = new { type = "BertPreTokenizer" },
            post_processor = Template([("[CLS]", 2)], [("[SEP]", 3)]),
            model = new
            {
                type = "WordPiece", unk_token = "[UNK]", continuing_subword_prefix = "##", max_input_chars_per_word = 100, vocab = Numbered(vocabulary),
            },
        };
    }

    public static object ByteLevelBpe()
    {
        // Every byte has a printable character, as in GPT-2.
        var characters = new char[256];
        var next = 256;
        for (var value = 0; value < 256; value++)
        {
            characters[value] = value is (>= 33 and <= 126) or (>= 161 and <= 172) or >= 174 ? (char)value : (char)next++;
        }
        var words = Corpus.SelectMany(text => Regex.Matches(text, Qwen))
            .Select(match => string.Concat(Encoding.UTF8.GetBytes(match.Value).Select(value => characters[value]))).ToList();
        var (pieces, merges) = Learn(words, 260);
        List<string> vocabulary = [.. characters.Select(character => character.ToString()), .. pieces];
        var end = vocabulary.Count;
        return new
        {
            version = "1.0",
            added_tokens = Added(end, "<|endoftext|>", "<|im_start|>"),
            normalizer = new { type = "NFC" },
            pre_tokenizer = new
            {
                type = "Sequence",
                pretokenizers = new object[]
                {
                    new { type = "Split", pattern = new { Regex = Qwen }, behavior = "Isolated", invert = false },
                    new { type = "ByteLevel", add_prefix_space = false, trim_offsets = false, use_regex = false },
                },
            },
            post_processor = Template([], [("<|endoftext|>", end)]),
            model = new { type = "BPE", unk_token = (string?)null, fuse_unk = false, byte_fallback = false, vocab = Numbered(vocabulary), merges },
        };
    }

    public static object SentencePieceBpe()
    {
        var words = MetaspaceWords();
        var (pieces, merges) = Learn(words, 260);
        string[] special = ["<pad>", "<eos>", "<bos>", "<unk>", "<mask>"];
        List<string> vocabulary =
        [
            .. special, "\n\n", "\t",
            .. Enumerable.Range(0, 256).Select(value => $"<0x{value:X2}>"),
            .. words.SelectMany(Symbols).Distinct().Order(StringComparer.Ordinal), .. pieces,
        ];
        return new
        {
            version = "1.0",
            added_tokens = (object[])[.. Added(0, special), .. Added(special.Length, special: false, "\n\n", "\t")],
            normalizer = new { type = "Replace", pattern = new { String = " " }, content = "▁" },
            pre_tokenizer = new { type = "Split", pattern = new { String = " " }, behavior = "MergedWithPrevious", invert = false },
            post_processor = Template([("<bos>", 2)], [("<eos>", 1)]),
            model = new { type = "BPE", unk_token = "<unk>", fuse_unk = true, byte_fallback = true, vocab = Numbered(vocabulary), merges },
        };
    }

    public static object Unigram()
    {
        var words = MetaspaceWords();
        var pieces = Learn(words, 260).Pieces;
        var letters = words.SelectMany(Symbols).Distinct().Order(StringComparer.Ordinal).ToList();
        List<(string Piece, double Score)> vocabulary =
        [
            ("<s>", 0), ("<pad>", 0), ("</s>", 0), ("<unk>", 0),
            .. pieces.Select((piece, rank) => (piece, Math.Round(-3 - 0.0173 * rank, 4))),
            .. letters.Select((letter, rank) => (letter, Math.Round(-8 - 0.0091 * rank, 4))),
            ("<mask>", 0),
        ];
        return new
        {
            version = "1.0",
            added_tokens = (object[])
            [
                .. Added(0, "<s>", "<pad>", "</s>", "<unk>"),
                new { id = vocabulary.Count - 1, content = "<mask>", single_word = false, lstrip = true, rstrip = false, normalized = false, special = true },
            ],
            normalizer = new
            {
                type = "Sequence",
                normalizers = new object[]
                {
                    new { type = "Precompiled", precompiled_charsmap = Convert.ToBase64String(CharacterTable.Build()) },
                    new { type = "Replace", pattern = new { Regex = " {2,}" }, content = " " },
                },
            },
            pre_tokenizer = new { type = "Metaspace", replacement = "▁", prepend_scheme = "always", split = true },
            post_processor = Template([("<s>", 0)], [("</s>", 2)]),
            model = new { type = "Unigram", unk_id = 3, byte_fallback = false, vocab = vocabulary.Select(entry => new object[] { entry.Piece, entry.Score }) },
        };
    }

    private static List<string> MetaspaceWords() =>
        [.. Corpus.SelectMany(text => text.Split(' ')).Select(word => "▁" + word)];

    /// <summary>Byte pair encoding: joins the most frequent pair until <paramref name="count"/> pieces exist or no pair occurs twice.</summary>
    private static (List<string> Pieces, List<string[]> Merges) Learn(IEnumerable<string> words, int count)
    {
        var symbols = words.Select(word => Symbols(word).ToList()).ToList();
        var pieces = new List<string>();
        var merges = new List<string[]>();
        while (pieces.Count < count)
        {
            var best = symbols.SelectMany(word => word.Zip(word.Skip(1)))
                .GroupBy(pair => pair)
                .Where(group => group.Count() > 1)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key.First, StringComparer.Ordinal).ThenBy(group => group.Key.Second, StringComparer.Ordinal)
                .Select(group => ((string First, string Second)?)group.Key)
                .FirstOrDefault();
            if (best is not var (first, second))
            {
                break;
            }
            foreach (var word in symbols)
            {
                for (var i = 0; i + 1 < word.Count; i++)
                {
                    if (word[i] == first && word[i + 1] == second)
                    {
                        word[i] = first + second;
                        word.RemoveAt(i + 1);
                    }
                }
            }
            merges.Add([first, second]);
            if (!pieces.Contains(first + second))
            {
                pieces.Add(first + second);
            }
        }
        return (pieces, merges);
    }

    private static IEnumerable<string> Symbols(string word) => word.EnumerateRunes().Select(rune => rune.ToString());

    private static Dictionary<string, int> Numbered(List<string> vocabulary) =>
        vocabulary.Select((piece, id) => (piece, id)).ToDictionary(entry => entry.piece, entry => entry.id);

    private static object[] Added(int first, params string[] tokens) => Added(first, special: true, tokens);

    private static object[] Added(int first, bool special, params string[] tokens) =>
        [.. tokens.Select((content, i) => new { id = first + i, content, single_word = false, lstrip = false, rstrip = false, normalized = false, special })];

    private static object Template((string Token, int Id)[] before, (string Token, int Id)[] after)
    {
        static object Special((string Token, int Id) token) => new { SpecialToken = new { id = token.Token, type_id = 0 } };
        return new
        {
            type = "TemplateProcessing",
            single = (object[])[.. before.Select(Special), new { Sequence = new { id = "A", type_id = 0 } }, .. after.Select(Special)],
            special_tokens = before.Concat(after).ToDictionary(
                token => token.Token, token => new { id = token.Token, ids = new[] { token.Id }, tokens = new[] { token.Token } }),
        };
    }
}

/// <summary>
/// The table of characters of a SentencePiece tokenizer (<c>precompiled_charsmap</c>): the size of a double-array trie, the trie over UTF-8
/// bytes, and the replacements, each ending with a zero byte.
/// </summary>
internal static class CharacterTable
{
    private sealed class Node
    {
        public SortedDictionary<byte, Node> Children { get; } = [];

        public int? Value { get; set; }
    }

    public static byte[] Build()
    {
        var map = new Dictionary<string, string>
        {
            ["\t"] = " ", ["\n"] = " ", ["\r"] = " ", ["\u00A0"] = " ", ["\u3000"] = " ", ["\u200B"] = "",
            ["ﬁ"] = "fi", ["ﬂ"] = "fl", ["™"] = "TM", ["½"] = "1/2", ["…"] = "...", ["。"] = ".", ["e\u0301"] = "é", ["a\u0300"] = "à",
        };
        for (var c = '！'; c <= '～'; c++)
        {
            map[c.ToString()] = ((char)(c - '！' + '!')).ToString();
        }

        var pool = new List<byte>();
        var root = new Node();
        foreach (var (from, to) in map)
        {
            var node = root;
            foreach (var value in Encoding.UTF8.GetBytes(from))
            {
                node = node.Children.TryGetValue(value, out var child) ? child : node.Children[value] = new Node();
            }
            node.Value = pool.Count;
            pool.AddRange(Encoding.UTF8.GetBytes(to));
            pool.Add(0);
        }

        // A node has a base; its child for byte b is the unit at base ^ b, its value the unit at the base itself.
        var units = new Dictionary<int, uint>();
        var bases = new HashSet<int>();
        void Place(Node node, int position, uint label)
        {
            var start = 1;
            while (bases.Contains(start) || start == position || units.ContainsKey(start)
                || node.Children.Keys.Any(value => (start ^ value) == position || (start ^ value) == 0 || units.ContainsKey(start ^ value)))
            {
                start++;
            }
            bases.Add(start);
            units[position] = label | (node.Value is null ? 0 : 1u << 8) | ((uint)(position ^ start) << 10);
            units[start] = node.Value is { } value ? 1u << 31 | (uint)value : 0;
            foreach (var key in node.Children.Keys)
            {
                units[start ^ key] = 0;
            }
            foreach (var (key, child) in node.Children)
            {
                Place(child, start ^ key, key);
            }
        }
        Place(root, 0, 0);

        var size = (units.Keys.Max() / 256 + 1) * 256;
        return
        [
            .. BitConverter.GetBytes(size * 4),
            .. Enumerable.Range(0, size).SelectMany(position => BitConverter.GetBytes(units.GetValueOrDefault(position))),
            .. pool,
        ];
    }
}

/// <summary>
/// The model. A token has a row in a table; the state of a token is its row plus the mean of the rows of the text, so that also the first
/// and the last token depend on the text. <c>sentence_embedding</c> is that mean times a matrix, as in a model with a dense layer.
/// </summary>
internal static class Model
{
    public const int Dimensions = 8;

    public static byte[] Build(int tokens)
    {
        // Multiples of 1/64: their sums are exact in every order.
        var random = new Random(20261223);
        byte[] Values(int count) => [.. Enumerable.Range(0, count).SelectMany(_ => BitConverter.GetBytes(random.Next(-64, 65) / 64f))];
        byte[] body =
        [
            .. Node("Gather", ["table", "input_ids"], "rows"),
            .. Node("Cast", ["attention_mask"], "mask", [.. Text(1, "to"), .. Number(3, 1), .. Number(20, 2)]),
            .. Node("Unsqueeze", ["mask", "axis2"], "real"),
            .. Node("Mul", ["rows", "real"], "kept"),
            .. Node("ReduceSum", ["kept", "axis1"], "sum"),
            .. Node("ReduceSum", ["real", "axis1"], "count"),
            .. Node("Div", ["sum", "count"], "mean"),
            .. Node("Add", ["rows", "mean"], "last_hidden_state"),
            .. Node("Squeeze", ["mean", "axis1"], "flat"),
            .. Node("MatMul", ["flat", "dense"], "sentence_embedding"),
            .. Text(2, "reference"),
            .. Tensor("table", 1, Values(tokens * Dimensions), tokens, Dimensions),
            .. Tensor("dense", 1, Values(Dimensions * Dimensions), Dimensions, Dimensions),
            .. Tensor("axis1", 7, BitConverter.GetBytes(1L), 1),
            .. Tensor("axis2", 7, BitConverter.GetBytes(2L), 1),
            .. Field(11, Value("input_ids", 7, "batch", "length")),
            .. Field(11, Value("attention_mask", 7, "batch", "length")),
            .. Field(12, Value("last_hidden_state", 1, "batch", "length", Dimensions)),
            .. Field(12, Value("sentence_embedding", 1, "batch", Dimensions)),
        ];
        return [.. Number(1, 7), .. Field(7, body), .. Field(8, [.. Text(1, ""), .. Number(2, 13)])];
    }

    // The ONNX file format is a protocol buffer; these are the few fields the graph needs.
    private static byte[] Node(string type, string[] inputs, string output, byte[]? attribute = null) =>
        Field(1, [.. inputs.SelectMany(input => Text(1, input)), .. Text(2, output), .. Text(4, type), .. attribute is null ? [] : Field(5, attribute)]);

    private static byte[] Tensor(string name, int type, byte[] data, params int[] shape) =>
        Field(5, [.. shape.SelectMany(size => Number(1, size)), .. Number(2, type), .. Text(8, name), .. Field(9, data)]);

    private static byte[] Value(string name, int type, params object[] shape)
    {
        var dimensions = shape.SelectMany(size => Field(1, size is int fixedSize ? Number(1, fixedSize) : Text(2, (string)size)));
        return [.. Text(1, name), .. Field(2, Field(1, [.. Number(1, type), .. Field(2, [.. dimensions])]))];
    }

    private static byte[] Text(int field, string value) => Field(field, Encoding.UTF8.GetBytes(value));

    private static byte[] Field(int field, byte[] content) => [.. Varint(field << 3 | 2), .. Varint(content.Length), .. content];

    private static byte[] Number(int field, long value) => [.. Varint(field << 3), .. Varint(value)];

    private static byte[] Varint(long value)
    {
        var bytes = new List<byte>();
        for (; value > 127; value >>= 7)
        {
            bytes.Add((byte)(value & 127 | 128));
        }
        bytes.Add((byte)value);
        return [.. bytes];
    }
}
