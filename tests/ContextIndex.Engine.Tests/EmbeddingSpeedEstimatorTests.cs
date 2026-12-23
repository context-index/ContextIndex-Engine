// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;

namespace ContextIndex.Engine.Tests;

/// <summary>Speed estimates: tables of numbers and rules that hold for many random models and devices. No device is opened.</summary>
public sealed class EmbeddingSpeedEstimatorTests
{
    private const int Nvidia = 0x10DE, Amd = 0x1002, Intel = 0x8086;
    private const long GiB = 1L << 30;

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly EmbeddingDeviceInfo Processor = new(EmbeddingDeviceKind.Cpu);
    private static readonly EmbeddingDeviceInfo Card = new(EmbeddingDeviceKind.Gpu) { VendorId = Nvidia, MemoryBytes = 16 * GiB };
    private static readonly EmbeddingModelCost Small = new(EmbeddingPrecision.Int8) { Parameters = 118_000_000 };
    private static readonly EmbeddingModelCost Large = new(EmbeddingPrecision.Int8) { Parameters = 568_000_000 };

    private static readonly EmbeddingPrecision[] Precisions = Enum.GetValues<EmbeddingPrecision>();
    private static readonly ProcessorClass[] Processors = Enum.GetValues<ProcessorClass>();

    private static EmbeddingSpeedEstimate? Estimate(
        EmbeddingModelCost cost, EmbeddingDeviceInfo device, int threads = 12, IReadOnlyList<SpeedMeasurement>? measured = null,
        Func<string, EmbeddingModelCost?>? costOf = null, ProcessorClass processor = ProcessorClass.Avx512, string deviceId = "device") =>
        EmbeddingSpeedEstimator.Estimate("model", cost, deviceId, device, threads, measured ?? [], costOf, processor);

    private static double Speed(EmbeddingModelCost cost, EmbeddingDeviceInfo device, int threads = 12, ProcessorClass processor = ProcessorClass.Avx512)
    {
        var estimate = Estimate(cost, device, threads, processor: processor);
        Assert.Equal(SpeedConfidence.Rough, estimate!.Confidence);
        return estimate.PassagesPerSecond;
    }

    private static SpeedMeasurement Measured(string model, double passages, double perSecond, int threads = 12, string device = "device", int minutes = 0) =>
        new(model, device, threads) { Chunks = passages, Tokens = passages * 100, Seconds = passages / perSecond, UpdatedAt = Now.AddMinutes(minutes) };

    private static EmbeddingSpeedEstimate AsMeasured(double perSecond) => new("device", perSecond, SpeedConfidence.Measured);

    private static EmbeddingModelCost RandomCost(Random random) =>
        new(Precisions[random.Next(Precisions.Length)]) { Parameters = (long)Math.Pow(10, 6 + random.NextDouble() * 4) };

    private static EmbeddingDeviceInfo RandomDevice(Random random) => random.Next(3) == 0
        ? Processor
        : new(EmbeddingDeviceKind.Gpu)
        {
            VendorId = new int?[] { Nvidia, Amd, Intel, 0x1234, null }[random.Next(5)],
            SharesSystemMemory = random.Next(3) == 0,
            MemoryBytes = random.Next(4) == 0 ? null : random.NextInt64(GiB / 4, 48 * GiB),
        };

    [Theory]
    [InlineData(EmbeddingPrecision.Int8, 118, 65.9)]
    [InlineData(EmbeddingPrecision.Int4, 300, 17.1)]
    [InlineData(EmbeddingPrecision.Float32, 596, 2.9)]
    [InlineData(EmbeddingPrecision.Float32, 568, 3.8)]
    [InlineData(EmbeddingPrecision.Int8, 568, 9.9)]
    public void The_rough_value_fits_what_the_reference_processor_measured(EmbeddingPrecision precision, int millions, double measured) =>
        Assert.InRange(Speed(new(precision) { Parameters = millions * 1_000_000L }, Processor) / measured, 0.75, 1.25);

