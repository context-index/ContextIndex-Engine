// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>
/// A kind of source of the application, besides the passages and tool results of the engine, for example rows of a database or pages of a user
/// guide. Its sources have ids of their own (<see cref="IdPrefix"/> and a number), which the answer cites like <c>[P1]</c>. Several kinds can
/// share one prefix: their sources are then numbered together, so every id stays unique. Register every kind
/// in <see cref="ChatOptions.SourceKinds"/> and give the sources of a turn with <see cref="ChatOptions.Sources"/>. All texts of a kind are
/// trusted: never put foreign text here.
/// </summary>
public sealed class ChatSourceKind
{
    /// <summary>Creates a kind.</summary>
    /// <param name="idPrefix">
    /// The prefix of the ids: 1 to 4 upper-case ASCII letters, different from <see cref="ChatPromptProfile.PassageIdPrefix"/> and
    /// <see cref="ChatPromptProfile.ToolResultIdPrefix"/>. Another kind may have the same prefix.
    /// </param>
    /// <param name="type">
    /// The <c>type</c> of its source elements: 1 to 32 lower-case ASCII letters, digits and <c>-</c>, beginning with a letter; not
    /// <c>passage</c> or <c>tool-result</c>.
    /// </param>
    /// <exception cref="ArgumentException">A parameter breaks these rules.</exception>
    public ChatSourceKind(string idPrefix, string type)
    {
        ArgumentNullException.ThrowIfNull(idPrefix);
        ArgumentNullException.ThrowIfNull(type);
        if (idPrefix.Length is 0 or > 4 || !idPrefix.All(char.IsAsciiLetterUpper))
        {
            throw new ArgumentException("An id prefix has 1 to 4 upper-case letters.", nameof(idPrefix));
        }
        if (!ChatPrompt.IsAttributeName(type) || type is "passage" or "tool-result")
        {
            throw new ArgumentException("The type is invalid or one of the engine's.", nameof(type));
        }
        IdPrefix = idPrefix;
        Type = type;
    }

    /// <summary>The prefix of the ids.</summary>
    public string IdPrefix { get; }

    /// <summary>The <c>type</c> of the source elements.</summary>
    public string Type { get; }

    /// <summary>
    /// The rule of the system message for turns that have sources of this kind, after the engine's source rules; <c>{id}</c> becomes an example of
    /// an id. Empty: no rule.
    /// </summary>
    public string Rule { get; init; } = "";

    /// <summary>The line before the sources of this kind in the user message. Empty: no line.</summary>
    public string Introduction { get; init; } = "";

    /// <summary>
    /// True when the texts hold SQL: they are neutralised with <see cref="PromptText.NeutralizeSql"/> instead of
    /// <see cref="PromptText.Neutralize"/>.
    /// </summary>
    public bool ContainsSql { get; init; }

    /// <summary>
    /// True for the results of tool calls the application ran itself: each source of the kind is written as plain text,
    /// <c>&lt;tool_response&gt;</c>, the text, <c>&lt;/tool_response&gt;</c>, after the question, not as a source element before it. Its id and
    /// <see cref="Type"/> are not written, so the model cannot cite it, and it takes no <see cref="ChatSourceEntry.Attributes"/>. The text is
    /// untrusted and neutralised like that of every source, and <see cref="ChatPromptProfile.ToolResponseRule"/> goes into the system message.
    /// The other kinds stay where they are.
    /// </summary>
    public bool AsToolResponse { get; init; }
}

/// <summary>One source of the application for a turn.</summary>
/// <param name="Kind">Its kind, the same object as in <see cref="ChatOptions.SourceKinds"/>.</param>
/// <param name="Text">The content. It is untrusted: the engine neutralises it.</param>
public sealed record ChatSourceEntry(ChatSourceKind Kind, string Text)
{
    /// <summary>
    /// The id to cite the source by, given by the application: the <see cref="ChatSourceKind.IdPrefix"/> of its kind and a number of 1 to 4 digits,
    /// for example <c>R17</c>. Null: the engine numbers it, skipping the ids that sources of the same prefix were given. A given id must be unique
    /// within the sources of a prompt; a source that does not fit is left out with its id.
    /// </summary>
    public string? Id { get; init; }

    /// <summary>
    /// Whether this text holds SQL, so that it is neutralised with <see cref="PromptText.NeutralizeSql"/> instead of
    /// <see cref="PromptText.Neutralize"/>. Null: <see cref="ChatSourceKind.ContainsSql"/> of its kind decides.
    /// </summary>
    public bool? ContainsSql { get; init; }

    /// <summary>
    /// The attributes of the source element after its <c>id</c> and <c>type</c>, in order, with the rules of
    /// <see cref="ChatCitationFormatter.PassageAttributes"/>. The values are untrusted.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> Attributes { get; init; } = [];
}

/// <summary>A source of the application in the prompt of a turn.</summary>
/// <param name="Id">The id to cite it by.</param>
/// <param name="Entry">What the application gave.</param>
public sealed record ChatApplicationSource(string Id, ChatSourceEntry Entry);

/// <summary>
/// Host port that supplies the application's sources of a turn. It is asked once per turn, after the search and before the prompt is built. They
/// take their room in the token budget in their order, before the passages; one that does not fit is left out. In the prompt they stand before the
/// passages, grouped by kind in the order in which the kinds first appear. Null entries are left out. Its exceptions end the turn as they are.
/// </summary>
public interface IChatSourceProvider
{
    /// <summary>The sources of the turn, most important first; empty for none.</summary>
    ValueTask<IReadOnlyList<ChatSourceEntry>> GetSourcesAsync(ChatTurnRequest request, CancellationToken cancellationToken = default);
}
