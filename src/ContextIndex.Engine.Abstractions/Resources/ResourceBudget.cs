// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Resources;

/// <summary>The kinds of work an <see cref="IResourceBudget"/> limits.</summary>
public enum WorkKind
{
    /// <summary>Index runs: listing, reading, cutting and writing documents.</summary>
    Indexing,

    /// <summary>Computing the vectors of passages. Queries are embedded too, but never paused.</summary>
    Embedding,

    /// <summary>Answers of a local chat model.</summary>
    Chat,
}

/// <summary>How much of the memory of one GPU a kind of work may use.</summary>
/// <param name="GpuId">The GPU, by its <see cref="GpuAdapter.Id"/>.</param>
/// <param name="MaxMemoryPercent">
/// The share of all its memory in percent, from 0 to 100. 0: the work does not use this GPU; 100: no limit. It is a share of the memory, not of the
/// computing time: that is <see cref="ResourceLimits.MaxGpuTimePercent"/>.
/// </param>
public sealed record GpuLimit(string GpuId, int MaxMemoryPercent)
{
    private readonly string _gpuId = CheckId(GpuId);
    private readonly int _maxMemoryPercent = CheckPercent(MaxMemoryPercent, nameof(MaxMemoryPercent));

    /// <summary>The GPU, by its <see cref="GpuAdapter.Id"/>.</summary>
    public string GpuId
    {
        get => _gpuId;
        init => _gpuId = CheckId(value);
    }

    /// <summary>The share of all its memory in percent, from 0 to 100.</summary>
    public int MaxMemoryPercent
    {
        get => _maxMemoryPercent;
        init => _maxMemoryPercent = CheckPercent(value, nameof(MaxMemoryPercent));
    }

    private readonly int? _maxTimePercent;

    /// <summary>
    /// The share of the time this GPU may compute for the work, in percent from 1 to 100; it counts instead of
    /// <see cref="ResourceLimits.MaxGpuTimePercent"/>. Null, the default: that one counts. For a limit of the time alone, set
    /// <see cref="MaxMemoryPercent"/> to 100.
    /// </summary>
    public int? MaxTimePercent
    {
        get => _maxTimePercent;
        init => _maxTimePercent = ResourceLimits.CheckTimePercent(value, nameof(MaxTimePercent));
    }

    internal static int CheckPercent(int percent, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percent, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100, name);
        return percent;
    }

    private static string CheckId(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id, nameof(GpuId));
        return id;
    }
}

/// <summary>What a kind of work may use. <see cref="None"/> limits nothing; what a component does with each limit is in its documentation.</summary>
public sealed record ResourceLimits
{
    private readonly int? _maxThreads;
    private readonly long? _maxMemoryBytes;
    private readonly int? _maxGpuMemoryPercent;
    private readonly int? _maxGpuTimePercent;
    private readonly int? _maxCpuTimePercent;
    private readonly IReadOnlyList<GpuLimit> _gpuLimits = [];

    /// <summary>Nothing is limited: every component uses its own settings.</summary>
    public static ResourceLimits None { get; } = new();

