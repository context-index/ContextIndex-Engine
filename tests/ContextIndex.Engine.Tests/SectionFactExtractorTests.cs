// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Tests;

/// <summary>Which headings are numbered sections, and where a section ends.</summary>
public sealed class SectionFactExtractorTests
{
    private static async Task<IReadOnlyList<DocumentFact>> FindAsync(string text, TextHeading[] headings, SectionFactOptions? options = null)
    {
        var extractor = new SectionFactExtractor(options);
        var facts = await extractor.ExtractAsync(
            new FactDocument("c", Guid.Empty, "a", DocumentKind.Markdown, text) { Headings = headings }, TestContext.Current.CancellationToken);
        Assert.Null(FactRules.Validate(new FactSet(extractor.Id, extractor.Version, facts)));
        return facts;
    }

    private static string Lines(int count) => string.Join('\n', Enumerable.Range(1, count));

    private static string Describe(DocumentFact fact) => string.Create(
        CultureInfo.InvariantCulture, $"{fact.Key} in {fact.Parent ?? "-"} {fact.Lines!.Value.Start}-{fact.Lines.Value.End} L{fact.Attributes!["level"]}");

    [Theory]
    [InlineData("4 Scope", "4", "Scope")]
    [InlineData("4. Scope", "4", "Scope")]
    [InlineData("4) Scope", "4", "Scope")]
    [InlineData("4.2 Terms of payment", "4.2", "Terms of payment")]
    [InlineData("4.2. Terms", "4.2", "Terms")]
    [InlineData("4.2: Terms", "4.2", "Terms")]
    [InlineData("4.2 \u2013 Terms", "4.2", "Terms")]
    [InlineData("4.2\tTerms", "4.2", "Terms")]
    [InlineData("  4.2   Terms  ", "4.2", "Terms")]
    [InlineData("10.11.12.13 Deep", "10.11.12.13", "Deep")]
    [InlineData("4.2a Added later", "4.2a", "Added later")]
    [InlineData("12a. Added later", "12a", "Added later")]
    [InlineData("A.1 Forms", "A.1", "Forms")]
    [InlineData("B.2.3. Tables", "B.2.3", "Tables")]
    [InlineData("\u00a7 12 K\u00fcndigung", "\u00a7 12", "K\u00fcndigung")]
    [InlineData("\u00a7\u00a012 K\u00fcndigung", "\u00a7 12", "K\u00fcndigung")]
    [InlineData("\u00a712 K\u00fcndigung", "\u00a712", "K\u00fcndigung")]
    [InlineData("\u00a7 12a Abs. 3", "\u00a7 12a", "Abs. 3")]
    [InlineData("\u00a7\u00a7 5 Fristen", "\u00a7\u00a7 5", "Fristen")]
    [InlineData("\u0664.\u0662 \u0627\u0644\u062f\u0641\u0639", "\u0664.\u0662", "\u0627\u0644\u062f\u0641\u0639")]
    [InlineData("4.2", "4.2", null)]
    [InlineData("4.2.", "4.2", null)]
    [InlineData("1.0.0 - 2024-01-01", "1.0.0", "2024-01-01")]
    public async Task A_heading_that_begins_with_a_number_is_a_section(string title, string key, string? name)
    {
        var fact = Assert.Single(await FindAsync("line", [new TextHeading(1, 1, title)]));
        Assert.Equal((SectionFactExtractor.SectionKind, key, name), (fact.Kind, fact.Key, fact.Name));
        Assert.Equal((null, null, DocumentFact.MaxCertainty), (fact.Target, fact.Parent, fact.Certainty));
    }

