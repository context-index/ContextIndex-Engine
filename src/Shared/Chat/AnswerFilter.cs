// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat;

/// <summary>
/// Turns the output of the model into the answer: separates a leading reasoning block from it and ends at a stop sequence. Text that may be the
/// beginning of either is held back until that is clear. This file is compiled into every package with a chat model.
/// </summary>
internal sealed class AnswerFilter
{
    private const string ReasoningStart = "<think>";
    private const string ReasoningEnd = "</think>";

    private readonly IReadOnlyList<string> _stops;
    private readonly StringBuilder _held = new();
    private readonly StringBuilder _reasoning = new();
    private readonly bool _opened;
    private Part _part;
    private bool _skipWhitespace;
    private bool _reasoned;

    /// <param name="stops">The texts that end the answer.</param>
    /// <param name="prompt">The prompt. Some chat templates open the reasoning block themselves.</param>
    public AnswerFilter(IReadOnlyList<string> stops, string prompt)
    {
        _stops = stops;
        _opened = prompt.AsSpan().TrimEnd().EndsWith(ReasoningStart, StringComparison.Ordinal);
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
                // After a prompt that opened the block, a model that opens it once more is understood as well.
                _part = _opened ? Part.Reasoning : Part.Answer;
            }
        }
        if (_part == Part.Reasoning)
        {
            var end = text.IndexOf(ReasoningEnd, StringComparison.Ordinal);
            if (end < 0)
            {
                // White space waits too: at the end of the block it is left out.
                var certain = text.AsSpan(0, text.Length - PartialEnd(text)).TrimEnd().Length;
                Reason(text[..certain]);
                _held.Append(text.AsSpan(certain));
                return string.Empty;
            }
            Reason(text[..end].TrimEnd());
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

    /// <summary>Returns the reasoning that was read since the last call.</summary>
    public string TakeReasoning()
    {
        var text = _reasoning.ToString();
        _reasoning.Clear();
        return text;
    }

    /// <summary>The output is complete: returns what was held back.</summary>
    public string Finish()
    {
        if (_part == Part.Beginning && _opened)
        {
            _part = Part.Reasoning;
        }
        if (_part == Part.Reasoning)
        {
            Reason(_held.ToString().TrimEnd());
        }
        var rest = Stopped || _part == Part.Reasoning ? string.Empty : _held.ToString();
        _held.Clear();
        return rest;
    }

    /// <summary>The length of the longest end of the text that is the beginning of the mark that ends the reasoning.</summary>
    private static int PartialEnd(string text)
    {
        for (var length = Math.Min(ReasoningEnd.Length - 1, text.Length); length > 0; length--)
        {
            if (text.AsSpan(text.Length - length).SequenceEqual(ReasoningEnd.AsSpan(0, length)))
            {
                return length;
            }
        }
        return 0;
    }

    private void Reason(string text)
    {
        // White space at the beginning of the block is left out.
        var piece = _reasoned ? text : text.TrimStart();
        _reasoning.Append(piece);
        _reasoned |= piece.Length > 0;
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
