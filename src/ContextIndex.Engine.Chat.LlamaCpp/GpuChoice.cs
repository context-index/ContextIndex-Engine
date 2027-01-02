// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>A device for the weights.</summary>
/// <param name="Gpu">The graphics processor; null: not described, or the processor.</param>
/// <param name="Index">The place in the order of llama.cpp when the application chose by it; null: by <paramref name="Gpu"/>.</param>
internal sealed record LlamaTarget(GpuAdapter? Gpu, int? Index = null)
{
    public static LlamaTarget Processor { get; } = new(null, null);

    /// <summary>The most layers the limits of the resource budget leave it; null: as many as the options say.</summary>
    public int? MaxLayers { get; init; }

    public bool IsGpu => Gpu is not null || Index is not null;

    /// <summary>What a failed graphics processor is remembered by.</summary>
    public string Key => Gpu?.Id ?? "#" + Index;
}

/// <summary>Where a model may be loaded, best first.</summary>
/// <param name="Targets">At least one.</param>
/// <param name="Warning">Why the graphics processor that was asked for is not among them, or gets fewer layers; null: it is, or none was asked for.</param>
internal sealed record GpuPlan(IReadOnlyList<LlamaTarget> Targets, string? Warning)
{
    /// <summary>
    /// The graphics processors a <see cref="LlamaCppModelPool"/> may take instead of the first target, best first: all that can be used, when the
    /// application asked for none in particular. Otherwise empty.
    /// </summary>
    public IReadOnlyList<LlamaTarget> Choices { get; init; } = [];

    /// <summary>The error code of a start that <see cref="LlamaCppGpuGuard"/> remembers, when it moved the model; otherwise null.</summary>
    public string? AbortedCode { get; init; }

    /// <summary>The same plan with another device at this place.</summary>
    public GpuPlan With(int place, LlamaTarget target)
    {
        if (Targets[place] == target)
        {
            return this;
        }
        LlamaTarget[] targets = [.. Targets];
        // When the other one comes later as a fallback, the two change places.
        var later = Array.FindIndex(targets, place + 1, other => other.Key == target.Key);
        if (later > 0)
        {
            targets[later] = targets[place];
        }
        targets[place] = target;
        return this with { Targets = targets, Warning = target.MaxLayers is null ? null : EngineMessageCodes.ChatGpuLimited };
    }
}

/// <summary>Chooses the devices of a load. A pure function of the options, the limits and of what is there.</summary>
internal static class GpuChoice
{
    /// <summary>Discrete ones first, integrated ones last, otherwise in the order of llama.cpp.</summary>
    public static IEnumerable<GpuAdapter> BestFirst(IEnumerable<GpuAdapter> gpus) =>
        gpus.OrderBy(gpu => gpu.Kind switch { GpuKind.Discrete => 0, GpuKind.Integrated => 2, _ => 1 });

    /// <param name="options">The options of the model.</param>
    /// <param name="gpus">See <see cref="ILlamaBackend.Gpus"/>.</param>
    /// <param name="failed">The keys of the graphics processors that failed before.</param>
    /// <param name="limits">The limits of the resource budget; null: none.</param>
    /// <param name="memory">What the model takes, for limits in percent; null: not known.</param>
    public static GpuPlan Plan(
        LlamaCppModelOptions options, IReadOnlyList<GpuAdapter>? gpus, IReadOnlyCollection<string> failed, ResourceLimits? limits = null,
        LlamaModelMemory? memory = null)
    {
        limits ??= ResourceLimits.None;
        if (options.GpuLayers == 0 || !limits.AllowGpu)
        {
            return new GpuPlan([LlamaTarget.Processor], null);
        }
        var isShort = false;
        // Automatic selection only: never asked for a certain card, so DiscreteGpuOnly can change what "the best one" means.
        var isFree = limits.GpuId is null && options.GpuId is null && options.ChosenGpuIndex is null;
        var discreteOnly = isFree && options.DiscreteGpuOnly;
        var chosen = Chosen(limits.GpuId ?? options.GpuId, limits.GpuId is null ? options.ChosenGpuIndex : null, gpus, Within, discreteOnly);
        var targets = new List<LlamaTarget>();
        if (chosen.Usable is { } usable)
        {
            targets.Add(usable);
        }
        // Discrete only, chosen automatically: never another card, so that a failed one falls back to the processor directly.
        if (options.GpuFallback == LlamaCppGpuFallback.NextGpu && !discreteOnly)
        {
            targets.AddRange(BestFirst(gpus ?? []).Where(gpu => gpu.Id != (chosen.Usable ?? chosen.Found)?.Gpu?.Id)
                .Select(gpu => Within(new LlamaTarget(gpu))).OfType<LlamaTarget>());
        }
        targets.RemoveAll(target => failed.Contains(target.Key));
        // None is left also when the only one was taken away as failed.
        if (targets.Count == 0 || chosen.Usable is null || options.GpuFallback != LlamaCppGpuFallback.None)
        {
            targets.Add(LlamaTarget.Processor);
        }
        return new GpuPlan(
            targets,
            chosen.Found is null ? (limits.GpuId ?? options.GpuId) is null ? EngineMessageCodes.ChatGpuUnavailable : EngineMessageCodes.GpuAdapterMissing
                : isShort && targets[0] is { IsGpu: false } or { MaxLayers: not null } ? EngineMessageCodes.ChatGpuLimited
                : null)
        {
            Choices = isFree
                ? [.. BestFirst(discreteOnly ? (gpus ?? []).Where(gpu => gpu.Kind != GpuKind.Integrated) : gpus ?? [])
                      .Select(gpu => Within(new LlamaTarget(gpu))).OfType<LlamaTarget>().Where(target => !failed.Contains(target.Key))]
                : [],
        };

        // The device with the layers its limit leaves; null when that is none.
        LlamaTarget? Within(LlamaTarget target)
        {
            // Without a description it can be any of the limited ones.
            var percent = target.Gpu is { } gpu
                ? limits.GetMaxGpuMemoryPercent(gpu.Id)
                : limits.GpuLimits.Select(limit => limit.MaxMemoryPercent).Append(limits.GetMaxGpuMemoryPercent(null)).Min();
            if (percent == 0 || (percent == 100 && options.MaxGpuMemoryBytes is null))
            {
                return percent == 0 ? null : target;
            }
            var bytes = Math.Min(percent == 100 ? long.MaxValue : ChatMemoryEstimate.ShareOf(target.Gpu, percent), options.MaxGpuMemoryBytes ?? long.MaxValue);
            var wanted = Math.Min(options.GpuLayers, memory?.Layers ?? 0);
            var layers = Math.Min(wanted, memory?.LayersWithin(bytes) ?? 0);
            isShort |= layers < wanted || layers == 0;
            return layers == 0 ? null : layers < wanted ? target with { MaxLayers = layers } : target;
        }
    }

