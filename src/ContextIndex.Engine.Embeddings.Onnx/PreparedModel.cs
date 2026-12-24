// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>A prepared model that a device loads; its files are held until it is disposed.</summary>
/// <param name="files">The checked files.</param>
/// <param name="shapes">The shapes, in the order of their folders.</param>
/// <param name="withCache">For a provider with a cache of its own: the device that uses the cache in a folder. Null: each shape has a graph file.</param>
/// <param name="device">The device.</param>
internal sealed class PreparedModel(
    PreparedFiles files, EmbeddingInputShape[] shapes, Func<string, IExecutionProviderModule>? withCache, IExecutionProviderModule device) : IDisposable
{
    /// <summary>The compiled graph in the folder of a shape.</summary>
    public const string GraphFile = "model.onnx";

    /// <summary>Weights of the graph that no provider has compiled.</summary>
    public const string WeightFile = "model.weights.bin";

    /// <summary>What a session for this shape is opened with.</summary>
    /// <param name="shape">One of the shapes.</param>
    /// <param name="original">The graph that was prepared.</param>
    public (IExecutionProviderModule Device, DeviceGraph Graph) For(EmbeddingInputShape shape, DeviceGraph original)
    {
        var folder = Path.Combine(files.Folder, PreparationRequest.ShapeFolder(Array.IndexOf(shapes, shape)));
        return withCache is null ? (device, DeviceGraph.File(Path.Combine(folder, GraphFile))) : (withCache(folder), original);
    }

    /// <summary>The target as data for one shape, with the cache of the provider in this folder if it has one.</summary>
    public static OnnxProviderTarget ForFolder(OnnxProviderTarget target, string folder) => target with
    {
        PreparedModelsFolder = null,
        CacheFolderOption = null,
        ProviderOptions = target.CacheFolderOption is { } option
            ? new Dictionary<string, string>(target.ProviderOptions) { [option] = folder } : target.ProviderOptions,
    };

    public void Dispose() => files.Dispose();
}

/// <summary>The files of a prepared model after they were compared with their checksums.</summary>
internal sealed class PreparedFiles(string folder, IReadOnlyList<IDisposable> hold) : IDisposable
{
    public string Folder => folder;

    public void Dispose()
    {
        foreach (var held in hold)
        {
            held.Dispose();
        }
    }
}
