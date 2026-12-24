// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text.Json;
using ContextIndex.Engine.Text;
using static ContextIndex.Engine.Tests.Text.StructuredSamples;
using JsonValueKind = System.Text.Json.JsonValueKind;

namespace ContextIndex.Engine.Tests.Text;

/// <summary>
/// <see cref="StructuredTextChunker.TryChunkJson"/>: the pointers of a passage name the elements it holds. A resolver of its own (RFC 6901
/// over <see cref="JsonDocument"/>) follows them in the document, so the tests do not trust the code that writes them.
/// </summary>
public sealed class StructuredPointerTests
{
    private static readonly ChunkerOptions Small = new() { TargetCharacters = 400, MaxCharacters = 800 };

    [Fact]
    public void Every_pointer_leads_to_the_elements_of_its_passage()
    {
        foreach (var options in new[] { ChunkerOptions.Default, Small })
        {
            var nested = NestedJson(300, 200);
            Assert.Empty(Mistakes(Parse(nested), Read(nested, StructuredFormat.Json, options), options));
            var matrix = Matrix(12, 60);
            Assert.Empty(Mistakes(Parse(matrix), Read(matrix, StructuredFormat.Json, options), options));
            var (lines, records) = JsonLines(500);
            Assert.Empty(Mistakes(Parse("[" + string.Join(',', records) + "]"), Read(lines, StructuredFormat.JsonLines, options), options));
        }
    }

    /// <summary>The check above is worth something only when it fails for wrong pointers: each mistake is made on purpose.</summary>
    [Fact]
    public void Wrong_pointers_are_found_by_the_check()
    {
        var text = $"{{\"a/b\": {{\"m~n\": {Matrix(6, 60)}}}}}";
        var document = Parse(text);
        var passages = Read(text, StructuredFormat.Json, Small);
        Assert.Empty(Mistakes(document, passages, Small));
        Assert.True(passages.Count > 5);

        // The pointers of the neighbour.
        Assert.NotEmpty(Mistakes(document, [.. passages.Zip(passages.Skip(1), (one, next) => one with
        {
            Pointer = next.Pointer, FirstPointer = next.FirstPointer, LastPointer = next.LastPointer,
        })], Small));
        // Names without the escapes of a pointer, and escapes in the wrong order ("/" to "~1" to "~01").
        Assert.NotEmpty(Mistakes(document, Change(pointer => pointer.Replace("~1", "/", StringComparison.Ordinal)), Small));
        Assert.NotEmpty(Mistakes(document, Change(pointer => pointer.Replace("~1", "~01", StringComparison.Ordinal)), Small));
        Assert.NotEmpty(Mistakes(document, Change(pointer => pointer.Replace("~0", "~", StringComparison.Ordinal)), Small));
        // Indices from 1.
        Assert.NotEmpty(Mistakes(document, Change(pointer => string.Join('/', pointer.Split('/')
            .Select(part => int.TryParse(part, CultureInfo.InvariantCulture, out var index) ? (index + 1).ToString(CultureInfo.InvariantCulture) : part))), Small));
        // An element that contains the records but is not the smallest one.
        Assert.NotEmpty(Mistakes(document, [.. passages.Select(passage => passage with { Pointer = "" })], Small));

        IReadOnlyList<JsonPassage> Change(Func<string, string> change) => [.. passages.Select(passage => passage with
        {
            Pointer = change(passage.Pointer), FirstPointer = change(passage.FirstPointer), LastPointer = change(passage.LastPointer),
        })];
    }

    [Fact]
    public void Nested_arrays_are_named_by_all_their_indices()
    {
        // Rows of 60 cells of about 14 characters are larger than a passage and cut; the rows of 3 cells are merged.
        var text = "{\"grid\": [" + string.Join(",\n", Matrix(2, 60), Matrix(30, 3)) + "]}";
        var passages = Read(text, StructuredFormat.Json, Small);

        Assert.Empty(Mistakes(Parse(text), passages, Small));
        var cells = passages.Where(passage => passage.Pointer == "/grid/0/1").ToList();
        Assert.NotEmpty(cells);
        Assert.All(cells, passage => Assert.Matches("^/grid/0/1/[0-9]+$", passage.FirstPointer));
        Assert.Contains(passages, passage => passage.Pointer == "/grid/1" && passage.FirstPointer != passage.LastPointer);
        Assert.Equal("/grid/0/0/0", passages[0].FirstPointer);
        Assert.Equal("/grid/1/29", passages[^1].LastPointer);
    }

