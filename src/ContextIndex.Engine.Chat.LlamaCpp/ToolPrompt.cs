// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// Writes tools, calls and results into the messages of a prompt, as the chat templates of Qwen 2.5, Qwen 3, Hermes and Granite 4 do. llama.cpp
/// applies only the roles of a template, not its part for tools.
/// </summary>
internal static partial class ToolPrompt
{
    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const string Introduction =
        "# Tools\n\nYou may call one or more functions to assist with the user query.\n\n"
        + "You are provided with function signatures within <tools></tools> XML tags:\n<tools>";

    private const string Explanation =
        "\n</tools>\n\nFor each function call, return a json object with function name and arguments within <tool_call></tool_call> XML tags:\n"
        + "<tool_call>\n{\"name\": <function-name>, \"arguments\": <args-json-object>}\n</tool_call>";

    /// <summary>
    /// Whether the model was trained for this format: its template has the marks with a JSON object between them, and the beginning of a call is one
    /// token, so that the grammar takes over exactly there.
    /// </summary>
    public static bool IsSupported(ILlamaVocabulary vocabulary)
    {
        bool Has(string text) => vocabulary.ChatTemplate?.Contains(text, StringComparison.Ordinal) ?? false;
        return Has(ToolCallReader.Start) && Has(ToolCallReader.End) && Has("<tool_response>") && Has("name") && Has("arguments")
            // Formats with the same marks and something else than JSON between them.
            && !Has("<function=") && !Has("<arg_key>")
            && vocabulary.Count(ToolCallReader.Start, wholePrompt: false) == 1;
    }

    /// <summary>Adds what the format needs besides the texts the engine counts itself.</summary>
    public static ChatModelInfo Measure(ILlamaVocabulary vocabulary, ChatModelInfo info)
    {
        const string text = "a";
        const string json = "{}";
        var tool = new ChatToolDefinition(text, text, json);
        var call = new ChatToolCall(text, text, json);
        ChatMessage[] start = [new(ChatRole.System, text), new(ChatRole.User, text)];
        int Count(IReadOnlyList<ChatMessage> messages, params ChatToolDefinition[] tools) =>
            vocabulary.Count(vocabulary.Render(Render(messages, tools)), wholePrompt: true);
        var letter = vocabulary.Count(text, wholePrompt: false);
        var empty = vocabulary.Count(json, wholePrompt: false);

        var none = Count(start);
        var one = Count(start, tool);
        var perTool = Count(start, tool, tool) - one;
        var exchange = Count([.. start, new(ChatRole.Assistant, string.Empty) { ToolCalls = [call] }, new(ChatRole.Tool, text)]) - none;
        // The engine adds the message overhead to the message with the calls, to every call and to every result.
        var perCallAndResult = (exchange - (2 * letter) - empty - (3 * info.MessageOverheadTokens) + 1) / 2;
        // One more: two texts side by side can need a token more than each alone.
        var overhead = Math.Max(0, Math.Max(perTool - (2 * letter) - empty - info.MessageOverheadTokens, perCallAndResult)) + 1;
        return info with { ToolPromptTokens = Math.Max(0, one - none - perTool) + 1, ToolOverheadTokens = overhead };
    }

    /// <summary>The messages for the chat template, which knows only the roles system, user and assistant.</summary>
    public static IReadOnlyList<TemplateMessage> Render(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ChatToolDefinition> tools)
    {
        var rendered = new List<TemplateMessage>();
        var offer = tools.Count > 0 ? Offer(tools) : null;
        if (offer is not null && (messages.Count == 0 || messages[0].Role != ChatRole.System))
        {
            rendered.Add(new TemplateMessage("system", offer));
            offer = null;
        }
        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            switch (message.Role)
            {
                case ChatRole.System:
                    rendered.Add(new TemplateMessage("system", offer is null ? message.Content : message.Content + "\n\n" + offer));
                    offer = null;
                    break;
                case ChatRole.Assistant when message.ToolCalls.Count > 0:
                    var parts = message.ToolCalls.Select(Call);
                    rendered.Add(new TemplateMessage("assistant", string.Join('\n', message.Content.Length > 0 ? parts.Prepend(Guard(message.Content)) : parts)));
                    break;
                case ChatRole.Assistant:
                    rendered.Add(new TemplateMessage("assistant", message.Content));
                    break;
                case ChatRole.Tool:
                    // The results of one round are one message.
                    var results = new StringBuilder(Result(message));
                    while (i + 1 < messages.Count && messages[i + 1].Role == ChatRole.Tool)
                    {
                        results.Append('\n').Append(Result(messages[++i]));
                    }
                    rendered.Add(new TemplateMessage("user", results.ToString()));
                    break;
                default:
                    rendered.Add(new TemplateMessage("user", message.Content));
                    break;
            }
        }
        return rendered;
    }

    private static string Offer(IReadOnlyList<ChatToolDefinition> tools)
    {
        var text = new StringBuilder(Introduction);
        foreach (var tool in tools)
        {
            text.Append("\n{\"type\": \"function\", \"function\": {\"name\": ").Append(JsonSerializer.Serialize(tool.Name, Json))
                .Append(", \"description\": ").Append(JsonSerializer.Serialize(tool.Description, Json))
                .Append(", \"parameters\": ").Append(tool.ParametersSchema.Trim()).Append("}}");
        }
        return text.Append(Explanation).ToString();
    }

    private static string Call(ChatToolCall call) =>
        ToolCallReader.Start + "\n{\"name\": " + Guard(JsonSerializer.Serialize(call.ToolName, Json)) + ", \"arguments\": "
        + (string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : Guard(call.Arguments)) + "}\n" + ToolCallReader.End;

    private static string Result(ChatMessage message) => "<tool_response>\n" + Guard(message.Content) + "\n</tool_response>";

    /// <summary>
    /// The engine has already taken the effect from control tokens in foreign text. This keeps the frames written here intact also for a caller
    /// that uses the model without the engine.
    /// </summary>
    private static string Guard(string text) => Frame().Replace(text, "‹");

    [GeneratedRegex("<(?=/?tool_)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Frame();
}
