// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>What a <see cref="ChatPromptBuilder"/> makes a prompt of.</summary>
/// <param name="Question">The question to answer. It is neutralised, with <see cref="PromptText.NeutralizeSql"/> when <see cref="ContainsSql"/> is set.</param>
public sealed record ChatPromptInput(string Question)
{
    /// <summary>
    /// The application's sources, most important first, of the kinds the builder was given. They take their room before the passages; one that
    /// does not fit is left out. Those of a kind with <see cref="ChatSourceKind.AsToolResponse"/> stand after the question.
    /// </summary>
    public IReadOnlyList<ChatSourceEntry> Sources { get; init; } = [];

    /// <summary>The passages found for the question, best first; empty: the search found none; null: there was no search.</summary>
    public IReadOnlyList<ChatPassage>? Passages { get; init; }

    /// <summary>
    /// True when the question and the earlier turns hold SQL: they are neutralised with <see cref="PromptText.NeutralizeSql"/> instead of
    /// <see cref="PromptText.Neutralize"/>, as the texts of a <see cref="ChatSourceKind"/> with <see cref="ChatSourceKind.ContainsSql"/> are. It
    /// recognises fewer imitations of delimiters, so leave it false for ordinary text.
    /// </summary>
    public bool ContainsSql { get; init; }

    /// <summary>
    /// True: the sources of <see cref="Sources"/> (trusted text of the application) stand after the question in the user message, not before it;
    /// the passages stay before it. False: all sources stand before the question, as the orchestrator builds its prompts.
    /// </summary>
    public bool SourcesAfterQuestion { get; init; }

    /// <summary>
    /// A text of the application at the end of the user message, after the question and after everything else that follows it, for example how this
    /// answer is to be written. It is trusted and not neutralised: never put foreign text here. It counts against the token limit and is never left
    /// out (<see cref="EnforceTokenLimit"/>). It is not a part of <see cref="ChatTurn.Question"/> of later turns. Null or empty: none.
    /// </summary>
    public string? QuestionSuffix { get; init; }

    /// <summary>
    /// True (default): the prompt is kept within the context window of the model: sources, passages and the oldest turns that do not fit are left
    /// out, and a question that does not fit fails with <see cref="EngineMessageCodes.ChatPromptTooLong"/>. False: nothing is left out and nothing
    /// fails, the host budgets the context itself; <see cref="ChatPromptSize.Tokens"/> still counts what the prompt takes.
    /// </summary>
    public bool EnforceTokenLimit { get; init; } = true;

    /// <summary>Earlier turns, oldest first. The oldest are left out when the room is short (with <see cref="EnforceTokenLimit"/>).</summary>
    public IReadOnlyList<ChatTurn> History { get; init; } = [];

    /// <summary>The host's sections of the system message, after the rules.</summary>
    public IReadOnlyList<ChatPromptSection> Sections { get; init; } = [];

    /// <summary>
    /// The tools the request will offer. They decide between <see cref="ChatPromptProfile.ToolRule"/> and
    /// <see cref="ChatPromptProfile.NoToolsRule"/> and take room; put them into <see cref="ChatModelRequest.Tools"/> yourself.
    /// </summary>
    public IReadOnlyList<ChatToolDefinition> Tools { get; init; } = [];

    /// <summary>Images for the question.</summary>
    public IReadOnlyList<ChatAttachment> Attachments { get; init; } = [];

    /// <summary>The language to answer in, as for <see cref="ChatOptions.ReplyLanguage"/>; null: the language of the question.</summary>
    public string? ReplyLanguage { get; init; }

    /// <summary>
    /// The limits. <see cref="ChatLimits.MaxOutputTokens"/> is kept free for the answer, <see cref="ChatLimits.HistoryShare"/> is the share of the
    /// earlier turns, and with tools room for <see cref="ChatLimits.MaxToolResultTokens"/> is left. The others have no effect here.
    /// </summary>
    public ChatLimits Limits { get; init; } = new();
}

/// <summary>A prompt of <see cref="ChatPromptBuilder"/>.</summary>
/// <param name="Messages">The messages for <see cref="ChatModelRequest"/>: the system message, earlier turns, the question with its sources.</param>
/// <param name="Size">Its tokens, the sources in it with their ids, and what was left out.</param>
public sealed record ChatBuiltPrompt(IReadOnlyList<ChatMessage> Messages, ChatPromptSize Size);

/// <summary>
/// Builds the messages of a prompt without a <see cref="ChatOrchestrator"/>: the rules of the profile, sources in elements with a random end,
/// neutralised text, all within the context window of the model. The orchestrator builds its prompts with it, so the same input gives the same
/// messages except for these random ends. It asks no port and starts no generation. Thread-safe as far as the model's
/// <see cref="IChatModel.CountTokens"/> is.
/// </summary>
public sealed class ChatPromptBuilder
{
    private readonly ChatPromptProfile _profile;
    private readonly IReadOnlyList<ChatSourceKind> _kinds;

