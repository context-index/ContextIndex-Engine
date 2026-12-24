// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings;

/// <summary>
/// The scheduler of <see cref="EmbeddingSchedulers.FastDevices"/>. It has no state of its own, because several runs may use it at the same time:
/// the dispatcher takes a <see cref="FastDeviceRun"/> for each run.
/// </summary>
internal sealed class FastDeviceScheduler(double minShare) : IEmbeddingScheduler
{
    /// <summary>A smaller lead is noise, as in <see cref="EmbeddingCalibrationOptions.MinLead"/>.</summary>
    internal const double MinLead = 0.05;

    /// <summary>A run that takes longer than this tries slow devices again: what that costs is small then.</summary>
    internal static readonly TimeSpan LongRun = TimeSpan.FromMinutes(10);

    public ValueTask<EmbeddingPoolPlan?> PlanAsync(EmbeddingPoolRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var usable = request.Devices.Where(device => device.Problem is null).ToList();
        if (usable.Count == 0)
        {
            return ValueTask.FromResult<EmbeddingPoolPlan?>(null);
        }
        var best = usable.Max(SpeedOf);
        // A stored speed is one number without its rounds, so only a lead that is not narrow (EmbeddingCalibrator) counts. The run judges the others.
        var enough = best * minShare / (1 + 4 * MinLead);
        var isLong = best > 0 && request.PendingPassages / best >= LongRun.TotalSeconds;
        var chosen = usable.Where(device => isLong || SpeedOf(device) is 0 || SpeedOf(device) >= enough)
            // The devices are opened in this order, so the fastest one begins. The sort keeps the order of equal ones.
            .OrderByDescending(SpeedOf);
        return ValueTask.FromResult<EmbeddingPoolPlan?>(
            new([.. chosen.Select(device => new EmbeddingPoolDeviceUse(device.DeviceId))]) { RepeatLastBatches = true });
    }

    public FastDeviceRun BeginRun(EmbeddingPoolPlan plan, int batchTexts, TimeProvider time) => new(plan, batchTexts, minShare, time);

    /// <summary>0: never measured.</summary>
    private static double SpeedOf(EmbeddingPoolDevice device) => device.PassagesPerSecond is > 0 and < double.PositiveInfinity and var speed ? speed : 0;
}

/// <summary>
/// One run with <see cref="FastDeviceScheduler"/>. It measures every batch and leaves out a device while another one of the pool is faster by more
/// than the allowed factor. The rule against noise is that of <see cref="EmbeddingCalibrator"/>.
/// </summary>
internal sealed class FastDeviceRun(EmbeddingPoolPlan plan, int batchTexts, double minShare, TimeProvider time) : IEmbeddingScheduler
{
    /// <summary>The size of the first batches of a device: until its speed is known, it gets no large one that would keep it busy for long.</summary>
    internal const int TrialTexts = 32;

    /// <summary>The batches a device is judged by: the latest ones, so that a change shows.</summary>
    private const int MaxSamples = 5;

    /// <summary>A device that is left out gets a batch again after this many times the duration of that batch, so it works 5 % of the time.</summary>
    private const int RetryPause = 19;

    /// <summary>A batch waits for a faster device this many times as long as that one usually needs. Then the device hangs.</summary>
    private const int HoldFactor = 4;

    private readonly Dictionary<string, Device> _devices = new(StringComparer.Ordinal);
    private readonly long _origin = time.GetTimestamp();
    private EmbeddingPoolPlan _plan = plan;
    private int _batchTexts = batchTexts;

    /// <summary>Those that can take work, as of the last call of <see cref="Route"/>.</summary>
    private Device[] _present = [];

    /// <summary>How long the batch that was held last may wait.</summary>
    public TimeSpan HoldTime { get; private set; } = EmbeddingDispatcherRun.HoldTime;

    private TimeSpan Now => time.GetElapsedTime(_origin);

    /// <summary>Not used: the plan is made before the run.</summary>
    public ValueTask<EmbeddingPoolPlan?> PlanAsync(EmbeddingPoolRequest request, CancellationToken cancellationToken = default) => new(_plan);

