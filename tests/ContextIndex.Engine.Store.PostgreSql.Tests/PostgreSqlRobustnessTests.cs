// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>Text of strangers on its way to the server. These parts need no server.</summary>
[Collection(nameof(Robustness))]
public sealed class PostgreSqlRobustnessTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData("a")]
    [InlineData("a ")]
    [InlineData("\0")]
    [InlineData("\uD800")]
    [InlineData("\uDC00\uD800")]
    [InlineData("\uFFFF")]
    [InlineData("\u0301")]
    [InlineData("' : \\ ")]
    [InlineData("\u001B0")]
    public async Task Text_of_any_shape_becomes_valid_values(string piece)
    {
        var text = HostileInput.Repeat(piece, 5_000_000);
        var name = string.Concat(piece.Select(c => char.IsAsciiLetterOrDigit(c) ? c.ToString() : $"[{(int)c:X4}]"));
        var result = await HostileInput.MeasureAsync($"postgresql, 5 million characters of '{name}'", _ =>
        {
            var encoded = Sql.Encode(text);
            Assert.False(encoded.Contains('\0'));
            Assert.Equal(text, Sql.Decode(encoded));
            var words = FullText.Words(text);
            var vector = FullText.Vector(words, new Dictionary<string, string>());
            // The server refuses a tsvector above 1 MB; the literal has the numbers as text.
            Assert.InRange(vector.Length, 0, 8_000_000);
            Assert.DoesNotContain('\0', vector);
            return Task.CompletedTask;
        }, Limit);
        Assert.Null(result.Failure);
    }

    [Fact]
    public async Task Countless_different_words_stay_below_the_limit_of_the_server()
    {
        var text = string.Join(' ', Enumerable.Range(0, 800_000).Select(i => "w" + i));
        var result = await HostileInput.MeasureAsync("postgresql, 800 000 different words", _ =>
        {
            Assert.InRange(FullText.Vector(FullText.Words(text), new Dictionary<string, string>()).Length, 1, 2_000_000);
            return Task.CompletedTask;
        }, Limit);
        Assert.Null(result.Failure);
    }

    /// <summary>Rows that something else than the engine changed. These tests need a server.</summary>
    [Theory]
    [InlineData("UPDATE {0}.documents_2 SET attributes = 'no json'")]
    [InlineData("UPDATE {0}.documents_2 SET attributes = '[1]'")]
    [InlineData("UPDATE {0}.chunks_2 SET heading_path = '{{'")]
    [InlineData("UPDATE {0}.run_journal_1 SET state = 'Nonsense'")]
    [InlineData("UPDATE {0}.run_journal_1 SET counts = '{{'")]
    [InlineData("UPDATE {0}.run_journal_1 SET stages = 'x'")]
    [InlineData("UPDATE {0}.run_journal_1 SET started_ticks = -1")]
    public async Task Wrong_values_in_the_rows_fail_with_a_code(string sql)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = new PostgreSqlStoreFactory();
        await using var store = factory.Create("values");
        await store.OpenAsync(cancellationToken: cancellationToken);
        await store.UpsertDocumentsAsync(
            [
                new IndexDocument
                {
                    CollectionId = "c", SourceId = Guid.NewGuid(), Key = "k", Kind = DocumentKind.Text, ContentHash = ContentHash.Compute("text"),
                    Attributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["a"] = "b" },
                    Chunks = [new DocumentChunk(0, "text") { HeadingPath = ["One"] }],
                },
            ],
            cancellationToken);
        var schema = factory.SchemaOf("values");
        var journal = new PostgreSqlRunJournal(PostgreSqlTestServer.DataSource, schema);
        await journal.StartAsync(new IndexRun { Id = Guid.NewGuid(), CollectionId = "c", StartedAt = DateTimeOffset.UtcNow }, cancellationToken);
        var document = Assert.Single((await store.ListDocumentsAsync(new DocumentListQuery("c"), cancellationToken)).Items);

        await PostgreSqlStoreFactory.ExecuteAsync(string.Format(CultureInfo.InvariantCulture, sql, schema), cancellationToken);

        var failure = await Assert.ThrowsAsync<StoreFailureException>(async () =>
        {
            await store.ListDocumentsAsync(new DocumentListQuery("c"), cancellationToken);
            await store.GetDocumentChunkPageAsync(document.Id, 0, 10, cancellationToken);
            await journal.ListAsync(new RunListQuery(), cancellationToken);
        });
        Assert.Equal(EngineMessageCodes.StoreDamaged, failure.ErrorCode);
    }
}
