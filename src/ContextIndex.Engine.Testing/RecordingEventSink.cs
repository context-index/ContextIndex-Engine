// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Testing;

/// <summary>An <see cref="IEngineEventSink"/> that records every event (a fake for engine and host tests). Thread-safe.</summary>
public sealed class RecordingEventSink : IEngineEventSink
{
    private readonly Lock _gate = new();
    private readonly List<EngineEvent> _events = [];

    /// <summary>A copy of the events received so far, in order.</summary>
    public IReadOnlyList<EngineEvent> Events
    {
        get
        {
            lock (_gate)
            {
                return [.. _events];
            }
        }
    }

    public void Publish(EngineEvent engineEvent)
    {
        ArgumentNullException.ThrowIfNull(engineEvent);
        lock (_gate)
        {
            _events.Add(engineEvent);
        }
    }

    /// <summary>The recorded events of type <typeparamref name="T"/>.</summary>
    public IReadOnlyList<T> OfType<T>()
        where T : EngineEvent => [.. Events.OfType<T>()];
}
