// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// Repositories are written by strangers: every damaged or hostile file ends in an answer or in an error with a code, soon and with little memory.
/// </summary>
[Collection(nameof(Robustness))]
public sealed class EmbeddingModelReaderRobustnessTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly RepositoryFolder _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private Task ReadAsync(CancellationToken cancellationToken) => EmbeddingModelReader.ReadAsync(_files.Path, "own", "r1", cancellationToken: cancellationToken);

    /// <summary>One hostile file: refused with this reason, in a few seconds, with less than this memory.</summary>
    private async Task AssertRefusedAsync(string name, string reason, int maxMegabytes = 100)
    {
        var result = await HostileInput.MeasureAsync($"onnx reader, {name}", ReadAsync, Limit);
        var exception = Assert.IsType<EmbeddingException>(result.Failure);
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, exception.ErrorCode);
        Assert.Contains($"({reason})", exception.Message, StringComparison.Ordinal);
        Assert.InRange(result.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(20));
        Assert.InRange(result.AllocatedBytes, 0, maxMegabytes * 1024L * 1024);
    }

    [Theory]
    [InlineData("model.onnx", 800)]
    [InlineData("config.json", 200)]
    [InlineData("modules.json", 400)]
    [InlineData("1_Pooling/config.json", 300)]
    [InlineData("sentence_bert_config.json", 100)]
    [InlineData("config_sentence_transformers.json", 200)]
    [InlineData("tokenizer_config.json", 100)]
    [InlineData("tokenizer.json", 400)]
    public Task Damaged_files_have_a_code(string name, int rounds)
    {
        var path = _files.PathOf(name);
        _files.Graph(
            OnnxBytes.Weights("w", OnnxBytes.Float, 8, 4), OnnxBytes.Field(5, OnnxBytes.External("model.data")),
            OnnxBytes.Node("If", "", OnnxBytes.GraphAttribute(OnnxBytes.Field(1, OnnxBytes.NodeBody("Add")))));
        return HostileInput.ReadAllAsync(
            $"onnx reader, damaged {name}", HostileInput.Damaged(File.ReadAllBytes(path), HostileInput.Rounds(rounds)),
            async (bytes, token) =>
            {
                await File.WriteAllBytesAsync(path, bytes, token);
                await ReadAsync(token);
            },
            exception => exception is EmbeddingException, Limit);
    }

    [Theory]
    [InlineData("no graph")]
    [InlineData("a length behind the end")]
    [InlineData("a length behind the end of its part")]
    [InlineData("a negative length")]
    [InlineData("a number without an end")]
    [InlineData("a group")]
    [InlineData("a negative size")]
    [InlineData("a long name")]
    [InlineData("external without a file")]
    [InlineData("parts of one tensor")]
    [InlineData("too many inputs")]
    [InlineData("too many dimensions")]
    public Task Malformed_graphs_are_refused(string shape)
    {
        byte[] unfinished = [.. Enumerable.Repeat<byte>(0xFF, 11)];
        _files.Write("model.onnx", shape switch
        {
            "no graph" => OnnxBytes.Number(1, 7),
            "a length behind the end" => [.. OnnxBytes.Varint(7 << 3 | 2), .. OnnxBytes.Varint(1_000_000), 1],
            "a length behind the end of its part" =>
                [.. OnnxBytes.Field(7, [.. OnnxBytes.Varint(5 << 3 | 2), .. OnnxBytes.Varint(100)]), .. OnnxBytes.Text(6, new string('x', 200))],
            "a negative length" => [.. OnnxBytes.Varint(7 << 3 | 2), .. OnnxBytes.Varint(ulong.MaxValue)],
            "a number without an end" => [.. OnnxBytes.Varint(1 << 3), .. unfinished],
            "a group" => [.. OnnxBytes.Model(OnnxBytes.Usual()), .. OnnxBytes.Varint(9 << 3 | 3)],
            "a negative size" => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Weights("w", 1, -1))),
            "a long name" => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Weights(new string('w', 2_000)))),
            "external without a file" => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Field(5, OnnxBytes.Tensor("w", 1, [1], OnnxBytes.Number(14, 1))))),
            // A reader that merges the two parts would find the file.
            "parts of one tensor" => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Node("Constant", "",
                [.. OnnxBytes.Field(5, OnnxBytes.Number(14, 1)), .. OnnxBytes.Field(5, OnnxBytes.Entry("location", "data"))]))),
            "too many inputs" => OnnxBytes.Model(OnnxBytes.Usual([.. Enumerable.Range(0, 5_000).Select(i => OnnxBytes.Input($"past_key_values.{i}"))])),
            _ => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Input("x", 7, [.. Enumerable.Repeat<object>("n", 40)]))),
        });
        return AssertRefusedAsync(shape, "model");
    }

    /// <summary>Every level is a call on the stack, which cannot be caught when it overflows.</summary>
    [Theory]
    [InlineData(17)]
    [InlineData(2_000)]
    public Task Graphs_in_graphs_have_a_limit(int depth)
    {
        byte[] graph = [];
        for (var i = 0; i < depth; i++)
        {
            graph = OnnxBytes.Node("If", "", OnnxBytes.GraphAttribute(graph));
        }
        _files.Graph(graph);
        return AssertRefusedAsync($"{depth} graphs in graphs", "model");
    }

    [Fact]
    public async Task Sixteen_graphs_in_graphs_are_read()
    {
        byte[] graph = [];
        for (var i = 0; i < 16; i++)
        {
            graph = OnnxBytes.Node("If", "", OnnxBytes.GraphAttribute(graph));
        }
        _files.Graph(graph);
        Assert.NotNull((await _files.ReadAsync()).Model);
    }

    [Theory]
    [InlineData("fields")]
    [InlineData("nodes")]
    [InlineData("names")]
    [InlineData("types")]
    public Task Endless_graphs_have_a_limit(string content)
    {
        byte[] Many(int count, Func<int, byte[]> part)
        {
            var bytes = new MemoryStream();
            for (var i = 0; i < count; i++)
            {
                bytes.Write(part(i));
            }
            return bytes.ToArray();
        }
        _files.Graph(content switch
        {
            "fields" => Many(12_000_000, _ => [0x48, 0]),
            "nodes" => Many(12_000_000, _ => [0x0A, 0]),
            "names" => Many(40_000, i => OnnxBytes.Weights(i + new string('w', 900))),
            _ => Many(3_000_000, i => OnnxBytes.Field(5, OnnxBytes.Number(2, i))),
        });
        return AssertRefusedAsync($"endless {content}", "model");
    }

    /// <summary>A graph can have gigabytes of weights in it.</summary>
    [Fact]
    public async Task Weights_are_not_loaded()
    {
        const int Size = 200 * 1024 * 1024;
        byte[] head = [.. OnnxBytes.Number(1, Size / 4), .. OnnxBytes.Number(2, 1), .. OnnxBytes.Varint(9 << 3 | 2), .. OnnxBytes.Varint(Size)];
        var usual = OnnxBytes.Usual();
        byte[] tensor = [.. OnnxBytes.Varint(5 << 3 | 2), .. OnnxBytes.Varint((ulong)(head.Length + Size)), .. head];
        await using (var file = File.Create(_files.PathOf("model.onnx")))
        {
            await file.WriteAsync((byte[])[.. OnnxBytes.Varint(7 << 3 | 2), .. OnnxBytes.Varint((ulong)(usual.Length + tensor.Length + Size)), .. usual, .. tensor], Ct);
            file.SetLength(file.Position + Size);
        }
        var result = await HostileInput.MeasureAsync("onnx reader, 200 MB of weights", ReadAsync, Limit);
        Assert.Null(result.Failure);
        Assert.InRange(result.AllocatedBytes, 0, 10 * 1024 * 1024);
    }

    [Theory]
    [InlineData("config.json", "config.json")]
    [InlineData("modules.json", "modules.json")]
    [InlineData("1_Pooling/config.json", "config.json of a module")]
    [InlineData("sentence_bert_config.json", "sentence_bert_config.json")]
    [InlineData("config_sentence_transformers.json", "config_sentence_transformers.json")]
    [InlineData("tokenizer_config.json", "tokenizer_config.json")]
    public async Task Settings_that_are_too_large_too_deep_or_of_another_kind_are_refused(string file, string reason)
    {
        _files.Write(file, "{ \"a\": \"" + new string('x', file == "tokenizer_config.json" ? 8_000_000 : 1_000_000) + "\" }");
        await AssertRefusedAsync($"large {file}", reason, maxMegabytes: 20);
        _files.Write(file, HostileInput.Repeat("[", 900_000));
        await AssertRefusedAsync($"deep {file}", reason);
        _files.Write(file, "7");
        await AssertRefusedAsync($"number in {file}", reason);
    }

    [Fact]
    public async Task Half_a_character_is_refused()
    {
        _files.Write("config_sentence_transformers.json", """{ "prompts": { "query": "\ud800" } }""");
        await AssertRefusedAsync("half a character", "text");
    }

    [Theory]
    [InlineData("../other")]
    [InlineData("..")]
    [InlineData("/etc")]
    [InlineData("C:\\\\Windows")]
    [InlineData("a/b")]
    [InlineData("")]
    [InlineData("con")]
    public async Task A_module_outside_the_folder_is_refused(string path)
    {
        // There is a file where the path leads, so that it would be read.
        _files.Write("../other/config.json", """{ "pooling_mode": "cls" }""");
        _files.Modules(RepositoryFolder.Module("Pooling", path));
        await AssertRefusedAsync($"module in {path}", "modules.json");
    }

    [Fact]
    public async Task A_link_instead_of_the_folder_of_a_module_is_refused()
    {
        Directory.Move(_files.PathOf("1_Pooling"), _files.PathOf("elsewhere"));
        try
        {
            Directory.CreateSymbolicLink(_files.PathOf("1_Pooling"), _files.PathOf("elsewhere"));
        }
        catch (Exception exception) when (OperatingSystem.IsWindows() && exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This account may not create links.");
        }
        await AssertRefusedAsync("link", "config.json of a module");
    }

    [Fact]
    public async Task A_tokenizer_that_is_too_large_blocks()
    {
        await using (var file = File.Create(_files.PathOf("tokenizer.json")))
        {
            file.SetLength(65L * 1024 * 1024);
        }
        Assert.Contains(new EmbeddingModelFinding(EmbeddingModelAspect.Tokenizer, EmbeddingFindingLevel.Blocked, "The file is too large."), (await _files.ReadAsync()).Findings);
        foreach (var text in new[]
        {
            "{ \"model\": { \"type\": \"BPE\", \"vocab\": {}, \"merges\": [" + HostileInput.Repeat("1,", 4_000_000) + "1] } }",
            "{ \"model\": { \"type\": \"BPE\", \"vocab\": {}, \"merges\": [] }, \"added_tokens\": [" + HostileInput.Repeat("1,", 200_000) + "1] }",
        })
        {
            _files.Write("tokenizer.json", text);
            Assert.Contains(new EmbeddingModelFinding(EmbeddingModelAspect.Tokenizer, EmbeddingFindingLevel.Blocked, "The vocabulary is too large."), (await _files.ReadAsync()).Findings);
        }
    }

    [Fact]
    public void A_graph_that_is_being_read_can_be_cancelled() =>
        Assert.Throws<OperationCanceledException>(() => OnnxGraphFile.Read(_files.PathOf("model.onnx"), new CancellationToken(canceled: true)));
}