    /// <summary>Creates a builder.</summary>
    /// <param name="profile">The texts of the prompt; null: those of the engine.</param>
    /// <param name="sourceKinds">The application's kinds of sources, with the rules of <see cref="ChatOptions.SourceKinds"/>; null: none.</param>
    /// <exception cref="ArgumentException">An id prefix is one of the engine's, a type is not unique, or a kind is missing.</exception>
    public ChatPromptBuilder(ChatPromptProfile? profile = null, IReadOnlyList<ChatSourceKind>? sourceKinds = null)
    {
        _profile = profile ?? new ChatPromptProfile();
        _kinds = [.. sourceKinds ?? []];
        if (!IsPrefix(_profile.PassageIdPrefix) || !IsPrefix(_profile.ToolResultIdPrefix) || _profile.PassageIdPrefix == _profile.ToolResultIdPrefix)
        {
            throw new ArgumentException("The id prefixes have 1 to 4 upper-case letters and differ.", nameof(profile));
        }
        if (_kinds.Any(kind => kind is null))
        {
            throw new ArgumentException("A source kind is missing.", nameof(sourceKinds));
        }
        string[] kindPrefixes = [.. _kinds.Select(kind => kind.IdPrefix).Distinct(StringComparer.Ordinal)];
        if (kindPrefixes.Contains(_profile.PassageIdPrefix) || kindPrefixes.Contains(_profile.ToolResultIdPrefix)
            || _kinds.Select(kind => kind.Type).Distinct(StringComparer.Ordinal).Count() != _kinds.Count)
        {
            throw new ArgumentException("The id prefixes of the source kinds differ from the engine's, and the types of the kinds differ.", nameof(sourceKinds));
        }
        Citations = new CitationReader([_profile.PassageIdPrefix, _profile.ToolResultIdPrefix, .. kindPrefixes]);
    }

    /// <summary>How passages are named in the prompt.</summary>
    public ChatCitationFormatter CitationFormatter { get; init; } = ChatCitationFormatter.Default;

    /// <summary>Finds the ids of all kinds in an answer.</summary>
    internal CitationReader Citations { get; }

    /// <summary>
    /// Builds the prompt. Whether the model reads images and answers in the language is not checked here
    /// (<see cref="ChatModelInfo.SupportsImages"/>, <see cref="ChatModelInfo.SupportsReplyLanguage"/>).
    /// </summary>
    /// <param name="model">The model the prompt is for: it states its context window and counts the tokens. It generates nothing.</param>
    /// <param name="input">What the prompt is made of.</param>
    /// <exception cref="ArgumentException">
    /// The question is empty and no source stands for a tool's response, something in a list is missing, a source has no text, a kind the
    /// builder does not know or an invalid or repeated id, the language is neither a tag nor an English name, or a limit is out of range.
    /// </exception>
    /// <exception cref="InvalidOperationException">Two sections have the same name, or an attribute of a source is invalid or repeated.</exception>
    /// <exception cref="ChatFailureException">
    /// With <see cref="EngineMessageCodes.ChatPromptTooLong"/>: the rules, the sections, the tools and the question do not fit.
    /// </exception>
    public ChatBuiltPrompt Build(IChatModel model, ChatPromptInput input)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.Question) && !input.Sources.Any(entry => entry is { } given && given.Kind.AsToolResponse))
        {
            throw new ArgumentException("The question is empty.", nameof(input));
        }
        if (IsIncomplete(input.Sources) || IsIncomplete(input.History) || IsIncomplete(input.Sections) || IsIncomplete(input.Tools)
            || IsIncomplete(input.Attachments) || (input.Passages is { } passages && IsIncomplete(passages)))
        {
            throw new ArgumentException("Something in a list is missing.", nameof(input));
        }
        if (!input.Sources.All(Accepts))
        {
            throw new ArgumentException(
                "A source has no text, a kind the builder does not know, an id that is not the prefix of its kind and a number, or attributes on a tool response.",
                nameof(input));
        }
        if (HasRepeatedId(input.Sources))
        {
            throw new ArgumentException("Two sources have the same id.", nameof(input));
        }
        if (input.ReplyLanguage is { } language && !IsLanguage(language))
        {
            throw new ArgumentException("The reply language is neither a language tag nor an English language name.", nameof(input));
        }
        if (input.Limits is not { IsValidForPrompt: true })
        {
            throw new ArgumentException("A limit is out of range.", nameof(input));
        }
        var prompt = Create(model, input);
        return new ChatBuiltPrompt(prompt.Messages(), prompt.Size);
    }

    /// <summary>The prompt of a turn, which tool calls can still make longer. The input is checked by the caller.</summary>
    internal ChatPrompt Create(IChatModel model, ChatPromptInput input) => new(model, _profile, CitationFormatter, Citations, input);

    /// <summary>
    /// Whether a source has a text, a known kind, when it brings one an id of the prefix of its kind and 1 to 4 digits, and no attributes that
    /// could not be written.
    /// </summary>
    internal bool Accepts(ChatSourceEntry entry) =>
        entry.Text is not null && _kinds.Contains(entry.Kind) && (entry.Id is not { } id || IsId(entry.Kind.IdPrefix, id))
        && !(entry.Kind.AsToolResponse && entry.Attributes is { Count: > 0 });

    /// <summary>Whether two sources were given the same id.</summary>
    internal static bool HasRepeatedId(IEnumerable<ChatSourceEntry> entries)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return entries.Any(entry => entry.Id is { } id && !seen.Add(id));
    }

    private static bool IsId(string prefix, string id) =>
        id.Length > prefix.Length && id.Length <= prefix.Length + 4 && id.StartsWith(prefix, StringComparison.Ordinal)
        && id.AsSpan(prefix.Length).IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>Whether a name can stand in the rules of the prompt.</summary>
    internal static bool IsLanguage(string language) =>
        LanguageTags.IsTag(language) || (language.Length is > 0 and <= 50 && language.All(c => char.IsAsciiLetter(c) || c is ' ' or '-' or '(' or ')'));

    private static bool IsPrefix(string prefix) => prefix.Length is > 0 and <= 4 && prefix.All(char.IsAsciiLetterUpper);

    private static bool IsIncomplete<T>(IReadOnlyList<T> list)
        where T : class => list is null || list.Any(item => item is null);
}