    /// <summary>
    /// The run goes on with another plan. A device whose batches get another size is measured anew, because speeds of different sizes cannot be compared;
    /// it is prepared already, so its next batch counts.
    /// </summary>
    public void ChangePlan(EmbeddingPoolPlan plan, int batchTexts)
    {
        (_plan, _batchTexts) = (plan, batchTexts);
        foreach (var device in _devices.Values.Where(device => device.Size != SizeOf(device.Id)).ToList())
        {
            _devices[device.Id] = new Device(device.Id, SizeOf(device.Id)) { IsWarm = device.IsWarm };
        }
        _present = [];
    }

    /// <summary>The most texts the next batch of a device may have.</summary>
    public int MaxTexts(string deviceId) =>
        _plan.Devices.Count > 1 && Find(deviceId) is { IsTried: false } ? TrialTexts : int.MaxValue;

    public EmbeddingRoute Route(EmbeddingRouteRequest request)
    {
        var free = new List<Device>();
        var present = new List<Device>();
        foreach (var load in request.Devices.Where(load => load.MaxConcurrentBatches > 0))
        {
            var device = Find(load.DeviceId);
            device.Running = load.Running;
            present.Add(device);
            if (load.Running < load.MaxConcurrentBatches)
            {
                free.Add(device);
            }
        }
        _present = [.. present];
        // The fastest one first; those that were never measured come last.
        var next = free.Where(device => !IsLeftOut(device)).OrderByDescending(device => device.TextsPerSecond).FirstOrDefault()
            ?? free.Find(device => device.Running == 0 && Now - device.LastEnded >= RetryPause * device.NextDuration);
        if (next is null || IsTooLate(next, request))
        {
            var longest = _present.Where(device => device.TextsPerSecond > 0 && !IsLeftOut(device))
                .Max(device => (double?)(device.Size * Math.Max(1, device.Running) / device.TextsPerSecond)) ?? 0;
            HoldTime = TimeSpan.FromSeconds(Math.Max(EmbeddingDispatcherRun.HoldTime.TotalSeconds, HoldFactor * longest));
            return EmbeddingRoute.Hold;
        }
        next.Running++;
        return EmbeddingRoute.To(next.Id);
    }

    public void Completed(EmbeddingBatchCompletion completion)
    {
        var device = Find(completion.DeviceId);
        if (completion.Error is not null || completion.Duration <= TimeSpan.Zero)
        {
            return;
        }
        device.LastEnded = Now;
        device.NextDuration = completion.Duration * Math.Max(1, (double)device.Size / completion.Texts);
        // The time of a batch is shared by those that ran beside it.
        var parallel = Math.Max(1, device.Running) / completion.Duration.TotalSeconds;
        var sample = new Sample(completion.Texts * parallel, completion.Tokens * parallel);
        if (!device.IsWarm)
        {
            // The first batch also prepares the device.
            device.IsWarm = true;
            return;
        }
        // A rest of a few texts says little about the speed with whole batches.
        var isTrial = !device.IsTried && device.Size > TrialTexts;
        if (completion.Texts * 2 < (isTrial ? TrialTexts : device.Size))
        {
            return;
        }
        if (IsLeftOut(device) && !Array.Exists(_present, other => other != device && other.TextsPerSecond > 0 && IsSlow([sample], [other.Median])))
        {
            // It is fast enough now. What was measured before does not count any more, and the next batches show whether it stays so.
            device.Trials.Clear();
            device.Batches.Clear();
        }
        var samples = isTrial ? device.Trials : device.Batches;
        samples.Add(sample);
        if (samples.Count > MaxSamples)
        {
            samples.RemoveAt(0);
        }
    }

    /// <summary>
    /// Another device leads so clearly that this one would hold up the run more than it helps. It ends by itself when the other device leaves the pool.
    /// </summary>
    private bool IsLeftOut(Device device) => Array.Exists(_present, other => other != device && LeadsByFar(other, device));

