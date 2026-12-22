// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Chat;

/// <summary>Reads the citation marks of an answer: <c>[P1]</c>, <c>[P1, D2]</c>.</summary>
internal sealed class CitationReader
{
    private readonly Regex _mark;
    private readonly Regex _id;

    public CitationReader(ChatPromptProfile prompts)
    {
        // The prefixes are checked: upper-case letters only.
        var id = $"(?:{prompts.PassageIdPrefix}|{prompts.ToolResultIdPrefix})[0-9]{{1,4}}";
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
        _mark = new Regex($@"\[\s*{id}(?:\s*[,;]\s*{id})*\s*\]", options);
        _id = new Regex(id, options);
    }

    /// <summary>The cited ids in upper case, each once, in order.</summary>
    public IReadOnlyList<string> Read(string answer) =>
    [
        .. _mark.Matches(answer).SelectMany(mark => _id.Matches(mark.Value)).Select(id => id.Value.ToUpperInvariant())
            .Distinct(StringComparer.Ordinal),
    ];

    /// <summary>The answer with every mark replaced; the function gets the mark and its ids as <see cref="Read"/> gives them.</summary>
    public string Replace(string answer, Func<string, IReadOnlyList<string>, string> format) =>
        _mark.Replace(answer, mark => format(mark.Value, Read(mark.Value)));

    /// <summary>An earlier answer without its marks: the ids mean other sources now.</summary>
    public string Remove(string answer) => _mark.Replace(answer, string.Empty);
}
