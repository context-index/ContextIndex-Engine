// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>The graph file one device loads: the one of the definition, or one of the application with its lease.</summary>
internal sealed class DeviceGraph : IDisposable
{
    private readonly ModelGraphLease? _lease;

    private DeviceGraph(string path, ModelGraphLease? lease)
    {
        Path = path;
        _lease = lease;
    }

    public string Path { get; }

    /// <summary>Asks the source of the application. Without a source, or without an answer, it is <paramref name="modelPath"/>.</summary>
    public static async ValueTask<DeviceGraph> OpenAsync(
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
            return File.Exists(graph.Path) ? graph : throw new FileNotFoundException("The graph file of the device does not exist.");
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
