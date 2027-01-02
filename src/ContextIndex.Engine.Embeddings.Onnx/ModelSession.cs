// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// One model on one device: a native session, or one per shape of the device (<see cref="IExecutionProviderModule.Shapes"/>), with the names of
/// its inputs and outputs. Safe to run from several threads. On a device
/// whose sessions take turns (<see cref="IProviderLibraryDevice.Turn"/>), it waits for the turn. It can have several users
/// (<see cref="TryShare"/>); the last one frees it.
/// </summary>
internal sealed class ModelSession : IDisposable
{
    private const string PastPrefix = "past_key_values.";

    private const string SentenceOutput = "sentence_embedding";
    
    /// <summary>The smallest similarity of the vectors of one text in two shapes.</summary>
    internal const double MinShapeCosine = 0.999;

    /// <summary>One per shape, in their order; one alone for any shape.</summary>
    private readonly InferenceSession[] _sessions;
    private readonly SemaphoreSlim? _turn;

    /// <summary>Held by the inference that runs, where a session runs one at a time: the users do not know of each other.</summary>
    private readonly SemaphoreSlim? _exclusive;
    private readonly OnnxEmbeddingModel _model;
    private readonly int _padId;
    private readonly bool _allowZeroVectors;
    private readonly string[] _inputs;
    private readonly string _output;
    private int _users = 1;

    private ModelSession(
        InferenceSession[] sessions, EmbeddingInputShape[]? shapes, OnnxEmbeddingModel model, int padId, bool allowZeroVectors, SemaphoreSlim? turn,
        bool concurrent)
    {
        _sessions = sessions;
        _exclusive = concurrent ? null : new SemaphoreSlim(1, 1);
        Shapes = shapes;
        _turn = turn;
        _model = model;
        _padId = padId;
        _allowZeroVectors = allowZeroVectors;
        // The sessions of all shapes come from one file.
        _inputs = [.. sessions[0].InputMetadata.Keys];
        if (!_inputs.All(name => IsTokenInput(name) || IsPastInput(name)))
        {
            throw new InvalidDataException("The model has an unknown input.");
        }
        _output = SelectOutput(model.Pooling, [.. sessions[0].OutputMetadata.Keys]);
    }

    /// <summary>The shapes from <see cref="FixedShapes.Of"/>; null for any shape.</summary>
    public EmbeddingInputShape[]? Shapes { get; }

    /// <summary>Opens the sessions and checks them against the definition; when one does not fit or open, all are closed.</summary>
    /// <param name="open">Opens the graph on a device.</param>
    /// <param name="device">The device.</param>
    /// <param name="shapes">Its shapes from <see cref="FixedShapes.Of"/>.</param>
    /// <param name="graph">The graph.</param>
    /// <param name="model">The definition of the model.</param>
    /// <param name="padId">The token for the padding.</param>
    /// <param name="allowZeroVectors">
    /// An all-zero vector is kept instead of becoming unusable (<see cref="PoolingMath.Finish"/>); for a deliberate test or stub device.
    /// </param>
    /// <param name="cancellationToken">Stops between two shapes: a device can need minutes to compile one.</param>
    public static ModelSession Open(
        Func<IExecutionProviderModule, DeviceGraph, InferenceSession> open, IExecutionProviderModule device, EmbeddingInputShape[]? shapes,
        DeviceGraph graph, OnnxEmbeddingModel model, int padId, CancellationToken cancellationToken, bool allowZeroVectors = false)
    {
        var turn = TurnOf(device);
        var sessions = new List<InferenceSession>();
        try
        {
            if (shapes is null)
            {
                sessions.Add(open(device, graph));
            }
            else
            {
                IReadOnlyList<GraphInput>? inputs = null;
                foreach (var shape in shapes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (graph.Prepared is { } prepared)
                    {
                        var (module, compiled) = prepared.For(shape, graph);
                        sessions.Add(open(FixedShapes.Device(module, GraphInputs.Read(compiled), shape), compiled));
                    }
                    else
                    {
                        sessions.Add(open(FixedShapes.Device(device, inputs ??= GraphInputs.Read(graph), shape), graph));
                    }
                }
            }
            return new ModelSession([.. sessions], shapes, model, padId, allowZeroVectors, turn, device.AllowsConcurrentRuns);
        }
        catch
        {
            sessions.ForEach(session => Close(session, turn));
            throw;
        }
    }

