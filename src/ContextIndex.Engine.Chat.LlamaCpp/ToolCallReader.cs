// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// Separates the text of an answer from the tool calls in it: <c>&lt;tool_call&gt;{"name": ..., "arguments": {...}}&lt;/tool_call&gt;</c>. The model is
/// not trusted: no output makes it throw, nothing is repaired or guessed, and what is no clean call is reported as a call of the tool
/// <see cref="Unreadable"/>, which cannot exist, so that the engine refuses and records it.
/// </summary>
internal sealed class ToolCallReader
{
    public const string Start = "<tool_call>";
    public const string End = "</tool_call>";

    /// <summary>The tool name of a call that cannot be read. No tool can have it: names have no parentheses.</summary>
    public const string Unreadable = "(unreadable)";

    // One name twice could mean one thing here and another one to the tool.
    private static readonly JsonDocumentOptions Strict = new() { MaxDepth = 64, AllowDuplicateProperties = false };

    private readonly StringBuilder _held = new();
    private Part _part;

    // The state of the search for the end of the JSON value: what was read is not read again.
    private int _scanned;
    private int _depth;
    private bool _inString;
    private bool _escaped;

    private enum Part
    {
        Text,

        /// <summary>The JSON value of a call.</summary>
        Call,

        /// <summary>After the value, before the end mark.</summary>
        CallEnd,

        /// <summary>After a call; only another one may follow.</summary>
        Between,
        Ended,
    }

    /// <summary>The output is inside a call.</summary>
    public bool InCall => _part is Part.Call or Part.CallEnd;

    /// <summary>Something else than a call followed a call. The model cannot know the result yet, so the rest is not wanted.</summary>
    public bool Ended => _part == Part.Ended;

    /// <summary>Takes the next piece of output and returns what is certain by now.</summary>
    public IReadOnlyList<ChatModelUpdate> Add(string piece)
    {
        var updates = new List<ChatModelUpdate>();
        if (Ended)
        {
            return updates;
        }
        _held.Append(piece);
        bool again;
        do
        {
            again = _part switch
            {
                Part.Text => ReadText(updates),
                Part.Call => ReadCall(updates),
                Part.CallEnd => ReadMark(End, Part.Between, Part.Between),
                Part.Between => ReadMark(Start, Part.Call, Part.Ended),
                _ => false,
            };
        }
        while (again);
        return updates;
    }

    /// <summary>The output is complete: returns what was held back.</summary>
    public IReadOnlyList<ChatModelUpdate> Finish()
    {
        var rest = _held.ToString();
        var part = _part;
        _held.Clear();
        _part = Part.Ended;
        return part switch
        {
            Part.Text when rest.TrimEnd() is { Length: > 0 } text => [new ChatModelText(text)],
            Part.Call => [new ChatModelToolCall(Parse(rest))],
            _ => [],
        };
    }