    [Fact]
    public void The_rough_value_fits_what_the_reference_graphics_cards_measured()
    {
        Assert.InRange(Speed(Small with { Precision = EmbeddingPrecision.Float16 }, Card), 320, 470);
        Assert.InRange(Speed(Small, Card), 146, 160);
        Assert.InRange(Speed(Small, new(EmbeddingDeviceKind.Gpu) { VendorId = Amd, SharesSystemMemory = true }), 12, 13);
    }

    [Theory]
    [InlineData((int)ProcessorClass.Avx512, 65.9)]
    [InlineData((int)ProcessorClass.Avx2Vnni, 59.31)]
    [InlineData((int)ProcessorClass.Avx2, 46.13)]
    [InlineData((int)ProcessorClass.Arm64, 46.13)]
    [InlineData((int)ProcessorClass.Baseline, 26.36)]
    public void The_instruction_set_changes_the_processor_and_not_the_graphics_card(int processor, double expected)
    {
        Assert.Equal(expected, Speed(Small, Processor, processor: (ProcessorClass)processor), 6);
        Assert.Equal(Speed(Small, Card), Speed(Small, Card, processor: (ProcessorClass)processor));
    }

    [Fact]
    public void Every_rough_value_is_a_positive_number_and_the_same_each_time()
    {
        var random = new Random(1);
        for (var i = 0; i < 2_000; i++)
        {
            var (cost, device, threads, processor) = (RandomCost(random), RandomDevice(random), random.Next(1, 257), Processors[random.Next(Processors.Length)]);
            var speed = Speed(cost, device, threads, processor);
            Assert.True(double.IsFinite(speed) && speed > 0, $"{cost} on {device}: {speed}");
            Assert.Equal(speed, Speed(cost, device, threads, processor));
        }
        foreach (var parameters in new[] { 1, long.MaxValue })
        {
            var speed = Speed(new(EmbeddingPrecision.Int4) { Parameters = parameters }, Processor, int.MaxValue);
            Assert.True(double.IsFinite(speed) && speed > 0);
        }
    }

    [Fact]
    public void A_larger_model_is_never_faster_and_more_threads_help_only_the_processor()
    {
        var random = new Random(2);
        for (var i = 0; i < 2_000; i++)
        {
            var (cost, device, threads) = (RandomCost(random), RandomDevice(random), random.Next(1, 65));
            var larger = cost with { Parameters = cost.Parameters + random.NextInt64(1, 1_000_000_000) };
            Assert.True(Speed(larger, device, threads) <= Speed(cost, device, threads), $"{larger} against {cost} on {device}");

            var (once, twice) = (Speed(cost, device, threads), Speed(cost, device, 2 * threads));
            Assert.Equal(device.Kind == EmbeddingDeviceKind.Cpu ? 2 : 1, twice / once, 9);
        }
    }

    [Fact]
    public void A_graphics_card_with_more_memory_is_never_slower_and_one_without_its_own_is_the_slowest()
    {
        var random = new Random(3);
        for (var i = 0; i < 2_000; i++)
        {
            var cost = RandomCost(random);
            var card = RandomDevice(random) with { Kind = EmbeddingDeviceKind.Gpu, SharesSystemMemory = false, MemoryBytes = random.NextInt64(GiB, 48 * GiB) };
            Assert.True(Speed(cost, card with { MemoryBytes = card.MemoryBytes + random.NextInt64(1, 24 * GiB) }) >= Speed(cost, card), $"{card}");
            Assert.True(Speed(cost, card with { SharesSystemMemory = true }) < Speed(cost, card), $"{card}");
        }
        // A card reports a little less than its nominal size.
        Assert.Equal(Speed(Small, Card), Speed(Small, Card with { MemoryBytes = 16 * GiB - 300 * (1L << 20) }));
    }

