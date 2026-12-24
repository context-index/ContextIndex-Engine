// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;

namespace ContextIndex.Engine.Events;

/// <summary>
/// What one device of a pool did in a run: one event per run and device of the plan that was tried, at the end, also when the run failed or was
/// cancelled. Carries no text.
/// </summary>
/// <param name="DeviceId">The device: an id of the application.</param>
/// <param name="Passages">Passages whose vectors from this device were kept.</param>
/// <param name="Tokens">The tokens of these passages.</param>
/// <param name="Busy">The time in which the device computed at least one batch, by the clock.</param>
/// <param name="State">What became of the device.</param>
public sealed record EmbeddingDeviceMeasured(string DeviceId, long Passages, long Tokens, TimeSpan Busy, EmbeddingDeviceState State) : EngineEvent;

/// <summary>What an <see cref="IEmbeddingScheduler"/> did wrong.</summary>
public enum EmbeddingSchedulerProblem
{
    /// <summary><see cref="IEmbeddingScheduler.PlanAsync"/> threw. The run works without a pool.</summary>
    PlanFailed,

    /// <summary><see cref="IEmbeddingScheduler.Route"/> threw.</summary>
    RouteFailed,

    /// <summary><see cref="IEmbeddingScheduler.Completed"/> threw.</summary>
    CompletedFailed,

    /// <summary><see cref="IEmbeddingScheduler.Route"/> named a device that does not work in this run.</summary>
    DeviceUnknown,

    /// <summary><see cref="IEmbeddingScheduler.Route"/> named a device that is not free.</summary>
    DeviceBusy,

    /// <summary><see cref="IEmbeddingScheduler.Repeat"/> threw.</summary>
    RepeatFailed,

    /// <summary><see cref="IEmbeddingScheduler.Repeat"/> named a batch that does not exist, or a device that cannot take it.</summary>
    RepeatInvalid,
}

/// <summary>
/// The scheduler of a pool made a mistake and the run went on without its answer. Raised once per run and problem. Carries no text and no
/// exception message.
/// </summary>
/// <param name="Problem">What went wrong.</param>
/// <param name="ErrorCode">
/// The type name of the exception, or <see cref="EngineMessageCodes.EmbeddingSchedulerFailed"/> when the scheduler gave an answer that cannot be used.
/// </param>
public sealed record EmbeddingSchedulerIssue(EmbeddingSchedulerProblem Problem, string ErrorCode) : EngineEvent;
