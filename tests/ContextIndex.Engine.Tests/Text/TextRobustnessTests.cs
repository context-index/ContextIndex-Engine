// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Tests.Text;

/// <summary>Text files of strangers without an analyzer: decoding, cutting into passages and a whole run.</summary>
[Collection(nameof(Robustness))]
public sealed class TextRobustnessTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    private static readonly string[] Names = ["a.txt", "a.md", "a.cs", "a.yaml", "a.csv", "a.xml", "a.json", "a.log"];

    public static TheoryData<string> FileNames => [.. Names];

    [Theory]
    [MemberData(nameof(FileNames))]
    public async Task Lines_of_any_shape_cost_linear_time(string name)
    {
        string[] pieces =
        [
            "a", " ", "\t", "<a id id  ", "<a id =", "\"", "'", "a:", "public ", "public static class ", "#", "`", "\r", "\n", "\n\n", "\0", "\uD800", "\u0301", "- ", "---\n", "# a\n",
            "2026-01-01 00:00", "<a>\n", " <b id=\"x\">\n", "a,b\n", "a: b\n", new string(' ', 4000) + "x\n", "<a " + new string(' ', 4000) + "\n", "<a" + string.Concat(Enumerable.Repeat(" id ", 1000)) + "\n",
        ];
        foreach (var piece in pieces)
        {
            var text = HostileInput.Repeat(piece, 4_000_000);
            foreach (var split in new[] { false, true })
            {
                var result = await HostileInput.MeasureAsync(
                    $"text {name}, 4 MB of '{Show(piece)}'{(split ? ", long lines split" : "")}", token =>
                    {
                        var chunker = new StreamingTextChunker(LineClassifiers.ForFileName(name), new ChunkerOptions { SplitLongLines = split });
                        long length = 0;
                        foreach (var chunk in chunker.Read(new StringReader(text), token))
                        {
                            length += chunk.Text.Length;
                        }
                        Assert.Equal(text.Length, length);
                        return Task.CompletedTask;
                    }, Limit);
                Assert.Null(result.Failure);
                Assert.InRange(result.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(30));
            }
        }
    }

    [Fact]
    public Task Any_bytes_can_be_decoded() => HostileInput.ReadAllAsync(
        "text, decoder",
        new[] { "plain text", "\uFEFFtext with a mark", "\u00E4\u0639\U0001F600" }
            .SelectMany(text => new[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32 }.Select(encoding => encoding.GetBytes(text)))
            .SelectMany(bytes => HostileInput.Damaged(bytes, HostileInput.Rounds(100))),
        (bytes, _) =>
        {
            TextDecoder.Decode(bytes);
            TextDecoder.Sniff(bytes);
            return Task.CompletedTask;
        },
        _ => false, Limit);

    /// <summary>Small and large files (read in memory and as a stream) of every kind of damage: the run completes.</summary>
    [Fact]
    public async Task A_run_over_damaged_files_completes()
    {
        var root = Directory.CreateTempSubdirectory("contextindex-engine-robust-").FullName;
        try
        {
            var number = 0;
            foreach (var name in Names)
            {
                foreach (var (_, bytes) in HostileInput.Damaged(Encoding.UTF8.GetBytes("# Title\n\nkey: value\n<a>\n\u00E4\n"), 10))
                {
                    await File.WriteAllBytesAsync(Path.Combine(root, $"{number++}{Path.GetExtension(name)}"), bytes);
                }
                foreach (var tail in new byte[][] { [0xC3], [0], [0xFF, 0xD8] })
                {
                    await File.WriteAllBytesAsync(
                        Path.Combine(root, $"{number++}{Path.GetExtension(name)}"), [.. Encoding.UTF8.GetBytes(HostileInput.Repeat("text ", 1_500_000)), .. tail]);
                }
            }
            await using var engine = await EngineBuilder.Create().UseStore(new InMemoryStoreFactory().Create("main")).OpenAsync(TestContext.Current.CancellationToken);
            engine.SetCollection(new CollectionSpec("c", [FileSource.Create(Guid.NewGuid(), root, ScanPolicy.Documents)]));
            var result = await HostileInput.MeasureAsync($"engine, a run over {number} damaged files", async token =>
            {
                var run = await engine.SyncAsync("c", cancellationToken: token);
                Assert.Null(run.Exception);
                Assert.Equal(IndexRunState.Completed, run.Run.State);
                await engine.SearchAsync(new SearchQuery("text", ["c"], SearchMode.Keyword), token);
            }, Limit);
            Assert.Null(result.Failure);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("a")]
    [InlineData(" ")]
    [InlineData("a ")]
    [InlineData("\"")]
    [InlineData("\0")]
    [InlineData("\uD800")]
    [InlineData("* OR (")]
    public async Task A_query_of_any_shape_is_answered_or_refused(string piece)
    {
        await using var engine = await EngineBuilder.Create().UseStore(new InMemoryStoreFactory().Create("main")).OpenAsync(TestContext.Current.CancellationToken);
        var query = HostileInput.Repeat(piece, 1_000_000);
        var result = await HostileInput.MeasureAsync($"engine, a query of 1 MB of '{Show(piece)}'", async token =>
            await engine.SearchAsync(new SearchQuery(query, ["c"], SearchMode.Keyword), token), Limit);
        Assert.True(result.Failure is null or ArgumentException or IEngineMessageException, result.Failure?.ToString());
    }

    private static string Show(string piece)
    {
        var text = piece.Replace("\0", "NUL", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal);
        return text.Length <= 30 ? text : text[..10] + "..." + text.Length;
    }
}
