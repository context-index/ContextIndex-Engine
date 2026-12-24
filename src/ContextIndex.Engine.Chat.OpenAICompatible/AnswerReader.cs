// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>
/// Turns the lines of a streamed answer into updates. Text goes on at once; tool calls and token counts follow at the end, when they are
/// complete. Reasoning, in a field of its own or as a leading block in the text, goes on as such and only when it was asked for.
/// </summary>
internal abstract class AnswerReader(bool includeReasoning)
{
    private readonly AnswerFilter _filter = new([], string.Empty);

    /// <summary>The answer is complete; nothing after it is read.</summary>
    public bool Ended { get; private set; }

    /// <summary>The model said that it is done, although the protocol may not have ended the answer.</summary>
    public bool Finished { get; protected set; }

    /// <summary>What the server wrote when the generation failed. Only looked at, never passed on.</summary>
    public string? Error { get; protected set; }

    /// <summary>The server ended the answer because of its content.</summary>
    public bool Filtered { get; protected set; }

    protected ChatModelUsage? Usage { get; set; }

    /// <summary>Reads one line. Returns whether it was part of the answer, not an empty line or a comment.</summary>
    /// <exception cref="JsonException">The line is no JSON.</exception>
    /// <exception cref="InvalidOperationException">The line is JSON, but not of the protocol.</exception>
    public abstract bool Read(ReadOnlyMemory<byte> line, List<ChatModelUpdate> updates);

    /// <summary>Ends the answer with what was held back.</summary>
    public void End(List<ChatModelUpdate> updates)
    {
        Ended = true;
        var rest = _filter.Finish();
        AddReasoning(_filter.TakeReasoning(), updates);
        AddText(rest, updates);
        updates.AddRange(Calls().Select(call => new ChatModelToolCall(call)));
        if (Usage is not null)
        {
            updates.Add(Usage);
        }
    }

    protected abstract IEnumerable<ChatToolCall> Calls();

    protected void AddPiece(string? piece, List<ChatModelUpdate> updates)
    {
        var text = _filter.Add(piece ?? string.Empty);
        AddReasoning(_filter.TakeReasoning(), updates);
        AddText(text, updates);
    }

    protected void AddReasoning(string? text, List<ChatModelUpdate> updates)
    {
        if (includeReasoning && !string.IsNullOrEmpty(text))
        {
            updates.Add(new ChatModelReasoning(text));
        }
    }

    private static void AddText(string text, List<ChatModelUpdate> updates)
    {
        if (text.Length > 0)
        {
            updates.Add(new ChatModelText(text));
        }
    }

    /// <summary>A call whose name is missing gets one no tool can have, so it does not run and is recorded.</summary>
    protected static ChatToolCall Call(string? id, string? name, string? arguments) => new(
        string.IsNullOrEmpty(id) ? "call" : id,
        string.IsNullOrWhiteSpace(name) ? "(unreadable)" : name,
        string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);

    protected static JsonElement? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value : null;

