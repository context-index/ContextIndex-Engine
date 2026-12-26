// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>A device that knows the adapter it computes on.</summary>
internal interface IAdapterDevice
{
    GpuAdapter? Adapter { get; }
}

/// <summary>
/// What sessions take of the memory of a GPU, as an estimate, not a measurement: every session holds the weights, about the size of the model files,
/// once for each of its shapes, and computes one batch of the longest texts at a time, at most the working memory budget.
/// </summary>
internal static class GpuMemoryEstimate
{
    /// <summary>The GPU of a device; null: it is none, or which one is not known.</summary>
    public static GpuAdapter? GpuOf(IExecutionProviderModule module)
    {
        if (DeviceChoice.KindOf(module) is EmbeddingDeviceKind.Cpu or EmbeddingDeviceKind.Npu)
        {
            return null;
        }
        if ((module as IAdapterDevice)?.Adapter is { } adapter)
        {
            return adapter;
        }
        var info = module.Info;
        return info.GpuId is not { } id ? null : new GpuAdapter(id, module.DeviceId)
        {
            Kind = info.SharesSystemMemory ? GpuKind.Integrated : GpuKind.Unknown,
            MemoryBytes = info.MemoryBytes ?? 0,
        };
    }

    public static long WeightsBytes(OnnxEmbeddingModel model, string folder) =>
        model.WeightFiles.Prepend(model.ModelFile).Sum(file => new FileInfo(Path.Combine(folder, file)).Length);

    /// <param name="model">The definition of the model.</param>
    /// <param name="weights">See <see cref="WeightsBytes"/>.</param>
    /// <param name="shapes">The shapes of the device; null: one session for any shape.</param>
    /// <param name="batches">The batches the session computes at the same time.</param>
    /// <param name="maxBatchTokens">The most padded tokens of a batch; 0: one text.</param>
    /// <param name="workingBudget">The most working memory of all inferences.</param>
    public static long Session(OnnxEmbeddingModel model, long weights, int shapes, int batches, int maxBatchTokens, long workingBudget)
    {
        var length = model.MaxInputTokens;
        var batch = MemoryGate.Estimate(Math.Max(1, maxBatchTokens / length), length, model.ModelDimensions);
        return (weights * Math.Max(1, shapes)) + (long)Math.Min((double)batch * batches, workingBudget);
    }

    /// <summary>Counts an open session, once.</summary>
    public static void Count(GpuMemoryBudget? budget, ModelSession session, IExecutionProviderModule module, OnnxEmbeddingModel model, Func<long> bytes)
    {
        if (budget is not null && session.Reservation is null && GpuOf(module) is { } gpu)
        {
            session.Reservation = budget.Reserve(gpu, ModelKind.Embedding, model.Id, bytes());
        }
    }
}
