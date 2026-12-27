// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>
/// Asks a server for its models and whether they can think. No prompt is sent and no model is loaded for it. The options are those of a chat model:
/// address, key and time limits count in the same way.
/// </summary>
public static class ChatServerModels
{
    private const int MaxModels = 10_000;
    private const int MaxNameLength = 256;

    /// <summary>
    /// The models of the server, in its order: <c>GET {BaseUrl}/models</c>, or <c>GET {BaseUrl}/api/tags</c> with <see cref="OllamaChatOptions"/>.
    /// <see cref="ChatServerOptions.Model"/> does not matter here. For the model in use, <see cref="DescribeAsync(ChatServerOptions, CancellationToken)"/>
    /// can know more.
    /// </summary>
    /// <param name="options">The server.</param>
    /// <param name="cancellationToken">Ends the question.</param>
    /// <exception cref="ChatFailureException">
    /// The server cannot be reached, refused the key or has no such list (<see cref="EngineMessageCodes.ChatServerModelNotFound"/> or
    /// <see cref="EngineMessageCodes.ChatServerAnswerInvalid"/>); see the codes in the README.
    /// </exception>
    public static Task<IReadOnlyList<ChatServerModel>> ListAsync(ChatServerOptions options, CancellationToken cancellationToken = default) =>
        ListAsync(options, null, cancellationToken);

    /// <summary>
    /// What is known about the reasoning of <see cref="ChatServerOptions.Model"/>. A server that has no list, or does not list the model, is no
    /// error: then only the name counts (<see cref="ChatServerModel.ReasoningSource"/>).
    /// </summary>
    /// <param name="options">The server and the name of the model.</param>
    /// <param name="cancellationToken">Ends the questions.</param>
    /// <exception cref="ChatFailureException">
    /// The server cannot be reached or refused the key, or Ollama does not have the model (<see cref="EngineMessageCodes.ChatServerModelNotFound"/>).
    /// </exception>
    public static Task<ChatServerModel> DescribeAsync(ChatServerOptions options, CancellationToken cancellationToken = default) =>
        DescribeAsync(options, null, cancellationToken);

    internal static async Task<IReadOnlyList<ChatServerModel>> ListAsync(
        ChatServerOptions options, ChatServerNetwork? network, CancellationToken cancellationToken)
    {
        using var client = Client(options, network);
        if (options is OllamaChatOptions)
        {
            using var tags = await client.ReadJsonAsync(options.BaseUrl, "/api/tags", null, cancellationToken);
            return [.. Items(tags.RootElement, "models").Select(entry => (Name: Text(entry, "name") ?? Text(entry, "model"), Entry: entry))
                .Where(item => IsName(item.Name)).Take(MaxModels).Select(item => Ollama(item.Name!, item.Entry))];
        }
        var models = await EntriesAsync(client, options, cancellationToken);
        return [.. models.Select(model => model.Model)];
    }

    internal static async Task<ChatServerModel> DescribeAsync(ChatServerOptions options, ChatServerNetwork? network, CancellationToken cancellationToken)
    {
        using var client = Client(options, network);
        if (options is OllamaChatOptions)
        {
            using var shown = await client.ReadJsonAsync(options.BaseUrl, "/api/show", RequestWriter.Name(options.Model), cancellationToken);
            return Ollama(options.Model, shown.RootElement);
        }
        List<Entry> entries;
        try
        {
            entries = await EntriesAsync(client, options, cancellationToken);
        }
        catch (ChatFailureException failure) when (failure.ErrorCode is EngineMessageCodes.ChatServerModelNotFound or EngineMessageCodes.ChatServerAnswerInvalid)
        {
            return ByName(new ChatServerModel(options.Model));
        }
        // The server of llama.cpp answers with its one model whatever the name is.
        var found = entries.Find(entry => entry.Model.Name == options.Model)
            ?? (entries is [{ IsLlamaServer: true, Model.ReasoningSource: ReasoningSource.Server } only]
                ? only with { Model = only.Model with { Name = options.Model } } : null);
        if (found is null)
        {
            // An alias: the server is known all the same.
            var switches = entries.Select(entry => entry.Model.ReasoningSwitch).Distinct().ToArray();
            return ByName(new ChatServerModel(options.Model) { ReasoningSwitch = switches is [{ } one] ? one : null });
        }
        // One of several models is loaded only by an answer, never by this question.
        return found.IsLlamaServer && found.Model.ReasoningSource != ReasoningSource.Server && entries.Count > 1
            ? await FromTemplateAsync(client, options, found.Model, $"/props?model={Uri.EscapeDataString(options.Model)}&autoload=false", cancellationToken)
            : found.Model;
    }

