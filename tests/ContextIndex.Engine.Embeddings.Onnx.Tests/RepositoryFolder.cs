// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>Writes the few parts of an ONNX file (a protocol buffer) the tests of the reader need, valid ones and others.</summary>
internal static class OnnxBytes
{
    public const int Float = 1;
    public const int Int32 = 6;
    public const int Int64 = 7;
    public const int Float16 = 10;

    public static byte[] Model(byte[] graph, params byte[][] more) =>
        [.. Number(1, 7), .. Field(7, graph), .. Field(8, [.. Text(1, ""), .. Number(2, 13)]), .. more.SelectMany(part => part)];

    /// <summary>A graph with the usual inputs, <c>last_hidden_state</c> with 4 values per token, and whatever else is given.</summary>
    public static byte[] Usual(params byte[][] parts) => Graph([Input("input_ids"), Input("attention_mask"), States(), .. parts]);

    public static byte[] Graph(params byte[][] parts) => [.. parts.SelectMany(part => part)];

    public static byte[] Input(string name, int type = Int64, params object[] shape) => Field(11, Value(name, type, shape.Length == 0 ? ["batch", "length"] : shape));

    public static byte[] Output(string name, int type, params object[] shape) => Field(12, Value(name, type, shape));

    public static byte[] States(object? dimensions = null, int type = Float) => Output("last_hidden_state", type, "batch", "length", dimensions ?? 4);

    public static byte[] Sentence(object? dimensions = null) => Output("sentence_embedding", Float, "batch", dimensions ?? 4);

    public static byte[] Node(string type, string domain = "", params byte[][] attributes) => Field(1, NodeBody(type, domain, attributes));

    public static byte[] NodeBody(string type, string domain = "", params byte[][] attributes) =>
        [.. Text(1, "x"), .. Text(2, "y"), .. Text(4, type), .. attributes.SelectMany(attribute => Field(5, attribute)), .. Text(7, domain)];

    public static byte[] GraphAttribute(byte[] graph) => [.. Text(1, "then_branch"), .. Field(6, graph), .. Number(20, 5)];

    public static byte[] Function(string domain, string name, params byte[][] nodes) =>
        Field(25, [.. Text(1, name), .. nodes.SelectMany(node => Field(7, node)), .. Text(10, domain)]);

    public static byte[] Weights(string name, int type = Float, params long[] sizes) => Field(5, Tensor(name, type, sizes));

    public static byte[] Tensor(string name, int type, long[] sizes, params byte[][] more) =>
        [.. sizes.SelectMany(size => Number(1, size)), .. Number(2, type), .. Text(8, name), .. more.SelectMany(part => part)];

    /// <summary>A tensor whose values are in another file.</summary>
    public static byte[] External(string location, string name = "w", params long[] sizes) =>
        Tensor(name, Float, sizes, Entry("location", location), Number(14, 1));

    public static byte[] Entry(string key, string value) => Field(13, [.. Text(1, key), .. Text(2, value)]);

    public static byte[] Value(string name, int type, params object[] shape) =>
        [.. Text(1, name), .. Field(2, Field(1, [.. Number(1, type), .. Field(2, [.. shape.SelectMany(size => Field(1, size is int n ? Number(1, n) : Text(2, (string)size)))])]))];

    public static byte[] Text(int field, string value) => Field(field, Encoding.UTF8.GetBytes(value));

    public static byte[] Field(int field, byte[] content) => [.. Varint((ulong)field << 3 | 2), .. Varint((ulong)content.Length), .. content];

    public static byte[] Number(int field, long value) => [.. Varint((ulong)field << 3), .. Varint((ulong)value)];

    public static byte[] Varint(ulong value)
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

/// <summary>A folder with the files of a repository in the layout of Sentence Transformers. A test changes or deletes some of them.</summary>
internal sealed class RepositoryFolder : IDisposable
{
    private const string Transformer = """{ "idx": 0, "name": "0", "path": "", "type": "sentence_transformers.models.Transformer" }""";

    public RepositoryFolder()
    {
        using var model = new TestModel();
        File.Copy(System.IO.Path.Combine(model.Folder, "tokenizer.json"), PathOf("tokenizer.json"));
        Write("model.onnx", OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Weights("w", OnnxBytes.Float, 8, 4))));
        Write("config.json", """{ "model_type": "bert", "hidden_size": 4, "max_position_embeddings": 512 }""");
        Modules(Module("Pooling", "1_Pooling"), Module("Normalize", "2_Normalize"));
        Write("sentence_bert_config.json", """{ "max_seq_length": 256, "do_lower_case": false }""");
        Write("config_sentence_transformers.json", """{ "prompts": { "query": "query: ", "passage": "passage: " }, "default_prompt_name": null }""");
        Write("tokenizer_config.json", """{ "model_max_length": 512 }""");
        Pooling("\"pooling_mode_cls_token\": false, \"pooling_mode_mean_tokens\": true, \"pooling_mode_max_tokens\": false");
    }

    /// <summary>A folder of its own above the repository, so that a test can see what is read from outside.</summary>
    public string Parent { get; } = Directory.CreateTempSubdirectory("ci-engine-reader-").FullName;

    public string Path => Directory.CreateDirectory(System.IO.Path.Combine(Parent, "repository")).FullName;

    public string PathOf(string name) => System.IO.Path.Combine(Path, name);

    public void Write(string name, string text) => Write(name, Encoding.UTF8.GetBytes(text));

    public void Write(string name, byte[] bytes)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathOf(name))!);
        File.WriteAllBytes(PathOf(name), bytes);
    }

    public void Graph(params byte[][] parts) => Write("model.onnx", OnnxBytes.Model(OnnxBytes.Usual(parts)));

    public void Pooling(string settings) => Write("1_Pooling/config.json", $$"""{ "word_embedding_dimension": 4, {{settings}} }""");

    public void Modules(params string[] modules) => Write("modules.json", $"[ {string.Join(", ", modules.Prepend(Transformer))} ]");

    public static string Module(string type, string path) => $$"""{ "path": "{{path}}", "type": "sentence_transformers.models.{{type}}" }""";

    /// <summary>Only the graph and the tokenizer stay.</summary>
    public void DeleteSettings()
    {
        foreach (var file in Directory.EnumerateFiles(Path, "*.json", SearchOption.AllDirectories).Where(file => System.IO.Path.GetFileName(file) != "tokenizer.json"))
        {
            File.Delete(file);
        }
    }

    public Task<EmbeddingModelReading> ReadAsync(EmbeddingModelReaderOptions? options = null) =>
        EmbeddingModelReader.ReadAsync(Path, "own", "r1", options, TestContext.Current.CancellationToken);

    public void Dispose() => Directory.Delete(Parent, recursive: true);
}