    /// <summary>The part of the limits that can change where a model with these options runs.</summary>
    public static ResourceLimits Relevant(LlamaCppModelOptions options, ResourceLimits limits) =>
        options.GpuLayers == 0 ? ResourceLimits.None
        : !limits.AllowGpu ? new ResourceLimits { AllowGpu = false }
        : new ResourceLimits { GpuId = limits.GpuId, MaxGpuMemoryPercent = limits.MaxGpuMemoryPercent, GpuLimits = limits.GpuLimits };

    /// <summary>Whether a plan needs to know what the model takes.</summary>
    public static bool NeedsMemory(LlamaCppModelOptions options, ResourceLimits limits) =>
        limits.AllowGpu && (options.MaxGpuMemoryBytes is not null || limits.MaxGpuMemoryPercent is > 0 and < 100 || limits.GpuLimits.Any(limit => limit.MaxMemoryPercent is > 0 and < 100));

    /// <param name="id">The id of the card that was asked for; null: none.</param>
    /// <param name="index">The place of the card that was asked for; null: none, or <paramref name="id"/> is set.</param>
    /// <param name="gpus">See <see cref="ILlamaBackend.Gpus"/>.</param>
    /// <param name="within">The device with the layers its limit leaves; null when that is none.</param>
    /// <param name="discreteOnly">Only for the branch where nobody asked for a certain card: leaves out an integrated one.</param>
    /// <returns>The device that was asked for, null when it is missing, and what the limits leave of it, null for nothing.</returns>
    private static (LlamaTarget? Found, LlamaTarget? Usable) Chosen(
        string? id, int? index, IReadOnlyList<GpuAdapter>? gpus, Func<LlamaTarget, LlamaTarget?> within, bool discreteOnly)
    {
        if (id is not null)
        {
            return Of(gpus?.FirstOrDefault(gpu => gpu.Id == id) is { } found ? new LlamaTarget(found) : null);
        }
        if (gpus is { Count: 0 })
        {
            return (null, null);
        }
        if (index is not null)
        {
            // llama.cpp counts the integrated one only when there is no other.
            var counted = (gpus ?? []).Where(gpu => gpu.Kind != GpuKind.Integrated).ToList();
            return Of(new LlamaTarget((counted.Count > 0 ? counted : [.. (gpus ?? []).Take(1)]).ElementAtOrDefault(index.Value), index));
        }
        if (gpus is null)
        {
            return Of(new LlamaTarget(null, 0));
        }
        // Nobody asked for a certain one: the best of those the limits leave something of; with DiscreteGpuOnly, only discrete ones.
        LlamaTarget[] all = [.. BestFirst(discreteOnly ? gpus.Where(gpu => gpu.Kind != GpuKind.Integrated) : gpus).Select(gpu => new LlamaTarget(gpu))];
        return all.Length == 0 ? (null, null) : (all[0], all.Select(within).FirstOrDefault(target => target is not null));

        (LlamaTarget? Found, LlamaTarget? Usable) Of(LlamaTarget? target) => (target, target is null ? null : within(target));
    }
}
