// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>The graph one device loads: the file of the definition, or a file or bytes of the application with their lease.</summary>
internal sealed class DeviceGraph : IDisposable
{
    private readonly ModelGraphLease? _lease;

    private DeviceGraph(string path, ModelGraphLease? lease)
    {
        Path = path;
        _lease = lease;
        if (lease?.Graph is { } graph)
        {
            // ONNX Runtime takes an array. A copy is only needed when the application gave a part of one.
            Bytes = MemoryMarshal.TryGetArray(graph, out var part) && part.Array is { } array && array.Length == part.Count ? array : graph.ToArray();
        }
    }

    /// <summary>The file; the folder with the weights when there are <see cref="Bytes"/>.</summary>
    public string Path { get; }

    /// <summary>The graph in memory; null: it is in the file.</summary>
    public byte[]? Bytes { get; }

    /// <summary>What <see cref="OnnxModelPreparation"/> has made of this graph for the device; null for a device that loads the graph itself.</summary>
    public PreparedModel? Prepared { get; private set; }

    /// <summary>A file that somebody else keeps.</summary>
    public static DeviceGraph File(string path) => new(path, null);

    /// <summary>
    /// Asks the source of the application. Without a source, or without an answer, it is <paramref name="modelPath"/>. For a device that needs a
    /// prepared model, that one is looked up and held too.
    /// </summary>
    /// <exception cref="EmbeddingException"><see cref="EngineMessageCodes.EmbeddingDeviceNotPrepared"/>.</exception>
    public static async ValueTask<DeviceGraph> OpenAsync(
        IModelGraphSource? source, OnnxEmbeddingModel model, ModelFolderLease folder, string modelPath, IExecutionProviderModule device,
        EmbeddingInputShape[]? shapes, CancellationToken cancellationToken)
    {
        var graph = await OpenAsync(source, model, folder, modelPath, device.DeviceId, cancellationToken);
        try
        {
            graph.Prepared = (device as IProviderLibraryDevice)?.OpenPrepared(graph, shapes, cancellationToken);
            return graph;
        }
        catch
        {
            graph.Dispose();
            throw;
        }
    }

    private static async ValueTask<DeviceGraph> OpenAsync(
        IModelGraphSource? source, OnnxEmbeddingModel model, ModelFolderLease folder, string modelPath, string deviceId, CancellationToken cancellationToken)
    {
        if (source is null)
        {
            return new DeviceGraph(modelPath, null);
        }
        ModelGraphLease? lease;
        try
        {
            lease = await source.OpenGraphAsync(model, folder, deviceId, cancellationToken);
        }
        catch (OperationCanceledException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // For example a timeout of the application. Passed on, it would look as if the caller had cancelled the load.
            throw new InvalidOperationException("The source of the graph file was cancelled.", exception);
        }
        var graph = new DeviceGraph(lease?.Path ?? modelPath, lease);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (graph.Bytes is not null)
            {
                return Directory.Exists(graph.Path) ? graph : throw new DirectoryNotFoundException("The folder with the weights of the graph does not exist.");
            }
            return System.IO.File.Exists(graph.Path) ? graph : throw new FileNotFoundException("The graph file of the device does not exist.");
        }
        catch
        {
            graph.Dispose();
            throw;
        }
    }

    /// <summary>Lets the file go. The session exists by then, or the device has failed for another reason, so a failure here changes nothing.</summary>
    public void Dispose()
    {
        Prepared?.Dispose();
        try
        {
            _lease?.Dispose();
        }
        catch (Exception)
        {
            // See above.
        }
    }
}
