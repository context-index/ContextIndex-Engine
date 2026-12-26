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
