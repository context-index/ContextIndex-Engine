// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// Gives a device another form of the graph of a model, for example one without an operator that the device cannot run itself. The
/// application makes such a graph and keeps it in a file of its own; nothing is rewritten or downloaded here.
/// </summary>
/// <remarks>
/// The other graph must compute the same function. It is not a part of <see cref="VectorSpace"/>: with
/// <see cref="OnnxEmbeddingOptions.ProbeVectors"/> the result of the device is compared with the vectors of the index, otherwise only with the
/// other devices of <see cref="EmbeddingDeviceUse.All"/>. A graph that computes other vectors needs another
/// <see cref="OnnxEmbeddingModel.Revision"/> or <see cref="OnnxEmbeddingModel.SpaceVariant"/>.
/// </remarks>
public interface IModelGraphSource
{
    /// <summary>
    /// The graph for a device, or null for the <see cref="OnnxEmbeddingModel.ModelFile"/> of the definition. The provider asks once per device
    /// and load, one device after the other, while the folder of the model is held. An exception makes the device fail, and the next one is
    /// tried.
    /// </summary>
    /// <remarks>
    /// The checksums of the folder do not cover this file, so the source answers for its content: made or compared by the application just now,
    /// and held against changes until the lease is disposed. Do not return a file only because it lies in a shared folder. When the source
    /// creates an <c>InferenceSession</c> of its own to make the graph, it calls <see cref="OnnxRuntimeSetup.Prepare"/> before.
    /// </remarks>
    /// <param name="model">The definition of the model.</param>
    /// <param name="folder">The folder with the checked files. Do not dispose it.</param>
    /// <param name="deviceId">The device, from <see cref="IExecutionProviderModule.DeviceId"/>.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    ValueTask<ModelGraphLease?> OpenGraphAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, string deviceId, CancellationToken cancellationToken = default);
}

/// <summary>A graph file while it is loaded (<see cref="IModelGraphSource.OpenGraphAsync"/>).</summary>
/// <param name="path">
/// The full path of the file. A graph with weights in a second file must lie where its relative paths lead to them, for example next to them.
/// </param>
/// <param name="hold">
/// What keeps the file unchanged; disposed with the lease, once. The provider does that when the sessions of the device exist, and for a
/// device that deviates from the stored vectors at the end of the load, because it may be opened again. So the leases of several devices can be
/// open at the same time. An exception of it is ignored there: the model is loaded.
/// </param>
/// <exception cref="ArgumentException">The path is not a full one.</exception>
public sealed class ModelGraphLease(string path, IDisposable? hold = null) : IDisposable
{
    private IDisposable? _hold = hold;

    /// <summary>The full path of the file.</summary>
    public string Path { get; } = System.IO.Path.IsPathFullyQualified(path)
        ? path
        : throw new ArgumentException("The path of a graph file must be a full one.", nameof(path));

    /// <summary>Lets the file go. Afterwards it may be replaced or deleted.</summary>
    public void Dispose() => Interlocked.Exchange(ref _hold, null)?.Dispose();
}