    /// <summary>The turn of a device; null when its sessions need none.</summary>
    public static SemaphoreSlim? TurnOf(IExecutionProviderModule device) => (device as IProviderLibraryDevice)?.Turn;

    /// <summary>Closes a session in its turn.</summary>
    private static void Close(InferenceSession session, SemaphoreSlim? turn)
    {
        turn?.Wait();
        try
        {
            session.Dispose();
        }
        finally
        {
            turn?.Release();
        }
    }

    /// <summary>An input with one number per token.</summary>
    internal static bool IsTokenInput(string name) => name is "input_ids" or "attention_mask" or "token_type_ids" or "position_ids";

    /// <summary>A part of the cache that exports of text generators expect; it is fed empty.</summary>
    internal static bool IsPastInput(string name) => name.StartsWith(PastPrefix, StringComparison.Ordinal);

    /// <summary>The output that fits the pooling.</summary>
    internal static string SelectOutput(EmbeddingPooling pooling, IReadOnlyCollection<string> outputs)
    {
        string[] wanted = pooling == EmbeddingPooling.Model ? [SentenceOutput] : ["last_hidden_state", "token_embeddings"];
        return wanted.FirstOrDefault(name => outputs.Contains(name))
            ?? throw new InvalidDataException("The model has no output that fits the pooling.");
    }

    /// <summary>
    /// The most texts for a batch whose longest one has this many tokens: the places of the shape a text of this length alone goes to. Null: the
    /// device takes any number.
    /// </summary>
    public int? PlacesFor(int longest) =>
        Shapes?.Where(shape => shape.Tokens >= longest).GroupBy(shape => shape.Tokens).FirstOrDefault()?.Max(shape => shape.Texts);

    /// <summary>Whether one inference can take so many texts of up to so many tokens.</summary>
    public bool Holds(int texts, int longest) => Shapes is null || Shapes.Any(shape => shape.Tokens >= longest && shape.Texts >= texts);

    /// <summary>The texts and tokens the device computes for a batch, padding and free places included.</summary>
    public (int Texts, int Tokens) SizeOf(IReadOnlyList<int[]> texts, int length) => Select(texts, length).Size;

    /// <summary>All texts in as few inferences as the device allows, in their order.</summary>
    public float[]?[] RunTogether(IReadOnlyList<int[]> texts, CancellationToken cancellationToken) =>
        [.. texts.Chunk(PlacesFor(texts.Max(text => text.Length)) ?? texts.Count)
            .SelectMany(batch => Run(batch, OnnxEmbeddingProvider.Padded(batch.Max(text => text.Length)), cancellationToken))];

    /// <summary>
    /// Compares the shapes with each other. Every shape is a graph of its own to the device, and a short text alone reaches only the first one:
    /// a mistake in a longer one would come to light in the index only.
    /// </summary>
    /// <param name="probes">The probe texts.</param>
    /// <param name="cancellationToken">Stops the inferences.</param>
    /// <exception cref="NotSupportedException">A text gets another vector in another shape.</exception>
    public void CheckShapes(IReadOnlyList<int[]> probes, CancellationToken cancellationToken)
    {
        if (Shapes is null)
        {
            return;
        }
        int[]? compared = null;
        float[]? expected = null;
        for (var i = 0; i < Shapes.Length - 1; i++)
        {
            if (probes.Where(probe => probe.Length <= Shapes[i].Tokens).MaxBy(probe => probe.Length) is not { } probe)
            {
                continue;
            }
            if (!ReferenceEquals(probe, compared))
            {
                expected = Run(_sessions[^1], SizeOf(Shapes[^1]), [probe], cancellationToken)[0];
                compared = probe;
            }
            var actual = Run(_sessions[i], SizeOf(Shapes[i]), [probe], cancellationToken)[0];
            if (expected is null || actual is null ? expected != actual : !(PoolingMath.Cosine(expected, actual) >= MinShapeCosine))
            {
                throw new NotSupportedException("The device computes another vector for the same text in another shape.");
            }
        }
    }