    protected static string? Text(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    protected static int? Count(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var count) && count >= 0 ? count : null;

    protected static IEnumerable<JsonElement> Items(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray() : [];

    protected static ChatModelUsage? ReadUsage(JsonElement element, string prompt, string output) =>
        Count(element, prompt) is { } promptTokens && Count(element, output) is { } outputTokens
            ? new ChatModelUsage(promptTokens, outputTokens) : null;
}

/// <summary>Server-sent events with <c>chat.completion.chunk</c> objects.</summary>
internal sealed class OpenAIAnswerReader(bool includeReasoning) : AnswerReader(includeReasoning)
{
    private readonly List<PartialCall> _calls = [];

    private sealed record PartialCall(int Index)
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public StringBuilder Arguments { get; } = new();
    }

    public override bool Read(ReadOnlyMemory<byte> line, List<ChatModelUpdate> updates)
    {
        // Only data matters; "event:", "id:", "retry:" and comments (":") do not. The space after the colon is optional.
        if (!line.Span.StartsWith("data:"u8))
        {
            return false;
        }
        var data = line["data:".Length..].Trim(" \t"u8);
        if (data.IsEmpty)
        {
            return false;
        }
        if (data.Span.SequenceEqual("[DONE]"u8))
        {
            Finished = true;
            End(updates);
            return true;
        }
        using var document = JsonDocument.Parse(data);
        var chunk = document.RootElement;
        if (chunk.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("The line is not of the protocol.");
        }
        if (Property(chunk, "error") is { } error)
        {
            Error = error.GetRawText();
            return true;
        }
        if (Property(chunk, "usage") is { } usage)
        {
            Usage = ReadUsage(usage, "prompt_tokens", "completion_tokens") ?? Usage;
        }
        foreach (var choice in Items(chunk, "choices").Take(1))
        {
            if (Property(choice, "delta") is { } delta)
            {
                AddReasoning(Reasoning(delta), updates);
                AddPiece(Content(delta), updates);
                foreach (var call in Items(delta, "tool_calls"))
                {
                    AddCall(call);
                }
            }
            if (Text(choice, "finish_reason") is { Length: > 0 } reason)
            {
                Finished = true;
                Filtered = reason == "content_filter";
            }
        }
        return true;
    }

    protected override IEnumerable<ChatToolCall> Calls() => _calls.Select(call => Call(call.Id, call.Name, call.Arguments.ToString()));

    /// <summary>The text, also of servers that send it in parts of several types; reasoning has another type.</summary>
    private static string? Content(JsonElement delta) =>
        Text(delta, "content") ?? string.Concat(Items(delta, "content").Where(part => Text(part, "type") == "text").Select(part => Text(part, "text")));

    /// <summary>The reasoning: servers name the field differently, and some send both names or a part of the content with a type of its own.</summary>
    private static string? Reasoning(JsonElement delta) =>
        Text(delta, "reasoning_content") is { Length: > 0 } content ? content
        : Text(delta, "reasoning") is { Length: > 0 } reasoning ? reasoning
        : string.Concat(Items(delta, "content").Where(part => Text(part, "type") == "thinking").Select(part =>
            Text(part, "thinking") ?? string.Concat(Items(part, "thinking").Select(piece => Text(piece, "text")))));

    private void AddCall(JsonElement piece)
    {
        var id = Text(piece, "id");
        var index = Count(piece, "index");
        var call = index is null ? _calls.LastOrDefault() : _calls.LastOrDefault(known => known.Index == index);
        // Some servers give every call the same index, or none: another id is another call.
        if (call is null || (!string.IsNullOrEmpty(id) && call.Id is not null && call.Id != id))
        {
            call = new PartialCall(index ?? _calls.Count);
            _calls.Add(call);
        }
        call.Id ??= string.IsNullOrEmpty(id) ? null : id;
        if (Property(piece, "function") is { } function)
        {
            call.Name ??= Text(function, "name") is { Length: > 0 } name ? name : null;
            // The arguments are text that holds JSON; some servers send the object itself.
            call.Arguments.Append(Property(function, "arguments") is { ValueKind: JsonValueKind.Object } whole
                ? whole.GetRawText() : Text(function, "arguments"));
        }
    }
}

/// <summary>One JSON object per line, as Ollama sends them.</summary>
internal sealed class OllamaAnswerReader(bool includeReasoning) : AnswerReader(includeReasoning)
{
    private readonly List<ChatToolCall> _calls = [];

    public override bool Read(ReadOnlyMemory<byte> line, List<ChatModelUpdate> updates)
    {
        if (line.Trim(" \t"u8).IsEmpty)
        {
            return false;
        }
        using var document = JsonDocument.Parse(line);
        var part = document.RootElement;
        if (Property(part, "error") is { } error)
        {
            Error = error.GetRawText();
            return true;
        }
        if (part.ValueKind != JsonValueKind.Object || (Property(part, "message") is null && Property(part, "done") is null))
        {
            throw new InvalidOperationException("The line is not of the protocol.");
        }
        if (Property(part, "message") is { } message)
        {
            AddReasoning(Text(message, "thinking"), updates);
            AddPiece(Text(message, "content"), updates);
            foreach (var call in Items(message, "tool_calls"))
            {
                var function = Property(call, "function");
                _calls.Add(Call(
                    Text(call, "id"),
                    function is null ? null : Text(function.Value, "name"),
                    function is null ? null : Property(function.Value, "arguments")?.GetRawText()));
            }
        }
        if (Property(part, "done") is { ValueKind: JsonValueKind.True })
        {
            Finished = true;
            Usage = ReadUsage(part, "prompt_eval_count", "eval_count");
            End(updates);
        }
        return true;
    }

    protected override IEnumerable<ChatToolCall> Calls() => _calls;
}
