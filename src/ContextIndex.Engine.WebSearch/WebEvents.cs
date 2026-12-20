// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.WebSearch;

/// <summary>What was done on the web.</summary>
public enum WebOperation
{
    /// <summary>A search at a provider.</summary>
    Search,

    /// <summary>Reading a page, with its redirects.</summary>
    FetchPage,
}

/// <summary>How a web operation ended.</summary>
public enum WebOperationOutcome
{
    /// <summary>It has a result.</summary>
    Completed,

    /// <summary>The caller cancelled it.</summary>
    Cancelled,

    /// <summary>It failed or was not allowed.</summary>
    Failed,
}

/// <summary>The measurements of one search or one page, published once when it ends. Carries no address, host, query or text.</summary>
/// <param name="Operation">What was measured: a search or a page.</param>
/// <param name="Outcome">How the operation ended.</param>
public sealed record WebOperationMeasured(WebOperation Operation, WebOperationOutcome Outcome) : EngineEvent
{
    /// <summary>From the start to the end, with <see cref="Waiting"/>.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>The time spent waiting because of the limit of requests per host.</summary>
    public TimeSpan Waiting { get; init; }

    /// <summary>Bytes of the answer that were read, decompressed.</summary>
    public long Bytes { get; init; }

    /// <summary>Followed redirects.</summary>
    public int Redirects { get; init; }

    /// <summary>The error code of a failed operation (<see cref="EngineMessageCodes"/>), otherwise null.</summary>
    public string? ErrorCode { get; init; }
}
