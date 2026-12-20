// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
namespace ContextIndex.Engine.Hosting;

/// <summary>Where the engine is in the life of its host.</summary>
public enum EngineHostState
{
    /// <summary>The host has not started.</summary>
    NotStarted,

    /// <summary>The store opens, or the other services of the host start.</summary>
    Starting,

    /// <summary>The engine is open.</summary>
    Running,

    /// <summary>The engine could not be opened or set up (<see cref="EngineHostStatus.ErrorCode"/>).</summary>
    Failed,

    /// <summary>Runs end and the stores close. It stays like this when something did not end within the time limit.</summary>
    Stopping,

    /// <summary>Everything has ended and the stores are closed.</summary>
    Stopped,
}

/// <summary>The health of the engine in one word, for a health check of the host.</summary>
public enum EngineHealth
{
    /// <summary>The engine works.</summary>
    Healthy,

    /// <summary>Searches work, but something is not kept up to date: see the other values of the status.</summary>
    Degraded,

    /// <summary>The engine is not open.</summary>
    Unhealthy,
}

/// <summary>The state of an <see cref="EngineHost"/> at one moment. Contains no path, collection id or exception text.</summary>
/// <param name="State">Where the engine is in the life of its host.</param>
/// <param name="Health">
/// Unhealthy unless the state is <see cref="EngineHostState.Running"/>; Degraded when the scheduler has ended with an error, a rebuild is
/// required, or a collection fails or is blocked.
/// </param>
public sealed record EngineHostStatus(EngineHostState State, EngineHealth Health)
{
    /// <summary>
    /// Why the engine could not start, or why the scheduler ended: a code of <see cref="EngineMessageCodes"/>, else the name of the
    /// exception type.
    /// </summary>
    public string? ErrorCode { get; init; }

    /// <summary>A store has content of another engine format: it answers searches, but must be indexed again.</summary>
    public bool RebuildRequired { get; init; }

    /// <summary>Runs that work now.</summary>
    public int RunningRuns { get; init; }

    /// <summary>Runs that wait for a place, a retry, an approval or a condition.</summary>
    public int WaitingRuns { get; init; }

    /// <summary>Collections the host paused.</summary>
    public int PausedCollections { get; init; }

    /// <summary>Collections whose last attempts failed, including the blocked ones.</summary>
    public int FailingCollections { get; init; }

    /// <summary>Collections that are not retried (<see cref="Scheduling.CollectionActivity.Blocked"/>).</summary>
    public int BlockedCollections { get; init; }

    /// <summary>Folders that are rescanned because their changes may be missed, for example on network drives. Not a fault.</summary>
    public int UnwatchedFolders { get; init; }

    /// <summary>Names of the conditions that hold runs back now.</summary>
    public IReadOnlyList<string> BlockingConditions { get; init; } = [];
}
