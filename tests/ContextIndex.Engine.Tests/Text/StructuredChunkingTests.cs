// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Text;
using static ContextIndex.Engine.Tests.Text.StructuredSamples;

namespace ContextIndex.Engine.Tests.Text;

/// <summary>
/// <see cref="StructuredTextChunker"/>: nothing lost or doubled, no passage ends inside a record, every passage names its columns or
/// JSON path, the same input gives the same passages, and what is not of the format falls back to the text chunker.
/// </summary>
public sealed class StructuredChunkingTests
{
    private static readonly ChunkerOptions Small = new() { TargetCharacters = 400, MaxCharacters = 800 };

    public static TheoryData<string, StructuredFormat> Samples() => new()
    {
        { Csv(5000).Text, StructuredFormat.Csv },
        { Csv(300).Text.Replace(',', '\t'), StructuredFormat.Tsv },
        { NestedJson(300, 200), StructuredFormat.Json },
        { JsonLines(2000).Text, StructuredFormat.JsonLines },
        { JsonLines(300).Text, StructuredFormat.Json },
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void Passages_are_exact_slices_whose_concatenation_is_the_text(string text, StructuredFormat format)
    {
        foreach (var options in new[] { ChunkerOptions.Default, Small })
        {
            Assert.True(StructuredTextChunker.TryChunk(text, format, options, out var chunks));
            Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
            Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(chunk => chunk.Ordinal));
            Assert.All(chunks, chunk => Assert.InRange(chunk.Text.Length, 1, options.MaxCharacters));
            Assert.All(chunks, chunk => Assert.Equal(ContentHash.Compute(chunk.Text), chunk.TextHash));
            Assert.True(chunks.Count > 3);
            // Records are merged: the mean passage is not far below the target.
            Assert.InRange(text.Length / chunks.Count, options.TargetCharacters / 2, options.MaxCharacters);
        }
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Line_ranges_name_the_lines_of_each_passage(string text, StructuredFormat format)
    {
        Assert.True(StructuredTextChunker.TryChunk(text, format, Small, out var chunks));
        var line = 1;
        foreach (var chunk in chunks)
        {
            var breaks = chunk.Text.Count(c => c == '\n');
            Assert.Equal(line, chunk.Lines!.Value.Start);
            Assert.Equal(line + breaks - (chunk.Text.EndsWith('\n') ? 1 : 0), chunk.Lines.Value.End);
            line += breaks;
        }
        Assert.True(StructuredTextChunker.TryChunk(text, format, Small with { LineNumbers = false }, out var withoutLines));
        Assert.All(withoutLines, chunk => Assert.Null(chunk.Lines));
    }

    [Fact]
    public void Csv_rows_are_never_cut_and_every_passage_names_the_columns()
    {
        var (text, rows) = Csv(5000);
        foreach (var options in new[] { ChunkerOptions.Default, Small })
        {
            Assert.True(StructuredTextChunker.TryChunk(text, StructuredFormat.Csv, options, out var chunks));
            Assert.Equal(0, CutSpans(chunks, SpansOf(text, rows), options.MaxCharacters));
            Assert.All(chunks, chunk => Assert.Equal(["columns: " + CsvHeader], chunk.HeadingPath!));
            // A passage starts at the beginning of a row, also after a row with a line break inside its quotes.
            Assert.All(chunks.Skip(1), chunk => Assert.Matches("^C[0-9]{5},", chunk.Text));
            Assert.StartsWith(CsvHeader + "\nC00000,", chunks[0].Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Json_records_are_never_cut_and_passages_carry_their_path()
    {
        var text = NestedJson(300, 200);
        foreach (var options in new[] { ChunkerOptions.Default, Small })
        {
            Assert.True(StructuredTextChunker.TryChunk(text, StructuredFormat.Json, options, out var chunks));
            var customers = ElementSpans(text, "customers");
            var orders = ElementSpans(text, "orders");
            Assert.Equal((300, 200), (customers.Count, orders.Count));
            Assert.Equal(0, CutSpans(chunks, customers, options.MaxCharacters));
            Assert.Equal(0, CutSpans(chunks, orders, options.MaxCharacters));
            var customerChunks = chunks.Where(chunk => chunk.Text.Contains("\"email\"", StringComparison.Ordinal)).ToList();
            var orderChunks = chunks.Where(chunk => chunk.Text.Contains("\"sku\"", StringComparison.Ordinal)).ToList();
            // Only the first passage (with the settings) and one at the border of two arrays may name only the store.
            Assert.True(customerChunks.Count(chunk => Path(chunk).StartsWith("store > customers", StringComparison.Ordinal)) >= customerChunks.Count - 2);
            Assert.True(orderChunks.Count(chunk => Path(chunk).StartsWith("store > orders", StringComparison.Ordinal)) >= orderChunks.Count - 1);
            // A passage starts at the beginning of a line of the pretty-printed text.
            Assert.All(chunks.SkipLast(1), chunk => Assert.EndsWith("\n", chunk.Text, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_record_larger_than_a_passage_is_cut_between_its_members_and_names_itself()
    {
        var items = string.Join(",\n", Enumerable.Range(0, 120).Select(i => $"      {{ \"sku\": \"S{i:000}\", \"quantity\": {i} }}"));
        var text = "{\n  \"orders\": [\n    { \"id\": \"small\" },\n    {\n      \"id\": \"big\",\n      \"items\": [\n" + items
            + "\n      ]\n    }\n  ]\n}\n";

        Assert.True(StructuredTextChunker.TryChunk(text, StructuredFormat.Json, Small, out var chunks));

        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
        var itemChunks = chunks.Where(chunk => chunk.Text.Contains("\"sku\"", StringComparison.Ordinal)).ToList();
        Assert.True(itemChunks.Count > 3);
        // The first one also holds the small order before it.
        Assert.StartsWith("orders", Path(itemChunks[0]), StringComparison.Ordinal);
        Assert.All(itemChunks.Skip(1), chunk => Assert.Equal("orders > [1] > items", Path(chunk)));
        // Every item is whole.
        Assert.All(itemChunks.SelectMany(chunk => chunk.Text.Split('\n')).Where(line => line.Contains("\"sku\"", StringComparison.Ordinal)),
            line => Assert.Matches("^      \\{ \"sku\": \"S[0-9]{3}\", \"quantity\": [0-9]+ \\},?$", line));
    }

    [Fact]
    public void A_single_value_larger_than_a_passage_is_cut_safely()
    {
        var words = string.Concat(Enumerable.Range(0, 3000).Select(i => i % 11 == 0 ? "🙂 " : "word" + i + " "));
        var text = "{\"title\": \"short\", \"body\": \"" + words + "\", \"after\": 1}";

        Assert.True(StructuredTextChunker.TryChunk(text, StructuredFormat.Json, Small, out var chunks));

        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
        Assert.All(chunks, chunk => Assert.InRange(chunk.Text.Length, 1, Small.MaxCharacters));
        Assert.All(chunks, chunk => Assert.False(char.IsHighSurrogate(chunk.Text[^1])));
        Assert.All(chunks.Where(chunk => chunk.Text.Contains("word2000 ", StringComparison.Ordinal)), chunk => Assert.Equal(["body"], chunk.HeadingPath!));

        var row = "id,text\n1," + words.Replace("🙂", "x", StringComparison.Ordinal) + "\n2,short\n";
        Assert.True(StructuredTextChunker.TryChunk(row, StructuredFormat.Csv, Small, out var rows));
        Assert.Equal(row, string.Concat(rows.Select(chunk => chunk.Text)));
        Assert.All(rows, chunk => Assert.InRange(chunk.Text.Length, 1, Small.MaxCharacters));
    }

    [Fact]
    public void Json_lines_are_never_cut_and_a_large_line_names_its_record()
    {
        var (text, records) = JsonLines(2000);
        Assert.True(StructuredTextChunker.TryChunk(text, StructuredFormat.JsonLines, Small, out var chunks));
        Assert.Equal(0, CutSpans(chunks, SpansOf(text, records), Small.MaxCharacters));

        var big = "{\"user\":\"big\",\"tags\":[" + string.Join(',', Enumerable.Range(0, 300).Select(i => $"\"tag{i}\"")) + "]}";
        var mixed = records[0] + "\n\n" + big + "\n" + records[1] + "\n";
        Assert.True(StructuredTextChunker.TryChunk(mixed, StructuredFormat.JsonLines, Small, out var parts));
        Assert.Equal(mixed, string.Concat(parts.Select(chunk => chunk.Text)));
        Assert.Contains(parts, chunk => Path(chunk) == "[1] > tags");
    }

    [Fact]
    public void The_same_input_gives_the_same_passages()
    {
        var text = NestedJson(120, 80);
        Assert.True(StructuredTextChunker.TryChunk(text, StructuredFormat.Json, Small, out var first));
        Assert.True(StructuredTextChunker.TryChunk(new StringBuilder(text).ToString(), StructuredFormat.Json, Small, out var second));
        Assert.Equal(
            first.Select(chunk => (chunk.Ordinal, chunk.TextHash, chunk.Lines, Path(chunk))),
            second.Select(chunk => (chunk.Ordinal, chunk.TextHash, chunk.Lines, Path(chunk))));
    }

    [Theory]
    [InlineData("{\"a\": [1, 2", StructuredFormat.Json)]
    [InlineData("{\"a\": 1} trailing words", StructuredFormat.Json)]
    [InlineData("Just a sentence about JSON.", StructuredFormat.Json)]
    [InlineData("   \n  ", StructuredFormat.Json)]
    [InlineData("{\"a\": \"line\nbreak\"}", StructuredFormat.Json)]
    [InlineData("{\"a\": 1}\n{\"b\": \n", StructuredFormat.JsonLines)]
    [InlineData("/* never closed {\"a\": 1}", StructuredFormat.Json)]
    [InlineData("id,notes\n1,\"never closed\n2,x\n", StructuredFormat.Csv)]
    [InlineData("id\tnotes\n1\t\"never closed\n", StructuredFormat.Tsv)]
    [InlineData("anything", StructuredFormat.None)]
    public void Input_that_is_not_of_the_format_falls_back_to_the_text_chunker(string text, StructuredFormat format)
    {
        Assert.False(StructuredTextChunker.TryChunk(text, format, null, out var none));
        Assert.Null(none);

        var chunks = StructuredTextChunker.Chunk(text, format);

        var classifier = format is StructuredFormat.Csv or StructuredFormat.Tsv ? LineClassifiers.Csv() : LineClassifiers.PlainText();
        var expected = new StreamingTextChunker(classifier).Read(new StringReader(text)).ToList();
        Assert.Equal(expected.Select(chunk => (chunk.TextHash, chunk.Lines, Path(chunk))), chunks.Select(chunk => (chunk.TextHash, chunk.Lines, Path(chunk))));
        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void Deep_nesting_falls_back_without_exhausting_the_stack()
    {
        var text = new string('[', 200_000) + new string(']', 200_000);
        Assert.False(StructuredTextChunker.TryChunk(text, StructuredFormat.Json, null, out _));
        Assert.Equal(text, string.Concat(StructuredTextChunker.Chunk(text, StructuredFormat.Json).Select(chunk => chunk.Text)));

        var allowed = new string('[', JsonOutline.MaxDepth) + new string(']', JsonOutline.MaxDepth);
        Assert.True(StructuredTextChunker.TryChunk(allowed, StructuredFormat.Json, null, out _));
    }

    [Fact]
    public void Comments_trailing_commas_and_a_byte_order_mark_are_accepted()
    {
        var text = "\uFEFF// settings\n{\n  /* the port */ \"port\": 80,\n  \"hosts\": [\"a\", \"b\",],\n}\n";
        Assert.True(StructuredTextChunker.TryChunk(text, StructuredFormat.Json, null, out var chunks));
        Assert.Equal(text, Assert.Single(chunks).Text);
        Assert.True(StructuredTextChunker.TryChunk("", StructuredFormat.Csv, null, out var empty));
        Assert.Empty(empty);
    }

    [Fact]
    public void Random_input_never_throws_and_is_never_lost()
    {
        string[] pieces = ["{", "}", "[", "]", "\"", "\\", ",", ":", "\n", "\r\n", "\t", " ", "a", "1", "true", "//", "/*", "*/", "\"k\":", "🙂", "\uD800", "x,y", "\"\""];
        var random = new Random(11);
        for (var round = 0; round < 3000; round++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 400)).Select(_ => pieces[random.Next(pieces.Length)]));
            foreach (var format in new[] { StructuredFormat.Json, StructuredFormat.JsonLines, StructuredFormat.Csv, StructuredFormat.Tsv })
            {
                var chunks = StructuredTextChunker.Chunk(text, format, Small);
                Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
            }
        }
    }

    [Fact]
    public void A_document_of_the_buffer_size_costs_linear_time_and_bounded_memory()
    {
        // The largest text the pipeline gives the chunker by default (1 MiB), as values that are as small as possible.
        var flat = "[" + string.Join(',', Enumerable.Range(0, 150_000)) + "]";
        var rows = "a,b\n" + string.Concat(Enumerable.Repeat("1,2\n", 250_000));
        foreach (var (text, format) in new[] { (flat, StructuredFormat.Json), (rows, StructuredFormat.Csv) })
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.True(StructuredTextChunker.TryChunk(text, format, null, out var chunks));
            watch.Stop();
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            TestContext.Current.SendDiagnosticMessage($"{format}: {text.Length:N0} characters, {chunks.Count:N0} passages, {watch.ElapsedMilliseconds} ms, {allocated / 1_000_000} MB allocated");
            Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
            Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
            Assert.InRange(allocated, 0, 200L * text.Length);
        }
    }

    [Theory]
    [InlineData("data.json", StructuredFormat.Json)]
    [InlineData("conf/settings.JSONC", StructuredFormat.Json)]
    [InlineData("events.jsonl", StructuredFormat.JsonLines)]
    [InlineData("events.ndjson", StructuredFormat.JsonLines)]
    [InlineData("rows.csv", StructuredFormat.Csv)]
    [InlineData("rows.tsv", StructuredFormat.Tsv)]
    [InlineData("notes.txt", StructuredFormat.None)]
    [InlineData("json", StructuredFormat.None)]
    public void The_format_follows_the_file_name(string name, StructuredFormat format) =>
        Assert.Equal(format, StructuredTextChunker.FormatOfFileName(name));

    [Theory]
    [InlineData("json", StructuredFormat.Json)]
    [InlineData("CSV", StructuredFormat.Csv)]
    [InlineData("ndjson", StructuredFormat.JsonLines)]
    [InlineData("table", StructuredFormat.None)]
    [InlineData(null, StructuredFormat.None)]
    public void The_format_follows_the_kind(string? kind, StructuredFormat format) =>
        Assert.Equal(format, StructuredTextChunker.FormatOfKind(kind));

    [Fact]
    public void The_default_options_leave_structured_records_off() => Assert.False(ChunkerOptions.Default.StructuredRecords);

    private static string Path(DocumentChunk chunk) => chunk.HeadingPath is { } path ? string.Join(" > ", path) : "";
}
