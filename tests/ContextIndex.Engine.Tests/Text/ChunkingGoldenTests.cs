// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Tests.Text;

/// <summary>
/// The default chunking equals the one of ContextIndex (design 6): <c>chunking-golden.json</c> holds texts in several scripts and formats
/// and the chunks ContextIndex made of them. A changed result needs a new <see cref="Events.EngineFormat"/>.
/// </summary>
public sealed class ChunkingGoldenTests
{
    private static readonly GoldenFile Golden = Load();

    public static TheoryData<string, int> Cases() => [.. Golden.Cases.Select(c => (c.Name, c.Target))];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Chunks_are_the_ones_of_ContextIndex(string name, int target)
    {
        var expected = Golden.Cases.Single(c => c.Name == name && c.Target == target);
        var text = Golden.Cases.First(c => c.Name == name).Text!;
        var options = new ChunkerOptions { TargetCharacters = expected.Target, MaxCharacters = expected.Max };

        var chunks = TextChunker.Chunk(text, [.. expected.Headings.Select(h => new TextHeading(h.Line, h.Level, h.Title))], options);
        AssertSame(expected.Chunks, chunks);

        var chunker = new StreamingTextChunker(LineClassifiers.ForFileName(expected.File), options);
        AssertSame(expected.Streamed, [.. chunker.Read(new StringReader(text))]);
        Assert.Equal(ContentHash.Compute(text), chunker.ContentHash);
    }

    private static void AssertSame(GoldenChunk[] expected, IReadOnlyList<DocumentChunk> chunks)
    {
        Assert.Equal(
            expected.Select((c, i) => (i, c.Lines[0], c.Lines[1], c.Heading, c.Hash)),
            chunks.Select(c => (c.Ordinal, c.Lines!.Value.Start, c.Lines.Value.End, Heading(c), c.TextHash)));

        static string? Heading(DocumentChunk chunk) => chunk.HeadingPath is { } path ? string.Join(" > ", path) : null;
    }

    private static GoldenFile Load()
    {
        using var stream = typeof(ChunkingGoldenTests).Assembly.GetManifestResourceStream("chunking-golden.json")!;
        return JsonSerializer.Deserialize<GoldenFile>(stream, JsonSerializerOptions.Web)!;
    }

    private sealed record GoldenFile(GoldenCase[] Cases);

    private sealed record GoldenCase(
        string Name, string File, string? Text, int Target, int Max, GoldenHeading[] Headings, GoldenChunk[] Chunks, GoldenChunk[] Streamed);

    private sealed record GoldenHeading(int Line, int Level, string Title);

    private sealed record GoldenChunk(int[] Lines, string? Heading, string Hash);
}