    /// <summary>
    /// One inference over texts padded to <paramref name="length"/>, or to the smallest shape of the device that holds them. A vector that cannot
    /// be used (all zero, not finite) is null. Cancelling stops the inference.
    /// </summary>
    public float[]?[] Run(IReadOnlyList<int[]> texts, int length, CancellationToken cancellationToken)
    {
        var (session, size) = Select(texts, length);
        return Run(session, size, texts, cancellationToken);
    }

    /// <summary>The session for a batch and what it computes.</summary>
    /// <remarks>Without shapes the size can be 0: a damaged tokenizer can give a text no token.</remarks>
    private (InferenceSession Session, (int Texts, int Tokens) Size) Select(IReadOnlyList<int[]> texts, int length)
    {
        if (Shapes is null)
        {
            return (_sessions[0], (texts.Count, length));
        }
        var longest = texts.Max(text => text.Length);
        for (var i = 0; i < Shapes.Length; i++)
        {
            if (Shapes[i].Tokens >= longest && Shapes[i].Texts >= texts.Count)
            {
                return (_sessions[i], SizeOf(Shapes[i]));
            }
        }
        throw new ArgumentException("No shape of the device holds the texts.", nameof(texts));
    }

    private static (int Texts, int Tokens) SizeOf(EmbeddingInputShape shape) => (shape.Texts, shape.Tokens);

    private float[]?[] Run(InferenceSession session, (int Texts, int Tokens) size, IReadOnlyList<int[]> texts, CancellationToken cancellationToken)
    {
        var (count, length) = size;
        var ids = new long[count * length];
        var mask = new long[count * length];
        var positions = new long[count * length];
        for (var row = 0; row < count; row++)
        {
            // A free place of a shape gets the last text again: an empty row could give a model without a token values that are not finite.
            var text = texts[Math.Min(row, texts.Count - 1)];
            for (var i = 0; i < length; i++)
            {
                var index = row * length + i;
                var real = i < text.Length;
                positions[index] = i;
                ids[index] = real ? text[i] : _padId;
                mask[index] = real ? 1 : 0;
            }
        }

        long[] shape = [count, length];
        var values = new List<OrtValue>(_inputs.Length);
        try
        {
            // Labelled as ordinary CPU memory: some execution providers refuse the label of the shorter overload.
            using var memory = new OrtMemoryInfo("Cpu", OrtAllocatorType.DeviceAllocator, 0, OrtMemType.Default);
            foreach (var name in _inputs)
            {
                values.Add(name switch
                {
                    "input_ids" => OrtValue.CreateTensorValueFromMemory(memory, ids.AsMemory(), shape),
                    "attention_mask" => OrtValue.CreateTensorValueFromMemory(memory, mask.AsMemory(), shape),
                    "position_ids" => OrtValue.CreateTensorValueFromMemory(memory, positions.AsMemory(), shape),
                    "token_type_ids" => OrtValue.CreateTensorValueFromMemory(memory, new long[count * length].AsMemory(), shape),
                    _ => EmptyPast(session.InputMetadata[name], count),
                });
            }
            using var options = new RunOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL };
            using var registration = cancellationToken.Register(static state => ((RunOptions)state!).Terminate = true, options);
            cancellationToken.ThrowIfCancellationRequested();
            _exclusive?.Wait(cancellationToken);
            try
            {
                _turn?.Wait(cancellationToken);
                try
                {
                    using var outputs = session.Run(options, _inputs, values, [_output]);
                    return Read(outputs[0], texts, size);
                }
                finally
                {
                    _turn?.Release();
                }
            }
            finally
            {
                _exclusive?.Release();
            }
        }
        catch (OnnxRuntimeException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        finally
        {
            foreach (var value in values)
            {
                value.Dispose();
            }
        }
    }

