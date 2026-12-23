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

    /// <summary>Answers of a local chat model. No component of the engine reads it yet.</summary>
    Chat,
}

/// <summary>What a kind of work may use. <see cref="None"/> limits nothing; what a component does with each limit is in its documentation.</summary>
public sealed record ResourceLimits
{
    private readonly int? _maxThreads;
    private readonly long? _maxMemoryBytes;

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

    /// <summary>True: the work yields to the other work of the computer, for example with a lower thread priority.</summary>
    public bool Background { get; init; }
}

/// <summary>
/// Host port that limits the resources of the engine's work and pauses it, for example while the computer runs on battery or the user is
/// working. The engine asks it; it never reads the battery or the user's activity itself. Default: <see cref="UnlimitedResourceBudget"/>.
/// </summary>
public interface IResourceBudget
{
    /// <summary>
    /// The limits of a kind of work now. Asked at the start of every unit of work (a source of an index run, a call of an embedding
    /// provider), so a change counts from the next one. It must return at once.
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
