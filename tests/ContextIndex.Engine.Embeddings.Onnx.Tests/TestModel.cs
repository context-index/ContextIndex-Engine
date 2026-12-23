// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>What the generated model does with the token states.</summary>
public enum TestGraph
{
    /// <summary>The state of a token is its row in a table: a text has the same vector alone and in a batch.</summary>
    Plain,

    /// <summary>The sum of the whole batch is added to every state, so a vector depends on the other texts.</summary>
    BatchDependent,

    /// <summary>The model also returns its own pooled vector, <c>sentence_embedding</c>.</summary>
    Pooled,

    /// <summary>
    /// The states of <see cref="Plain"/>, but the row of a token is looked up in a second table first. <see cref="SwitchDevice"/> replaces that
    /// table, so a test can let the inferences of an open session fail and work again.
    /// </summary>
    Switchable,
}

/// <summary>
/// A folder with a tiny model made here: a word-piece tokenizer with a few words and an ONNX graph that looks every token up in a table.
/// Nothing is downloaded, and every expected vector can be computed in the test.
/// </summary>
public sealed class TestModel : IDisposable
{
    public const int Dimensions = 4;
    public const string Id = "tiny";

    /// <summary>The name of the second table of <see cref="TestGraph.Switchable"/>: one row number per token.</summary>
    public const string RowsName = "rows";

    /// <summary>A word whose token is outside the table: the inference fails.</summary>
    public const string FailingWord = "broken";

    /// <summary>A word whose row is not a number.</summary>
    public const string NanWord = "nan";

    private static readonly string[] Words = ["[PAD]", "[UNK]", "[CLS]", "[SEP]", "red", "green", "blue", "query", "passage", ":", NanWord];

    /// <summary>The tokens the tables have a row for.</summary>
    public static int TokenCount => Words.Length;

    public TestModel(TestGraph graph = TestGraph.Plain, int seed = 1)
    {
        Root = Directory.CreateTempSubdirectory("ci-engine-onnx-").FullName;
        Folder = Directory.CreateDirectory(Path.Combine(Root, Id)).FullName;
        File.WriteAllText(Path.Combine(Folder, "tokenizer.json"), Tokenizer());
        WriteGraph("model.onnx", graph, seed);
    }

    public string Root { get; }

    public string Folder { get; }

    public FolderModelSource Source => new(Root);

    public static OnnxEmbeddingModel Definition { get; } = new()
    {
        Id = Id, Revision = "1", ModelDimensions = Dimensions, Pooling = EmbeddingPooling.Mean, MaxInputTokens = 32, ShorterDimensions = [2],
    };

    public void WriteGraph(string file, TestGraph graph, int seed = 1) =>
        File.WriteAllBytes(Path.Combine(Folder, file), Graph(graph, token => State(token, seed), Dimensions));

    /// <summary>A graph that gives every token this state, so every text has the vector <paramref name="state"/>.</summary>
    public void WriteFixedGraph(string file, float[] state) =>
        File.WriteAllBytes(Path.Combine(Folder, file), Graph(TestGraph.Plain, _ => state, state.Length));

    /// <summary>
    /// The plain graph without its table, for the memory: it names the bytes of the table in <paramref name="file"/>, which is a plain graph with them.
    /// </summary>
    public byte[] GraphWithoutWeights(string file = "model.onnx", int seed = 1)
    {
        var table = Table(token => State(token, seed));
        var offset = File.ReadAllBytes(Path.Combine(Folder, file)).AsSpan().IndexOf(table);
        return Graph(TestGraph.Plain, null, Dimensions,
        [
            .. External("location", file), .. External("offset", offset.ToString(CultureInfo.InvariantCulture)),
            .. External("length", table.Length.ToString(CultureInfo.InvariantCulture)), .. Number(14, 1),
        ]);

        static byte[] External(string key, string value) => Field(13, [.. Text(1, key), .. Text(2, value)]);
    }

    /// <summary>The state of a token of the plain graph.</summary>
    public static float[] State(int token, int seed = 1)
    {
        if (Words[token] == NanWord)
        {
            return [float.NaN, 0, 0, 0];
        }
        var random = new Random(seed * 1_000 + token);
        return [.. Enumerable.Range(0, Dimensions).Select(_ => (float)(random.NextDouble() * 2 - 1))];
    }

    /// <summary>The expected normalised mean vector of a text of known words.</summary>
    public static float[] Expected(string text)
    {
        int[] tokens = [2, .. text.Split(' ').Select(word => Array.IndexOf(Words, word)), 3];
        var sum = new double[Dimensions];
        foreach (var token in tokens)
        {
            var state = State(token);
            for (var i = 0; i < Dimensions; i++)
            {
                sum[i] += state[i];
            }
        }
        var norm = Math.Sqrt(sum.Sum(value => value * value));
        return [.. sum.Select(value => (float)(value / norm))];
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);

