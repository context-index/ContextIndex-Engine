// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Resources;

/// <summary>The names of the ways a package computes on a device, as <see cref="ComputeDevice.Backends"/> has them.</summary>
public static class ComputeBackends
{
    /// <summary>The processor.</summary>
    public const string Cpu = "cpu";

    /// <summary>DirectML, on Windows.</summary>
    public const string DirectMl = "directml";

    /// <summary>Vulkan.</summary>
    public const string Vulkan = "vulkan";

    /// <summary>CUDA, on cards of NVIDIA.</summary>
    public const string Cuda = "cuda";

    /// <summary>Metal, on macOS.</summary>
    public const string Metal = "metal";

    /// <summary>CoreML, on macOS: the same GPU as <see cref="Metal"/>, through ONNX Runtime's own CoreML execution provider.</summary>
    public const string CoreMl = "coreml";
}

/// <summary>
/// A device models can run on: the processor or a graphics processor. The packages that compute list them
/// (<c>ExecutionProviders.ListComputeDevices</c> of the ONNX embeddings, <c>LlamaCppGpus.ListComputeDevices</c> of the local chat models), and
/// <see cref="ComputePlacements.Merge"/> makes one list of theirs. Neural processors are not listed.
/// </summary>
public sealed class ComputeDevice
{
    /// <summary>The <see cref="Id"/> of the processor.</summary>
    public const string ProcessorId = "cpu";

    /// <param name="gpu">The graphics processor; null: the processor.</param>
    /// <param name="backends">The ways it can be computed on, see <see cref="ComputeBackends"/>. The list is copied.</param>
    public ComputeDevice(GpuAdapter? gpu, IReadOnlyList<string> backends)
    {
        ArgumentNullException.ThrowIfNull(backends);
        Gpu = gpu;
        Backends = Array.AsReadOnly(backends.ToArray());
    }

    /// <summary>The graphics processor; null: the processor.</summary>
    public GpuAdapter? Gpu { get; }

    /// <summary>The ways it can be computed on, by the packages that listed it.</summary>
    public IReadOnlyList<string> Backends { get; }

    /// <summary><see cref="GpuAdapter.Id"/>, or <see cref="ProcessorId"/>. It can be stored in settings.</summary>
    public string Id => Gpu?.Id ?? ProcessorId;

    /// <summary>The name the driver gives the graphics processor; <c>CPU</c> for the processor.</summary>
    public string Name => Gpu?.Name ?? "CPU";

    /// <summary>
    /// All the memory a graphics processor can use, in bytes, by <see cref="ChatMemoryRules.MemoryOf"/>. It is not what is free now. Null: not
    /// known, and always for the processor.
    /// </summary>
    public long? MemoryBytes
    {
        get
        {
            var bytes = ChatMemoryRules.MemoryOf(Gpu);
            return bytes > 0 ? bytes : null;
        }
    }
}

/// <summary>Whether something of a certain size fits on a device.</summary>
/// <param name="Device">The device.</param>
/// <param name="Fits">
/// True: it fits. False: it does not, or the limits do not allow the device. Null: it cannot be said, because the memory is not known; that is
/// always so for the processor.
/// </param>
/// <param name="AvailableBytes">
/// What the limits and the resident models leave of the memory of a graphics processor, by estimate, at least 0; null: not known, and for the
/// processor.
/// </param>
public sealed record ComputeDeviceFit(ComputeDevice Device, bool? Fits, long? AvailableBytes);

/// <summary>Where to run a model, from <see cref="ComputePlacements.Place"/>.</summary>
/// <param name="Device">The device to use: the best graphics processor it is known to fit on, otherwise the processor.</param>
/// <param name="Devices">
/// Every device with what was found: discrete graphics processors first, then those of unknown kind, integrated ones, and the processor last.
/// </param>
public sealed record ComputePlacement(ComputeDevice Device, IReadOnlyList<ComputeDeviceFit> Devices);

/// <summary>One list of the devices of a machine, and the choice of one for a model.</summary>
public static class ComputePlacements
{
    /// <summary>
    /// One list of the lists of several packages: a card has the same <see cref="GpuAdapter.Id"/> in all of them and appears once, with the
    /// backends of all. What one list does not know about it is taken from a later one. The processor is always in the result.
    /// </summary>
    /// <param name="lists">The lists. For what more than one knows, the first counts.</param>
    public static IReadOnlyList<ComputeDevice> Merge(params IReadOnlyList<ComputeDevice>[] lists)
    {
        ArgumentNullException.ThrowIfNull(lists);
        var merged = new Dictionary<string, ComputeDevice>(StringComparer.Ordinal);
        foreach (var device in lists.SelectMany(list => list))
        {
            merged[device.Id] = merged.TryGetValue(device.Id, out var known)
                ? new ComputeDevice(Completed(known.Gpu, device.Gpu), [.. known.Backends.Union(device.Backends, StringComparer.Ordinal)])
                : device;
        }
        merged.TryAdd(ComputeDevice.ProcessorId, new ComputeDevice(null, [ComputeBackends.Cpu]));
        return [.. BestFirst(merged.Values)];
    }