    [Theory]
    [InlineData("a/b", "a~1b")]
    [InlineData("m~n", "m~0n")]
    [InlineData("~1", "~01")]
    [InlineData("~0/", "~00~1")]
    [InlineData("", "")]
    [InlineData(" spaces ", " spaces ")]
    [InlineData("0", "0")]
    [InlineData("[3]", "[3]")]
    [InlineData("Größe", "Größe")]
    [InlineData("مفتاح", "مفتاح")]
    [InlineData("鍵🙂", "鍵🙂")]
    [InlineData("e\\u0301", "e\u0301")]
    [InlineData("\\u00fc\\/\\u007e", "ü~1~0")]
    [InlineData("\\ud83d\\uDE42", "🙂")]
    [InlineData("q\\\"b\\\\s\\b\\f\\n\\r\\t", "q\"b\\s\b\f\n\r\t")]
    [InlineData("\\\\u0041", "\\u0041")]
    public void A_member_name_is_written_as_the_standard_says(string written, string token)
    {
        var text = $"{{\"first\": 1, \"{written}\": {{\"in\": {Cells(0, 100)}}}}}";
        var passages = Read(text, StructuredFormat.Json, Small);

        Assert.Empty(Mistakes(Parse(text), passages, Small));
        Assert.Equal($"/{token}/in/99", passages[^1].LastPointer);
        Assert.Equal($"/{token}/in", passages[^1].Pointer);
    }

    [Fact]
    public void The_examples_of_the_standard_get_its_pointers()
    {
        // RFC 6901, section 5, with values that are too long for one passage together.
        string[] names = ["foo", "", "a/b", "c%d", "e^f", "g|h", "i\\\\j", "k\\\"l", " ", "m~n"];
        string[] expected = ["/foo", "/", "/a~1b", "/c%d", "/e^f", "/g|h", "/i\\j", "/k\"l", "/ ", "/m~0n"];
        var text = "{" + string.Join(',', names.Select((name, i) => $"\"{name}\": \"{i}{new string('x', 700)}\"")) + "}";

        var passages = Read(text, StructuredFormat.Json, Small);

        Assert.Equal(expected, passages.Select(passage => passage.Pointer));
        Assert.All(passages, passage => Assert.Equal((passage.Pointer, passage.Pointer), (passage.FirstPointer, passage.LastPointer)));
        Assert.Empty(Mistakes(Parse(text), passages, Small));
    }

    [Fact]
    public void Names_that_begin_alike_are_not_confused()
    {
        // The heading path cuts a name after 80 characters; a pointer must not.
        var start = new string('k', 100);
        var text = $"{{\"{start}1\": {Cells(0, 8)}, \"{start}2\": {Cells(8, 8)}, \"end\": \"{new string('x', 700)}\"}}";
        var passages = Read(text, StructuredFormat.Json, Small);

        Assert.Equal(("", $"/{start}1", $"/{start}2"), (passages[0].Pointer, passages[0].FirstPointer, passages[0].LastPointer));
        Assert.Empty(Mistakes(Parse(text), passages, Small));
    }

    [Fact]
    public void A_document_in_one_passage_is_the_whole_document()
    {
        foreach (var text in new[] { "{\"a\": [1, 2]}", "\"word\"", "\uFEFF// settings\n[1, 2,]\n" })
        {
            var passage = Assert.Single(Read(text, StructuredFormat.Json, null));
            Assert.Equal(("", "", ""), (passage.Pointer, passage.FirstPointer, passage.LastPointer));
        }
    }

    [Fact]
    public void The_parts_of_a_long_value_name_the_value()
    {
        var text = "{\"items\": [{\"title\": \"short\", \"body\": \"" + string.Concat(Enumerable.Range(0, 600).Select(i => $"word{i} ")) + "\"}]}";
        var passages = Read(text, StructuredFormat.Json, Small);

        var parts = passages.Where(passage => passage.Chunk.Text.Contains("word", StringComparison.Ordinal)).ToList();
        Assert.True(parts.Count > 3);
        Assert.All(parts.Skip(1), passage => Assert.Equal(
            ("/items/0/body", "/items/0/body", "/items/0/body"), (passage.Pointer, passage.FirstPointer, passage.LastPointer)));
    }

