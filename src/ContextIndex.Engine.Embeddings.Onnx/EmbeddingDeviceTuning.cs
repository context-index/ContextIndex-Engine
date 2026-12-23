// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// How one device is used, in place of the options for all devices. The package never chooses the values: an application takes them from
/// <see cref="OnnxEmbeddingSession.Measure"/> or from what it knows about the device, for example small batches for an integrated GPU.
/// </summary>
public sealed record EmbeddingDeviceTuning
{
    /// <summary>
    /// The most padded tokens in one batch, at least 1; a longer text runs alone. Null: <see cref="OnnxEmbeddingOptions.MaxBatchTokens"/>. Without
    /// effect on a device without batches (<see cref="IExecutionProviderModule.UsesBatches"/>) or with fixed shapes
    /// (<see cref="IExecutionProviderModule.Shapes"/>).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is below 1.</exception>
    public int? MaxBatchTokens
    {
        get;
        init => field = AtLeastOne(value, nameof(MaxBatchTokens));
    }

    /// <summary>
    /// Inferences at the same time, at least 1. Null: <see cref="OnnxEmbeddingOptions.BatchesPerDevice"/>, or
    /// <see cref="OnnxEmbeddingOptions.Parallelism"/> on a device without batches. Where one session runs one inference at a time
    /// (<see cref="IExecutionProviderModule.AllowsConcurrentRuns"/>), it is a number of sessions, each with its own copy of the weights in the
    /// memory of the device.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is below 1.</exception>
    public int? ParallelBatches
    {
        get;
        init => field = AtLeastOne(value, nameof(ParallelBatches));
    }

    private static int? AtLeastOne(int? value, string name) =>
        value < 1 ? throw new ArgumentOutOfRangeException(name, value, "The value must be at least 1.") : value;
}
