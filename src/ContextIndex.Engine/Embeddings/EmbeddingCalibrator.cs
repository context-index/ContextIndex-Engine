// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings.Onnx;

namespace ContextIndex.Engine.Embeddings;

/// <summary>Options of <see cref="EmbeddingCalibrator.CompareAsync"/>.</summary>
public sealed record EmbeddingCalibrationOptions
{
    /// <summary>The fewest rounds that can name a fastest device. A median of fewer says nothing about the noise.</summary>
    public const int MinRounds = 3;

    /// <summary>
    /// How often every device is measured, at least <see cref="MinRounds"/>. More rounds make the result more reliable on a busy computer.
    /// Default: 3.
    /// </summary>
    public int Rounds { get; init; } = MinRounds;

    /// <summary>
    /// How much faster a device must be to win, as a part of the speed of the other one, at least 0.01. A smaller lead is noise: there is no winner
    /// then. Default: 0.05.
    /// </summary>
    public double MinLead { get; init; } = 0.05;

    /// <summary>
    /// The shortest time of one measurement: a device repeats the texts until it is reached, because a very short measurement is mostly noise.
    /// Zero: the texts once. Default: 500 milliseconds.
    /// </summary>
    public TimeSpan MinRoundTime { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The longest time of the whole comparison, warm-up included, up to a day. With a <see cref="WarmUpTimeLimit"/> it begins after the warm-up.
    /// Afterwards only the complete rounds count. Default: 90 seconds.
    /// </summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>
    /// A limit of its own for the warm-up of all devices together, up to a day, so that a slow load takes no time from the rounds:
    /// <see cref="TimeLimit"/> then begins after the warm-up. When the warm-up takes longer, the comparison ends without a round. Null, the
    /// default: <see cref="TimeLimit"/> includes the warm-up.
    /// </summary>
    public TimeSpan? WarmUpTimeLimit { get; init; }

    /// <summary>
    /// Ends the comparison when a device fails, also in the warm-up: no other device is measured after it. The complete rounds of the other devices are in
    /// the result, but there is no <see cref="EmbeddingCalibration.Fastest"/>. False, the default: the other devices go on.
    /// </summary>
    public bool StopAtFirstFailure { get; init; }

    /// <summary>
    /// Texts per call of a device, from 1 to 1,000. Take the value of the index run (<see cref="EmbeddingPoolPlan.BatchTexts"/>): the speed depends
    /// on it. Default: 32, as in an <see cref="EmbeddingDispatcher"/>.
    /// </summary>
    public int BatchTexts { get; init; } = 32;

    /// <summary>The clock; replaced in tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>Finds out which of several devices computes the passages of an application fastest, despite the noise of measurements.</summary>
public static class EmbeddingCalibrator
{
    /// <summary>The most calls of one device at the same time.</summary>
    internal const int MaxCalls = 64;

    /// <summary>
    /// Measures the devices one after the other with the same texts and compares them: two rounds to warm up, then
    /// <see cref="EmbeddingCalibrationOptions.Rounds"/> rounds in alternating order, so that a slow moment of the computer hits all of them.
    /// <para>
    /// A device wins only when it leads each other one by <see cref="EmbeddingCalibrationOptions.MinLead"/>, both in the median speed and in the
    /// median of the ratios of the rounds. For a narrow lead (up to four times that value) all rounds must agree; for a larger one, one round in four may
    /// disagree, and one in any case. Otherwise <see cref="EmbeddingCalibration.Fastest"/> is null.
    /// </para>
    /// <para>
    /// It decides and stores nothing, and does not look at the vectors: compare only devices whose vectors fit the index. Run it while the
    /// computer has nothing else to do, not during an index run. Whether devices are faster together shows only in such a run.
    /// </para>
    /// </summary>
    /// <param name="devices">The devices, each with its own id. One alone is measured, but cannot win.</param>
    /// <param name="texts">
    /// Texts like the passages of the index, at least one; a few dozen are enough. All of them must be texts that the model can embed: a device
    /// that returns an error for one of them counts as failed.
    /// </param>
    /// <param name="options">The options; null: the default values.</param>
    /// <param name="cancellationToken">Stops the comparison; there is no result then.</param>
    /// <returns>
    /// The result, also when devices failed (<see cref="EmbeddingCalibration.Failures"/>, <see cref="EmbeddingCalibration.Exceptions"/>) or the time was
    /// too short. It comes after the devices have returned: one that ignores its token holds it up.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// There is no device or text, one of them is null, two devices have the same id, or an option is out of its range.
    /// </exception>
    public static Task<EmbeddingCalibration> CompareAsync(
        IReadOnlyList<IEmbeddingExecutor> devices, IReadOnlyList<string> texts, EmbeddingCalibrationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(texts);
        options ??= new EmbeddingCalibrationOptions();
        IEmbeddingExecutor[] compared = [.. devices];
        string[] measured = [.. texts];
        if (compared.Length == 0 || compared.Any(device => string.IsNullOrEmpty(device?.DeviceId)) ||
            compared.DistinctBy(device => device.DeviceId, StringComparer.Ordinal).Count() != compared.Length)
        {
            throw new ArgumentException("At least one device is needed, none may be null, and each needs an id of its own.", nameof(devices));
        }
        if (measured.Length == 0 || measured.Contains(null))
        {
            throw new ArgumentException("At least one text is needed, and none may be null.", nameof(texts));
        }
        Check(options.Rounds >= EmbeddingCalibrationOptions.MinRounds, nameof(options.Rounds));
        Check(options.MinLead >= 0.01 && double.IsFinite(options.MinLead), nameof(options.MinLead));
        Check(options.MinRoundTime >= TimeSpan.Zero, nameof(options.MinRoundTime));
        Check(IsLimit(options.TimeLimit), nameof(options.TimeLimit));
        Check(options.WarmUpTimeLimit is not { } warmUp || IsLimit(warmUp), nameof(options.WarmUpTimeLimit));
        Check(options.BatchTexts is >= 1 and <= 1_000, nameof(options.BatchTexts));
        ArgumentNullException.ThrowIfNull(options.TimeProvider, nameof(options));
        // On the thread pool: a device may compute before it returns its task, and the caller may be a user interface.
        return Task.Run(() => new DeviceComparison(compared, measured, options).RunAsync(cancellationToken), cancellationToken);

        static bool IsLimit(TimeSpan time) => time > TimeSpan.Zero && time <= TimeSpan.FromDays(1);

        static void Check(bool valid, string option)
        {
            if (!valid)
            {
                throw new ArgumentOutOfRangeException(nameof(options), $"{option} is out of its range.");
            }
        }
    }

    /// <summary>The device that leads all others by more than the noise, or null. Every device has one speed per round, in the same order.</summary>
    internal static string? FindFastest(IReadOnlyList<(string DeviceId, double[] Speeds)> devices, double minLead)
    {
        if (devices.Count < 2 || devices[0].Speeds.Length < EmbeddingCalibrationOptions.MinRounds || devices.Any(device => device.Speeds.Any(speed => !(speed > 0))))
        {
            return null;
        }
        var best = devices.MaxBy(device => Median(device.Speeds));
        return devices.All(other => other.DeviceId == best.DeviceId || Leads(best.Speeds, other.Speeds, minLead)) ? best.DeviceId : null;
    }

    /// <summary>Whether a device leads another one by more than the noise. Both have as many speeds, at least one, in the order they were measured.</summary>
    internal static bool Leads(double[] speeds, double[] others, double minLead)
    {
        double[] ratios = [.. speeds.Zip(others, (speed, other) => speed / other)];
        var enough = 1 + minLead;
        // A narrow lead needs all rounds, so a median of the ratios below the lead never passes.
        var mayDisagree = Median(ratios) > 1 + 4 * minLead ? Math.Max(1, ratios.Length / 4) : 0;
        return Median(speeds) >= Median(others) * enough && ratios.Count(ratio => ratio < enough) <= mayDisagree;
    }

    /// <summary>The place of the median in a sorted list; of the two in the middle the lower one, so that it is always a measured value.</summary>
    internal static int MedianIndex(int count) => (count - 1) / 2;

    private static double Median(double[] values) => values.Order().ElementAt(MedianIndex(values.Length));
}
