// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>Checks a request against what a model can do and writes it in the format of a server.</summary>
internal static class RequestWriter
{
    // The body is JSON over HTTP, never part of a page: other scripts need no escapes, which would make a prompt several times longer.
    private static readonly JsonWriterOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Refuses what the model cannot do, so that nothing of a request is silently ignored. Returns whether it has images.</summary>
    public static bool Check(ChatModelRequest request, ChatModelInfo info)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.MaxOutputTokens, 1);
        SamplingRules.Check(request);
        if (request.Thinking == true && !info.SupportsReasoning)
        {
            throw new ArgumentException("The model cannot reason: Thinking must not be true.", nameof(request));
        }
        if (request.Thinking == false && info.AlwaysReasons)
        {
            throw new ArgumentException("The model always reasons: Thinking must not be false.", nameof(request));
        }
        if (!info.SupportsTools
            && (request.Tools.Count > 0 || request.Messages.Any(message => message.Role == ChatRole.Tool || message.ToolCalls.Count > 0)))
        {
            throw new ArgumentException("The model does not support tools.", nameof(request));
        }
        var hasImages = false;
        foreach (var message in request.Messages.Where(message => message.Attachments.Count > 0))
        {
            if (message.Role != ChatRole.User)
            {
                throw new ArgumentException("Only a user message can have attachments.", nameof(request));
            }
            if (message.Attachments.Any(attachment => attachment is not ChatImage))
            {
                throw new ArgumentException("An attachment is no image.", nameof(request));
            }
            hasImages = true;
        }
        if (hasImages && !info.SupportsImages)
        {
            throw new ArgumentException("The model reads no images.", nameof(request));
        }
        return hasImages;
    }

    public static byte[] OpenAI(ChatModelRequest request, OpenAICompatibleChatOptions options) => Write(writer =>
    {
        writer.WriteString("model", options.Model);
        writer.WriteBoolean("stream", true);
        if (options.RequestUsage)
        {
            writer.WriteStartObject("stream_options");
            writer.WriteBoolean("include_usage", true);
            writer.WriteEndObject();
        }
        writer.WriteNumber(options.UseMaxCompletionTokens ? "max_completion_tokens" : "max_tokens", request.MaxOutputTokens);
        if (options.SendTemperature)
        {
            writer.WriteNumber("temperature", Math.Max(0, request.Temperature));
        }
        if (request.TopP is { } topP)
        {
            writer.WriteNumber("top_p", topP);
        }
        if (request.Seed is { } seed)
        {
            writer.WriteNumber("seed", seed);
        }
        var thinking = options is { SupportsReasoning: true, AlwaysReasons: false } ? request.Thinking : null;
        if (thinking is { } effort && options.ReasoningSwitch == ReasoningSwitchFormat.Effort)
        {
            writer.WriteString("reasoning_effort", effort ? "medium" : "none");
        }
        else if (thinking is { } value && options.ReasoningSwitch == ReasoningSwitchFormat.ChatTemplate)
        {
            // DeepSeek-V3.1 and Granite call the variable "thinking"; a template ignores the one it does not know.
            writer.WriteStartObject("chat_template_kwargs");
            writer.WriteBoolean(ReasoningTemplate.SwitchVariable, value);
            writer.WriteBoolean("thinking", value);
            writer.WriteEndObject();
        }
        // The last mark counts for the model, so an earlier one in a question or a passage changes nothing.
        var marked = thinking is not null && options.ReasoningSwitch == ReasoningSwitchFormat.Prompt
            ? request.Messages.LastOrDefault(message => message.Role == ChatRole.User) : null;
        writer.WriteStartArray("messages");
        foreach (var message in request.Messages)
        {
            var content = ReferenceEquals(message, marked) ? message.Content + (thinking == true ? " /think" : " /no_think") : message.Content;
            writer.WriteStartObject();
            writer.WriteString("role", Role(message.Role));
            if (message.Attachments.Count > 0)
            {
                writer.WriteStartArray("content");
                foreach (var image in message.Attachments.Cast<ChatImage>())
                {
                    writer.WriteStartObject();
                    writer.WriteString("type", "image_url");
                    writer.WriteStartObject("image_url");
                    writer.WriteString("url", $"data:{image.MediaType};base64,{Convert.ToBase64String(image.Data.Span)}");
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }
                writer.WriteStartObject();
                writer.WriteString("type", "text");
                writer.WriteString("text", content);
                writer.WriteEndObject();
                writer.WriteEndArray();
            }
            else
            {
                writer.WriteString("content", content);
            }
            if (message.ToolCalls.Count > 0)
            {
                writer.WriteStartArray("tool_calls");
                foreach (var call in message.ToolCalls)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", call.Id);
                    writer.WriteString("type", "function");
                    writer.WriteStartObject("function");
                    writer.WriteString("name", call.ToolName);
                    writer.WriteString("arguments", call.Arguments);
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            if (message.ToolCallId is { } id)
            {
                writer.WriteString("tool_call_id", id);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        WriteTools(writer, request.Tools);
    });

    public static byte[] Ollama(ChatModelRequest request, OllamaChatOptions options) => Write(writer =>
    {
        writer.WriteString("model", options.Model);
        writer.WriteBoolean("stream", true);
        // Without these Ollama drops the beginning of a prompt that does not fit, with the rules and the sources in it, and says nothing.
        writer.WriteBoolean("truncate", false);
        writer.WriteBoolean("shift", false);
        if ((options.SupportsReasoning || options.AlwaysReasons) && request.Thinking is { } thinking)
        {
            writer.WriteBoolean("think", thinking);
        }
        if (options.KeepAlive is { } time)
        {
            writer.WriteString("keep_alive", time < TimeSpan.Zero ? "-1s" : FormattableString.Invariant($"{(long)Math.Ceiling(time.TotalSeconds)}s"));
        }
        writer.WriteStartObject("options");
        writer.WriteNumber("num_ctx", options.ContextTokens);
        writer.WriteNumber("num_predict", request.MaxOutputTokens);
        writer.WriteNumber("temperature", Math.Max(0, request.Temperature));
        if (request.TopP is { } topP)
        {
            writer.WriteNumber("top_p", topP);
        }
        if (request.TopK is { } topK)
        {
            writer.WriteNumber("top_k", topK);
        }
        if (request.MinP is { } minP)
        {
            writer.WriteNumber("min_p", minP);
        }
        if (request.RepeatPenalty is { } penalty)
        {
            writer.WriteNumber("repeat_penalty", penalty);
        }
        if (request.Seed is { } seed)
        {
            writer.WriteNumber("seed", seed);
        }
        writer.WriteEndObject();
        writer.WriteStartArray("messages");
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var message in request.Messages)
        {
            writer.WriteStartObject();
            writer.WriteString("role", Role(message.Role));
            writer.WriteString("content", message.Content);
            if (message.Attachments.Count > 0)
            {
                writer.WriteStartArray("images");
                foreach (var image in message.Attachments.Cast<ChatImage>())
                {
                    writer.WriteBase64StringValue(image.Data.Span);
                }
                writer.WriteEndArray();
            }
            if (message.ToolCalls.Count > 0)
            {
                writer.WriteStartArray("tool_calls");
                foreach (var call in message.ToolCalls)
                {
                    names[call.Id] = call.ToolName;
                    writer.WriteStartObject();
                    writer.WriteStartObject("function");
                    writer.WriteString("name", call.ToolName);
                    writer.WritePropertyName("arguments");
                    WriteArguments(writer, call.Arguments);
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            // Ollama connects a result with its call by the name of the tool.
            if (message.ToolCallId is { } id && names.TryGetValue(id, out var name))
            {
                writer.WriteString("tool_name", name);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        WriteTools(writer, request.Tools);
    });

    /// <summary>A question about one model of Ollama.</summary>
    public static byte[] Name(string model) => Write(writer => writer.WriteString("model", model));

    private static byte[] Write(Action<Utf8JsonWriter> content)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(buffer, Json))
        {
            writer.WriteStartObject();
            content(writer);
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteTools(Utf8JsonWriter writer, IReadOnlyList<ChatToolDefinition> tools)
    {
        if (tools.Count == 0)
        {
            return;
        }
        writer.WriteStartArray("tools");
        foreach (var tool in tools)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "function");
            writer.WriteStartObject("function");
            writer.WriteString("name", tool.Name);
            writer.WriteString("description", tool.Description);
            writer.WritePropertyName("parameters");
            try
            {
                using var schema = JsonDocument.Parse(tool.ParametersSchema);
                schema.RootElement.WriteTo(writer);
            }
            catch (JsonException exception)
            {
                throw new ArgumentException("The schema of a tool is not valid JSON.", nameof(tools), exception);
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    /// <summary>Arguments of an earlier call. Ollama takes only an object; a call with anything else did not run, and its result says why.</summary>
    private static void WriteArguments(Utf8JsonWriter writer, string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                document.RootElement.WriteTo(writer);
                return;
            }
        }
        catch (JsonException)
        {
            // Written as an empty object below.
        }
        writer.WriteStartObject();
        writer.WriteEndObject();
    }

    private static string Role(ChatRole role) => role switch
    {
        ChatRole.System => "system",
        ChatRole.User => "user",
        ChatRole.Assistant => "assistant",
        ChatRole.Tool => "tool",
        _ => throw new ArgumentOutOfRangeException(nameof(role)),
    };
}