    /// <summary>
    /// Chooses where to run a model: the first graphics processor, discrete ones first, that the whole model is known to fit on, otherwise the
    /// processor. It is advice from estimates. Nothing is loaded or reserved, and the loaders keep their own choice and fallbacks: set the device
    /// in the options of the model. A chat model can also put only a part of its layers on a graphics processor; this does not look at that.
    /// </summary>
    /// <param name="devices">The devices, for example from <see cref="Merge"/>.</param>
    /// <param name="requiredBytes">
    /// The estimated memory of the model on a graphics processor, at least 0: <c>ChatModelMemory.TotalBytes</c> of the catalog of models, or
    /// <see cref="GpuMemoryCheck.RequiredBytes"/> of <c>OnnxEmbeddingProvider.CheckGpuMemoryAsync</c>.
    /// </param>
    /// <param name="limits">
    /// The limits the model will run with: <see cref="ResourceLimits.AllowGpu"/>, <see cref="ResourceLimits.GpuId"/> and the limits of the
    /// memory. Null: none.
    /// </param>
    /// <param name="budget">The memory the resident models take and its budgets. Null: nothing is counted.</param>
    public static ComputePlacement Place(
        IReadOnlyList<ComputeDevice> devices, long requiredBytes, ResourceLimits? limits = null, GpuMemoryBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentOutOfRangeException.ThrowIfNegative(requiredBytes);
        limits ??= ResourceLimits.None;
        ComputeDeviceFit[] fits = [.. Merge(devices).Select(device => Fit(device, requiredBytes, limits, budget))];
        // The processor is the last one and never says that it fits.
        var chosen = fits.FirstOrDefault(fit => fit.Fits == true) ?? fits[^1];
        return new ComputePlacement(chosen.Device, Array.AsReadOnly(fits));
    }

    private static ComputeDeviceFit Fit(ComputeDevice device, long requiredBytes, ResourceLimits limits, GpuMemoryBudget? budget)
    {
        if (device.Gpu is not { } gpu)
        {
            return new ComputeDeviceFit(device, null, null);
        }
        var percent = limits.GetMaxGpuMemoryPercent(gpu.Id);
        if (!limits.AllowGpu || percent == 0 || (limits.GpuId is { } only && only != gpu.Id))
        {
            return new ComputeDeviceFit(device, false, 0);
        }
        var check = budget?.Check(gpu, requiredBytes);
        var used = check?.UsedBytes ?? 0;
        long? share = device.MemoryBytes is { } all ? (percent == 100 ? all : all / 100 * percent) : null;
        var cap = share is { } most ? Math.Min(most, check?.BudgetBytes ?? long.MaxValue) : check?.BudgetBytes;
        long? available = cap is { } bytes ? Math.Max(0, bytes - used) : null;
        // Without the memory of the card, a budget in bytes can only say no.
        bool? fitting = available is { } left && requiredBytes > left ? false
            : share is null || check?.IsBudgetUnknown == true ? null : true;
        return new ComputeDeviceFit(device, fitting, fitting is null ? null : available);
    }

    /// <summary>The order of the loaders: discrete, unknown, integrated, otherwise as listed; the processor last.</summary>
    private static IEnumerable<ComputeDevice> BestFirst(IEnumerable<ComputeDevice> devices) => devices.OrderBy(device => device.Gpu?.Kind switch
    {
        null => 3,
        GpuKind.Discrete => 0,
        GpuKind.Integrated => 2,
        _ => 1,
    });

    private static GpuAdapter? Completed(GpuAdapter? first, GpuAdapter? later) => first is null || later is null ? first : first with
    {
        Kind = first.Kind == GpuKind.Unknown ? later.Kind : first.Kind,
        MemoryBytes = first.MemoryBytes > 0 ? first.MemoryBytes : later.MemoryBytes,
        SharedMemoryBytes = first.SharedMemoryBytes > 0 ? first.SharedMemoryBytes : later.SharedMemoryBytes,
        FreeMemoryBytes = first.FreeMemoryBytes ?? later.FreeMemoryBytes,
        DriverVersion = first.DriverVersion ?? later.DriverVersion,
        AdapterLuid = first.AdapterLuid ?? later.AdapterLuid,
    };
}