    /// <summary>Its last user has left.</summary>
    public bool IsFreed => Volatile.Read(ref _users) <= 0;

    /// <summary>Adds a user, who disposes the session too. False: its last user has freed it.</summary>
    public bool TryShare()
    {
        for (var users = Volatile.Read(ref _users); users > 0;)
        {
            var before = Interlocked.CompareExchange(ref _users, users + 1, users);
            if (before == users)
            {
                return true;
            }
            users = before;
        }
        return false;
    }

    /// <summary>Its place in the shared GPU memory budget; given back when the last user leaves.</summary>
    public GpuMemoryReservation? Reservation { get; set; }

    /// <summary>Call it once per user. The last one frees the session.</summary>
    public void Dispose()
    {
        if (Interlocked.Decrement(ref _users) != 0)
        {
            return;
        }
        foreach (var session in _sessions)
        {
            Close(session, _turn);
        }
        Reservation?.Dispose();
    }

    private float[]?[] Read(OrtValue output, IReadOnlyList<int[]> texts, (int Texts, int Tokens) size)
    {
        var (count, length) = size;
        var info = output.GetTensorTypeAndShape();
        var dimensions = (int)info.Shape[^1];
        var states = _model.Pooling == EmbeddingPooling.Model ? 1L : length;
        if (dimensions != _model.ModelDimensions || info.ElementCount != count * states * dimensions)
        {
            throw new InvalidDataException("The model returned vectors of another length than its definition says.");
        }
        ReadOnlySpan<float> data;
        if (info.ElementDataType == TensorElementType.Float16)
        {
            var half = output.GetTensorDataAsSpan<Float16>();
            var converted = new float[half.Length];
            for (var i = 0; i < converted.Length; i++)
            {
                converted[i] = (float)half[i];
            }
            data = converted;
        }
        else
        {
            data = output.GetTensorDataAsSpan<float>();
        }
        var vectors = new float[]?[texts.Count];
        for (var text = 0; text < vectors.Length; text++)
        {
            var pooled = _model.Pooling == EmbeddingPooling.Model
                ? data.Slice(text * dimensions, dimensions).ToArray()
                : PoolingMath.Pool(_model.Pooling, data, text, length, texts[text].Length, dimensions);
            vectors[text] = PoolingMath.Finish(pooled, _model.CutDimensions ?? dimensions, _model.Normalization, _allowZeroVectors);
        }
        return vectors;
    }

    /// <summary>A key/value cache of length 0, which exports of text generators expect as an input.</summary>
    private static OrtValue EmptyPast(NodeMetadata input, int texts) => OrtValue.CreateAllocatedTensorValue(
        OrtAllocator.DefaultInstance, input.ElementDataType,
        [.. input.Dimensions.Select((size, axis) => size > 0 ? size : axis == 0 ? texts : 0L)]);
}

/// <summary>A device that is in use, with the inferences it may run at the same time.</summary>
internal sealed record PooledDevice(IExecutionProviderModule Module, ModelSession Session, int Slots, bool PadsBatches) : IDisposable
{
    /// <summary>The sessions of the slots after the first one, when every slot has its own; empty when all slots share <see cref="Session"/>.</summary>
    public IReadOnlyList<ModelSession> MoreSessions { get; init; } = [];

    /// <summary>The most padded tokens in one of its batches.</summary>
    public required int MaxBatchTokens { get; init; }

    /// <summary>Its vectors differ from the stored ones, and its results say so.</summary>
    public bool Deviates { get; init; }

    /// <summary>Shared by the copies for the slots.</summary>
    public DeviceHealth Health { get; } = new();

    /// <summary>The device as one of its slots uses it.</summary>
    public PooledDevice ForSlot(int slot) => slot == 0 || MoreSessions.Count == 0 ? this : this with { Session = MoreSessions[slot - 1] };

    public void Dispose()
    {
        Session.Dispose();
        foreach (var session in MoreSessions)
        {
            session.Dispose();
        }
    }
}

