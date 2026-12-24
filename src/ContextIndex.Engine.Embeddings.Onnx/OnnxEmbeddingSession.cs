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
    private readonly bool _batches;
    private readonly Lock _gate = new();
    private int _calls;
    private bool _disposed;

    private OnnxEmbeddingSession(OnnxEmbeddingModel model, IExecutionProviderModule device, ModelSession session, IEmbeddingTokenizer tokenizer)
    {
        Model = model;
        DeviceId = device.DeviceId;
        _session = session;
        _tokenizer = tokenizer;
        _batches = device.UsesBatches;
        Turn = device.AllowsConcurrentRuns ? null : new SemaphoreSlim(1, 1);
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
    /// <see cref="EngineMessageCodes.GpuAdapterMissing"/>, <see cref="EngineMessageCodes.EmbeddingDeviceShapesTooShort"/>,
    /// <see cref="EngineMessageCodes.EmbeddingDeviceNotPrepared"/> or <see cref="EngineMessageCodes.EmbeddingDeviceUnavailable"/>.
    /// </exception>
    public static Task<OnnxEmbeddingSession> OpenAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, IExecutionProviderModule device, IEmbeddingTokenizer tokenizer,
        CancellationToken cancellationToken) =>
        OpenAsync(model, folder, device, tokenizer, graphs: null, cancellationToken);

    /// <summary>
    /// Loads the model on the device, on a thread of the thread pool, from a graph that the application may choose. The telemetry of ONNX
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
    /// <param name="paddedLength">
    /// The tokens per text after padding: at least the longest text. A device with fixed shapes (<see cref="IExecutionProviderModule.Shapes"/>)
    /// pads to the smallest shape that holds the texts instead.
    /// </param>
    /// <param name="cancellationToken">Stops the inference, or the wait for the one before it.</param>
    /// <exception cref="ArgumentException">
    /// A text is null, empty, too long or has a negative id, the batch is too large for an array, or no shape of the device has room for the texts.
    /// </exception>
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
        CheckTexts(batch, paddedLength, nameof(texts));
        if (!_session.Holds(batch.Length, batch.Max(text => text.Length)))
        {
            throw new ArgumentException("No shape of the device has room for these texts.", nameof(texts));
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
    /// compares. Null when one of them cannot be used; such a device is no reference. A vector of zeros stands for a text the tokenizer cannot
    /// encode; null also when it can encode none of them.
    /// </summary>
    /// <remarks>
    /// An index that has vectors but no probe vectors gets those of the device that loads the model first. To avoid it, save the result of a
    /// session on the device that made the index before that.
    /// </remarks>
    /// <param name="cancellationToken">Stops the inferences.</param>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingTextFailed"/>: an inference failed; <see cref="EngineMessageCodes.EmbeddingModelInvalid"/>: the
    /// tokenizer is damaged.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The session was disposed before the call.</exception>
    public IReadOnlyList<ReadOnlyMemory<float>>? ComputeProbes(CancellationToken cancellationToken = default)
    {
        Enter();
        try
        {
            var encoded = EmbeddingProbes.Encode(_tokenizer, Model.MaxInputTokens, storedOnly: true);
            if (!encoded.Comparable)
            {
                return null;
            }
            var probes = new List<ReadOnlyMemory<float>>();
            foreach (var place in encoded.Stored)
            {
                if (place is not { } index)
                {
                    probes.Add(new float[Model.Space.Dimensions]);
                    continue;
                }
                var probe = encoded.Texts[index];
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
    /// Measures the speed of the device with a tuning: one batch to warm up, then whole passes over the texts until
    /// <paramref name="atLeast"/> is reached. The batches are those <see cref="OnnxEmbeddingProvider"/> forms from the same texts. It blocks the
    /// calling thread, and decides and stores nothing.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>It does not look at the vectors. Whether the device fits an index is said by <see cref="ComputeProbes"/> and
    /// <see cref="EmbeddingProbes.Compare"/>.</item>
    /// <item>The provider can use smaller batches than those measured: <see cref="OnnxEmbeddingOptions.MemoryBudgetBytes"/> stays a limit there,
    /// and a device whose vectors depend on the batch (<see cref="EmbeddingDeviceStatus.BatchIndependent"/>) gets single texts. A
    /// <see cref="EmbeddingDeviceTuning.MaxBatchTokens"/> of 1 measures single texts.</item>
    /// <item>Other work on the device at the same time makes the result lower.</item>
    /// </list>
    /// </remarks>
    /// <param name="texts">
    /// The token ids of each text, at least one. Take texts like those of the index: the speed depends on their lengths. With very few texts
    /// the batches stay small whatever the tuning says.
    /// </param>
    /// <param name="tuning">
    /// The values to try. Null values stand for the defaults of <see cref="OnnxEmbeddingOptions"/>, and for one inference at a time where a session
    /// runs only one. A tuning the device has itself is not used. With fixed shapes the batches are those of the shapes, whatever
    /// <see cref="EmbeddingDeviceTuning.MaxBatchTokens"/> says.
    /// </param>
    /// <param name="atLeast">The shortest duration; zero: one pass.</param>
    /// <param name="cancellationToken">Stops the measurement; there is no result then.</param>
    /// <exception cref="ArgumentException">
    /// A text is null, empty, longer than the shapes of the device or has a negative id, <paramref name="atLeast"/> is negative, or the tuning asks
    /// for several inferences at the same time where a session runs only one (<see cref="IExecutionProviderModule.AllowsConcurrentRuns"/>): to
    /// measure that, open as many sessions, measure them at the same time and add up the results.
    /// </exception>
    /// <exception cref="EmbeddingException"><see cref="EngineMessageCodes.EmbeddingTextFailed"/>: an inference failed, for example because the
    /// memory of the device has no room for the batch. The session stays usable.</exception>
    /// <exception cref="ObjectDisposedException">The session was disposed before the call.</exception>
    public EmbeddingDeviceMeasurement Measure(
        IReadOnlyList<int[]> texts, EmbeddingDeviceTuning tuning, TimeSpan atLeast, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(tuning);
        ArgumentOutOfRangeException.ThrowIfLessThan(atLeast, TimeSpan.Zero);
        int[][] measured = [.. texts];
        CheckTexts(measured, _session.Shapes?[^1].Tokens ?? Array.MaxLength, nameof(texts));
        if (Turn is not null && tuning.ParallelBatches > 1)
        {
            // Taking turns would look as if more inferences at the same time brought nothing.
            throw new ArgumentException("A session on this device runs one inference at a time.", nameof(tuning));
        }
        var defaults = new OnnxEmbeddingOptions();
        var workers = tuning.ParallelBatches ?? (Turn is not null ? 1 : _batches ? defaults.BatchesPerDevice : defaults.Parallelism);
        var batches = _batches
            ? BatchMeasuring.Form(measured, tuning.MaxBatchTokens ?? defaults.MaxBatchTokens, _session.PlacesFor)
            : BatchMeasuring.Form(measured, 1);

        Enter();
        try
        {
            var (passes, duration) = BatchMeasuring.Run(
                batches, workers, atLeast, (batch, stop) => Infer(batch.Texts, batch.PaddedLength, stop), cancellationToken);
            return new EmbeddingDeviceMeasurement(
                DeviceId, checked(passes * measured.Length), passes * measured.Sum(text => (long)text.Length), duration);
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
            var shapes = FixedShapes.Of(device, model);
            using var graph = await DeviceGraph.OpenAsync(graphs, model, folder, modelPath, device, shapes, cancellationToken);
            session = ModelSession.Open(
                (module, opened) => OnnxEmbeddingProvider.OpenSession(module, opened.Path, opened.Bytes, cancellationToken), device, shapes, graph, model,
                tokenizer.PadId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (shapes is not null)
            {
                session.CheckShapes(EmbeddingProbes.Encode(tokenizer, model.MaxInputTokens).Texts, cancellationToken);
            }
            return new OnnxEmbeddingSession(model, device, session, tokenizer);
        }
        catch (Exception exception)
        {
            session?.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            throw OnnxEmbeddingProvider.Unusable(exception);
        }
    }

    private static void CheckTexts(int[][] texts, int longest, string argument)
    {
        foreach (var text in texts)
        {
            if (text is null || text.Length == 0 || text.Length > longest)
            {
                throw new ArgumentException("A text is null, has no token or is longer than the padded length.", argument);
            }
            // A graph reads a negative id as a place from the end of its table, so it would give a wrong vector instead of an error.
            if (text.AsSpan().ContainsAnyInRange(int.MinValue, -1))
            {
                throw new ArgumentException("A token id is negative.", argument);
            }
        }
        if (texts.Length == 0)
        {
            throw new ArgumentException("At least one text is needed.", argument);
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
