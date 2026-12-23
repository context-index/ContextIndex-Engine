// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat;

/// <summary>
/// Turns the output of the model into the answer: leaves out a leading reasoning block and ends at a stop sequence. Text that may be the
/// beginning of either is held back until that is clear. This file is compiled into every package with a chat model.
/// </summary>
internal sealed class AnswerFilter
{
    private const string ReasoningStart = "<think>";
    private const string ReasoningEnd = "</think>";

    private readonly IReadOnlyList<string> _stops;
    private readonly StringBuilder _held = new();
    private Part _part;
    private bool _skipWhitespace;

    /// <param name="stops">The texts that end the answer.</param>
    /// <param name="prompt">The prompt. Some chat templates open the reasoning block themselves.</param>
    public AnswerFilter(IReadOnlyList<string> stops, string prompt)
    {
        _stops = stops;
        _part = prompt.AsSpan().TrimEnd().EndsWith(ReasoningStart, StringComparison.Ordinal) ? Part.Reasoning : Part.Beginning;
    }

    private enum Part
    {
        Beginning,
        Reasoning,
        Answer,
    }

    /// <summary>A stop sequence was found; nothing follows.</summary>
    public bool Stopped { get; private set; }

    /// <summary>Takes the next piece of output and returns the text that is certainly part of the answer.</summary>
    public string Add(string piece)
    {
        if (Stopped || piece.Length == 0)
        {
            return string.Empty;
        }
        var text = _held.Append(piece).ToString();
        _held.Clear();
        if (_part == Part.Beginning)
        {
            var start = text.TrimStart();
            if (start.StartsWith(ReasoningStart, StringComparison.Ordinal))
            {
                _part = Part.Reasoning;
                text = start[ReasoningStart.Length..];
            }
            else if (ReasoningStart.StartsWith(start, StringComparison.Ordinal))
            {
                _held.Append(text);
                return string.Empty;
            }
            else
            {
                _part = Part.Answer;
            }
        }
        if (_part == Part.Reasoning)
        {
            var end = text.IndexOf(ReasoningEnd, StringComparison.Ordinal);
            if (end < 0)
            {
                _held.Append(text.AsSpan(Math.Max(0, text.Length - ReasoningEnd.Length + 1)));
                return string.Empty;
            }
            _part = Part.Answer;
            _skipWhitespace = true;
            text = text[(end + ReasoningEnd.Length)..];
        }
        if (_skipWhitespace)
        {
            text = text.TrimStart();
            _skipWhitespace = text.Length == 0;
        }
        return CutAtStop(text);
    }

    /// <summary>The output is complete: returns what was held back.</summary>
    public string Finish()
    {
        var rest = Stopped || _part == Part.Reasoning ? string.Empty : _held.ToString();
        _held.Clear();
        return rest;
    }

    private string CutAtStop(string text)
    {
        var first = -1;
        var hold = 0;
        foreach (var stop in _stops)
        {
            var index = text.IndexOf(stop, StringComparison.Ordinal);
            if (index >= 0 && (first < 0 || index < first))
            {
                first = index;
            }
            for (var length = Math.Min(stop.Length - 1, text.Length); length > hold; length--)
            {
                if (text.AsSpan(text.Length - length).SequenceEqual(stop.AsSpan(0, length)))
                {
                    hold = length;
                }
            }
        }
        if (first >= 0)
        {
            Stopped = true;
            return text[..first];
        }
        _held.Append(text.AsSpan(text.Length - hold));
        return text[..^hold];
    }
}