/// <summary>A loaded model: its tokenizer and its devices. A pool has one of these per device.</summary>
internal sealed class LoadedModel(IEmbeddingTokenizer tokenizer, IReadOnlyList<PooledDevice> devices) : IDisposable
{
    /// <summary>Free inference slots; calls that run at the same time share them.</summary>
    private readonly Queue<PooledDevice> _free = new(Interleave(devices));
    private readonly SemaphoreSlim _available = new(devices.Sum(device => device.Slots));

    /// <summary>The slots of the devices that were not removed; guarded by <see cref="_free"/>.</summary>
    private int _usable = devices.Sum(device => device.Slots);

    public IEmbeddingTokenizer Tokenizer => tokenizer;

    public IReadOnlyList<PooledDevice> Devices => devices;

    public int Slots { get; } = devices.Sum(device => device.Slots);

    /// <summary>Calls that use the model; guarded by the provider.</summary>
    public int Users { get; set; }

    /// <summary>The model is disposed when its last user leaves; guarded by the provider.</summary>
    public bool Retired { get; set; }

    /// <summary>The devices it was loaded for.</summary>
    public required DeviceChoice Choice { get; init; }

    /// <summary>The one its sessions are registered for (<see cref="DeviceChoice.Sessions"/>).</summary>
    public required SessionHolder Holder { get; init; }

    /// <summary>The vectors of the probe texts a device that takes over is compared with, when none are stored.</summary>
    public required float[]?[] Reference { get; init; }

    /// <summary>What the devices were compared with at the load; null: with nothing.</summary>
    public DeviceVectorReference? ComparedWith { get; init; }

    /// <summary>What the resource budget allowed at the load, as far as the devices have such kinds (<see cref="DeviceChoice.Relevant"/>).</summary>
    public required AllowedDevices Allowed { get; init; }

    /// <summary>What became of the devices at the load and since; guarded by the provider.</summary>
    public required IReadOnlyList<EmbeddingDeviceStatus> Statuses { get; set; }

    /// <summary>The token ids of the shortest probe text, to tell a lost device from a text it cannot process.</summary>
    public required int[] ShortestProbe { get; init; }

    /// <summary>Why the device may not compute passages; null when it may.</summary>
    public EngineMessage? PassagesRefused { get; init; }

    /// <summary>All its sessions.</summary>
    public IEnumerable<ModelSession> Sessions => devices.SelectMany(device => device.MoreSessions.Prepend(device.Session));

    /// <summary>A free slot; null when every device was removed.</summary>
    public async ValueTask<PooledDevice?> RentAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            await _available.WaitAsync(cancellationToken);
            lock (_free)
            {
                if (_usable == 0)
                {
                    // Wakes the next one that waits.
                    _available.Release();
                    return null;
                }
                if (_free.Dequeue() is { Health.Removed: false } device)
                {
                    return device;
                }
                // A slot of a removed device leaves the queue together with its place in the semaphore.
            }
        }
    }

    public void Return(PooledDevice device)
    {
        lock (_free)
        {
            if (device.Health.Removed)
            {
                return;
            }
            _free.Enqueue(device);
        }
        _available.Release();
    }

    /// <summary>Gives a device no more texts, once. Returns true when no device is left.</summary>
    public bool Remove(PooledDevice device)
    {
        lock (_free)
        {
            device.Health.Removed = true;
            _usable -= device.Slots;
            if (_usable > 0)
            {
                return false;
            }
        }
        _available.Release();
        return true;
    }

    public void Dispose()
    {
        foreach (var device in devices)
        {
            device.Dispose();
        }
        _available.Dispose();
    }

    private static IEnumerable<PooledDevice> Interleave(IReadOnlyList<PooledDevice> devices) =>
        devices.SelectMany(device => Enumerable.Range(0, device.Slots).Select(slot => (device, slot)))
            .OrderBy(entry => entry.slot)
            .Select(entry => entry.device.ForSlot(entry.slot));
}
