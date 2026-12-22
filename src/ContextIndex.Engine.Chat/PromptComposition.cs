// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>
/// A part of the system prompt that the host supplies, for example a catalog of what the index holds or rules of its domain. It stands after the
/// engine's own rules, under its name as a heading. The text is trusted like <see cref="ChatPromptProfile.Role"/>; the engine still applies
/// <see cref="PromptText.Neutralize"/> to it, so names taken from foreign data cannot close the message or imitate a token of the chat template.
/// </summary>
public sealed class ChatPromptSection
{
    /// <summary>Creates a section.</summary>
    /// <param name="name">The heading: 1 to 64 ASCII letters, digits, spaces and <c>- _ . ( )</c>, beginning and ending with a letter or digit.</param>
    /// <param name="text">The text; an empty one leaves the section out.</param>
    /// <exception cref="ArgumentException">The name breaks these rules.</exception>
    public ChatPromptSection(string name, string text)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(text);
        if (name.Length is 0 or > 64 || !char.IsAsciiLetterOrDigit(name[0]) || !char.IsAsciiLetterOrDigit(name[^1])
            || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '(' or ')'))
        {
            throw new ArgumentException("A section name has 1 to 64 ASCII letters, digits, spaces and - _ . ( ).", nameof(name));
        }
        Name = name;
        Text = text;
    }

    /// <summary>The heading of the section; unique within a turn, ignoring case.</summary>
    public string Name { get; }

    /// <summary>The text of the section.</summary>
    public string Text { get; }
}

/// <summary>
/// Host port that supplies the sections of the system prompt of a turn, in their order. It is asked once per turn, before the prompt is built.
/// Null entries and sections whose text is empty are left out. Its exceptions end the turn as they are.
/// </summary>
public interface IPromptSectionProvider
{
    /// <summary>The sections of the turn, in order; empty for none.</summary>
    ValueTask<IReadOnlyList<ChatPromptSection>> GetSectionsAsync(ChatTurnRequest request, CancellationToken cancellationToken = default);
}

/// <summary>The same sections for every turn.</summary>
public sealed class FixedPromptSections : IPromptSectionProvider
{
    private readonly IReadOnlyList<ChatPromptSection> _sections;

    /// <summary>Creates the provider.</summary>
    /// <param name="sections">The sections, in order.</param>
    public FixedPromptSections(params IEnumerable<ChatPromptSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        _sections = [.. sections];
    }

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<ChatPromptSection>> GetSectionsAsync(ChatTurnRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(_sections);
}

/// <summary>
/// How passages appear as citations: the attributes of their element in the prompt, and the marks of the answer in
/// <see cref="ChatOrchestrator.FormatAnswer"/>. Override what you need; <see cref="Default"/> writes the prompt as the engine always did and
/// leaves the marks as the model wrote them. The ids (<c>P1</c>, <c>D1</c>) and the marks the model is asked for do not change.
/// </summary>
public class ChatCitationFormatter
{
    /// <summary>The formatter of the engine.</summary>
    public static ChatCitationFormatter Default { get; } = new();

    /// <summary>
    /// The attributes of the element of a passage after its <c>id</c> and <c>type</c>, in order. Names have 1 to 32 lower-case ASCII letters,
    /// digits and <c>-</c>, begin with a letter, and appear once; <c>id</c> and <c>type</c> are the engine's. Values are untrusted: the engine
    /// neutralises them, replaces quotes and angle brackets, puts them on one line and cuts them to 300 code units. Default: <c>document</c>
    /// (<see cref="Citation.Location"/>), <c>title</c> when there is one, <c>section</c> (the headings joined by <c>" / "</c>) when there are any.
    /// </summary>
    /// <param name="source">The passage and the id it is cited by.</param>
    public virtual IEnumerable<KeyValuePair<string, string>> PassageAttributes(ChatSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        yield return new("document", source.Citation.Location);
        if (!string.IsNullOrWhiteSpace(source.Citation.Title))
        {
            yield return new("title", source.Citation.Title);
        }
        if (source.Citation.HeadingPath is { Count: > 0 } headings)
        {
            yield return new("section", string.Join(" / ", headings));
        }
    }

    /// <summary>
    /// The text that replaces a citation mark of the answer, for example <c>[P1, D2]</c>. Default: the mark as it is. The answer is output of a
    /// model, so the host still shows the result as untrusted text.
    /// </summary>
    /// <param name="mark">The mark as the model wrote it.</param>
    /// <param name="ids">The ids in the mark in upper case, each once, in order; also ids of no source (<see cref="ChatAnswer.UnknownCitations"/>).</param>
    /// <param name="answer">The answer: <see cref="ChatAnswer.Sources"/> and <see cref="ChatAnswer.ToolCalls"/> hold what the ids name.</param>
    public virtual string FormatMark(string mark, IReadOnlyList<string> ids, ChatAnswer answer) => mark;
}
