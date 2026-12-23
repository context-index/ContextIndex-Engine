// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text.RegularExpressions;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Facts;

/// <summary>Options of <see cref="SectionFactExtractor"/>.</summary>
public sealed record SectionFactOptions
{
    /// <summary>
    /// Also gives a fact for every heading without a number, with the key <c>line:&lt;n&gt;</c> (the 1-based line of the heading in the text that
    /// is indexed). Default: false.
    /// </summary>
    public bool IncludeUnnumbered { get; init; }
}

/// <summary>
/// Finds the numbered sections of a document, so that "section 4.2" can be looked up: one declaration of the kind <see cref="SectionKind"/> for
/// every heading that begins with a number.
/// <list type="bullet">
/// <item><see cref="DocumentFact.Key"/> is the number as written, without a final dot: <c>4.2</c>, <c>A.1</c>, <c>§ 12</c>.
/// <see cref="DocumentFact.Name"/> is the title without it, null when there is none.</item>
/// <item><see cref="DocumentFact.Parent"/> is the key of the section around it, <see cref="DocumentFact.Lines"/> goes to the line before the next
/// heading of the same or a higher level, and the attribute <c>level</c> is the level of the heading (1: the top).</item>
/// <item>It reads the headings an analyzer found (<see cref="FactDocument.Headings"/>); a document without an analyzer has none.</item>
/// </list>
/// It is off until the host adds it with <see cref="EngineBuilder.AddFactExtractors"/>.
/// </summary>
public sealed partial class SectionFactExtractor : IFactExtractor
{
    /// <summary>The kind of its facts.</summary>
    public const string SectionKind = "engine.section";

    private const string LevelAttribute = "level";

    /// <summary>Its producer id (<see cref="FactSet.Producer"/>).</summary>
    internal const string ProducerId = "engine.sections";

    private readonly bool _includeUnnumbered;

    /// <summary>Creates the extractor.</summary>
    /// <param name="options">Null: the defaults.</param>
    public SectionFactExtractor(SectionFactOptions? options = null)
    {
        _includeUnnumbered = options?.IncludeUnnumbered ?? false;
        Version = _includeUnnumbered ? "1+unnumbered" : "1";
    }

    /// <summary>Always <c>engine.sections</c>.</summary>
    public string Id => ProducerId;

    /// <summary>Changes with the rules and with the options.</summary>
    public string Version { get; }

    /// <summary>True for every kind: only the analyzer of a document knows whether it has headings.</summary>
    public bool Reads(string kind) => true;

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<DocumentFact>> ExtractAsync(FactDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        TextHeading[] headings = [.. document.Headings.OrderBy(heading => heading.Line)];
        if (headings.Length == 0)
        {
            return ValueTask.FromResult<IReadOnlyList<DocumentFact>>([]);
        }
        var ends = EndsOf(headings, LastLineOf(document.Text));
        var facts = new List<DocumentFact>();
        // The headings around the current one, each with the key of its section or, without one, of the nearest section around it.
        var around = new Stack<(int Level, string? Key)>();
        for (var i = 0; i < headings.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var heading = headings[i];
            while (around.TryPeek(out var last) && last.Level >= heading.Level)
            {
                around.Pop();
            }
            var parent = around.TryPeek(out var outer) ? outer.Key : null;
            var (key, name) = Split(heading);
            if (key is not null)
            {
                facts.Add(Named(new DocumentFact(SectionKind, key)
                {
                    Parent = parent,
                    Lines = new LineRange(heading.Line, ends[i]),
                    Attributes = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [LevelAttribute] = heading.Level.ToString(CultureInfo.InvariantCulture),
                    },
                }, name));
            }
            around.Push((heading.Level, key ?? parent));
        }
        return ValueTask.FromResult<IReadOnlyList<DocumentFact>>(facts);
    }

    /// <summary>The key of a heading, null when it gets no fact, and its title without the number.</summary>
    private (string? Key, string Name) Split(TextHeading heading)
    {
        var title = heading.Title.Trim();
        var match = NumberPattern().Match(title);
        if (!match.Success)
        {
            return (_includeUnnumbered ? string.Create(CultureInfo.InvariantCulture, $"line:{heading.Line}") : null, title);
        }
        var number = match.Groups["number"].Value;
        if (match.Groups["sign"] is { Success: true } sign && match.Groups["space"].Length > 0)
        {
            // A sign and its number are often held together by a space that does not break. Nobody types that one into a query.
            number = $"{sign.Value} {number[(sign.Length + match.Groups["space"].Length)..]}";
        }
        return (number, title[match.Length..]);
    }

    /// <summary>The fact with its name. A title that breaks a rule of facts is left out: the other sections must not go with it.</summary>
    private static DocumentFact Named(DocumentFact fact, string name)
    {
        var named = fact with { Name = name };
        return FactRules.Validate(new FactSet(ProducerId, "1", [named])) is null ? named : fact;
    }

    /// <summary>The last line of every section: the one before the next heading of the same or a higher level.</summary>
    private static int[] EndsOf(TextHeading[] headings, int lastLine)
    {
        var ends = new int[headings.Length];
        var open = new Stack<int>();
        for (var i = 0; i < headings.Length; i++)
        {
            while (open.TryPeek(out var last) && headings[last].Level >= headings[i].Level)
            {
                ends[open.Pop()] = headings[i].Line - 1;
            }
            open.Push(i);
        }
        while (open.TryPop(out var last))
        {
            ends[last] = lastLine;
        }
        for (var i = 0; i < ends.Length; i++)
        {
            ends[i] = Math.Max(ends[i], headings[i].Line);
        }
        return ends;
    }

    private static int LastLineOf(string text)
    {
        var breaks = text.AsSpan().Count('\n');
        return text.EndsWith('\n') ? Math.Max(1, breaks) : breaks + 1;
    }

    // "4", "4.2", "4.2a", "A.1", "§ 12", "§ 12a", "§ 12.3", each perhaps with a final dot, parenthesis or colon and a dash before the title. A
    // letter directly after a whole number counts only with a section sign or a final mark: "3d models" is no section. A date, a percentage or
    // a version such as "1.0-beta" goes on after the number, so it is none.
    [GeneratedRegex(
        @"^(?<number>(?<sign>§§?)(?<space>\s*)\p{Nd}{1,9}[a-z]?(?:\.\p{Nd}{1,9}){0,15}[a-z]?" +
        @"|[A-Z](?:\.\p{Nd}{1,9}){1,15}[a-z]?" +
        @"|\p{Nd}{1,9}(?:\.\p{Nd}{1,9}){1,15}[a-z]?" +
        @"|\p{Nd}{1,9}[a-z](?=[.):])" +
        @"|\p{Nd}{1,9})[.):]?(?:\s+(?:[-–—]\s+)?|$)",
        RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();
}