    [Fact]
    public void Json_lines_pointers_begin_with_the_index_of_the_record()
    {
        var big = $"{{\"user\": \"big\", \"tags\": {Cells(0, 100)}}}";
        var text = "\n{\"user\": \"first\"}\n\n" + big + "\r\n{\"user\": \"last\"}\n";
        foreach (var format in new[] { StructuredFormat.JsonLines, StructuredFormat.Json })
        {
            var passages = Read(text, format, Small);
            Assert.Empty(Mistakes(Parse($"[{{\"user\": \"first\"}},{big},{{\"user\": \"last\"}}]"), passages, Small));
            Assert.Equal("/0", passages[0].FirstPointer);
            Assert.Contains(passages, passage => passage.Pointer == "/1/tags");
            Assert.Equal("/2", passages[^1].LastPointer);
        }
    }

    [Fact]
    public void The_passages_are_those_of_the_chunker_without_pointers()
    {
        foreach (var (text, format) in new[] { (NestedJson(120, 80), StructuredFormat.Json), (JsonLines(300).Text, StructuredFormat.JsonLines) })
        {
            Assert.True(StructuredTextChunker.TryChunk(text, format, Small, out var chunks));
            var passages = Read(text, format, Small);
            Assert.Equal(chunks.Count, passages.Count);
            Assert.All(chunks.Zip(passages), pair =>
            {
                Assert.Equal((pair.First.Ordinal, pair.First.Text, pair.First.Lines), (pair.Second.Chunk.Ordinal, pair.Second.Chunk.Text, pair.Second.Chunk.Lines));
                Assert.Equal(pair.First.HeadingPath, pair.Second.Chunk.HeadingPath);
            });
        }
    }

    [Theory]
    [InlineData("id,name\n1,x\n", StructuredFormat.Csv)]
    [InlineData("id\tname\n1\tx\n", StructuredFormat.Tsv)]
    [InlineData("", StructuredFormat.Csv)]
    [InlineData("{\"a\": 1}", StructuredFormat.None)]
    [InlineData("{\"a\": [1, 2", StructuredFormat.Json)]
    [InlineData("{\"a\": 1}\n{\"b\": \n", StructuredFormat.JsonLines)]
    public void What_is_not_json_has_no_pointers(string text, StructuredFormat format)
    {
        Assert.False(StructuredTextChunker.TryChunkJson(text, format, null, out var passages));
        Assert.Null(passages);
    }

    [Fact]
    public void An_empty_text_has_no_passages() => Assert.Empty(Read("", StructuredFormat.Json, null));

    [Fact]
    public void A_name_with_escapes_json_does_not_know_stays_as_it_is_written()
    {
        // The chunker accepts such texts, so the pointer must not fail either.
        var text = $"{{\"a\\x\\u12\\u+123\\ud83d\": {Cells(0, 100)}}}";
        Assert.Equal("/a\\x\\u12\\u+123\ud83d", Read(text, StructuredFormat.Json, Small)[^1].Pointer);
    }

    [Fact]
    public void A_pointer_above_the_limit_names_the_closest_element_within_it()
    {
        // The parts "/" + name + "/" + index: with two digits the pointer has exactly the largest length.
        var name = new string('n', JsonPassage.MaxPointerLength - 4);
        var text = $"{{\"a\": {{\"{name[2..]}\": {Cells(0, 101)}}}}}";
        var passages = Read(text, StructuredFormat.Json, Small);
        Assert.Equal($"/a/{name[2..]}", passages[^1].Pointer);
        Assert.Contains(passages, passage => passage.LastPointer.Length == JsonPassage.MaxPointerLength);
        // The element with the index 100 has one character too many.
        Assert.Equal($"/a/{name[2..]}", passages[^1].LastPointer);

        // Everything below a name that is too long is named by what is around the name, also when its own part is short.
        text = $"{{\"a\": {{\"{new string('/', JsonPassage.MaxPointerLength)}\": {{\"b\": {Cells(0, 100)}}}}}}}";
        Assert.All(Read(text, StructuredFormat.Json, Small).TakeLast(2), passage => Assert.Equal(
            ("/a", "/a", "/a"), (passage.Pointer, passage.FirstPointer, passage.LastPointer)));
    }