    [Theory]
    [InlineData(EmbeddingPrecision.Int8, 118_000_000)]
    [InlineData(EmbeddingPrecision.Float16, 236_000_000)]
    [InlineData(EmbeddingPrecision.Float32, 472_000_000)]
    [InlineData(EmbeddingPrecision.Unknown, 472_000_000)]
    [InlineData(EmbeddingPrecision.Int4, 64_900_000)]
    public void The_size_of_the_files_stands_in_for_the_number_of_weights(EmbeddingPrecision precision, long bytes)
    {
        var known = Speed(new(precision) { Parameters = 118_000_000 }, Processor);
        Assert.Equal(known, Speed(new(precision) { WeightBytes = bytes }, Processor), 6);
        Assert.Equal(known, Speed(new(precision) { Parameters = 0, WeightBytes = bytes }, Processor), 6);
        Assert.Equal(known, Speed(new(precision) { Parameters = 118_000_000, WeightBytes = 1 }, Processor));
    }

    [Fact]
    public void Without_a_reference_or_a_size_there_is_no_rough_value_but_a_measurement_counts()
    {
        SpeedMeasurement[] other = [Measured("other", 1_000, 50)];
        SpeedMeasurement[] own = [Measured("model", 1_000, 50)];
        foreach (var kind in new[] { EmbeddingDeviceKind.Npu, EmbeddingDeviceKind.Remote, (EmbeddingDeviceKind)99 })
        {
            Assert.Null(Estimate(Small, new(kind)));
            Assert.Null(Estimate(Small, new(kind), measured: other, costOf: _ => Small));
            Assert.Equal(AsMeasured(50), Estimate(Small, new(kind), measured: own));
        }
        foreach (var unknown in new EmbeddingModelCost[] { new(EmbeddingPrecision.Int8), new(EmbeddingPrecision.Int8) { Parameters = -1, WeightBytes = 0 } })
        {
            Assert.Null(Estimate(unknown, Processor));
            Assert.Null(Estimate(unknown, Card, measured: other, costOf: _ => Small));
            Assert.Equal(AsMeasured(50), Estimate(unknown, Processor, measured: own));
        }
    }

    [Fact]
    public void A_device_that_does_not_say_its_kind_is_the_processor_under_the_id_cpu_and_a_GPU_otherwise()
    {
        var unknown = new EmbeddingDeviceInfo(EmbeddingDeviceKind.Unknown);
        Assert.Equal(Estimate(Small, Processor, deviceId: "cpu"), Estimate(Small, unknown, deviceId: "cpu"));
        Assert.Equal(Estimate(Small, new(EmbeddingDeviceKind.Gpu), deviceId: "CPU"), Estimate(Small, unknown, deviceId: "CPU"));
        // The kind that the device states wins over its id.
        Assert.Equal(Speed(Small, Card), Estimate(Small, Card, deviceId: "cpu")!.PassagesPerSecond);
    }

    [Fact]
    public void A_measurement_replaces_the_estimate_from_200_passages_on()
    {
        Assert.Equal(AsMeasured(8), Estimate(Small, Processor, measured: [Measured("model", 200, 8)]));
        Assert.Equal(Estimate(Small, Processor), Estimate(Small, Processor, measured: [Measured("model", 199.9, 7)]));
        // Of another device or another model: not this speed.
        Assert.Equal(Estimate(Small, Processor), Estimate(Small, Processor, measured: [Measured("model", 5_000, 7, device: "Device")]));
        Assert.Equal(Estimate(Small, Processor), Estimate(Small, Processor, measured: [Measured("MODEL", 5_000, 7)]));
    }

    [Fact]
    public void On_the_processor_a_measurement_with_other_threads_only_corrects_the_estimate()
    {
        // Half the expected speed with 6 threads: half the expected speed with 12 too.
        var measured = new[] { Measured("model", 1_000, Speed(Small, Processor, 6) / 2, threads: 6) };
        var estimate = Estimate(Small, Processor, 12, measured)!;
        Assert.Equal(SpeedConfidence.Adjusted, estimate.Confidence);
        Assert.Equal(Speed(Small, Processor, 12) / 2, estimate.PassagesPerSecond, 6);
        Assert.Equal(SpeedConfidence.Measured, Estimate(Small, Processor, 6, measured)!.Confidence);
    }

