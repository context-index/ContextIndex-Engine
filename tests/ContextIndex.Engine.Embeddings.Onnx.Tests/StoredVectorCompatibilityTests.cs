// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>What an application has stored with an earlier version stays valid: the ids of the vectors, and which device may add to them.</summary>
public sealed class StoredVectorCompatibilityTests : IDisposable
{
    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The ids of 0.1.0-preview.3. They are keys in the stores of applications: never edit a line. A model whose vectors change gets another
    /// revision, and with it a new line.
    /// </summary>
    private static readonly Dictionary<string, string> SpaceIds = new()
    {
        ["multilingual-e5-small"] = "multilingual-e5-small|761b726dd34fb83930e26aab4e9ac3899aa1fa78|384|Mean|L2|t512-707ad539|txt2",
        ["multilingual-e5-small-fp16"] = "multilingual-e5-small-fp16|761b726dd34fb83930e26aab4e9ac3899aa1fa78|384|Mean|L2|t512-707ad539|txt2",
        ["embeddinggemma-300m"] = "embeddinggemma-300m|5090578d9565bb06545b4552f76e6bc2c93e4a66|768|Model|L2|t1024-34669e56|txt2",
        ["embeddinggemma-300m-fp32"] = "embeddinggemma-300m-fp32|5090578d9565bb06545b4552f76e6bc2c93e4a66|768|Model|L2|t1024-34669e56|txt2",
        ["qwen3-embedding-0.6b"] = "qwen3-embedding-0.6b|c25a394dd583836952667c12f008335071b3f43d|1024|LastToken|L2|t1024-e3b0c442|txt2",
        ["bge-m3"] = "bge-m3|5617a9f61b028005a4858fdac845db406aefb181|1024|Cls|L2|t1024-e3b0c442|txt2",
        ["snowflake-arctic-embed-l-v2.0"] = "snowflake-arctic-embed-l-v2.0|ac6544c8a46e00af67e330e85a9028c66b8cfd9a|1024|Cls|L2|t1024-e3b0c442|txt2",
    };

    public void Dispose() => _files.Dispose();

    [Fact]
    public async Task Existing_spaces_keep_their_ids()
    {
        Assert.Equal(SpaceIds.Keys.Order(StringComparer.Ordinal), OnnxEmbeddingModels.All.Select(model => model.Id).Order(StringComparer.Ordinal));
        foreach (var model in OnnxEmbeddingModels.All)
        {
            Assert.Equal(SpaceIds[model.Id], model.Space.Id);
            await using var provider = new OnnxEmbeddingProvider(model, _files.Source);
            Assert.Equal(SpaceIds[model.Id], provider.Space.Id);
            Assert.Equal(SpaceIds[model.Id] + "|p1", provider.ProbeKey);
        }
    }

    private sealed class Probes(float[] stored) : IProbeVectorStore
    {
        public bool Saved { get; private set; }

        public ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default) =>
            new([stored, stored, stored]);

        public ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default)
        {
            Saved = true;
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Every text has the vector (1, 0, 0, 0, 0). The stored vectors are whole numbers, so the cosines are exact on every processor:
    /// 99000 / sqrt(99000² + 13000² + 5000² + 2000² + 1000²) = 99000 / 100000.
    /// </summary>
    [Theory]
    [InlineData(1001, false)]
    [InlineData(1000, true)]
    [InlineData(999, true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_default_check_refuses_below_0_99_only(int last, bool accepted)
    {
        float[] stored = [99_000, 13_000, 5_000, 2_000, last];
        Assert.Equal(last.CompareTo(1_000), 0.99.CompareTo(PoolingMath.Cosine([1, 0, 0, 0, 0], stored)));
        _files.WriteFixedGraph("model.onnx", [1, 0, 0, 0, 0]);
        var probes = new Probes(stored);
        await using var provider = new OnnxEmbeddingProvider(
            TestModel.Definition with { ModelDimensions = 5, ShorterDimensions = [] }, _files.Source, new OnnxEmbeddingOptions { ProbeVectors = probes });

        if (accepted)
        {
            await provider.LoadAsync(Ct);
            var result = (await provider.EmbedAsync(["red"], EmbeddingPurpose.Passage, Ct))[0];
            Assert.Equal([1f, 0, 0, 0, 0], result.Vector.ToArray());
        }
        else
        {
            var exception = await Assert.ThrowsAsync<EmbeddingException>(() => provider.LoadAsync(Ct));
            Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, exception.ErrorCode);
        }
        Assert.Equal(accepted ? EmbeddingDeviceState.Active : EmbeddingDeviceState.Inconsistent, Assert.Single(provider.Devices).State);
        Assert.False(probes.Saved);
    }
}
