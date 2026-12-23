// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace ContextIndex.Engine.Embeddings;

/// <summary>The number format of the weights of an embedding model.</summary>
public enum EmbeddingPrecision
{
    /// <summary>Not known. An estimate then takes <see cref="Float32"/>, the usual format of a file that does not name another one.</summary>
    Unknown = 0,

    /// <summary>32-bit floating point.</summary>
    Float32 = 1,

    /// <summary>16-bit floating point.</summary>
    Float16 = 2,

    /// <summary>8-bit integers.</summary>
    Int8 = 3,

    /// <summary>4-bit integers, also with some layers in a higher precision.</summary>
    Int4 = 4,
}

/// <summary>
/// What a passage costs with a model, as far as its files or its repository say it. Without <see cref="Parameters"/> and
/// <see cref="WeightBytes"/> the model has no expected speed, only a measured one.
/// </summary>
/// <param name="Precision">The number format of the weights.</param>
public sealed record EmbeddingModelCost(EmbeddingPrecision Precision)
{
    /// <summary>The number of weights, with the table of the tokens; null or not above 0: not known.</summary>
    public long? Parameters { get; init; }

    /// <summary>
    /// The size of the graph with its weights in bytes, without the tokenizer; null or not above 0: not known. Used only without
    /// <see cref="Parameters"/>.
    /// </summary>
    public long? WeightBytes { get; init; }
}

/// <summary>Where a speed comes from. A higher value is more reliable.</summary>
public enum SpeedConfidence
{
    /// <summary>From the size of the model and the class of the device alone. It can be wrong by a factor: never show it like a measurement.</summary>
    Rough = 0,

    /// <summary>The rough value, corrected by what was measured on the same device with other models or another number of threads.</summary>
    Adjusted = 1,

    /// <summary>Measured with this model on this device.</summary>
    Measured = 2,
}

/// <summary>The expected speed of a model on a device.</summary>
/// <param name="DeviceId">The device.</param>
/// <param name="PassagesPerSecond">Passages per second while an index is built.</param>
/// <param name="Confidence">Where the speed comes from.</param>
public sealed record EmbeddingSpeedEstimate(string DeviceId, double PassagesPerSecond, SpeedConfidence Confidence)
{
    /// <summary>
    /// The time for a number of passages at this speed; <see cref="TimeSpan.MaxValue"/> when it is longer than a <see cref="TimeSpan"/> or the
    /// speed is not above 0.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="passages"/> is negative.</exception>
    public TimeSpan TimeFor(long passages)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(passages);
        if (passages == 0)
        {
            return TimeSpan.Zero;
        }
        var ticks = passages / PassagesPerSecond * TimeSpan.TicksPerSecond;
        // Also false for a speed that is not a number.
        return PassagesPerSecond > 0 && ticks < TimeSpan.MaxValue.Ticks ? TimeSpan.FromTicks((long)ticks) : TimeSpan.MaxValue;
    }
}

/// <summary>
/// The expected speed of a model on a device, also before it ran there. It opens no device and no file and reads no clock: the same arguments
/// give the same result on the same computer.
/// </summary>
/// <remarks>
/// The constants behind <see cref="SpeedConfidence.Rough"/> were measured on one reference computer. They are not a promise and can change in
/// any version.
/// </remarks>
public static class EmbeddingSpeedEstimator
{
    /// <summary>Passages a measurement needs before it counts.</summary>
    internal const double MinPassages = 200;

    /// <summary>Limits of the correction by other measurements: a broken one must not make an estimate absurd.</summary>
    internal const double MinCorrection = 0.25, MaxCorrection = 4;

    // The reference model: 118 million weights. It ran as Int8 on a processor with AVX-512, 12 inferences at a time, and as Float16 with
    // DirectML on a graphics card of 16 GB.
    private const double ReferenceParameters = 118e6;
    private const double ReferenceProcessorSpeed = 65.9;
    private const double ReferenceThreads = 12;
    private const double ReferenceGpuSpeed = 400;

    /// <summary>How the work of a passage grows with the weights: five measured models fit, the worst one within a quarter.</summary>
    private const double SizeExponent = 1.2;

    /// <summary>The smallest work of a passage: also a tiny model has to be fed.</summary>
    private const double MinWork = 0.05;

