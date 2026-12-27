// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The check of one file for an application that takes over a model itself.</summary>
public sealed class ModelFileCheckTests : IDisposable
{
    private static readonly byte[] Content = [1, 2, 3, 4, 5];

    private readonly string _folder = Directory.CreateTempSubdirectory("ci-engine-check-").FullName;

    public ModelFileCheckTests() => File.WriteAllBytes(Path.Combine(_folder, "model.onnx"), Content);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static ModelFileRecord Record(string path = "model.onnx") =>
        new(path, Convert.ToHexStringLower(SHA256.HashData(Content)), Content.Length);

    private async Task<ModelFileCheckResult> CheckAsync(ModelFileRecord record) =>
        await ModelFileCheck.CheckAsync(_folder, record, TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_file_with_the_recorded_size_and_checksum_is_valid()
    {
        Assert.Equal(ModelFileCheckResult.Valid, await CheckAsync(Record()));
        Assert.Equal(ModelFileCheckResult.Valid, await CheckAsync(Record() with { Sha256 = Record().Sha256.ToUpperInvariant() }));
    }

    [Fact]
    public async Task Another_size_another_content_and_no_file_are_told_apart()
    {
        Assert.Equal(ModelFileCheckResult.WrongSize, await CheckAsync(Record() with { SizeBytes = 6 }));
        Assert.Equal(ModelFileCheckResult.WrongChecksum, await CheckAsync(Record() with { Sha256 = new string('0', 64) }));
        Assert.Equal(ModelFileCheckResult.Missing, await CheckAsync(Record("other.onnx")));
        Assert.Equal(ModelFileCheckResult.Missing, await CheckAsync(Record("sub/model.onnx")));
    }

    private async Task<bool> IsGraphAsync(string path) => await ModelFileCheck.IsOnnxGraphAsync(path, TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_real_onnx_model_reads_as_a_graph_with_or_without_its_weights()
    {
        using var model = new TestModel();
        var withoutWeights = Path.Combine(model.Folder, "external.onnx");
        File.WriteAllBytes(withoutWeights, model.GraphWithoutWeights());

        Assert.True(await IsGraphAsync(Path.Combine(model.Folder, "model.onnx")));
        Assert.True(await IsGraphAsync(withoutWeights));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<!DOCTYPE html><html><body>Not found</body></html>")]
    [InlineData("version https://git-lfs.github.com/spec/v1\noid sha256:0000\nsize 90387630\n")]
    [InlineData("{\"version\":\"1.0\"}")]
    [InlineData("GGUF\u0003\0\0\0")]
    [InlineData("PK\u0003\u0004\u0014\0")]
    public async Task A_renamed_file_of_another_format_is_no_graph(string content)
    {
        var path = Path.Combine(_folder, "renamed.onnx");
        File.WriteAllText(path, content);

        Assert.False(await IsGraphAsync(path));
    }

    [Fact]
    public async Task A_truncated_or_overwritten_model_is_no_graph()
    {
        using var model = new TestModel();
        var path = Path.Combine(model.Folder, "model.onnx");
        var bytes = File.ReadAllBytes(path);
        var damaged = Path.Combine(model.Folder, "damaged.onnx");
        foreach (var length in new[] { 1, bytes.Length / 2, bytes.Length - 1 })
        {
            File.WriteAllBytes(damaged, bytes[..length]);
            Assert.False(await IsGraphAsync(damaged), $"the first {length} bytes");
        }
        // The size is right, the start is lost.
        var overwritten = (byte[])bytes.Clone();
        overwritten.AsSpan(0, 64).Fill(0xFF);
        File.WriteAllBytes(damaged, overwritten);
        Assert.False(await IsGraphAsync(damaged));
    }

    [Fact]
    public async Task No_file_and_a_cancelled_check_are_not_an_answer()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => IsGraphAsync(Path.Combine(_folder, "other.onnx")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await ModelFileCheck.IsOnnxGraphAsync(Path.Combine(_folder, "model.onnx"), new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData("../model.onnx", null, 5)]
    [InlineData("/model.onnx", null, 5)]
    [InlineData("C:model.onnx", null, 5)]
    [InlineData("model.onnx", "abc", 5)]
    [InlineData("model.onnx", "zz", 5)]
    [InlineData("model.onnx", null, -1)]
    public async Task A_record_of_the_wrong_format_is_refused(string path, string? sha256, long size) =>
        Assert.Equal(ModelFileCheckResult.InvalidRecord, await CheckAsync(new ModelFileRecord(path, sha256 ?? Record().Sha256, size)));
}