    private bool LeadsByFar(Device fast, Device slow)
    {
        // Only batches of about the same size: a GPU is much slower with small ones.
        var (leading, others) = Math.Min(fast.Batches.Count, slow.Batches.Count) >= EmbeddingCalibrationOptions.MinRounds
            ? (fast.Batches, slow.Batches)
            : (fast.Trials, slow.Trials);
        var count = Math.Min(leading.Count, others.Count);
        if (count < EmbeddingCalibrationOptions.MinRounds)
        {
            return false;
        }
        var (speeds, slowSpeeds) = Speeds([.. leading.TakeLast(count)], [.. others.TakeLast(count)]);
        return EmbeddingCalibrator.Leads(speeds, Array.ConvertAll(slowSpeeds, speed => speed / minShare), FastDeviceScheduler.MinLead);
    }

    private bool IsSlow(Sample[] samples, Sample[] others)
    {
        var (speeds, otherSpeeds) = Speeds(samples, others);
        return speeds[0] < otherSpeeds[0] * minShare;
    }

    /// <summary>In tokens, because texts have different lengths; in texts when the provider does not count tokens.</summary>
    private static (double[] First, double[] Second) Speeds(Sample[] first, Sample[] second)
    {
        var inTokens = first.Concat(second).All(sample => sample.Tokens > 0);
        return (Array.ConvertAll(first, Speed), Array.ConvertAll(second, Speed));

        double Speed(Sample sample) => inTokens ? sample.Tokens : sample.Texts;
    }

    /// <summary>At the end of a run: the faster devices finish everything before this one would finish the batch.</summary>
    private bool IsTooLate(Device device, EmbeddingRouteRequest request)
    {
        if (request.RemainingPassages is not { } remaining || device.TextsPerSecond is 0)
        {
            return false;
        }
        var faster = Array.FindAll(_present, other => other.TextsPerSecond > device.TextsPerSecond);
        var perSecond = faster.Sum(other => other.TextsPerSecond);
        // The running batches count as if they had just begun, so a batch is held only when it is certain to be worth it.
        var rest = remaining + faster.Sum(other => (long)other.Running * other.Size);
        var texts = Math.Min(request.Texts, Math.Min(device.Size, MaxTexts(device.Id)));
        return perSecond > 0 && texts * (device.Running + 1) / device.TextsPerSecond > rest / perSecond;
    }

    private Device Find(string id)
    {
        if (!_devices.TryGetValue(id, out var device))
        {
            _devices.Add(id, device = new Device(id, SizeOf(id)));
        }
        return device;
    }

    private int SizeOf(string id) => _plan.MaxBatchTexts.TryGetValue(id, out var texts) ? Math.Clamp(texts, 1, _batchTexts) : _batchTexts;

    /// <summary>The speed of a device during one batch, all its batches at that time together.</summary>
    private readonly record struct Sample(double Texts, double Tokens);

    private sealed class Device(string id, int size)
    {
        public string Id => id;

        /// <summary>The texts of its batches, except the first ones.</summary>
        public int Size => size;

        public int Running { get; set; }

        public bool IsWarm { get; set; }

        /// <summary>The first, small batches.</summary>
        public List<Sample> Trials { get; } = [];

        /// <summary>The latest whole batches.</summary>
        public List<Sample> Batches { get; } = [];

        public bool IsTried => Trials.Count >= EmbeddingCalibrationOptions.MinRounds || Batches.Count > 0;

        public TimeSpan LastEnded { get; set; }

        /// <summary>What a whole batch will take, by the latest one: that one can have been a small one.</summary>
        public TimeSpan NextDuration { get; set; }

        /// <summary>The middle one of the latest batches; of an even number the slower one of the two.</summary>
        public Sample Median
        {
            get
            {
                var samples = Batches.Count > 0 ? Batches : Trials;
                return samples.Count == 0 ? default : samples.OrderBy(sample => sample.Texts).ElementAt(EmbeddingCalibrator.MedianIndex(samples.Count));
            }
        }

        /// <summary>0: not measured yet.</summary>
        public double TextsPerSecond => Median.Texts;
    }
}
