// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Events;

/// <summary>A measured stage of engine work.</summary>
public enum EngineStage
{
    /// <summary>Opening, reading and decoding documents.</summary>
    Parse,

    /// <summary>Cutting documents into passages.</summary>
    Chunk,

    /// <summary>Computing vectors.</summary>
    Embed,

    /// <summary>Writing to the store.</summary>
    Write,

    /// <summary>Answering a search.</summary>
    Search,

    /// <summary>Finding the facts of documents (<see cref="ContextIndex.Engine.Facts.IFactExtractor"/>).</summary>
    Facts,
}

/// <summary>What <see cref="StageMeasured.Count"/> counts.</summary>
public enum MeasuredUnit
{
    /// <summary>Documents were counted.</summary>
    Documents,

    /// <summary>Passages were counted.</summary>
    Chunks,

    /// <summary>Search results were counted.</summary>
    Results,
}

/// <summary>
/// One summary per stage and index run, or one per search. <see cref="Duration"/> is busy time: stages run in parallel, so the times
/// of a run do not add up to its wall time (<see cref="Runs.IndexRun.Duration"/>). Carries no text, key or question.
/// </summary>
/// <param name="Stage">The stage.</param>
/// <param name="Duration">The busy time of the stage.</param>
/// <param name="Count">How many units the stage handled.</param>
/// <param name="Unit">What <paramref name="Count"/> counts.</param>
public sealed record StageMeasured(EngineStage Stage, TimeSpan Duration, long Count, MeasuredUnit Unit) : EngineEvent
{
    /// <summary>The index run the stage belongs to; null for a search.</summary>
    public Guid? RunId { get; init; }
}
