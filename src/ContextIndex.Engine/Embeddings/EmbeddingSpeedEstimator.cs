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
/// What a passage costs with a model, as far as its files or its repository say it. Without <see cref="Parameters"/>,
/// <see cref="WeightBytes"/> and <see cref="ReferenceSpeeds"/> the model has no expected speed, only a measured one.
/// </summary>
/// <param name="Precision">The number format of the weights.</param>
public sealed record EmbeddingModelCost(EmbeddingPrecision Precision)
{
    private readonly IReadOnlyList<EmbeddingReferenceSpeed> _referenceSpeeds = [];

    /// <summary>The number of weights, with the table of the tokens; null or not above 0: not known.</summary>
    public long? Parameters { get; init; }

    /// <summary>
    /// The size of the graph with its weights in bytes, without the tokenizer; null or not above 0: not known. Used only without
    /// <see cref="Parameters"/>.
    /// </summary>
    public long? WeightBytes { get; init; }

    /// <summary>
    /// What was measured with these files on other computers, for example by the publisher of the application. An estimate then starts from the
    /// reference whose device is most like the one it is for, and the size of the model is not used. Default: none. The list is copied.
    /// </summary>
    /// <exception cref="ArgumentException">An entry is null or has no device.</exception>
    public IReadOnlyList<EmbeddingReferenceSpeed> ReferenceSpeeds
    {
        get => _referenceSpeeds;
        init
        {
            ArgumentNullException.ThrowIfNull(value, nameof(ReferenceSpeeds));
            EmbeddingReferenceSpeed[] speeds = [.. value];
            if (Array.Exists(speeds, speed => speed?.Device is null))
            {
                throw new ArgumentException("A reference speed is null or has no device.", nameof(ReferenceSpeeds));
            }
            _referenceSpeeds = Array.AsReadOnly(speeds);
        }
    }

    /// <summary>Whether everything is the same; the reference speeds also in their order.</summary>
    public bool Equals(EmbeddingModelCost? other) =>
        other is not null && Precision == other.Precision && Parameters == other.Parameters && WeightBytes == other.WeightBytes
        && _referenceSpeeds.SequenceEqual(other._referenceSpeeds);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Precision, Parameters, WeightBytes, _referenceSpeeds.Count);
}

/// <summary>
/// The measured speed of a model on a device of another computer. What was measured on this computer is a <see cref="SpeedMeasurement"/>.
/// </summary>
/// <param name="Device">
/// The device it was measured on: the processor or a GPU. For a GPU, give the vendor, the memory and
/// <see cref="EmbeddingDeviceInfo.SharesSystemMemory"/>. A reference of any other kind is not used.
/// </param>
/// <param name="Threads">Inferences that ran at the same time; below 1 counts as 1. It matters for the processor only.</param>
/// <param name="PassagesPerSecond">Passages per second. A value outside of 0.000001 to 1,000,000 is taken for damaged, and the reference is not used.</param>
public sealed record EmbeddingReferenceSpeed(EmbeddingDeviceInfo Device, int Threads, double PassagesPerSecond)
{
    /// <summary>
    /// The instruction set of the processor, as in <see cref="HardwareProfile.InstructionSet"/>: <c>avx512</c>, <c>avx2-vnni</c>, <c>avx2</c>,
    /// <c>arm64</c> or <c>baseline</c>. Null or another value: not known. The speed is then not corrected for it, and an estimate from it is
    /// <see cref="SpeedConfidence.Rough"/>.
    /// </summary>
    public string? InstructionSet { get; init; }
}

/// <summary>
/// Where a speed comes from. Of <see cref="Rough"/>, <see cref="Adjusted"/> and <see cref="Measured"/>, a higher value is more reliable.
/// <see cref="Reference"/> has no place in that order: compare it by its name.
/// </summary>
public enum SpeedConfidence
{
    /// <summary>
    /// Measured with this model on similar hardware of another computer (<see cref="EmbeddingModelCost.ReferenceSpeeds"/>) and scaled to this
    /// device: more reliable than <see cref="Rough"/>, but not a measurement of this computer. Its number is below the others so that a
    /// comparison such as <c>&gt;= Measured</c> never takes it for a measurement.
    /// </summary>
    Reference = -1,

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
    /// For a <see cref="SpeedConfidence.Measured"/> speed, what would be expected without any measurement of this model, for example to show
    /// both or to notice a device that is slower than it should be. Null: not measured, or nothing else is known.
    /// </summary>
    public EmbeddingSpeedEstimate? Expected { get; init; }

    /// <summary>
    /// The factor by which measurements on this device corrected the speed; it is already part of <see cref="PassagesPerSecond"/>. Null: nothing
    /// corrected it, or it is measured.
    /// </summary>
    public double? Correction { get; init; }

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