    [Fact]
    public void Random_input_never_throws()
    {
        string[] pieces = ["{", "}", "[", "]", "\"", "\\", ",", ":", "\n", " ", "1", "\"k\":", "\"~/\\u00e9\":", "\"\\u12\":", "[[1,2],{\"a\":3}]", "🙂", "\uD800"];
        var random = new Random(12);
        for (var round = 0; round < 3000; round++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 400)).Select(_ => pieces[random.Next(pieces.Length)]));
            if (round % 2 == 0)
            {
                text = "{\"~\\u12/\": [" + string.Join(',', Enumerable.Repeat("[[1,2],{\"\\ud800\":3}]", random.Next(1, 200))) + "]}";
            }
            if (StructuredTextChunker.TryChunkJson(text, StructuredFormat.Json, Small, out var passages))
            {
                Assert.Equal(text, string.Concat(passages.Select(passage => passage.Chunk.Text)));
            }
        }
    }

    /// <summary>What is wrong with the pointers of <paramref name="passages"/>; empty when they are right. Needs elements with different texts.</summary>
    private static List<string> Mistakes(JsonElement document, IReadOnlyList<JsonPassage> passages, ChunkerOptions options)
    {
        var mistakes = new List<string>();
        foreach (var passage in passages)
        {
            foreach (var pointer in new[] { passage.FirstPointer, passage.LastPointer })
            {
                if (Resolve(document, pointer) is not { } element)
                {
                    mistakes.Add($"{passage.Chunk.Ordinal}: '{pointer}' leads nowhere");
                }
                // An element that fits into a passage is whole in the one that names it; a larger one is cut.
                else if (element.GetRawText() is var raw && raw.Length < options.MaxCharacters / 2 && !passage.Chunk.Text.Contains(raw, StringComparison.Ordinal))
                {
                    mistakes.Add($"{passage.Chunk.Ordinal}: '{pointer}' is not in the passage");
                }
            }
            var first = passage.FirstPointer.Split('/');
            var common = first.Zip(passage.LastPointer.Split('/')).TakeWhile(pair => pair.First == pair.Second).Count();
            if (passage.Pointer != string.Join('/', first[..common]))
            {
                mistakes.Add($"{passage.Chunk.Ordinal}: '{passage.Pointer}' is not the smallest element around '{passage.FirstPointer}' and '{passage.LastPointer}'");
            }
        }
        return mistakes;
    }

    /// <summary>Follows a pointer as RFC 6901 section 4 says: "~1" first, then "~0"; an index has no leading zero.</summary>
    private static JsonElement? Resolve(JsonElement element, string pointer)
    {
        if (pointer.Length > 0 && pointer[0] != '/')
        {
            return null;
        }
        foreach (var part in pointer.Split('/').Skip(1))
        {
            if (part.Replace("~0", "", StringComparison.Ordinal).Replace("~1", "", StringComparison.Ordinal).Contains('~', StringComparison.Ordinal))
            {
                return null;
            }
            var name = part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var member))
            {
                element = member;
            }
            else if (element.ValueKind == JsonValueKind.Array && int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                && index < element.GetArrayLength() && (name == "0" || name[0] != '0'))
            {
                element = element[index];
            }
            else
            {
                return null;
            }
        }
        return element;
    }

    private static IReadOnlyList<JsonPassage> Read(string text, StructuredFormat format, ChunkerOptions? options)
    {
        Assert.True(StructuredTextChunker.TryChunkJson(text, format, options, out var passages));
        Assert.Equal(text, string.Concat(passages.Select(passage => passage.Chunk.Text)));
        return passages;
    }

    private static JsonElement Parse(string text) => JsonDocument.Parse(text).RootElement;

    /// <summary>An array of arrays of strings; every cell is different.</summary>
    private static string Matrix(int rows, int columns) => "[" + string.Join(",\n", Enumerable.Range(0, rows).Select(row => Cells(row * columns, columns))) + "]";

    private static string Cells(int first, int count) => "[" + string.Join(", ", Enumerable.Range(first, count).Select(i => $"\"cell-{i:00000}\"")) + "]";
}