    private static ChatServerClient Client(ChatServerOptions options, ChatServerNetwork? network)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        return new ChatServerClient(options, string.Empty, "application/json", network);
    }

    /// <param name="Model">The model.</param>
    /// <param name="IsLlamaServer">The server is the one of llama.cpp.</param>
    private sealed record Entry(ChatServerModel Model, bool IsLlamaServer);

    private static async Task<List<Entry>> EntriesAsync(ChatServerClient client, ChatServerOptions options, CancellationToken cancellationToken)
    {
        using var list = await client.ReadJsonAsync(options.BaseUrl, "/models", null, cancellationToken);
        var data = list.RootElement.ValueKind == JsonValueKind.Array ? list.RootElement
            : Property(list.RootElement, "data") is { ValueKind: JsonValueKind.Array } array ? array
            : throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatServerAnswerInvalid));
        var entries = new List<Entry>();
        var isLmStudio = false;
        foreach (var item in data.EnumerateArray().Where(item => IsName(Text(item, "id"))).Take(MaxModels))
        {
            var owner = Text(item, "owned_by");
            isLmStudio |= owner is "organization_owner" or "organization-owner";
            var model = new ChatServerModel(Text(item, "id")!)
            {
                ReasoningSwitch = owner is "llamacpp" or "vllm" or "sglang" ? ReasoningSwitchFormat.ChatTemplate : null,
            };
            entries.Add(new Entry(Listed(item) is { } kind ? model.With(kind, ReasoningSource.Server) : ByName(model), owner == "llamacpp"));
        }
        if (entries is [{ IsLlamaServer: true }])
        {
            entries[0] = entries[0] with { Model = await FromTemplateAsync(client, options, entries[0].Model, "/props", cancellationToken) };
        }
        else if (isLmStudio && await TryReadAsync(client, options, "/api/v1/models", cancellationToken) is { } details)
        {
            using (details)
            {
                var stated = LmStudio(details.RootElement);
                entries = [.. entries.Select(entry =>
                    stated.TryGetValue(entry.Model.Name, out var kind) ? entry with { Model = entry.Model.With(kind, ReasoningSource.Server) } : entry)];
            }
        }
        return entries;
    }

    /// <summary>What an entry of the list says, in the way of OpenRouter; null: nothing.</summary>
    private static ReasoningKind? Listed(JsonElement item) =>
        Property(item, "reasoning") is { ValueKind: JsonValueKind.Object } reasoning
            ? Property(reasoning, "mandatory") is { ValueKind: JsonValueKind.True } ? ReasoningKind.Always : ReasoningKind.Switchable
        : Property(item, "supported_parameters") is { ValueKind: JsonValueKind.Array } parameters
            ? Has(parameters, "reasoning") ? ReasoningKind.Switchable : ReasoningKind.None
        : null;

    /// <summary>The names under which LM Studio lists a model, with the settings it allows. A model without settings is not in the result.</summary>
    private static Dictionary<string, ReasoningKind> LmStudio(JsonElement root)
    {
        var stated = new Dictionary<string, ReasoningKind>(StringComparer.Ordinal);
        foreach (var model in Items(root, "models").Take(MaxModels))
        {
            if (Property(model, "capabilities") is { } capabilities && Property(capabilities, "reasoning") is { } reasoning
                && Property(reasoning, "allowed_options") is { ValueKind: JsonValueKind.Array } allowed && allowed.GetArrayLength() > 0)
            {
                var kind = !Has(allowed, "off") ? ReasoningKind.Always : allowed.GetArrayLength() > 1 ? ReasoningKind.Switchable : ReasoningKind.None;
                foreach (var name in Items(model, "loaded_instances").Select(instance => Text(instance, "id")).Append(Text(model, "key")).OfType<string>())
                {
                    stated[name] = kind;
                }
            }
        }
        return stated;
    }

    /// <summary>
    /// What Ollama says: newer versions the values of <c>think</c>, older ones only the capability. There the switch is assumed, except for gpt-oss,
    /// which has levels but cannot be turned off.
    /// </summary>
    private static ChatServerModel Ollama(string name, JsonElement entry)
    {
        var model = new ChatServerModel(name);
        if (Property(entry, "thinking") is { } thinking && Property(thinking, "values") is { ValueKind: JsonValueKind.Array } values)
        {
            var canBeOff = values.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.False);
            var canBeOn = values.EnumerateArray().Any(value => value.ValueKind is JsonValueKind.True or JsonValueKind.String);
            return model.With(!canBeOn ? ReasoningKind.None : canBeOff ? ReasoningKind.Switchable : ReasoningKind.Always, ReasoningSource.Server);
        }
        return Property(entry, "capabilities") is not { ValueKind: JsonValueKind.Array } capabilities ? ByName(model)
            : model.With(
                !Has(capabilities, "thinking") ? ReasoningKind.None
                : name.Contains("gpt-oss", StringComparison.OrdinalIgnoreCase) ? ReasoningKind.Always : ReasoningKind.Switchable,
                ReasoningSource.Server);
    }

    /// <summary>The chat template the server of llama.cpp shows. It applies the template itself, so more families work than inside an application.</summary>
    private static async Task<ChatServerModel> FromTemplateAsync(
        ChatServerClient client, ChatServerOptions options, ChatServerModel model, string path, CancellationToken cancellationToken)
    {
        using var props = await TryReadAsync(client, options, path, cancellationToken);
        if (props is null || Text(props.RootElement, "chat_template") is not { Length: > 0 } template)
        {
            return model;
        }
        var kind = template.Contains(ReasoningTemplate.SwitchVariable, StringComparison.Ordinal) ? ReasoningKind.Switchable
            : template.Contains("<|channel|>analysis", StringComparison.Ordinal) ? ReasoningKind.Always
            : ReasoningTemplate.Read(template);
        return model.With(kind, ReasoningSource.Server);
    }

    /// <summary>
    /// Something beside the OpenAI-compatible interface, in front of its <c>/v1</c>. Null: the server refused or does not have it, which says nothing
    /// about the model.
    /// </summary>
    private static async Task<JsonDocument?> TryReadAsync(
        ChatServerClient client, ChatServerOptions options, string path, CancellationToken cancellationToken)
    {
        var root = options.BaseUrl.AbsolutePath.TrimEnd('/');
        root = root.EndsWith("/v1", StringComparison.Ordinal) ? root[..^"/v1".Length] : root;
        try
        {
            return await client.ReadJsonAsync(new UriBuilder(options.BaseUrl) { Path = root }.Uri, path, null, cancellationToken);
        }
        catch (ChatFailureException)
        {
            return null;
        }
    }

    private static ChatServerModel ByName(ChatServerModel model) =>
        ReasoningNames.Read(model.Name) is { } kind ? model.With(kind, ReasoningSource.ModelName) : model.With(ReasoningKind.None, ReasoningSource.Unknown);

    private static bool IsName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= MaxNameLength && !name.Any(char.IsControl);

    private static JsonElement? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static string? Text(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static IEnumerable<JsonElement> Items(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray() : [];

    private static bool Has(JsonElement array, string text) =>
        array.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.ValueEquals(text));
}
