// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// One model on one device, for an application that forms its own batches and chooses its devices itself. It computes the vectors that
/// <see cref="OnnxEmbeddingProvider"/> computes, from token ids. Prefixes, batches, memory and priority belong to the caller.
/// </summary>
/// <remarks>
/// Every member is safe to use from several threads. On a device that allows one inference at a time
/// (<see cref="IExecutionProviderModule.AllowsConcurrentRuns"/>) they wait for each other; for more, open several sessions, each with its own
/// copy of the weights.
/// </remarks>
public sealed class OnnxEmbeddingSession : IDisposable
{
    private readonly ModelSession _session;
    private readonly IEmbeddingTokenizer _tokenizer;
    private readonly Lock _gate = new();
    private int _calls;
    private bool _disposed;

    private OnnxEmbeddingSession(OnnxEmbeddingModel model, string deviceId, ModelSession session, IEmbeddingTokenizer tokenizer, bool concurrent)
    {
        Model = model;
        DeviceId = deviceId;
        _session = session;
        _tokenizer = tokenizer;
        Turn = concurrent ? null : new SemaphoreSlim(1, 1);
    }

    /// <summary>The definition of the model.</summary>
    public OnnxEmbeddingModel Model { get; }

    /// <summary>The device, from <see cref="IExecutionProviderModule.DeviceId"/>.</summary>
    public string DeviceId { get; }

    /// <summary>Held by the inference that runs; null on a device that runs several at the same time.</summary>
    internal SemaphoreSlim? Turn { get; }

