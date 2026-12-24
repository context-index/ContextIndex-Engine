// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>A device for the weights.</summary>
/// <param name="Gpu">The graphics processor; null: not described, or the processor.</param>
/// <param name="Index">The place in the order of llama.cpp when the application chose by it; null: by <paramref name="Gpu"/>.</param>
internal sealed record LlamaTarget(GpuAdapter? Gpu, int? Index = null)
{
    public static LlamaTarget Processor { get; } = new(null, null);

    public bool IsGpu => Gpu is not null || Index is not null;

    /// <summary>What a failed graphics processor is remembered by.</summary>
    public string Key => Gpu?.Id ?? "#" + Index;
}

/// <summary>Where a model may be loaded, best first.</summary>
/// <param name="Targets">At least one.</param>
/// <param name="Warning">Why the graphics processor that was asked for is not among them; null: it is, or none was asked for.</param>
internal sealed record GpuPlan(IReadOnlyList<LlamaTarget> Targets, string? Warning);

/// <summary>Chooses the devices of a load. A pure function of the options and of what is there.</summary>
internal static class GpuChoice
{
    /// <summary>Discrete ones first, integrated ones last, otherwise in the order of llama.cpp.</summary>
    public static IEnumerable<GpuAdapter> BestFirst(IEnumerable<GpuAdapter> gpus) =>
        gpus.OrderBy(gpu => gpu.Kind switch { GpuKind.Discrete => 0, GpuKind.Integrated => 2, _ => 1 });

    /// <param name="options">The options of the model.</param>
    /// <param name="gpus">See <see cref="ILlamaBackend.Gpus"/>.</param>
    /// <param name="failed">The keys of the graphics processors that failed before.</param>
    public static GpuPlan Plan(LlamaCppModelOptions options, IReadOnlyList<GpuAdapter>? gpus, IReadOnlyCollection<string> failed)
    {
        if (options.GpuLayers == 0)
        {
            return new GpuPlan([LlamaTarget.Processor], null);
        }
        var chosen = Chosen(options, gpus);
        var targets = new List<LlamaTarget>();
        if (chosen is not null)
        {
            targets.Add(chosen);
        }
        if (options.GpuFallback == LlamaCppGpuFallback.NextGpu)
        {
            targets.AddRange(BestFirst(gpus ?? []).Where(gpu => gpu.Id != chosen?.Gpu?.Id).Select(gpu => new LlamaTarget(gpu)));
        }
        targets.RemoveAll(target => failed.Contains(target.Key));
        if (chosen is null || options.GpuFallback != LlamaCppGpuFallback.None)
        {
            targets.Add(LlamaTarget.Processor);
        }
        return new GpuPlan(
            targets,
            chosen is not null ? null : options.GpuId is null ? EngineMessageCodes.ChatGpuUnavailable : EngineMessageCodes.GpuAdapterMissing);
    }

    private static LlamaTarget? Chosen(LlamaCppModelOptions options, IReadOnlyList<GpuAdapter>? gpus)
    {
        if (options.GpuId is { } id)
        {
            return gpus?.FirstOrDefault(gpu => gpu.Id == id) is { } found ? new LlamaTarget(found) : null;
        }
        if (gpus is { Count: 0 })
        {
            return null;
        }
        if (options.ChosenGpuIndex is { } index)
        {
            // llama.cpp counts the integrated one only when there is no other.
            var counted = (gpus ?? []).Where(gpu => gpu.Kind != GpuKind.Integrated).ToList();
            return new LlamaTarget((counted.Count > 0 ? counted : [.. (gpus ?? []).Take(1)]).ElementAtOrDefault(index), index);
        }
        return gpus is null ? new LlamaTarget(null, 0) : new LlamaTarget(BestFirst(gpus).First());
    }
}