    private const int AmdVendorId = 0x1002;
    private const int NvidiaVendorId = 0x10DE;

    /// <summary>The speed of a model on a device.</summary>
    /// <param name="modelId">The model, as in <see cref="SpeedMeasurement.ModelId"/>.</param>
    /// <param name="cost">What a passage costs with the model.</param>
    /// <param name="deviceId">The device, as in <see cref="SpeedMeasurement.DeviceId"/>.</param>
    /// <param name="device">
    /// What is known about the device. With <see cref="EmbeddingDeviceKind.Unknown"/>, <c>cpu</c> is the processor and every other id a GPU. For
    /// a GPU, the vendor, the memory and <see cref="EmbeddingDeviceInfo.SharesSystemMemory"/> make the rough value better.
    /// </param>
    /// <param name="threads">Inferences at the same time, at least 1. It matters for the processor only.</param>
    /// <param name="measured">What was measured on this computer, for example from <see cref="ISpeedSampleStore.ReadAsync"/>.</param>
    /// <param name="costOf">The cost of another model in <paramref name="measured"/>, or null for one that is not known. Without it, other models correct nothing.</param>
    /// <returns>
    /// The speed, or null when nothing is known: no measurement of the model on the device, and no rough value either. An NPU, a device of
    /// another computer and a model of unknown size have no rough value.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="modelId"/> or <paramref name="deviceId"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="threads"/> is below 1.</exception>
    public static EmbeddingSpeedEstimate? Estimate(
        string modelId, EmbeddingModelCost cost, string deviceId, EmbeddingDeviceInfo device, int threads,
        IReadOnlyList<SpeedMeasurement> measured, Func<string, EmbeddingModelCost?>? costOf = null) =>
        Estimate(modelId, cost, deviceId, device, threads, measured, costOf, ThisProcessor());

    internal static EmbeddingSpeedEstimate? Estimate(
        string modelId, EmbeddingModelCost cost, string deviceId, EmbeddingDeviceInfo device, int threads,
        IReadOnlyList<SpeedMeasurement> measured, Func<string, EmbeddingModelCost?>? costOf, ProcessorClass processor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        ArgumentNullException.ThrowIfNull(cost);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentOutOfRangeException.ThrowIfLessThan(threads, 1);
        ArgumentNullException.ThrowIfNull(measured);

        var kind = device.Kind is not EmbeddingDeviceKind.Unknown ? device.Kind
            : deviceId == "cpu" ? EmbeddingDeviceKind.Cpu
            : EmbeddingDeviceKind.Gpu;
        var here = measured.Where(m => m.DeviceId == deviceId && Counts(m)).ToList();

        // On the processor, another number of threads is another speed. On other devices it is a setting that changes little: the same one
        // first, then the newest measurement. The last two keys only make the choice independent of the order of the list.
        var own = here
            .Where(m => m.ModelId == modelId && (kind != EmbeddingDeviceKind.Cpu || m.Threads == threads))
            .OrderByDescending(m => m.Threads == threads)
            .ThenByDescending(m => m.UpdatedAt)
            .ThenByDescending(m => m.Chunks)
            .ThenByDescending(m => m.ChunksPerSecond)
            .FirstOrDefault();
        if (own is not null)
        {
            return new(deviceId, own.ChunksPerSecond, SpeedConfidence.Measured);
        }

        if (Expected(cost, kind, device, threads, processor) is not { } rough)
        {
            return null;
        }
        var ratios = here
            .Select(m => (Measured: m, Cost: m.ModelId == modelId ? cost : costOf?.Invoke(m.ModelId)))
            .Where(m => m.Cost is not null)
            .Select(m => (m.Measured.ChunksPerSecond, Expected: Expected(m.Cost!, kind, device, Math.Max(1, m.Measured.Threads), processor)))
            .Where(m => m.Expected is not null)
            .Select(m => Math.Log(m.ChunksPerSecond / m.Expected!.Value))
            .Order() // The sum, and so the last digit of the result, does not depend on the order of the list.
            .ToList();
        return ratios.Count == 0
            ? new(deviceId, rough, SpeedConfidence.Rough)
            : new(deviceId, rough * Math.Clamp(Math.Exp(ratios.Average()), MinCorrection, MaxCorrection), SpeedConfidence.Adjusted);
    }