    /// <summary>Loads the model on the device, on a thread of the thread pool. The telemetry of ONNX Runtime is switched off before it.</summary>
    /// <param name="model">The definition of the model.</param>
    /// <param name="folder">
    /// The folder with the files, for example from <see cref="IEmbeddingModelSource.OpenModelAsync"/>. The caller keeps it until the task has
    /// ended and disposes it then.
    /// </param>
    /// <param name="device">The device. No other one is tried.</param>
    /// <param name="tokenizer">The tokenizer of the model, for the padding and for <see cref="ComputeProbes"/>.</param>
    /// <param name="cancellationToken">Stops the loading.</param>
    /// <exception cref="ArgumentException">The definition of the model is wrong.</exception>
    /// <exception cref="EmbeddingException">
    /// The model cannot be used on the device, with the codes of the provider: <see cref="EngineMessageCodes.EmbeddingModelMissing"/>,
    /// <see cref="EngineMessageCodes.EmbeddingModelInvalid"/> (also for a file that <see cref="ModelFolderLease.CheckedFiles"/> does not name),
    /// <see cref="EngineMessageCodes.EmbeddingRuntimeMissing"/>, <see cref="EngineMessageCodes.EmbeddingRuntimeTooOld"/>,
    /// <see cref="EngineMessageCodes.GpuAdapterMissing"/> or <see cref="EngineMessageCodes.EmbeddingDeviceUnavailable"/>.
    /// </exception>
    public static Task<OnnxEmbeddingSession> OpenAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, IExecutionProviderModule device, IEmbeddingTokenizer tokenizer,
        CancellationToken cancellationToken) =>
        OpenAsync(model, folder, device, tokenizer, graphs: null, cancellationToken);

    /// <summary>
    /// Loads the model on the device, on a thread of the thread pool, from a graph file that the application may choose. The telemetry of ONNX
    /// Runtime is switched off before it.
    /// </summary>
    /// <param name="model">The definition of the model.</param>
    /// <param name="folder">
    /// The folder with the files, for example from <see cref="IEmbeddingModelSource.OpenModelAsync"/>. The caller keeps it until the task has
    /// ended and disposes it then.
    /// </param>
    /// <param name="device">The device. No other one is tried.</param>
    /// <param name="tokenizer">The tokenizer of the model, for the padding and for <see cref="ComputeProbes"/>.</param>
    /// <param name="graphs">
    /// Gives the device another form of the graph. It is asked once, and its lease is disposed before the task ends. Null: the
    /// <see cref="OnnxEmbeddingModel.ModelFile"/> is loaded.
    /// </param>
    /// <param name="cancellationToken">Stops the loading.</param>
    /// <exception cref="ArgumentException">The definition of the model is wrong.</exception>
    /// <exception cref="EmbeddingException">
    /// The model cannot be used on the device, with the codes of the other overload. A failure of <paramref name="graphs"/>, or a graph file that
    /// does not exist, is <see cref="EngineMessageCodes.EmbeddingDeviceUnavailable"/> with the cause as the inner exception.
    /// </exception>
    public static Task<OnnxEmbeddingSession> OpenAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, IExecutionProviderModule device, IEmbeddingTokenizer tokenizer,
        IModelGraphSource? graphs = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(tokenizer);
        model.Validate();
        return Task.Run(() => LoadAsync(model, folder, device, tokenizer, graphs, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// One inference over texts of any length, padded to the same one. The results have the order of the texts; null stands for a vector that
    /// cannot be used, because it is all zero or not finite.
    /// </summary>
    /// <param name="texts">
    /// The token ids of each text (<see cref="IEmbeddingTokenizer.Encode"/>), at least one. With several texts, some models and devices give
    /// vectors that depend a little on the other texts; with one text and no padding they are those the provider computes on the processor.
    /// </param>
    /// <param name="paddedLength">The tokens per text after padding: at least the longest text.</param>
    /// <param name="cancellationToken">Stops the inference, or the wait for the one before it.</param>
    /// <exception cref="ArgumentException">A text is null, empty, too long or has a negative id, or the batch is too large for an array.</exception>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingTextFailed"/>: the inference failed, and with it all its texts. The inner exception has the cause.
    /// The session stays usable; tried alone, only the texts that cause it fail.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The session was disposed before the call.</exception>
    public float[]?[] Run(IReadOnlyList<int[]> texts, int paddedLength, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(paddedLength);
        int[][] batch = [.. texts];
        if ((long)batch.Length * paddedLength > Array.MaxLength)
        {
            throw new ArgumentOutOfRangeException(nameof(paddedLength), paddedLength, "The batch is too large.");
        }
        foreach (var text in batch)
        {
            if (text is null || text.Length == 0 || text.Length > paddedLength)
            {
                throw new ArgumentException("A text is null, has no token or is longer than the padded length.", nameof(texts));
            }
            // A graph reads a negative id as a place from the end of its table, so it would give a wrong vector instead of an error.
            if (text.AsSpan().ContainsAnyInRange(int.MinValue, -1))
            {
                throw new ArgumentException("A token id is negative.", nameof(texts));
            }
        }
        if (batch.Length == 0)
        {
            throw new ArgumentException("At least one text is needed.", nameof(texts));
        }

        Enter();
        try
        {
            return Infer(batch, paddedLength, cancellationToken);
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>
    /// The vectors an <see cref="IProbeVectorStore"/> keeps under <see cref="EmbeddingProbes.KeyFor"/>: the same ones the provider stores and
    /// compares. Null when one of them cannot be used; such a device is no reference.
    /// </summary>
    /// <remarks>
    /// An index that has vectors but no probe vectors gets those of the device that loads the model first. To avoid it, save the result of a
    /// session on the device that made the index before that.
    /// </remarks>
    /// <param name="cancellationToken">Stops the inferences.</param>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingTextFailed"/>: an inference failed; <see cref="EngineMessageCodes.EmbeddingModelInvalid"/>: the
    /// tokenizer cannot encode the texts.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The session was disposed before the call.</exception>
    public IReadOnlyList<ReadOnlyMemory<float>>? ComputeProbes(CancellationToken cancellationToken = default)
    {
        Enter();
        try
        {
            var probes = new List<ReadOnlyMemory<float>>();
            foreach (var probe in EmbeddingProbes.Encode(_tokenizer, Model.MaxInputTokens, EmbeddingProbes.Stored))
            {
                // Alone and without padding, as the provider does.
                if (Infer([probe], probe.Length, cancellationToken)[0] is not { } vector)
                {
                    return null;
                }
                probes.Add(vector);
            }
            return probes.AsReadOnly();
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>
    /// Ends the session and returns at once. Calls that have begun finish, also those that wait for their turn; the last one frees the model.
    /// Later calls throw <see cref="ObjectDisposedException"/>.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            if (_calls > 0)
            {
                return;
            }
        }
        Free();
    }

    private static async Task<OnnxEmbeddingSession> LoadAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, IExecutionProviderModule device, IEmbeddingTokenizer tokenizer, IModelGraphSource? graphs,
        CancellationToken cancellationToken)
    {
        var (modelPath, _) = ModelFiles.Check(model, folder);
        ModelSession? session = null;
        try
        {
            using var graph = await DeviceGraph.OpenAsync(graphs, model, folder, modelPath, device.DeviceId, cancellationToken);
            session = ModelSession.Open(() => OnnxEmbeddingProvider.OpenSession(device, graph.Path, cancellationToken), model, tokenizer.PadId);
            cancellationToken.ThrowIfCancellationRequested();
            return new OnnxEmbeddingSession(model, device.DeviceId, session, tokenizer, device.AllowsConcurrentRuns);
        }
        catch (Exception exception)
        {
            session?.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            throw OnnxEmbeddingProvider.Unusable(exception);
        }
    }

    private float[]?[] Infer(int[][] batch, int paddedLength, CancellationToken cancellationToken)
    {
        Turn?.Wait(cancellationToken);
        try
        {
            return _session.Run(batch, paddedLength, cancellationToken);
        }
        catch (Exception exception) when (exception is OnnxRuntimeException or InvalidDataException)
        {
            throw new EmbeddingException(
                EngineMessage.Create(EngineMessageCodes.EmbeddingTextFailed, ("Error", exception.GetType().Name)), exception);
        }
        finally
        {
            Turn?.Release();
        }
    }

    private void Enter()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _calls++;
        }
    }

    private void Leave()
    {
        lock (_gate)
        {
            if (--_calls > 0 || !_disposed)
            {
                return;
            }
        }
        Free();
    }

    private void Free()
    {
        _session.Dispose();
        Turn?.Dispose();
    }
}
