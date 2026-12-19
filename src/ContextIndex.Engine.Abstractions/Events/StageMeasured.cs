// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Events;

/// <summary>A measured stage of engine work (design 3.11, N5).</summary>
public enum EngineStage
{
    Parse,
    Chunk,
    Embed,
    Write,
    Search,
}

/// <summary>What <see cref="StageMeasured.Count"/> counts.</summary>
public enum MeasuredUnit
{
    Documents,
    Chunks,
    Results,
}

/// <summary>
/// One summary per stage and index run, or one per search. <see cref="Duration"/> is busy time: stages run in parallel, so the times
/// of a run do not add up to its wall time (<see cref="Runs.IndexRun.Duration"/>). Carries no text, key or question.
/// </summary>
public sealed record StageMeasured(EngineStage Stage, TimeSpan Duration, long Count, MeasuredUnit Unit) : EngineEvent
{
    /// <summary>The index run the stage belongs to; null for a search.</summary>
    public Guid? RunId { get; init; }
}
