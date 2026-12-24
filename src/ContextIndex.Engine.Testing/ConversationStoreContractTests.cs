// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Chat;
using Xunit;

namespace ContextIndex.Engine.Testing;

/// <summary>The rules of <see cref="IConversationStore"/>. Derive a class from it for a store of your own.</summary>
public abstract class ConversationStoreContractTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>An empty store.</summary>
    protected abstract IConversationStore CreateStore();

    [Fact]
    public async Task An_unknown_conversation_is_empty()
    {
        var store = CreateStore();
        Assert.Empty(await store.LoadAsync("unknown", 10, Ct));
        await store.AppendAsync("known", new ChatTurn("q", "a"), Ct);
        Assert.Empty(await store.LoadAsync("unknown", 10, Ct));
        Assert.Empty(await store.LoadAsync("KNOWN", 10, Ct));
    }

    [Fact]
    public async Task The_newest_turns_are_loaded_oldest_first()
    {
        var store = CreateStore();
        for (var i = 1; i <= 12; i++)
        {
            await store.AppendAsync("c", new ChatTurn("q" + i, "a" + i), Ct);
        }
        Assert.Equal(["q10", "q11", "q12"], (await store.LoadAsync("c", 3, Ct)).Select(turn => turn.Question));
        Assert.Equal(Enumerable.Range(1, 12).Select(i => "a" + i), (await store.LoadAsync("c", 100, Ct)).Select(turn => turn.Answer));
        Assert.Empty(await store.LoadAsync("c", 0, Ct));
    }

    [Fact]
    public async Task Conversations_do_not_mix()
    {
        var store = CreateStore();
        await store.AppendAsync("a", new ChatTurn("in a", "1"), Ct);
        await store.AppendAsync("b", new ChatTurn("in b", "2"), Ct);
        Assert.Equal("in a", Assert.Single(await store.LoadAsync("a", 10, Ct)).Question);
        Assert.Equal("in b", Assert.Single(await store.LoadAsync("b", 10, Ct)).Question);
    }

    [Fact]
    public async Task A_turn_comes_back_with_its_citations_and_its_time()
    {
        var store = CreateStore();
        var source = new ChatSource(
            "P1",
            new Citation(new PassageRef("notes", Guid.Parse("0f4f3c4e-55a1-4c56-9d1e-3b0a8b7f0a01"), "towers/north.md", 3, "hash"), "markdown")
            {
                Title = "Türme \"Nord\"", HeadingPath = ["Facts", "Size"], Lines = new LineRange(12, 20),
            },
            "The tower is 93 metres high. 塔 🗼")
        {
            StoreId = "main", DocumentId = 7, ChunkId = 70,
        };
        var plain = new ChatSource("P2", new Citation(new PassageRef("notes", Guid.Empty, "b.pdf", 0, "h2"), "pdf") { Page = 4 }, "") { DocumentId = 8, ChunkId = 80 };
        var turn = new ChatTurn("How high?\nReally?", "93 metres [P1, P2]. '); DROP TABLE x; --")
        {
            Citations = [source, plain], FinishedAt = new DateTimeOffset(2026, 12, 24, 10, 30, 0, TimeSpan.Zero).AddTicks(1),
        };
        await store.AppendAsync("c", turn, Ct);

        var loaded = Assert.Single(await store.LoadAsync("c", 1, Ct));
        Assert.Equal((turn.Question, turn.Answer, turn.FinishedAt), (loaded.Question, loaded.Answer, loaded.FinishedAt));
        Assert.Equal(source.Citation.HeadingPath, loaded.Citations[0].Citation.HeadingPath);
        Assert.Null(loaded.Citations[1].Citation.HeadingPath);
        Assert.Equal(turn.Citations.Select(Comparable), loaded.Citations.Select(Comparable));

        // The ids inside the store may be left out, and lists are compared above.
        static ChatSource Comparable(ChatSource value) =>
            value with { DocumentId = 0, ChunkId = 0, Citation = value.Citation with { HeadingPath = null } };
    }

    [Fact]
    public async Task Turns_written_at_the_same_time_all_arrive()
    {
        var store = CreateStore();
        await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(
            async () => await store.AppendAsync("c" + (i % 3), new ChatTurn("q" + i, "a"), Ct), Ct)));
        for (var c = 0; c < 3; c++)
        {
            var questions = (await store.LoadAsync("c" + c, 100, Ct)).Select(turn => turn.Question);
            Assert.Equal(Enumerable.Range(0, 24).Where(i => i % 3 == c).Select(i => "q" + i).Order(), questions.Order());
        }
    }
}
