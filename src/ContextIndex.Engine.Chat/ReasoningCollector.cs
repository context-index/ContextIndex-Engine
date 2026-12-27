// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat;

/// <summary>Collects what a model reasons during a turn, and how long.</summary>
internal sealed class ReasoningCollector(TimeProvider time)
{
    private readonly StringBuilder _text = new();
    private TimeSpan _time;
    private long? _started;

    public string? Text => _text.Length == 0 ? null : _text.ToString();

    public TimeSpan? Time => _text.Length == 0 ? null : _time;

    public void Add(string piece)
    {
        if (_started is null)
        {
            _started = time.GetTimestamp();
            _text.Append(_text.Length == 0 ? string.Empty : "\n\n");
        }
        _text.Append(piece);
    }

    /// <summary>Something else came, or the generation ended.</summary>
    public void EndBlock()
    {
        if (_started is { } started)
        {
            _time += time.GetElapsedTime(started);
            _started = null;
        }
    }
}
