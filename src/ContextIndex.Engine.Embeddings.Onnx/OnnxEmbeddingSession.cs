// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// One model on one device, for an application that forms its own batches and chooses its devices itself. It computes the vectors that
/// <see cref="OnnxEmbeddingProvider"/> computes, from token ids. Prefixes, batches, memory and priority belong to the caller.
/// </summary>
/// <remarks>
/// A new session compares nothing. An application that keeps the vectors in an index guards it with
/// <see cref="ApplyVectorPolicyAsync(IReadOnlyList{ReadOnlyMemory{float}}, IDeviceVectorPolicy?, DeviceVectorReference, CancellationToken)"/>.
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
    private volatile EmbeddingDeviceStatus? _vectorStatus;

    private OnnxEmbeddingSession(OnnxEmbeddingModel model, IExecutionProviderModule device, ModelSession session, IEmbeddingTokenizer tokenizer)
    {
        Model = model;
        DeviceId = device.DeviceId;
        _session = session;
        _tokenizer = tokenizer;
        _batches = device.UsesBatches;
        Turn = device.AllowsConcurrentRuns ? null : new SemaphoreSlim(1, 1);
        var versions = (device as IVersionedDevice)?.Versions;
        ProbeIdentity = new EmbeddingProbeIdentity(
            OnnxProviderLibraries.Registry.RuntimeVersion(), RuntimeInformation.OSDescription.Trim(), OnnxEmbeddingProvider.InstructionSet())
        {
            DriverVersion = versions?.Driver, DirectMlVersion = versions?.DirectMl,
        };
    }

    /// <summary>The definition of the model.</summary>
    public OnnxEmbeddingModel Model { get; }

    /// <summary>The device, from <see cref="IExecutionProviderModule.DeviceId"/>.</summary>
    public string DeviceId { get; }

    /// <summary>
    /// What the vectors of this session are computed with: driver, ONNX Runtime and operating system. It costs no inference. When it is not equal to the
    /// one stored with the vectors of the probe texts, the application checks the device again (<see cref="CheckDevice"/>).
    /// </summary>
    public EmbeddingProbeIdentity ProbeIdentity { get; }

    /// <summary>
    /// The result of the last <c>ApplyVectorPolicyAsync</c>: the similarity, the decision that <see cref="Run"/> and
    /// <see cref="RunQueries"/> follow, and the state. Null when it was never called: the session then computes everything.
    /// </summary>
    public EmbeddingDeviceStatus? VectorStatus => _vectorStatus;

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
        return Task.Run(() => LoadAsync(model, folder, device, tokenizer, graphs, null, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// As <c>OpenAsync</c>, and the session is counted in a shared GPU memory budget until it is disposed: the size of the model files for each shape of the device
    /// and the working memory of one text of the longest length, at most 1 GiB, as an estimate. Ask <see cref="GpuMemoryBudget.Check"/> before. A device
    /// that is not a GPU, or whose GPU is not known, is not counted.
    /// </summary>
    /// <param name="model">The definition of the model.</param>
    /// <param name="folder">The folder with the files.</param>
    /// <param name="device">The device. No other one is tried.</param>
    /// <param name="tokenizer">The tokenizer of the model.</param>
    /// <param name="graphs">Gives the device another form of the graph; null: none.</param>
    /// <param name="gpuMemory">The budget that counts the session.</param>
    /// <param name="cancellationToken">Stops the loading.</param>
    public static Task<OnnxEmbeddingSession> OpenCountedAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, IExecutionProviderModule device, IEmbeddingTokenizer tokenizer,
        IModelGraphSource? graphs, GpuMemoryBudget gpuMemory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(tokenizer);
        ArgumentNullException.ThrowIfNull(gpuMemory);
        model.Validate();
        return Task.Run(() => LoadAsync(model, folder, device, tokenizer, graphs, gpuMemory, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Compares the vectors of this device with those an index was built with, or with those of the device it replaces, asks the policy and
    /// from then on keeps its decision: with <see cref="DeviceVectorDecision.Refuse"/> <see cref="Run"/> and <see cref="RunQueries"/> fail, with
    /// <see cref="DeviceVectorDecision.QueriesOnly"/> only <see cref="Run"/> fails. With <see cref="DeviceVectorDecision.UseAndMark"/> both
    /// compute, and the application marks the passages. The session never changes its device: to switch, open a session on another one and
    /// guard it too. The vectors are compared as <see cref="OnnxEmbeddingProvider"/> compares them.
    /// </summary>
    /// <remarks>
    /// While the first call runs, and after it fails or is cancelled, the session refuses. It can be called again at any time, for example
    /// after a driver reset; a cancelled later call keeps the earlier decision, a failed one refuses.
    /// </remarks>
    /// <param name="stored">
    /// The vectors of the probe texts, as <see cref="ComputeProbes"/> returns them: those stored with the index under
    /// <see cref="EmbeddingProbes.KeyFor"/>, or those of the session of the lost device.
    /// </param>
    /// <param name="policy">Decides. Null: <see cref="DeviceVectorPolicies.Default"/>. An exception of it counts as refused.</param>
    /// <param name="reference">What <paramref name="stored"/> is; the policy gets it.</param>
    /// <param name="cancellationToken">Stops the inferences and the policy.</param>
    /// <returns>The new <see cref="VectorStatus"/>. A refused device is no exception here.</returns>
    /// <exception cref="ArgumentException">There is no stored vector, or <paramref name="reference"/> is not known.</exception>
    /// <exception cref="EmbeddingException">The inferences failed, with the codes of <see cref="ComputeProbes"/>.</exception>
    /// <exception cref="ObjectDisposedException">The session was disposed before the call.</exception>
    public async Task<EmbeddingDeviceStatus> ApplyVectorPolicyAsync(
        IReadOnlyList<ReadOnlyMemory<float>> stored, IDeviceVectorPolicy? policy = null,
        DeviceVectorReference reference = DeviceVectorReference.Stored, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ReadOnlyMemory<float>[] expected = [.. stored];
        if (expected.Length == 0)
        {
            throw new ArgumentException("There is no vector to compare with.", nameof(stored));
        }
        if (!Enum.IsDefined(reference))
        {
            throw new ArgumentOutOfRangeException(nameof(reference), reference, "Unknown kind of vectors.");
        }
        return await ApplyAsync(
            () => Probes(cancellationToken) is { } current ? EmbeddingProbes.Compare(expected, current) : 0, policy, reference, cancellationToken);
    }

    /// <summary>
    /// <see cref="ApplyVectorPolicyAsync(IReadOnlyList{ReadOnlyMemory{float}}, IDeviceVectorPolicy?, DeviceVectorReference, CancellationToken)"/>
    /// with the probe texts of the application instead of those of the engine: computes every text of the record alone and compares its vector
    /// with the one of the record. The smallest cosine counts; a text the tokenizer cannot encode or without a usable vector counts 0. The policy
    /// gets <see cref="DeviceVectorReference.Imported"/>.
    /// </summary>
    /// <remarks>
    /// Take this one when the application already has a record of its own texts with the vectors of its index, for example from a check it had
    /// before it used the engine, or from <see cref="EmbeddingDeviceCheck.Current"/>, or when the texts of the engine say too little about its
    /// data (languages, long texts). Every text costs one inference. Otherwise take the other overload with the vectors of
    /// <see cref="ComputeProbes"/>: three short texts that the engine keeps the same, under <see cref="EmbeddingProbes.KeyFor"/>.
    /// </remarks>
    /// <param name="stored">The texts, exactly as the tokenizer shall get them, with their vectors.</param>
    /// <param name="policy">Decides. Null: <see cref="DeviceVectorPolicies.Default"/>. An exception of it counts as refused.</param>
    /// <param name="cancellationToken">Stops the inferences and the policy.</param>
    /// <returns>The new <see cref="VectorStatus"/>. A refused device is no exception here.</returns>
    /// <exception cref="ArgumentException">The vectors have another length than <see cref="VectorSpace.Dimensions"/>.</exception>
    /// <exception cref="EmbeddingException">The inferences failed, with the codes of <see cref="CheckDevice"/>.</exception>
    /// <exception cref="ObjectDisposedException">The session was disposed before the call.</exception>
    public async Task<EmbeddingDeviceStatus> ApplyVectorPolicyAsync(
        EmbeddingProbeRecord stored, IDeviceVectorPolicy? policy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (stored.Vectors[0].Length != Model.Space.Dimensions)
        {
            throw new ArgumentException("The stored vectors have another length than those of the model.", nameof(stored));
        }
        return await ApplyAsync(
            () => stored.Compare(stored.Texts.Select(text => Alone(text, cancellationToken))).Min, policy, DeviceVectorReference.Imported,
            cancellationToken);
    }

    /// <summary>The vector of one text of the application, computed without others; null when there is no usable one.</summary>
    private ReadOnlyMemory<float>? Alone(string text, CancellationToken cancellationToken) =>
        EncodeProbe(text, Model.MaxInputTokens) is { } ids && Infer([ids], ids.Length, cancellationToken)[0] is { } vector
            ? new ReadOnlyMemory<float>(vector)
            : null;

    private async Task<EmbeddingDeviceStatus> ApplyAsync(
        Func<double> compare, IDeviceVectorPolicy? policy, DeviceVectorReference reference, CancellationToken cancellationToken)
    {
        Enter();
        try
        {
            var refused = new EmbeddingDeviceStatus(DeviceId, EmbeddingDeviceState.Inconsistent)
            {
                Reference = reference, Decision = DeviceVectorDecision.Refuse, Error = EngineMessageCodes.EmbeddingDeviceMismatch,
            };
            // Before the first decision nothing may be computed for the index.
            Interlocked.CompareExchange(ref _vectorStatus, refused, null);
            try
            {
                var cosine = await Task.Run(compare, cancellationToken);
                var status = await OnnxEmbeddingProvider.CompareAsync(
                    policy ?? DeviceVectorPolicies.Default, Model.Space.Id, new EmbeddingDeviceStatus(DeviceId, EmbeddingDeviceState.Active),
                    cosine, reference, cancellationToken);
                if (status.Decision == DeviceVectorDecision.Refuse)
                {
                    status = status with { State = EmbeddingDeviceState.Inconsistent, Error = EngineMessageCodes.EmbeddingDeviceMismatch };
                }
                return _vectorStatus = status;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                _vectorStatus = refused;
                throw;
            }
        }
        finally
        {
            Leave();
        }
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
    /// <see cref="EngineMessageCodes.EmbeddingDeviceMismatch"/>: <see cref="VectorStatus"/> says <see cref="DeviceVectorDecision.Refuse"/> or
    /// <see cref="DeviceVectorDecision.QueriesOnly"/>; the texts of this method count as passages.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The session was disposed before the call.</exception>
    public float[]?[] Run(IReadOnlyList<int[]> texts, int paddedLength, CancellationToken cancellationToken = default) =>
        RunFor(EmbeddingPurpose.Passage, texts, paddedLength, cancellationToken);

    /// <summary>
    /// <see cref="Run"/> for queries, whose vectors the application does not put into the index: also a device with
    /// <see cref="DeviceVectorDecision.QueriesOnly"/> computes them.
    /// </summary>
    /// <param name="texts">As for <see cref="Run"/>.</param>
    /// <param name="paddedLength">As for <see cref="Run"/>.</param>
    /// <param name="cancellationToken">Stops the inference, or the wait for the one before it.</param>
    /// <exception cref="ArgumentException">As for <see cref="Run"/>.</exception>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingTextFailed"/> as for <see cref="Run"/>; <see cref="EngineMessageCodes.EmbeddingDeviceMismatch"/>:
    /// <see cref="VectorStatus"/> says <see cref="DeviceVectorDecision.Refuse"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The session was disposed before the call.</exception>
    public float[]?[] RunQueries(IReadOnlyList<int[]> texts, int paddedLength, CancellationToken cancellationToken = default) =>
        RunFor(EmbeddingPurpose.Query, texts, paddedLength, cancellationToken);

    private float[]?[] RunFor(EmbeddingPurpose purpose, IReadOnlyList<int[]> texts, int paddedLength, CancellationToken cancellationToken)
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
            if (_vectorStatus is { } status && (status.Decision == DeviceVectorDecision.Refuse
                || status.Decision == DeviceVectorDecision.QueriesOnly && purpose == EmbeddingPurpose.Passage))
            {
                throw new EmbeddingException(OnnxEmbeddingProvider.Mismatch(status));
            }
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
            return Probes(cancellationToken);
        }
        finally
        {
            Leave();
        }
    }

    private IReadOnlyList<ReadOnlyMemory<float>>? Probes(CancellationToken cancellationToken)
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

    /// <summary>
    /// Checks the device with texts of the application: computes every text alone and compares the vectors with stored ones, then computes the texts in
    /// batches and compares each vector with the one the text had alone. It blocks the calling thread, and decides and stores nothing.
    /// </summary>
    /// <remarks>
    /// The texts of the engine are checked with <see cref="ComputeProbes"/>. To compare with more than one record, compare
    /// <see cref="EmbeddingDeviceCheck.Current"/> with the others (<see cref="EmbeddingProbeRecord.CompareWith"/>): that needs no inference.
    /// </remarks>
    /// <param name="texts">
    /// The texts, 1 to <see cref="EmbeddingProbeRecord.MaxTexts"/>, exactly as the tokenizer shall get them: the engine adds no prefix. Take short and
    /// long ones: a mistake of a device can concern long texts only.
    /// </param>
    /// <param name="stored">
    /// The record to compare with: the same texts in the same order, with the vectors of the device that made the index. Null: none, for the first
    /// check of an application.
    /// </param>
    /// <param name="options">Limits for the tokens. Null: the defaults.</param>
    /// <param name="cancellationToken">Stops the inferences; there is no result then.</param>
    /// <exception cref="ArgumentException">
    /// There is no text or too many, a text is null, a limit is not positive, or <paramref name="stored"/> has other texts or vectors of another length than
    /// <see cref="VectorSpace.Dimensions"/>.
    /// </exception>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingTextFailed"/>: an inference failed, for example because the memory of the device has no room for a batch; the
    /// session stays usable. <see cref="EngineMessageCodes.EmbeddingModelInvalid"/>: the tokenizer is damaged. A text that the tokenizer cannot
    /// encode is no error: it has no usable vector.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The session was disposed before the call.</exception>
    public EmbeddingDeviceCheck CheckDevice(
        IReadOnlyList<string> texts, EmbeddingProbeRecord? stored = null, EmbeddingDeviceCheckOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        string[] probes = [.. texts];
        if (probes.Length is 0 or > EmbeddingProbeRecord.MaxTexts || probes.Contains(null))
        {
            throw new ArgumentException($"A check has 1 to {EmbeddingProbeRecord.MaxTexts} texts, none of them null.", nameof(texts));
        }
        if (stored is not null && !stored.Texts.SequenceEqual(probes, StringComparer.Ordinal))
        {
            throw new ArgumentException("The stored vectors belong to other texts.", nameof(stored));
        }
        if (stored is not null && stored.Vectors[0].Length != Model.Space.Dimensions)
        {
            throw new ArgumentException("The stored vectors have another length than those of the model.", nameof(stored));
        }
        options ??= new EmbeddingDeviceCheckOptions();
        if (options.MaxTokens is <= 0 || options.MaxBatchTokens is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "A limit must be positive.");
        }
        var maxTokens = Math.Min(options.MaxTokens ?? Model.MaxInputTokens, Model.MaxInputTokens);
        var maxBatchTokens = options.MaxBatchTokens ?? (_batches ? new OnnxEmbeddingOptions().MaxBatchTokens : 1);

        Enter();
        try
        {
            int[]?[] encoded = [.. probes.Select(text => EncodeProbe(text, maxTokens))];
            // Alone and without padding, as the vectors of a record are made.
            float[]?[] alone = [.. encoded.Select(ids => ids is null ? null : Infer([ids], ids.Length, cancellationToken)[0])];
            var vectors = alone.Select(vector => vector is null ? (ReadOnlyMemory<float>?)null : new ReadOnlyMemory<float>(vector));
            return new EmbeddingDeviceCheck(DeviceId, Model.Space.Id, ProbeIdentity)
            {
                Stored = stored?.Compare(vectors),
                Batched = maxBatchTokens > 1 ? CompareBatches(encoded, alone, maxBatchTokens, cancellationToken) : null,
                Current = alone.Contains(null) ? null : new EmbeddingProbeRecord(probes, [.. vectors.Select(vector => vector!.Value)]),
            };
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
        GpuMemoryBudget? gpuMemory, CancellationToken cancellationToken)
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
            // There are no options here: the working memory is bounded as by default of OnnxEmbeddingOptions.MemoryBudgetBytes.
            GpuMemoryEstimate.Count(gpuMemory, session, device, model, () => GpuMemoryEstimate.Session(
                model, GpuMemoryEstimate.WeightsBytes(model, folder.Folder), shapes?.Length ?? 1, 1, 0, 1L << 30));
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

    /// <summary>
    /// The token ids of a text of the application, in an array of its own; null when the tokenizer has none for it.
    /// </summary>
    /// <exception cref="EmbeddingException">The tokenizer is damaged.</exception>
    private int[]? EncodeProbe(string text, int maxTokens)
    {
        try
        {
            int[] ids = [.. _tokenizer.Encode(text, maxTokens)];
            // A graph reads a negative id as a place from the end of its table.
            return ids.Length == 0 || ids.AsSpan().ContainsAnyInRange(int.MinValue, -1) ? null : ids;
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            // The two errors IEmbeddingTokenizer.Encode has for a text.
            return null;
        }
        catch (Exception exception) when (EmbeddingTokenizer.IsInvalidFile(exception))
        {
            throw EmbeddingTokenizer.InvalidFile(exception);
        }
    }

    /// <summary>The vectors of the texts alone against those in batches; null when no two texts share one.</summary>
    private EmbeddingCosines? CompareBatches(int[]?[] encoded, float[]?[] alone, int maxBatchTokens, CancellationToken cancellationToken)
    {
        var expected = new Dictionary<int[], float[]?>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < encoded.Length; i++)
        {
            if (encoded[i] is { } ids)
            {
                expected.Add(ids, alone[i]);
            }
        }
        var cosines = new List<double>();
        // A batch of one text would only repeat the inference before, and its cosine of 1 would hide that nothing was compared.
        foreach (var batch in BatchMeasuring.Form([.. expected.Keys], maxBatchTokens, _session.PlacesFor).Where(batch => batch.Texts.Length > 1))
        {
            foreach (var (ids, vector) in batch.Texts.Zip(Infer(batch.Texts, batch.PaddedLength, cancellationToken)))
            {
                switch (expected[ids], vector)
                {
                    case (null, null):
                        // No vector either way: nothing to compare.
                        break;
                    case ({ } before, { } together):
                        cosines.Add(PoolingMath.Cosine(before, together));
                        break;
                    default:
                        cosines.Add(0);
                        break;
                }
            }
        }
        return EmbeddingCosines.Of(cosines);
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
                EngineMessage.Create(EngineMessageCodes.EmbeddingTextFailed, ("Error", exception.GetType().Name), ("Message", exception.Message)),
                exception);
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
