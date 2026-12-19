// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Tests.Text;

/// <summary>Chunking of texts held in memory: sizes, lines, headings, scripts, documents without lines, determinism (design 3.7).</summary>
public sealed class ChunkingTests
{
    private const string ArabicSentence = "كَتَبَ الطَّالِبُ الدَّرْسَ في الكتاب (الفصل 3) ثمّ قرأ Chapter 7. ";

    private static readonly ChunkerOptions Small = new() { TargetCharacters = 200, MaxCharacters = 300 };

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    [Fact]
    public void The_defaults_are_the_ones_of_ContextIndex()
    {
        Assert.Equal((1200, 2400), (ChunkerOptions.Default.TargetCharacters, ChunkerOptions.Default.MaxCharacters));
        Assert.True(ChunkerOptions.Default.LineNumbers);
        Assert.False(ChunkerOptions.Default.SplitLongLines);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\t\n")]
    [InlineData("\uFEFF")]
    public void Blank_text_has_no_chunks(string text) => Assert.Empty(TextChunker.Chunk(text));

    [Fact]
    public void Small_paragraphs_are_merged_and_large_ones_start_a_new_chunk()
    {
        var paragraph = Repeat("word ", 30).TrimEnd();
        var chunks = TextChunker.Chunk($"a\n\nb\n\n{paragraph}\n\n{paragraph}\n", options: Small);
        Assert.Equal([new LineRange(1, 5), new LineRange(7, 7)], chunks.Select(c => c.Lines!.Value));
        Assert.Equal($"a\n\nb\n\n{paragraph}", chunks[0].Text);
        Assert.Equal([0, 1], chunks.Select(c => c.Ordinal));
        Assert.All(chunks, c => Assert.Null(c.HeadingPath));
    }

    [Fact]
    public void Line_ranges_name_exactly_the_lines_of_the_text_also_with_windows_line_breaks()
    {
        var lines = Enumerable.Range(1, 200).Select(i => i % 7 == 0 ? "" : $"line {i} " + new string('x', i % 60)).ToArray();
        foreach (var lineBreak in new[] { "\n", "\r\n" })
        {
            var chunks = TextChunker.Chunk(string.Join(lineBreak, lines), options: Small);
            Assert.True(chunks.Count > 10);
            Assert.All(chunks, c => Assert.Equal(string.Join('\n', lines[(c.Lines!.Value.Start - 1)..c.Lines.Value.End]), c.Text));
            Assert.All(chunks, c => Assert.True(c.Text.Length <= 300));
            var covered = chunks.SelectMany(c => Enumerable.Range(c.Lines!.Value.Start, c.Lines.Value.End - c.Lines.Value.Start + 1)).ToArray();
            Assert.Equal(covered.Distinct(), covered);
            Assert.All(Enumerable.Range(1, 200).Except(covered), line => Assert.Equal("", lines[line - 1]));
        }
    }

    [Fact]
    public void Headings_give_the_path_and_main_headings_start_a_chunk()
    {
        const string text = "intro\n# الفصل الأول\nنص\n### Deep\ntext\n## Teil > A\ntext\n# Last\nend\n";
        TextHeading[] headings = [new(8, 1, "Last"), new(2, 1, "الفصل الأول"), new(4, 3, "Deep"), new(6, 2, "Teil > A"), new(99, 1, "outside")];
        var chunks = TextChunker.Chunk(text, headings);
        Assert.Equal([new LineRange(1, 1), new LineRange(2, 5), new LineRange(6, 7), new LineRange(8, 9)], chunks.Select(c => c.Lines!.Value));
        Assert.Null(chunks[0].HeadingPath);
        Assert.Equal(["الفصل الأول"], chunks[1].HeadingPath!);
        // A title that contains the usual separator stays one element.
        Assert.Equal(["الفصل الأول", "Teil > A"], chunks[2].HeadingPath!);
        Assert.Equal(["Last"], chunks[3].HeadingPath!);
    }

    [Fact]
    public void A_table_is_kept_together_up_to_the_maximum()
    {
        var lines = Enumerable.Range(0, 12).Select(i => i == 8 ? "" : new string('c', 30)).ToArray();
        var split = ChunkBuilder.Build(lines, [new ChunkSegment(1, 12)], Small);
        var atomic = ChunkBuilder.Build(lines, [new ChunkSegment(1, 12, Atomic: true)], Small);
        Assert.Equal(new LineRange(1, 8), split[0].Lines);
        Assert.Equal(new LineRange(1, 10), atomic[0].Lines);
    }

    [Fact]
    public void Segments_outside_the_text_are_clamped()
    {
        Assert.Empty(ChunkBuilder.Build([], [new ChunkSegment(1, 5)]));
        Assert.Equal(new LineRange(1, 2), Assert.Single(ChunkBuilder.Build(["a", "b"], [new ChunkSegment(-3, 50)])).Lines);
    }

    [Fact]
    public void A_long_line_stays_whole_by_default_and_is_split_on_request()
    {
        var text = "first\n\n" + Repeat(ArabicSentence, 100).TrimEnd() + "\n\nlast";
        Assert.Contains(TextChunker.Chunk(text), c => c.Text.Length > ChunkerOptions.DefaultMaxCharacters);

        var chunks = TextChunker.Chunk(text, options: ChunkerOptions.Default with { SplitLongLines = true });
        Assert.All(chunks, c => Assert.InRange(c.Text.Length, 1, ChunkerOptions.DefaultMaxCharacters));
        var longLine = chunks.Where(c => c.Lines == new LineRange(3, 3)).ToArray();
        Assert.Equal(text.Split('\n')[2], string.Concat(longLine.Select(c => c.Text)));
        Assert.All(longLine[..^1], c => Assert.EndsWith(". ", c.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void A_document_without_lines_has_chunks_without_line_ranges()
    {
        var text = Repeat("هل قرأت الكتاب؟ نعم، قرأته أمس! ", 300);
        var chunks = TextChunker.Chunk(text, options: ChunkerOptions.WithoutLines);
        Assert.True(chunks.Count > 3);
        Assert.Equal(text, string.Concat(chunks.Select(c => c.Text)));
        Assert.All(chunks, c => Assert.Null(c.Lines));
        Assert.All(chunks, c => Assert.Null(c.HeadingPath));
        Assert.All(chunks.SkipLast(1), c => Assert.True(c.Text.EndsWith("؟ ", StringComparison.Ordinal) || c.Text.EndsWith("! ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("بِسْمِ")] // letters with marks, no space at all
    [InlineData("👩‍👩‍👧‍👦")] // one family emoji, joined from four
    [InlineData("𝒳")] // a surrogate pair
    [InlineData("ก็")]
    [InlineData("\u200F\u0628\u0651\u0650")] // a right-to-left mark before the letter
    public void Text_without_spaces_is_never_cut_inside_a_character(string unit)
    {
        var text = Repeat(unit, 700);
        var boundaries = StringInfo.ParseCombiningCharacters(text).ToHashSet();
        var chunks = TextChunker.Chunk(text, options: ChunkerOptions.WithoutLines);
        Assert.True(chunks.Count > 1 || text.Length <= ChunkerOptions.DefaultMaxCharacters);
        Assert.Equal(text, string.Concat(chunks.Select(c => c.Text)));
        var offset = 0;
        foreach (var chunk in chunks)
        {
            Assert.Contains(offset, boundaries);
            offset += chunk.Text.Length;
        }
    }

    [Fact]
    public void One_letter_with_thousands_of_marks_still_ends()
    {
        var text = "ب" + new string('\u064E', 10_000);
        var chunks = TextChunker.Chunk(text, options: ChunkerOptions.WithoutLines);
        Assert.Equal(text, string.Concat(chunks.Select(c => c.Text)));
        Assert.All(chunks, c => Assert.True(c.Text.Length <= ChunkerOptions.DefaultMaxCharacters));
    }

    [Fact]
    public void Chinese_sentences_end_a_chunk()
    {
        var chunks = TextChunker.Chunk(Repeat("这是一个很长的文档。", 600), options: ChunkerOptions.WithoutLines);
        Assert.All(chunks, c => Assert.EndsWith("。", c.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void Marks_joiners_and_direction_marks_are_kept_as_they_are()
    {
        const string text = "\u202Bكتـــاب مُحَمَّد\u202C می\u200Cخواهم \u200Fabc\u200E e\u0301 é";
        Assert.Equal(text, Assert.Single(TextChunker.Chunk(text)).Text);
    }

    [Fact]
    public void The_same_text_gives_the_same_ordinals_and_hashes_in_every_culture()
    {
        var text = string.Join("\n\n", Enumerable.Range(0, 80).Select(i => $"İstanbul {i}: " + Repeat(ArabicSentence, i % 5 + 1)));
        var expected = TextChunker.Chunk(text).Select(c => (c.Ordinal, c.TextHash, c.Lines)).ToArray();
        var culture = CultureInfo.CurrentCulture;
        try
        {
            foreach (var name in new[] { "tr-TR", "ar-SA", "de-DE" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                Assert.Equal(expected, TextChunker.Chunk(text).Select(c => (c.Ordinal, c.TextHash, c.Lines)));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
        Assert.Equal(Enumerable.Range(0, expected.Length), expected.Select(c => c.Ordinal));
        Assert.All(TextChunker.Chunk(text), c => Assert.Equal(ContentHash.Compute(c.Text), c.TextHash));
    }

    [Fact]
    public void An_edit_changes_only_the_hashes_near_it()
    {
        var paragraphs = Enumerable.Range(0, 60).Select(i => $"{i} " + new string('x', 900)).ToArray();
        var before = TextChunker.Chunk(string.Join("\n\n", paragraphs)).Select(c => c.TextHash).ToHashSet();
        paragraphs[30] += " changed";
        var after = TextChunker.Chunk(string.Join("\n\n", paragraphs)).Select(c => c.TextHash).ToArray();
        Assert.Single(after, hash => !before.Contains(hash));
    }

    [Fact]
    public void Line_index_maps_offsets_to_lines()
    {
        var index = new LineIndex("ab\ncd\n");
        Assert.Equal((3, 6), (index.LineCount, index.Length));
        Assert.Equal([1, 1, 1, 2, 2, 2, 3], Enumerable.Range(0, 7).Select(index.LineOf));
        Assert.Equal([0, 3, 6, 6], new[] { 1, 2, 3, 9 }.Select(index.StartOf));
        Assert.Equal(["a", "b", "", "c\rd"], LineIndex.SplitLines("a\r\nb\n\nc\rd"));
    }

    private static (List<DocumentChunk> Chunks, StreamingTextChunker Chunker) Stream(
        string text, ILineClassifier classifier, ChunkerOptions? options = null)
    {
        var chunker = new StreamingTextChunker(classifier, options ?? new ChunkerOptions { TargetCharacters = 300, MaxCharacters = 600 });
        return ([.. chunker.Read(new StringReader(text), TestContext.Current.CancellationToken)], chunker);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Streamed_chunks_are_exact_slices_with_exact_lines_and_hash(bool splitLongLines)
    {
        var text = new StringBuilder();
        for (var chapter = 1; chapter <= 400; chapter++)
        {
            text.Append("# فصل ").Append(chapter).Append("\r\n\r\n```\n# no heading\n```\n\n## Section\n\n")
                .Append(Repeat(ArabicSentence, chapter % 13)).Append("\n\n");
        }
        var document = text.ToString();
        Assert.True(document.Length > 1 << 17); // several read blocks
        var (chunks, chunker) = Stream(
            document, LineClassifiers.Markdown(), new ChunkerOptions { TargetCharacters = 300, MaxCharacters = 600, SplitLongLines = splitLongLines });
        Assert.Equal(document, string.Concat(chunks.Select(c => c.Text)));
        Assert.Equal(ContentHash.Compute(document), chunker.ContentHash);
        Assert.Equal(document.Split('\n').Length, chunker.LineCount);
        Assert.Equal((chunks.Count, document.Length), (chunker.ChunkCount, chunker.Characters));
        Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(c => c.Ordinal));
        var line = 1;
        foreach (var chunk in chunks)
        {
            Assert.InRange(chunk.Text.Length, 1, 600);
            Assert.Equal(line, chunk.Lines!.Value.Start);
            var breaks = chunk.Text.Count(c => c == '\n');
            Assert.Equal(line + breaks - (chunk.Text.EndsWith('\n') ? 1 : 0), chunk.Lines.Value.End);
            line += breaks;
        }
        Assert.Contains(chunks, c => c.HeadingPath is ["فصل 12", "Section"]);
        Assert.DoesNotContain(chunks, c => c.HeadingPath?.Contains("no heading") == true);
    }

    [Fact]
    public void A_streamed_document_is_read_lazily_and_once()
    {
        var chunker = new StreamingTextChunker(LineClassifiers.PlainText());
        Assert.Throws<InvalidOperationException>(() => chunker.ContentHash);
        Assert.Empty(chunker.Read(new StringReader("")));
        Assert.Equal((0, ContentHash.Compute("")), (chunker.LineCount, chunker.ContentHash));
        Assert.Throws<InvalidOperationException>(() => chunker.Read(new StringReader("")));

        var endless = new StreamingTextChunker(LineClassifiers.PlainText());
        Assert.Equal(1000, endless.Read(new EndlessReader()).Take(1000).Count());
        Assert.True(endless.Characters < 10_000_000);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(
            () => new StreamingTextChunker(LineClassifiers.PlainText()).Read(new EndlessReader(), cancelled.Token).First());
    }

    [Fact]
    public void A_streamed_document_without_line_numbers_has_none() =>
        Assert.All(Stream(Repeat("كلمة ", 2000), LineClassifiers.PlainText(), ChunkerOptions.WithoutLines).Chunks, c =>
        {
            Assert.Null(c.Lines);
            Assert.EndsWith(" ", c.Text, StringComparison.Ordinal);
        });

    [Fact]
    public void Classifiers_find_the_boundaries_of_their_format()
    {
        var yaml = LineClassifiers.Yaml();
        AssertBoundary(yaml.Classify("services:", 1), true, "services");
        AssertBoundary(yaml.Classify("  web:", 2), false, "services", "web");
        Assert.False(yaml.Classify("    image: nginx", 3).Starts);
        AssertBoundary(yaml.Classify("---", 4), true, "document 2");
        Assert.Equal([], yaml.Classify("\"\": x", 5).HeadingPath!); // an empty key is no heading
        AssertBoundary(yaml.Classify("  web:", 6), false, "web");

        var csv = LineClassifiers.Csv();
        Assert.Equal(["columns: id,name"], csv.Classify("id,name", 1).HeadingPath!);
        Assert.True(csv.Classify("1,a", 2).Starts);

        var xml = LineClassifiers.Xml();
        Assert.False(xml.Classify("<?xml version=\"1.0\"?>", 1).Starts);
        Assert.False(xml.Classify("<catalog>", 2).Starts);
        AssertBoundary(xml.Classify("  <book id=\"b7\">", 3), true, "book[b7]");
        Assert.True(xml.Classify("    <title>X</title>", 4) is { Starts: true, Strong: false });
        Assert.False(xml.Classify("  </book>", 5).Starts);

        var code = LineClassifiers.Code();
        AssertBoundary(code.Classify("public sealed class OrderService", 1), true, "public sealed class OrderService");
        Assert.False(code.Classify("    return 1;", 2).Starts);

        var text = LineClassifiers.PlainText();
        Assert.True(text.Classify("first", 1).Starts);
        Assert.False(text.Classify("second", 2).Starts);
        Assert.True(text.Classify("2026-01-31 10:20:30 started", 3).Starts);

        var markdown = LineClassifiers.Markdown();
        AssertBoundary(markdown.Classify("# One ##", 1), true, "One");
        AssertBoundary(markdown.Classify("#### Four", 2), false, "One", "Four");
        Assert.False(markdown.Classify("#hashtag", 3).Starts);
        Assert.False(markdown.Classify("    # code", 4).Starts);
        Assert.Equal("One", markdown.Title);

        static void AssertBoundary(LineBoundary boundary, bool strong, params string[] path)
        {
            Assert.True(boundary.Starts);
            Assert.Equal(strong, boundary.Strong);
            Assert.Equal(path, boundary.HeadingPath!);
        }
    }

    [Theory]
    [InlineData("docs/a.MD", "Markdown")]
    [InlineData("values.yaml", "Yaml")]
    [InlineData("export/catalog.xml", "Xml")]
    [InlineData("rows.csv", "Csv")]
    [InlineData("src/a.cs", "Code")]
    [InlineData("deploy/Dockerfile", "Code")]
    [InlineData("server.log", "PlainText")]
    [InlineData("data.json", "PlainText")]
    [InlineData("unknown", "PlainText")]
    public void The_classifier_follows_the_file_name(string name, string classifier) =>
        Assert.Equal(classifier + "LineClassifier", LineClassifiers.ForFileName(name).GetType().Name);

    private sealed class EndlessReader : TextReader
    {
        private int _count;

        public override int Read(char[] buffer, int index, int count)
        {
            for (var i = 0; i < count; i++)
            {
                buffer[index + i] = ++_count % 100 == 0 ? '\n' : 'x';
            }
            return count;
        }
    }
}
