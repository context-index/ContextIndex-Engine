// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>The shapes of a device: which ones a model can use, and how a session gets one. The graph file stays as it is.</summary>
internal static class FixedShapes
{
    private const string NotFixable = "An input of the graph cannot get a fixed size.";

    /// <summary>The shapes of the device, the shortest and then the smallest first; null when it takes any shape.</summary>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingDeviceShapesTooShort"/>. A text is never cut for a device: its vector would be another one.
    /// </exception>
    /// <exception cref="ArgumentException">A shape is null or too large for an array.</exception>
    public static EmbeddingInputShape[]? Of(IExecutionProviderModule device, OnnxEmbeddingModel model)
    {
        if (device.Shapes is not { } declared)
        {
            return null;
        }
        EmbeddingInputShape[] shapes = [.. declared];
        if (shapes.Any(shape => shape is null || (long)shape.Texts * shape.Tokens > Array.MaxLength))
        {
            throw new ArgumentException("A shape of the device is null or too large.");
        }
        var longest = shapes.Select(shape => shape.Tokens).DefaultIfEmpty().Max();
        return longest >= model.MaxInputTokens
            ? [.. shapes.Distinct().OrderBy(shape => shape.Tokens).ThenBy(shape => shape.Texts)]
            : throw new EmbeddingException(EngineMessage.Create(
                EngineMessageCodes.EmbeddingDeviceShapesTooShort,
                ("Device", device.DeviceId), ("Longest", longest), ("Needed", model.MaxInputTokens)));
    }

    /// <summary>The device with a session of this shape. An input that has the shape already, as in a compiled graph, needs nothing.</summary>
    /// <exception cref="NotSupportedException">The graph has another fixed size, a size without a name, or a key/value cache.</exception>
    public static IExecutionProviderModule Device(IExecutionProviderModule device, IReadOnlyList<GraphInput> inputs, EmbeddingInputShape shape)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            if (ModelSession.IsPastInput(input.Name))
            {
                throw new NotSupportedException("A graph with a key/value cache has no fixed shape.");
            }
            if (!ModelSession.IsTokenInput(input.Name))
            {
                continue;
            }
            if (input.Dimensions.Count != 2)
            {
                throw new NotSupportedException(NotFixable);
            }
            Fix(input.Dimensions[0], shape.Texts);
            Fix(input.Dimensions[1], shape.Tokens);
        }
        return new ShapedModule(device, sizes);

        void Fix(GraphDimension dimension, long size)
        {
            if (dimension.Size == size)
            {
                return;
            }
            // One name for the texts and the tokens cannot have two sizes.
            if (dimension.Size is not null || string.IsNullOrEmpty(dimension.Name)
                || (!sizes.TryAdd(dimension.Name, size) && sizes[dimension.Name] != size))
            {
                throw new NotSupportedException(NotFixable);
            }
        }
    }

    /// <summary>The device, with the sizes in the options of the session. ONNX Runtime sets them before the provider sees the graph.</summary>
    private sealed class ShapedModule(IExecutionProviderModule device, IReadOnlyDictionary<string, long> sizes)
        : IExecutionProviderModule, IProviderLibraryDevice
    {
        public string DeviceId => device.DeviceId;

        public EmbeddingDeviceInfo Info => device.Info;

        public bool UsesBatches => device.UsesBatches;

        public bool AllowsConcurrentRuns => device.AllowsConcurrentRuns;

        public EmbeddingDeviceTuning? Tuning => device.Tuning;

        public IReadOnlyList<EmbeddingInputShape>? Shapes => device.Shapes;

        public void Configure(SessionOptions options)
        {
            foreach (var (name, size) in sizes)
            {
                options.AddFreeDimensionOverrideByName(name, size);
            }
            device.Configure(options);
        }

        public EmbeddingLibraryTelemetry? CheckLibrary() => (device as IProviderLibraryDevice)?.CheckLibrary();

        public SemaphoreSlim? Turn => ModelSession.TurnOf(device);
    }
}