    private static ChatToolCall Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, Strict);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                string? name = null;
                string? arguments = null;
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    switch (property.Name)
                    {
                        case "name" when property.Value.ValueKind == JsonValueKind.String:
                            name = property.Value.GetString();
                            break;
                        case "name":
                        case "arguments" or "parameters" when arguments is not null:
                            return Refused(json);
                        case "arguments" or "parameters":
                            arguments = property.Value.ValueKind switch
                            {
                                JsonValueKind.Null => "{}",
                                JsonValueKind.String => property.Value.GetString()!,
                                _ => property.Value.GetRawText(),
                            };
                            break;
                    }
                }
                if (!string.IsNullOrEmpty(name))
                {
                    return new ChatToolCall(string.Empty, name, arguments ?? "{}");
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            // Not JSON, or a string with half a surrogate pair.
        }
        return Refused(json);
    }

    private static ChatToolCall Refused(string json) => new(string.Empty, Unreadable, json);

    /// <summary>The length of the longest end of the text that is the beginning of the mark.</summary>
    private static int PartialMark(string text, string mark)
    {
        for (var length = Math.Min(mark.Length - 1, text.Length); length > 0; length--)
        {
            if (text.AsSpan(text.Length - length).SequenceEqual(mark.AsSpan(0, length)))
            {
                return length;
            }
        }
        return 0;
    }

    private void Keep(string text, int from)
    {
        _held.Clear();
        _held.Append(text.AsSpan(from));
    }

    private void Enter(Part part)
    {
        _part = part;
        (_scanned, _depth, _inString, _escaped) = (0, 0, false, false);
    }

    private bool ReadText(List<ChatModelUpdate> updates)
    {
        var text = _held.ToString();
        var start = text.IndexOf(Start, StringComparison.Ordinal);
        // White space waits too: before a call it is left out.
        var end = text.AsSpan(0, start >= 0 ? start : text.Length - PartialMark(text, Start)).TrimEnd().Length;
        if (end > 0)
        {
            updates.Add(new ChatModelText(text[..end]));
        }
        if (start < 0)
        {
            Keep(text, end);
            return false;
        }
        Keep(text, start + Start.Length);
        Enter(Part.Call);
        return true;
    }

    private bool ReadCall(List<ChatModelUpdate> updates)
    {
        var text = _held.ToString();
        for (; _scanned < text.Length; _scanned++)
        {
            var c = text[_scanned];
            if (_inString)
            {
                (_inString, _escaped) = (c != '"' || _escaped, c == '\\' && !_escaped);
                continue;
            }
            switch (c)
            {
                case '"':
                    _inString = true;
                    break;
                case '<':
                    var rest = text.AsSpan(_scanned);
                    if (rest.StartsWith(End, StringComparison.Ordinal))
                    {
                        // Outside of a string it ends the call, complete or not.
                        updates.Add(new ChatModelToolCall(Parse(text[.._scanned])));
                        Keep(text, _scanned + End.Length);
                        Enter(Part.Between);
                        return true;
                    }
                    if (End.AsSpan().StartsWith(rest, StringComparison.Ordinal))
                    {
                        return false;
                    }
                    break;
                case '{' or '[':
                    _depth++;
                    break;
                case '}' or ']' when _depth > 0 && --_depth == 0:
                    updates.Add(new ChatModelToolCall(Parse(text[..(_scanned + 1)])));
                    Keep(text, _scanned + 1);
                    Enter(Part.CallEnd);
                    return true;
            }
        }
        return false;
    }

    /// <summary>Waits for a mark after white space; anything else leads to <paramref name="otherwise"/>.</summary>
    private bool ReadMark(string mark, Part then, Part otherwise)
    {
        var text = _held.ToString().TrimStart();
        if (text.StartsWith(mark, StringComparison.Ordinal))
        {
            Keep(text, mark.Length);
            Enter(then);
            return true;
        }
        Keep(text, 0);
        if (mark.StartsWith(text, StringComparison.Ordinal))
        {
            return false;
        }
        Enter(otherwise);
        return true;
    }
}

/// <summary>
/// The output of the model as updates: reasoning on its own and only when asked for, ended by stop sequences, with tool calls when tools are in
/// play.
/// </summary>
internal sealed class AnswerReader(IReadOnlyList<string> stops, string prompt, bool usesTools, bool includeReasoning = false)
{
    // With tools the stop sequences see only text: they must not cut a call or hold back its beginning.
    private readonly AnswerFilter _output = new(usesTools ? [] : stops, prompt);
    private readonly AnswerFilter _text = new(stops, string.Empty);
    private readonly ToolCallReader? _calls = usesTools ? new ToolCallReader() : null;

    /// <summary>Nothing that follows is part of the answer.</summary>
    public bool Ended => _output.Stopped || _text.Stopped || _calls is { Ended: true };

    public bool InCall => _calls is { InCall: true };

    public IReadOnlyList<ChatModelUpdate> Add(string piece)
    {
        var output = _output.Add(piece);
        return [.. Reasoning(), .. _calls is null ? Text(output) : Filter(_calls.Add(output))];
    }

    public IReadOnlyList<ChatModelUpdate> Finish()
    {
        var output = _output.Finish();
        return [.. Reasoning(), .. _calls is null ? Text(output) : [.. Filter(_calls.Add(output)), .. Filter(_calls.Finish()), .. Text(_text.Finish())]];
    }

    private ChatModelReasoning[] Reasoning() =>
        _output.TakeReasoning() is { Length: > 0 } text && includeReasoning ? [new ChatModelReasoning(text)] : [];

    private static ChatModelUpdate[] Text(string text) => text.Length > 0 ? [new ChatModelText(text)] : [];

    private ChatModelUpdate[] Filter(IReadOnlyList<ChatModelUpdate> updates)
    {
        var filtered = new List<ChatModelUpdate>();
        foreach (var update in updates)
        {
            if (_text.Stopped)
            {
                break;
            }
            if (update is ChatModelText text)
            {
                filtered.AddRange(Text(_text.Add(text.Text)));
            }
            else
            {
                filtered.AddRange(Text(_text.Finish()));
                filtered.Add(update);
            }
        }
        return [.. filtered];
    }
}