    [Theory]
    [InlineData("Scope")]
    [InlineData("Section 4.2")]
    [InlineData("A Introduction")]
    [InlineData("A. Introduction")]
    [InlineData("IV. Results")]
    [InlineData("2024-05-01 Release")]
    [InlineData("1.0-beta")]
    [InlineData("3D printing")]
    [InlineData("3d models")]
    [InlineData("3rd party")]
    [InlineData("50% more")]
    [InlineData("4.2Terms")]
    [InlineData("1,000 users")]
    [InlineData("\u00a7 of the law")]
    [InlineData(".5 Half")]
    [InlineData("12345678901234567890 Long")]
    [InlineData("")]
    public async Task A_heading_without_a_number_is_none(string title)
    {
        var headings = new[] { new TextHeading(3, 2, title) };
        Assert.Empty(await FindAsync(Lines(5), headings));
        var fact = Assert.Single(await FindAsync(Lines(5), headings, new SectionFactOptions { IncludeUnnumbered = true }));
        Assert.Equal(("line:3", title.Length == 0 ? null : title), (fact.Key, fact.Name));
        Assert.Equal("line:3 in - 3-5 L2", Describe(fact));
    }

    [Fact]
    public async Task A_section_ends_before_the_next_heading_of_its_level_or_above_and_knows_the_one_around_it()
    {
        TextHeading[] headings =
        [
            new(1, 1, "Contract"), new(3, 2, "4 Payment"), new(5, 3, "4.1 Price"), new(8, 3, "Notes"), new(9, 4, "4.1.1 Tax"), new(12, 3, "4.2 Due"),
            new(15, 2, "5 End"), new(18, 1, "A.1 Forms"),
        ];
        Assert.Equal(
            ["4 in - 3-14 L2", "4.1 in 4 5-7 L3", "4.1.1 in 4 9-11 L4", "4.2 in 4 12-14 L3", "5 in - 15-17 L2", "A.1 in - 18-20 L1"],
            (await FindAsync(Lines(20), headings)).Select(Describe));
        Assert.Equal(
            ["line:1 in - 1-17 L1", "4 in line:1 3-14 L2", "4.1 in 4 5-7 L3", "line:8 in 4 8-11 L3", "4.1.1 in line:8 9-11 L4", "4.2 in 4 12-14 L3",
                "5 in line:1 15-17 L2", "A.1 in - 18-20 L1"],
            (await FindAsync(Lines(20), headings, new SectionFactOptions { IncludeUnnumbered = true })).Select(Describe));
        // The order of the analyzer does not matter.
        Assert.Equal(6, (await FindAsync(Lines(20), [.. headings.Reverse()])).Count);
    }

    [Theory]
    [InlineData("1 A", 1)]
    [InlineData("1 A\n", 1)]
    [InlineData("1 A\r\ntext\r\n", 2)]
    [InlineData("1 A\ntext\n\n", 3)]
    public async Task The_last_section_ends_with_the_text(string text, int end) =>
        Assert.Equal(new LineRange(1, end), Assert.Single(await FindAsync(text, [new TextHeading(1, 1, "1 A")])).Lines);

    [Fact]
    public async Task The_same_number_twice_gives_two_facts_and_a_bad_title_only_loses_its_name()
    {
        TextHeading[] headings =
        [
            new(1, 1, "1 First"), new(2, 1, "1 Second"), new(3, 1, "2 " + new string('x', FactRules.MaxKeyLength + 1)), new(4, 1, "3 bad \ud800"),
        ];
        Assert.Equal(["1:First", "1:Second", "2:", "3:"], (await FindAsync(Lines(4), headings)).Select(fact => $"{fact.Key}:{fact.Name}"));
    }

    [Fact]
    public async Task Text_without_headings_gives_no_sections_and_the_options_are_part_of_the_version()
    {
        Assert.Empty(await FindAsync("4.2 Terms\n", []));
        var plain = new SectionFactExtractor();
        var all = new SectionFactExtractor(new SectionFactOptions { IncludeUnnumbered = true });
        Assert.Equal(("engine.sections", "engine.sections"), (plain.Id, all.Id));
        Assert.NotEqual(plain.Version, all.Version);
        Assert.True(plain.Reads("anything"));
        Assert.Equal("engine.section", SectionFactExtractor.SectionKind);
    }
}