    /// <summary>
    /// Threads, or inferences at the same time, the work may use; at least 1. Null: the component's own setting. A share of the processor
    /// is given as a part of <see cref="Environment.ProcessorCount"/>.
    /// </summary>
    public int? MaxThreads
    {
        get => _maxThreads;
        init
        {
            if (value is { } threads)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(threads, 1, nameof(MaxThreads));
            }
            _maxThreads = value;
        }
    }

    /// <summary>Working memory of the work in bytes, by the estimate of the component; at least 1. Null: the component's own setting.</summary>
    public long? MaxMemoryBytes
    {
        get => _maxMemoryBytes;
        init
        {
            if (value is { } bytes)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(bytes, 1, nameof(MaxMemoryBytes));
            }
            _maxMemoryBytes = value;
        }
    }

    /// <summary>False: the work uses no GPU, and no NPU either unless <see cref="AllowNpu"/> allows it. Default: true.</summary>
    public bool AllowGpu { get; init; } = true;

    /// <summary>Whether the work may use an NPU. Default: null, the value of <see cref="AllowGpu"/>.</summary>
    public bool? AllowNpu { get; init; }

    /// <summary>
    /// The GPU the work runs on when there are several, by its <see cref="GpuAdapter.Id"/>. It counts before the choice in the settings of a
    /// component. Null, the default: the component chooses.
    /// </summary>
    public string? GpuId { get; init; }

    /// <summary>
    /// The share of its memory the work may use of every GPU that is not in <see cref="GpuLimits"/>, in percent from 0 to 100. 0: only the GPUs in
    /// <see cref="GpuLimits"/> are used. Null, the default: no limit.
    /// </summary>
    public int? MaxGpuMemoryPercent
    {
        get => _maxGpuMemoryPercent;
        init => _maxGpuMemoryPercent = value is { } percent ? GpuLimit.CheckPercent(percent, nameof(MaxGpuMemoryPercent)) : null;
    }

    /// <summary>The limits of single GPUs, at most one for each. Default: none. The list is copied.</summary>
    public IReadOnlyList<GpuLimit> GpuLimits
    {
        get => _gpuLimits;
        init
        {
            ArgumentNullException.ThrowIfNull(value, nameof(GpuLimits));
            GpuLimit[] limits = [.. value];
            if (Array.Exists(limits, limit => limit is null) || limits.DistinctBy(limit => limit.GpuId, StringComparer.Ordinal).Count() < limits.Length)
            {
                throw new ArgumentException("A limit is null, or a GPU has two limits.", nameof(GpuLimits));
            }
            _gpuLimits = Array.AsReadOnly(limits);
        }
    }

    /// <summary>
    /// The share of the time a GPU may compute for the work, in percent from 1 to 100: with 30 it computes for at most 30 percent of the time and rests
    /// for the others. It is independent of the limits of the memory, and both count together. It counts for every GPU by itself. Null, the default,
    /// and 100: no limit. To use no GPU, set <see cref="AllowGpu"/> to false. A local chat model of the engine keeps it, and the ONNX embedding
    /// provider for passages (not for queries). <see cref="GpuLimit.MaxTimePercent"/> sets another share for one GPU.
    /// </summary>
    public int? MaxGpuTimePercent
    {
        get => _maxGpuTimePercent;
        init => _maxGpuTimePercent = CheckTimePercent(value, nameof(MaxGpuTimePercent));
    }

    /// <summary>
    /// The share of the time the processor may compute for the work, in percent from 1 to 100: with 30 the threads of the work compute for at most 30
    /// percent of the time and rest for the others. How many threads these are is <see cref="MaxThreads"/>; both count together. Null, the default, and
    /// 100: no limit. A local chat model of the engine keeps it, and the ONNX embedding provider for passages on the processor.
    /// </summary>
    public int? MaxCpuTimePercent
    {
        get => _maxCpuTimePercent;
        init => _maxCpuTimePercent = CheckTimePercent(value, nameof(MaxCpuTimePercent));
    }

    /// <summary>True: the work yields to the other work of the computer, for example with a lower thread priority.</summary>
    public bool Background { get; init; }

    /// <summary>
    /// The share of its memory the work may use of a GPU, in percent: its own limit in <see cref="GpuLimits"/>, otherwise
    /// <see cref="MaxGpuMemoryPercent"/>, otherwise 100. <see cref="AllowGpu"/> and <see cref="GpuId"/> are not looked at.
    /// </summary>
    /// <param name="gpuId">The <see cref="GpuAdapter.Id"/>; null: not known, so that only <see cref="MaxGpuMemoryPercent"/> counts.</param>
    public int GetMaxGpuMemoryPercent(string? gpuId)
    {
        foreach (var limit in _gpuLimits)
        {
            if (string.Equals(limit.GpuId, gpuId, StringComparison.Ordinal))
            {
                return limit.MaxMemoryPercent;
            }
        }
        return MaxGpuMemoryPercent ?? 100;
    }

    /// <summary>
    /// The share of the time a GPU may compute for the work: <see cref="GpuLimit.MaxTimePercent"/> of its limit, otherwise
    /// <see cref="MaxGpuTimePercent"/>. Null: no limit.
    /// </summary>
    /// <param name="gpuId">The <see cref="GpuAdapter.Id"/>; null: not known, so that only <see cref="MaxGpuTimePercent"/> counts.</param>
    public int? GetMaxGpuTimePercent(string? gpuId)
    {
        foreach (var limit in _gpuLimits)
        {
            if (limit.MaxTimePercent is { } own && string.Equals(limit.GpuId, gpuId, StringComparison.Ordinal))
            {
                return own;
            }
        }
        return MaxGpuTimePercent;
    }

    /// <summary>Whether all limits are the same; those in <see cref="GpuLimits"/> also in their order.</summary>
    public bool Equals(ResourceLimits? other) =>
        other is not null && MaxThreads == other.MaxThreads && MaxMemoryBytes == other.MaxMemoryBytes && AllowGpu == other.AllowGpu
        && AllowNpu == other.AllowNpu && Background == other.Background && MaxGpuMemoryPercent == other.MaxGpuMemoryPercent
        && MaxGpuTimePercent == other.MaxGpuTimePercent && MaxCpuTimePercent == other.MaxCpuTimePercent
        && string.Equals(GpuId, other.GpuId, StringComparison.Ordinal) && _gpuLimits.SequenceEqual(other._gpuLimits);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        HashCode.Combine(
            MaxThreads, MaxMemoryBytes, AllowGpu, AllowNpu, Background, MaxGpuMemoryPercent, GpuId,
            HashCode.Combine(_gpuLimits.Count, MaxGpuTimePercent, MaxCpuTimePercent));

    internal static int? CheckTimePercent(int? percent, string name)
    {
        if (percent is { } value)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1, name);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100, name);
        }
        return percent;
    }
}