    [Fact]
    public void On_other_devices_the_same_setting_comes_first_and_then_the_newest_measurement()
    {
        SpeedMeasurement[] measured = [Measured("model", 900, 100, threads: 1), Measured("model", 300, 120, threads: 2, minutes: 5), Measured("model", 500, 90, threads: 4, minutes: 9)];
        Assert.Equal(SpeedConfidence.Measured, Estimate(Small, Card, 3, measured)!.Confidence);
        Assert.Equal(120, Estimate(Small, Card, 2, measured)!.PassagesPerSecond, 9);
        Assert.Equal(90, Estimate(Small, Card, 3, measured)!.PassagesPerSecond, 9);

        // Two that differ in nothing but the speed: the same one, whatever the order of the list.
        SpeedMeasurement[] twins = [Measured("model", 500, 40, threads: 1), Measured("model", 500, 80, threads: 2)];
        Assert.Equal(80, Estimate(Small, Card, 3, twins)!.PassagesPerSecond, 9);
        Assert.Equal(80, Estimate(Small, Card, 3, [twins[1], twins[0]])!.PassagesPerSecond, 9);
    }

    [Fact]
    public void Other_models_on_the_same_device_correct_the_estimate_by_the_mean_of_their_ratios()
    {
        var costs = new Dictionary<string, EmbeddingModelCost> { ["a"] = Large, ["b"] = Small };
        // Twice as fast and eight times as slow: the geometric mean is a half.
        SpeedMeasurement[] measured = [Measured("a", 1_000, 2 * Speed(Large, Card)), Measured("b", 1_000, Speed(Small, Card) / 8), Measured("unknown", 1_000, 1)];
        var estimate = Estimate(Small, Card, measured: measured, costOf: costs.GetValueOrDefault)!;
        Assert.Equal(SpeedConfidence.Adjusted, estimate.Confidence);
        Assert.Equal(Speed(Small, Card) / 2, estimate.PassagesPerSecond, 6);

        // Nothing is known about the other models, or they ran elsewhere: the rough value.
        Assert.Equal(Estimate(Small, Card), Estimate(Small, Card, measured: measured));
        Assert.Equal(Estimate(Small, Card), Estimate(Small, Card, measured: measured, costOf: _ => null));
        Assert.Equal(Estimate(Small, Card), Estimate(Small, Card, measured: measured, costOf: _ => new(EmbeddingPrecision.Int8)));
        Assert.Equal(
            Estimate(Small, Card, deviceId: "other"), Estimate(Small, Card, measured: measured, costOf: costs.GetValueOrDefault, deviceId: "other"));
    }

    [Fact]
    public void The_correction_stays_within_its_limits_and_does_not_depend_on_the_order_of_the_measurements()
    {
        var random = new Random(4);
        for (var i = 0; i < 500; i++)
        {
            var (cost, device) = (RandomCost(random), RandomDevice(random));
            var costs = Enumerable.Range(0, random.Next(1, 8)).ToDictionary(n => $"m{n}", _ => RandomCost(random));
            var measured = costs.Keys.Append("model")
                .SelectMany(model => Enumerable.Range(1, 3).Select(threads => Measured(model, 100 + random.Next(2_000), Math.Pow(10, random.NextDouble() * 8 - 4), threads, minutes: random.Next(3))))
                .ToArray();
            var estimate = Estimate(cost, device, 5, measured, costs.GetValueOrDefault)!;
            if (estimate.Confidence != SpeedConfidence.Measured)
            {
                Assert.InRange(estimate.PassagesPerSecond / Speed(cost, device, 5), 0.25 - 1e-9, 4 + 1e-9);
            }
            random.Shuffle(measured);
            Assert.Equal(estimate, Estimate(cost, device, 5, measured, costs.GetValueOrDefault));
        }
    }