    /// <summary>Limits of a reference speed that counts: beyond them it is damaged, and the numbers computed from it could overflow.</summary>
    internal const double MinReference = 1e-6, MaxReference = 1e6;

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
    /// The speed, or null when nothing is known: no measurement of the model on the device, and no expected value either. An NPU and a device of
    /// another computer have none, and neither has a model without a size and a usable reference speed.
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
            return new(deviceId, own.ChunksPerSecond, SpeedConfidence.Measured) { Expected = Expect(here.Where(m => m.ModelId != modelId)) };
        }
        return Expect(here);

        EmbeddingSpeedEstimate? Expect(IEnumerable<SpeedMeasurement> measurements)
        {
            if (Expected(cost, kind, device, threads, processor) is not { } expected)
            {
                return null;
            }
            var ratios = measurements
                .Select(m => (Measured: m, Cost: m.ModelId == modelId ? cost : costOf?.Invoke(m.ModelId)))
                .Where(m => m.Cost is not null)
                .Select(m => (m.Measured.ChunksPerSecond, Expected: Expected(m.Cost!, kind, device, Math.Max(1, m.Measured.Threads), processor)?.Speed))
                .Where(m => m.Expected is not null)
                .Select(m => Math.Log(m.ChunksPerSecond / m.Expected!.Value))
                .Order() // The sum, and so the last digit of the result, does not depend on the order of the list.
                .ToList();
            double? correction = ratios.Count == 0 ? null : Math.Clamp(Math.Exp(ratios.Average()), MinCorrection, MaxCorrection);
            var confidence = expected.Similar ? SpeedConfidence.Reference : correction is null ? SpeedConfidence.Rough : SpeedConfidence.Adjusted;
            return new(deviceId, expected.Speed * (correction ?? 1), confidence) { Correction = correction };
        }
    }

    /// <summary>A measurement can come from a file that somebody changed: its numbers are checked before they are used.</summary>
    private static bool Counts(SpeedMeasurement measurement) =>
        measurement.Chunks >= MinPassages && double.IsFinite(measurement.ChunksPerSecond) && measurement.ChunksPerSecond > 0;

    /// <summary>
    /// The speed without measurements of this computer, and whether it was measured on similar hardware: from the best reference of the model,
    /// otherwise from its size. Null for a kind of device without constants, or when the model has neither.
    /// </summary>
    private static (double Speed, bool Similar)? Expected(
        EmbeddingModelCost cost, EmbeddingDeviceKind kind, EmbeddingDeviceInfo device, int threads, ProcessorClass processor)
    {
        if (DeviceSpeed(cost.Precision, kind, device, threads, processor) is not { } here)
        {
            return null;
        }
        (double Speed, bool Similar, bool SameKind, double Distance)? best = null;
        foreach (var reference in cost.ReferenceSpeeds)
        {
            // Without its instruction set, the processor of the reference counts as one like this.
            var known = Processor(reference.InstructionSet);
            if (reference.PassagesPerSecond is not (>= MinReference and <= MaxReference)
                || DeviceSpeed(cost.Precision, reference.Device.Kind, reference.Device, Math.Max(1, reference.Threads), known ?? processor) is not { } there)
            {
                continue;
            }
            var sameKind = reference.Device.Kind == kind;
            var similar = sameKind && (kind == EmbeddingDeviceKind.Cpu ? SimilarProcessors(known, processor) : SimilarGpus(reference.Device, device));
            var candidate = (reference.PassagesPerSecond * (here / there), similar, sameKind, Math.Abs(Math.Log(here / there)));
            if (best is null || Rank(candidate).CompareTo(Rank(best.Value)) < 0)
            {
                best = candidate;
            }
        }
        return best is { } found ? (found.Speed, found.Similar)
            : Parameters(cost) is { } parameters ? (here / Math.Max(MinWork, Math.Pow(parameters / ReferenceParameters, SizeExponent)), false)
            : null;

        // Similar hardware first, then the same kind, then the shortest way to scale. The speed only makes the choice independent of the order.
        static (bool, bool, double, double) Rank((double Speed, bool Similar, bool SameKind, double Distance) from) =>
            (!from.Similar, !from.SameKind, from.Distance, from.Speed);
    }

    /// <summary>Another number of threads or instruction set of the same architecture is scaled; x64 and Arm64 are not alike.</summary>
    private static bool SimilarProcessors(ProcessorClass? reference, ProcessorClass processor) =>
        reference is { } known && (known == ProcessorClass.Arm64) == (processor == ProcessorClass.Arm64);

    /// <summary>The same known vendor, and both integrated or both cards of known memory. What is not known is not called similar.</summary>
    private static bool SimilarGpus(EmbeddingDeviceInfo reference, EmbeddingDeviceInfo device) =>
        reference.VendorId is not null && reference.VendorId == device.VendorId && reference.SharesSystemMemory == device.SharesSystemMemory
        && (device.SharesSystemMemory || (reference.MemoryBytes is not null && device.MemoryBytes is not null));

    /// <summary>The speed of the reference model on a device; null for a kind of device without constants.</summary>
    private static double? DeviceSpeed(
        EmbeddingPrecision precision, EmbeddingDeviceKind kind, EmbeddingDeviceInfo device, int threads, ProcessorClass processor) => kind switch
        {
            EmbeddingDeviceKind.Cpu =>
                ReferenceProcessorSpeed * (threads / ReferenceThreads) * ProcessorFactor(processor, precision) * ProcessorPrecision(precision),
            EmbeddingDeviceKind.Gpu => ReferenceGpuSpeed * GpuFactor(device) * GpuPrecision(precision),
            _ => null,
        };

    /// <summary>The names of <see cref="HardwareProfile.InstructionSet"/>.</summary>
    private static ProcessorClass? Processor(string? instructionSet) => instructionSet switch
    {
        "avx512" => ProcessorClass.Avx512,
        "avx2-vnni" => ProcessorClass.Avx2Vnni,
        "avx2" => ProcessorClass.Avx2,
        "arm64" => ProcessorClass.Arm64,
        "baseline" => ProcessorClass.Baseline,
        _ => null,
    };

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