/// <summary>
/// Host port that limits the resources of the engine's work and pauses it, for example while the computer runs on battery or the user is
/// working. The engine asks it; it never reads the battery or the user's activity itself. Default: <see cref="UnlimitedResourceBudget"/>.
/// </summary>
public interface IResourceBudget
{
    /// <summary>
    /// The limits of a kind of work now. Asked at the start of every unit of work (a source of an index run, a call of an embedding
    /// provider; a local chat model also asks before every token), so a change counts from the next one. It must return at once.
    /// </summary>
    ResourceLimits GetLimits(WorkKind kind);

    /// <summary>
    /// Completes when the kind of work may go on: at once (synchronously) when it is not paused, otherwise when it is resumed. Cancelling
    /// the token ends a wait with <see cref="OperationCanceledException"/>.
    /// </summary>
    ValueTask WaitAsync(WorkKind kind, CancellationToken cancellationToken = default);
}

/// <summary>The default <see cref="IResourceBudget"/>: nothing is limited and nothing is paused, so the engine works as without a budget.</summary>
public sealed class UnlimitedResourceBudget : IResourceBudget
{
    private UnlimitedResourceBudget()
    {
    }

    /// <summary>The one instance.</summary>
    public static UnlimitedResourceBudget Instance { get; } = new();

    /// <inheritdoc/>
    public ResourceLimits GetLimits(WorkKind kind) => ResourceLimits.None;

    /// <inheritdoc/>
    public ValueTask WaitAsync(WorkKind kind, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
}

/// <summary>
/// An <see cref="IResourceBudget"/> the host sets: limits per kind of work, and a pause per kind that the host's power and activity
/// events turn on and off. Thread-safe.
/// </summary>
public sealed class ResourceBudget : IResourceBudget
{
    private readonly Lock _gate = new();
    private readonly Dictionary<WorkKind, ResourceLimits> _limits = [];
    private readonly Dictionary<WorkKind, TaskCompletionSource> _paused = [];

    /// <inheritdoc/>
    public ResourceLimits GetLimits(WorkKind kind)
    {
        lock (_gate)
        {
            return _limits.GetValueOrDefault(kind, ResourceLimits.None);
        }
    }

    /// <summary>Replaces the limits of a kind of work; <see cref="ResourceLimits.None"/> removes them.</summary>
    public void SetLimits(WorkKind kind, ResourceLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        lock (_gate)
        {
            _limits[kind] = limits;
        }
    }

    /// <summary>Whether a kind of work waits.</summary>
    public bool IsPaused(WorkKind kind)
    {
        lock (_gate)
        {
            return _paused.ContainsKey(kind);
        }
    }

    /// <summary>Lets the work of a kind wait at its next point to pause. Pausing a paused kind changes nothing.</summary>
    public void Pause(WorkKind kind)
    {
        lock (_gate)
        {
            _paused.TryAdd(kind, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }
    }

    /// <summary>Lets the work of a kind go on. Resuming a kind that is not paused changes nothing.</summary>
    public void Resume(WorkKind kind)
    {
        TaskCompletionSource? waiting;
        lock (_gate)
        {
            _paused.Remove(kind, out waiting);
        }
        waiting?.TrySetResult();
    }

    /// <inheritdoc/>
    public ValueTask WaitAsync(WorkKind kind, CancellationToken cancellationToken = default)
    {
        TaskCompletionSource? paused;
        lock (_gate)
        {
            _paused.TryGetValue(kind, out paused);
        }
        return paused is null ? ValueTask.CompletedTask : new ValueTask(paused.Task.WaitAsync(cancellationToken));
    }
}