    [Fact]
    public void Damaged_measurements_change_nothing()
    {
        var good = Measured("model", 1_000, 50);
        SpeedMeasurement[] damaged =
        [
            good with { Seconds = 0 }, good with { Seconds = -1 }, good with { Seconds = double.NaN }, good with { Seconds = double.PositiveInfinity },
            good with { Seconds = double.Epsilon }, good with { Chunks = double.NaN }, good with { Chunks = -1_000 }, good with { Chunks = double.PositiveInfinity },
        ];
        Assert.Equal(Estimate(Small, Card), Estimate(Small, Card, measured: damaged, costOf: _ => Small));
        Assert.Equal(Estimate(Small, Card, measured: [good]), Estimate(Small, Card, measured: [.. damaged, good]));
        // A number of threads below 1 counts as one.
        Assert.Equal(
            Estimate(Small, Processor, measured: [good with { Threads = 1 }]), Estimate(Small, Processor, measured: [good with { Threads = -3 }]));
    }

    [Fact]
    public void The_public_call_uses_the_instruction_set_of_this_computer()
    {
        var here = EmbeddingSpeedEstimator.Estimate("model", Small, "cpu", Processor, 12, []);
        Assert.Contains(here, Processors.Select(processor => Estimate(Small, Processor, processor: processor, deviceId: "cpu")));
    }

    [Fact]
    public void Wrong_arguments_are_refused()
    {
        Assert.Throws<ArgumentException>(() => EmbeddingSpeedEstimator.Estimate(" ", Small, "cpu", Processor, 1, []));
        Assert.Throws<ArgumentException>(() => EmbeddingSpeedEstimator.Estimate("model", Small, "", Processor, 1, []));
        Assert.Throws<ArgumentNullException>(() => EmbeddingSpeedEstimator.Estimate("model", null!, "cpu", Processor, 1, []));
        Assert.Throws<ArgumentNullException>(() => EmbeddingSpeedEstimator.Estimate("model", Small, "cpu", null!, 1, []));
        Assert.Throws<ArgumentNullException>(() => EmbeddingSpeedEstimator.Estimate("model", Small, "cpu", Processor, 1, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => EmbeddingSpeedEstimator.Estimate("model", Small, "cpu", Processor, 0, []));
    }

    [Fact]
    public void The_time_grows_with_the_passages_and_never_overflows()
    {
        var estimate = new EmbeddingSpeedEstimate("cpu", 50, SpeedConfidence.Rough);
        Assert.Equal(TimeSpan.FromSeconds(200), estimate.TimeFor(10_000));
        Assert.Equal(TimeSpan.Zero, estimate.TimeFor(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => estimate.TimeFor(-1));
        foreach (var speed in new[] { 0, -1, double.NaN, double.Epsilon })
        {
            Assert.Equal(TimeSpan.MaxValue, (estimate with { PassagesPerSecond = speed }).TimeFor(1));
            Assert.Equal(TimeSpan.Zero, (estimate with { PassagesPerSecond = speed }).TimeFor(0));
        }

        var random = new Random(5);
        for (var i = 0; i < 2_000; i++)
        {
            var some = estimate with { PassagesPerSecond = Math.Pow(10, random.NextDouble() * 12 - 6) };
            var passages = random.NextInt64(long.MaxValue);
            var time = some.TimeFor(passages);
            Assert.True(time >= TimeSpan.Zero);
            Assert.True(some.TimeFor(passages / 2) <= time);
        }
    }

    [Fact]
    public void A_more_reliable_value_has_a_higher_confidence() =>
        Assert.Equal([SpeedConfidence.Rough, SpeedConfidence.Adjusted, SpeedConfidence.Measured], Enum.GetValues<SpeedConfidence>().Order());
}
