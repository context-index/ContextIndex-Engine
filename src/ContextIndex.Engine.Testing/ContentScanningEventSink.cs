// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections;
using System.Globalization;
using System.Reflection;
using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// An <see cref="IEngineEventSink"/> that looks for marker texts in every event it receives: in each text it holds, also in nested
/// records and lists, and in its <see cref="object.ToString"/>. Put the markers into document texts, titles, file and folder names,
/// queries and error messages, run the engine, and assert that <see cref="Findings"/> is empty: the proof that no content reached the sink.
/// The markers are compared without regard to case. Thread-safe.
/// </summary>
public sealed class ContentScanningEventSink : IEngineEventSink
{
    private const int MaxDepth = 8;

    private readonly Lock _gate = new();
    private readonly string[] _markers;
    private readonly List<string> _findings = [];
    private readonly List<EngineEvent> _events = [];

    /// <summary>Creates a sink that looks for <paramref name="markers"/>.</summary>
    /// <exception cref="ArgumentException">There is no marker, or one is shorter than 4 characters (it would be found by chance).</exception>
    public ContentScanningEventSink(params IEnumerable<string> markers)
    {
        ArgumentNullException.ThrowIfNull(markers);
        _markers = [.. markers];
        if (_markers.Length == 0 || _markers.Any(marker => marker is null || marker.Length < 4))
        {
            throw new ArgumentException("At least one marker of 4 or more characters is needed.", nameof(markers));
        }
    }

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

    /// <summary>Where a marker was found, as <c>EventType.Property: marker</c>; empty when no event carried one.</summary>
    public IReadOnlyList<string> Findings
    {
        get
        {
            lock (_gate)
            {
                return [.. _findings];
            }
        }
    }

    /// <inheritdoc/>
    public void Publish(EngineEvent engineEvent)
    {
        ArgumentNullException.ThrowIfNull(engineEvent);
        var findings = new List<string>();
        var name = engineEvent.GetType().Name;
        Scan(engineEvent.ToString(), $"{name}.ToString()", findings);
        Walk(engineEvent, name, findings, new HashSet<object>(ReferenceEqualityComparer.Instance), 0);
        lock (_gate)
        {
            _events.Add(engineEvent);
            _findings.AddRange(findings);
        }
    }

    private void Walk(object? value, string path, List<string> findings, HashSet<object> seen, int depth)
    {
        switch (value)
        {
            case null:
                return;
            case string text:
                Scan(text, path, findings);
                return;
            case IFormattable formattable:
                Scan(formattable.ToString(null, CultureInfo.InvariantCulture), path, findings);
                return;
        }
        var type = value.GetType();
        if (type.IsPrimitive || type.IsEnum || depth >= MaxDepth || (!type.IsValueType && !seen.Add(value)))
        {
            return;
        }
        if (value is IEnumerable items)
        {
            var index = 0;
            foreach (var item in items)
            {
                Walk(item, $"{path}[{index++}]", findings, seen, depth + 1);
            }
            return;
        }
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length == 0 && property.GetMethod is { IsPublic: true })
            {
                Walk(property.GetValue(value), $"{path}.{property.Name}", findings, seen, depth + 1);
            }
        }
    }

    private void Scan(string text, string path, List<string> findings)
    {
        foreach (var marker in _markers)
        {
            if (text.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                findings.Add($"{path}: {marker}");
            }
        }
    }
}
