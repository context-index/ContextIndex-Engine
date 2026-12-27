// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Runs;

namespace ContextIndex.Engine.Events;

/// <summary>
/// An index run ended, in any state: one event per run, after its <see cref="StageMeasured"/> events. Carries no collection id, key,
/// path, text or exception message; <see cref="RunId"/> finds the run in the journal.
/// </summary>
/// <param name="RunId">The run (<see cref="IndexRun.Id"/>).</param>
/// <param name="State">How it ended (<see cref="IndexRun.State"/>).</param>
/// <param name="Duration">Its wall time (<see cref="IndexRun.Duration"/>).</param>
public sealed record IndexRunFinished(Guid RunId, IndexRunState State, TimeSpan Duration) : EngineEvent
{
    /// <summary>What the run did with the documents (<see cref="IndexRun.Counts"/>).</summary>
    public RunCounts Counts { get; init; } = RunCounts.Empty;

    /// <summary>
    /// Why it failed (<see cref="IndexRun.ReasonCode"/>): one of <see cref="EngineMessageCodes"/> or the type name of the exception. Null
    /// when it did not fail.
    /// </summary>
    public string? ReasonCode { get; init; }
}

/// <summary>What kind of model a model event is about.</summary>
public enum ModelKind
{
    /// <summary>A model that computes vectors.</summary>
    Embedding,

    /// <summary>A model that writes answers.</summary>
    Chat,
}

/// <summary>How a model load ended.</summary>
public enum ModelLoadOutcome
{
    /// <summary>The model is in memory.</summary>
    Loaded,

    /// <summary>It could not be loaded (<see cref="ModelLoadMeasured.ErrorCode"/>).</summary>
    Failed,

    /// <summary>The caller cancelled the load.</summary>
    Cancelled,
}

/// <summary>
/// A model was loaded into memory, or a load ended without it: one event per load, none when the model was in memory already. Carries
/// no path, model file name, device name or text.
/// </summary>
/// <param name="Kind">The kind of model.</param>
/// <param name="Outcome">How the load ended.</param>
/// <param name="Duration">From the start to the end of the load, with the checks of the devices.</param>
public sealed record ModelLoadMeasured(ModelKind Kind, ModelLoadOutcome Outcome, TimeSpan Duration) : EngineEvent
{
    /// <summary>The devices the model runs on after the load; 0 when it is not loaded.</summary>
    public int Devices { get; init; }

    /// <summary>Whether a graphics card or another accelerator takes part.</summary>
    public bool UsesGpu { get; init; }

    /// <summary>
    /// The error code of a failed load: one of <see cref="EngineMessageCodes"/> or the type name of the exception. Null when it did not
    /// fail.
    /// </summary>
    public string? ErrorCode { get; init; }
}

/// <summary>Why a model left the memory.</summary>
public enum ModelUnloadReason
{
    /// <summary>It was not used for the idle time of its options.</summary>
    Idle,

    /// <summary>The host asked for it, or changed the limits of the resource budget so that the model needs other devices.</summary>
    Requested,

    /// <summary>Its owner was disposed.</summary>
    Disposed,

    /// <summary>The device it worked on was lost or failed, and another device takes over.</summary>
    DeviceLost,

    /// <summary>Another chat model of the same pool needed its memory.</summary>
    Evicted,
}

/// <summary>A loaded model left the memory. Carries no path, model file name or text.</summary>
/// <param name="Kind">The kind of model.</param>
/// <param name="Reason">Why it left.</param>
public sealed record ModelUnloaded(ModelKind Kind, ModelUnloadReason Reason) : EngineEvent;

/// <summary>
/// An embedding model is about to be opened on a device that needs a provider library: one event per such device and load, before the library
/// is loaded and before the session is opened. Carries no path, library name or device name.
/// </summary>
/// <param name="Kind">The kind of the device, as the application stated it.</param>
/// <param name="Telemetry">What the file of the library says about telemetry of its own.</param>
public sealed record EmbeddingLibraryChecked(EmbeddingDeviceKind Kind, EmbeddingLibraryTelemetry Telemetry) : EngineEvent;