    /// <summary>A measurement can come from a file that somebody changed: its numbers are checked before they are used.</summary>
    private static bool Counts(SpeedMeasurement measurement) =>
        measurement.Chunks >= MinPassages && double.IsFinite(measurement.ChunksPerSecond) && measurement.ChunksPerSecond > 0;

    /// <summary>The speed from the reference computer; null without a reference for the kind of device, or for a model of unknown size.</summary>
    private static double? Expected(EmbeddingModelCost cost, EmbeddingDeviceKind kind, EmbeddingDeviceInfo device, int threads, ProcessorClass processor)
    {
        if (Parameters(cost) is not { } parameters)
        {
            return null;
        }
        var work = Math.Max(MinWork, Math.Pow(parameters / ReferenceParameters, SizeExponent));
        return kind switch
        {
            EmbeddingDeviceKind.Cpu =>
                ReferenceProcessorSpeed * (threads / ReferenceThreads) * ProcessorFactor(processor, cost.Precision) * ProcessorPrecision(cost.Precision) / work,
            EmbeddingDeviceKind.Gpu => ReferenceGpuSpeed * GpuFactor(device) * GpuPrecision(cost.Precision) / work,
            _ => null,
        };
    }

    private static double? Parameters(EmbeddingModelCost cost) =>
        cost.Parameters is > 0 ? cost.Parameters
        : cost.WeightBytes is > 0 ? cost.WeightBytes / BytesPerWeight(cost.Precision)
        : null;

    /// <summary>4-bit files keep scales and some layers in a higher precision.</summary>
    private static double BytesPerWeight(EmbeddingPrecision precision) => precision switch
    {
        EmbeddingPrecision.Int4 => 0.55,
        EmbeddingPrecision.Int8 => 1,
        EmbeddingPrecision.Float16 => 2,
        _ => 4,
    };

    private static double ProcessorPrecision(EmbeddingPrecision precision) => precision switch
    {
        EmbeddingPrecision.Int8 => 1,
        EmbeddingPrecision.Int4 => 0.8,
        EmbeddingPrecision.Float16 => 0.55,
        _ => 0.38,
    };

    /// <summary>A GPU computes integers slower: they are turned into floating point first.</summary>
    private static double GpuPrecision(EmbeddingPrecision precision) => precision switch
    {
        EmbeddingPrecision.Float16 => 1,
        EmbeddingPrecision.Int8 => 0.38,
        EmbeddingPrecision.Int4 => 0.3,
        _ => 0.5,
    };

    private static double ProcessorFactor(ProcessorClass processor, EmbeddingPrecision precision) => processor switch
    {
        ProcessorClass.Avx512 => 1,
        ProcessorClass.Avx2Vnni => 0.9,
        ProcessorClass.Avx2 => precision == EmbeddingPrecision.Int8 ? 0.7 : 0.85,
        ProcessorClass.Arm64 => 0.7,
        _ => 0.4,
    };

    private static double GpuFactor(EmbeddingDeviceInfo device)
    {
        if (device.SharesSystemMemory)
        {
            return device.VendorId == AmdVendorId ? 0.082 : 0.057;
        }
        var vendor = device.VendorId switch
        {
            NvidiaVendorId => 1,
            AmdVendorId => 0.7,
            _ => 0.5,
        };
        // Limits a little below the round sizes: a card reports less than is printed on its box.
        var memory = (device.MemoryBytes / (double)(1L << 30)) switch
        {
            null => 0.55,
            >= 20 => 1.3,
            >= 15 => 1,
            >= 11 => 0.8,
            >= 7 => 0.55,
            >= 3.5 => 0.35,
            _ => 0.2,
        };
        return vendor * memory;
    }

    private static ProcessorClass ThisProcessor() =>
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? ProcessorClass.Arm64
        : Avx512F.IsSupported ? ProcessorClass.Avx512
        : AvxVnni.IsSupported ? ProcessorClass.Avx2Vnni
        : Avx2.IsSupported ? ProcessorClass.Avx2
        : ProcessorClass.Baseline;
}

/// <summary>The instruction sets that matter for inference.</summary>
internal enum ProcessorClass
{
    /// <summary>None of the others.</summary>
    Baseline,
    Arm64,
    Avx2,
    Avx2Vnni,
    Avx512,
}