    private static string Tokenizer()
    {
        var vocabulary = Words.Select((word, id) => (word, id)).Append((word: FailingWord, id: 900)).ToDictionary(entry => entry.word, entry => entry.id);
        return $$"""
            {
              "added_tokens": [ { "id": 2, "content": "[CLS]", "special": true }, { "id": 3, "content": "[SEP]", "special": true } ],
              "normalizer": { "type": "BertNormalizer", "lowercase": true },
              "pre_tokenizer": { "type": "BertPreTokenizer" },
              "post_processor": { "type": "BertProcessing", "cls": ["[CLS]", 2], "sep": ["[SEP]", 3] },
              "model": { "type": "WordPiece", "unk_token": "[UNK]", "vocab": {{JsonSerializer.Serialize(vocabulary)}} }
            }
            """;
    }

    // The ONNX file format is a protocol buffer; only the few fields the graphs need are written here.
    private static byte[] Graph(TestGraph graph, Func<int, float[]> state, int dimensions) => Graph(graph, state, dimensions, null);

    /// <param name="graph">The kind of the graph.</param>
    /// <param name="state">The rows of the table; not needed with <paramref name="external"/>.</param>
    /// <param name="dimensions">The length of a row.</param>
    /// <param name="external">The fields that say where the table is; null: it is in the graph.</param>
    private static byte[] Graph(TestGraph graph, Func<int, float[]>? state, int dimensions, byte[]? external)
    {
        byte[] weights =
        [
            .. Number(1, Words.Length), .. Number(1, dimensions), .. Number(2, 1), .. Text(8, "table"), .. external ?? Field(9, Table(state!)),
        ];
        return Graph(graph, weights, dimensions);
    }

    private static byte[] Table(Func<int, float[]> state)
    {
        var table = new MemoryStream();
        for (var token = 0; token < Words.Length; token++)
        {
            foreach (var value in state(token))
            {
                table.Write(BitConverter.GetBytes(value));
            }
        }
        return table.ToArray();
    }

    private static byte[] Graph(TestGraph graph, byte[] weights, int dimensions)
    {
        byte[] rows =
        [
            .. Number(1, Words.Length), .. Number(2, 7), .. Text(8, RowsName),
            .. Field(9, [.. Enumerable.Range(0, Words.Length).SelectMany(row => BitConverter.GetBytes((long)row))]),
        ];
        var nodes = new List<byte[]>();
        var outputs = new List<byte[]> { Value("last_hidden_state", 1, "batch", "length", dimensions) };
        switch (graph)
        {
            case TestGraph.BatchDependent:
                nodes.Add(Node("Gather", ["table", "input_ids"], "states"));
                nodes.Add(Node("ReduceSum", ["states"], "sum"));
                nodes.Add(Node("Add", ["states", "sum"], "last_hidden_state"));
                break;
            case TestGraph.Pooled:
                nodes.Add(Node("Gather", ["table", "input_ids"], "last_hidden_state"));
                nodes.Add(Node("ReduceMean", ["last_hidden_state"], "sentence_embedding", Axis1(), KeepNoAxis()));
                outputs.Add(Value("sentence_embedding", 1, "batch", dimensions));
                break;
            case TestGraph.Switchable:
                nodes.Add(Node("Gather", [RowsName, "input_ids"], "row"));
                nodes.Add(Node("Gather", ["table", "row"], "last_hidden_state"));
                break;
            default:
                nodes.Add(Node("Gather", ["table", "input_ids"], "last_hidden_state"));
                break;
        }
        byte[] body =
        [
            .. nodes.SelectMany(node => Field(1, node)),
            .. Text(2, "tiny"),
            .. Field(5, weights),
            .. graph == TestGraph.Switchable ? Field(5, rows) : [],
            .. Field(11, Value("input_ids", 7, "batch", "length")),
            .. Field(11, Value("attention_mask", 7, "batch", "length")),
            .. outputs.SelectMany(output => Field(12, output)),
        ];
        return [.. Number(1, 7), .. Field(7, body), .. Field(8, [.. Text(1, ""), .. Number(2, 13)])];
    }

    private static byte[] Node(string type, string[] inputs, string output, params byte[][] attributes) =>
        [.. inputs.SelectMany(input => Text(1, input)), .. Text(2, output), .. Text(4, type), .. attributes.SelectMany(a => Field(5, a))];

    private static byte[] Axis1() => [.. Text(1, "axes"), .. Number(8, 1), .. Number(20, 7)];

    private static byte[] KeepNoAxis() => [.. Text(1, "keepdims"), .. Number(3, 0), .. Number(20, 2)];

    private static byte[] Value(string name, int elementType, params object[] shape)
    {
        var dimensions = shape.SelectMany(size => Field(1, size is int fixedSize ? Number(1, fixedSize) : Text(2, (string)size)));
        return [.. Text(1, name), .. Field(2, Field(1, [.. Number(1, elementType), .. Field(2, [.. dimensions])]))];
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

/// <summary>A clock the test moves; its timers run in <see cref="Advance"/>.</summary>
public sealed class ManualTime : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private TimeSpan _now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _now.Ticks;

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, () => callback(state));
        timer.Change(dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan time)
    {
        _now += time;
        foreach (var timer in _timers.Where(timer => timer.Due <= _now).ToArray())
        {
            timer.Due = null;
            timer.Run();
        }
    }

    private sealed class ManualTimer(ManualTime time, Action run) : ITimer
    {
        public TimeSpan? Due { get; set; }

        public Action Run => run;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : time._now + dueTime;
            return true;
        }

        public void Dispose() => Due = null;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
