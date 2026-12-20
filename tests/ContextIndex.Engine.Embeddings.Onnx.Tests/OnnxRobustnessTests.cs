// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Embeddings.Onnx.Tokenizers;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// Damaged model files. The ONNX runtime is native code in the process of the host: a crash there ends the test process, so that the whole run
/// fails.
/// </summary>
[RequiresNative(NativeRuntimeTests.Package)]
[Collection(nameof(Robustness))]
public sealed class OnnxRobustnessTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    private readonly TestModel _files = new();

    public void Dispose() => _files.Dispose();

    private async Task EmbedAsync(CancellationToken cancellationToken)
    {
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source);
        await provider.EmbedAsync(["red green", "blue", new string('x', 10_000), "\uD800", "a\0b", ""], EmbeddingPurpose.Passage, cancellationToken);
    }

    [Theory]
    [InlineData("model.onnx", 150)]
    [InlineData("tokenizer.json", 300)]
    public Task Damaged_files_have_a_code(string name, int rounds)
    {
        var path = Path.Combine(_files.Folder, name);
        return HostileInput.ReadAllAsync(
            $"onnx, damaged {name}", HostileInput.Damaged(File.ReadAllBytes(path), HostileInput.Rounds(rounds)),
            async (bytes, token) =>
            {
                await File.WriteAllBytesAsync(path, bytes, token);
                await EmbedAsync(token);
            },
            exception => exception is EmbeddingException, Limit);
    }

    [Theory]
    [InlineData("deep")]
    [InlineData("deep steps")]
    [InlineData("wrong numbers")]
    [InlineData("huge ids")]
    [InlineData("negative ids")]
    [InlineData("empty vocabulary")]
    public async Task Hostile_tokenizers_have_a_code(string shape)
    {
        var path = Path.Combine(_files.Folder, "tokenizer.json");
        var valid = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(path, shape switch
        {
            "deep" => HostileInput.Repeat("{\"model\":", 1_000_000),
            "deep steps" => valid.Replace("{ \"type\": \"BertNormalizer\", \"lowercase\": true }", string.Concat(Enumerable.Repeat("{\"type\":\"Sequence\",\"normalizers\":[", 100))
                + string.Concat(Enumerable.Repeat("]}", 100)), StringComparison.Ordinal),
            "wrong numbers" => valid.Replace("\"red\":4", "\"red\":1e99", StringComparison.Ordinal),
            "huge ids" => valid.Replace("\"red\":4", "\"red\":2147483647", StringComparison.Ordinal),
            "negative ids" => valid.Replace("\"red\":4", "\"red\":-7", StringComparison.Ordinal),
            _ => valid[..valid.IndexOf("\"vocab\"", StringComparison.Ordinal)] + "\"vocab\": {} } }",
        }, TestContext.Current.CancellationToken);
        var result = await HostileInput.MeasureAsync($"onnx, tokenizer: {shape}", EmbedAsync, Limit);
        Assert.True(result.Failure is null or EmbeddingException, result.Failure?.ToString());
    }

    /// <summary>The file of the tokenizer brings its own regular expression, and the text decides how long it takes.</summary>
    [Theory]
    [InlineData("pre_tokenizer", "{\"type\":\"Split\",\"pattern\":{\"Regex\":\"(a+)+$\"},\"behavior\":\"Isolated\"}")]
    [InlineData("normalizer", "{\"type\":\"Replace\",\"pattern\":{\"Regex\":\"(a+)+$\"},\"content\":\"\"}")]
    public async Task A_slow_pattern_of_a_tokenizer_is_stopped(string step, string definition)
    {
        var path = Path.Combine(_files.Folder, "bpe.json");
        await File.WriteAllTextAsync(
            path, $"{{\"model\":{{\"type\":\"BPE\",\"unk_token\":\"u\",\"vocab\":{{\"a\":0,\"!\":1,\"u\":2}},\"merges\":[]}},\"{step}\":{definition}}}",
            TestContext.Current.CancellationToken);
        var tokenizer = EmbeddingTokenizer.Load(path);
        var result = await HostileInput.MeasureAsync($"onnx, slow pattern in the {step}", _ =>
        {
            tokenizer.Encode(new string('a', 31) + "!", 512);
            return Task.CompletedTask;
        }, Limit);
        Assert.IsType<InvalidDataException>(result.Failure);
        Assert.InRange(result.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }
}
