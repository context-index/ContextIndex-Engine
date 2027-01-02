// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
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
            Citations = [source, plain],
            FinishedAt = new DateTimeOffset(2026, 12, 24, 10, 30, 0, TimeSpan.Zero).AddTicks(1),
            Reasoning = "The question asks for a height in metres.",
            ReasoningTime = TimeSpan.FromMilliseconds(842),
        };
        await store.AppendAsync("c", turn, Ct);

        var loaded = Assert.Single(await store.LoadAsync("c", 1, Ct));
        Assert.Equal(
            (turn.Question, turn.Answer, turn.FinishedAt, turn.Reasoning, turn.ReasoningTime),
            (loaded.Question, loaded.Answer, loaded.FinishedAt, loaded.Reasoning, loaded.ReasoningTime));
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

/// <summary>
/// The rules of <see cref="IManagedConversationStore"/>, and those of <see cref="IConversationStore"/> with them. Derive a class from it for a
/// store of your own.
/// </summary>
public abstract class ManagedConversationStoreContractTests : ConversationStoreContractTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset At(int minute) => new(2026, 12, 24, 10, minute, 0, TimeSpan.Zero);

    /// <summary>An empty store.</summary>
    protected abstract IManagedConversationStore CreateManagedStore();

    /// <inheritdoc/>
    protected sealed override IConversationStore CreateStore() => CreateManagedStore();

    private static async Task AppendAsync(IConversationStore store, string id, int minute) =>
        await store.AppendAsync(id, new ChatTurn("q", "a") { FinishedAt = At(minute) }, Ct);

    [Fact]
    public async Task An_empty_store_has_nothing_to_list_count_or_delete()
    {
        var store = CreateManagedStore();
        Assert.Empty(await store.ListPageAsync(10, cancellationToken: Ct));
        Assert.Equal(0, await store.CountAsync(Ct));
        Assert.False(await store.ExistsAsync("c", Ct));
        Assert.False(await store.DeleteAsync("c", Ct));
        Assert.Equal(0, await store.DeleteOlderThanAsync(DateTimeOffset.MaxValue, Ct));
        Assert.Equal(0, await store.DeleteAllAsync(Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await store.ListPageAsync(0, cancellationToken: Ct));
    }

    [Fact]
    public async Task Pages_list_every_conversation_once_with_the_newest_answer_first()
    {
        var store = CreateManagedStore();
        await AppendAsync(store, "old", 1);
        await AppendAsync(store, "tie-b", 2);
        await AppendAsync(store, "tie-a", 2);
        await AppendAsync(store, "tie-c", 2);
        await AppendAsync(store, "old", 3);
        await AppendAsync(store, "oldest", 0);

        ConversationSummary[] expected =
            [new("old", 2, At(3)), new("tie-a", 1, At(2)), new("tie-b", 1, At(2)), new("tie-c", 1, At(2)), new("oldest", 1, At(0))];
        Assert.Equal(expected, await store.ListPageAsync(100, cancellationToken: Ct));
        for (var size = 1; size <= expected.Length; size++)
        {
            var walked = new List<ConversationSummary>();
            while (await store.ListPageAsync(size, walked.LastOrDefault(), Ct) is { Count: > 0 } page)
            {
                Assert.True(page.Count <= size);
                walked.AddRange(page);
                Assert.True(walked.Count <= expected.Length);
            }
            Assert.Equal(expected, walked);
        }
    }

    [Fact]
    public async Task A_page_continues_although_its_last_conversation_was_deleted_or_answered_again()
    {
        var store = CreateManagedStore();
        for (var i = 1; i <= 4; i++)
        {
            await AppendAsync(store, "c" + i, i);
        }
        var first = await store.ListPageAsync(2, cancellationToken: Ct);
        Assert.Equal(["c4", "c3"], first.Select(conversation => conversation.Id));
        Assert.True(await store.DeleteAsync("c3", Ct));
        Assert.Equal(["c2", "c1"], (await store.ListPageAsync(2, first[^1], Ct)).Select(conversation => conversation.Id));
        await AppendAsync(store, "c4", 9);
        Assert.Equal(["c2", "c1"], (await store.ListPageAsync(2, first[^1], Ct)).Select(conversation => conversation.Id));
    }

    [Fact]
    public async Task Conversations_are_counted_and_deleted_one_by_one()
    {
        var store = CreateManagedStore();
        await AppendAsync(store, "a", 1);
        await AppendAsync(store, "a", 2);
        await AppendAsync(store, "b", 3);
        Assert.Equal(2, await store.CountAsync(Ct));
        Assert.True(await store.ExistsAsync("a", Ct));
        Assert.False(await store.ExistsAsync("A", Ct));

        Assert.True(await store.DeleteAsync("a", Ct));
        Assert.False(await store.DeleteAsync("a", Ct));
        Assert.False(await store.ExistsAsync("a", Ct));
        Assert.Empty(await store.LoadAsync("a", 10, Ct));
        Assert.Equal(1, await store.CountAsync(Ct));
        Assert.Single(await store.LoadAsync("b", 10, Ct));

        await AppendAsync(store, "a", 4);
        Assert.Single(await store.LoadAsync("a", 10, Ct));
        Assert.Equal(2, await store.DeleteAllAsync(Ct));
        Assert.Equal(0, await store.CountAsync(Ct));
    }

    [Fact]
    public async Task A_delete_by_age_takes_whole_conversations_by_their_newest_answer()
    {
        var store = CreateManagedStore();
        await AppendAsync(store, "old", 1);
        await AppendAsync(store, "old", 2);
        await AppendAsync(store, "still used", 1);
        await AppendAsync(store, "still used", 9);
        await AppendAsync(store, "at the cutoff", 5);
        await store.AppendAsync("without a time", new ChatTurn("q", "a"), Ct);

        // The same moment with another offset: only the moment counts.
        Assert.Equal(3, await store.DeleteOlderThanAsync(At(5).ToOffset(TimeSpan.FromHours(3)), Ct));
        Assert.Equal(["still used", "at the cutoff"], (await store.ListPageAsync(10, cancellationToken: Ct)).Select(conversation => conversation.Id));
        Assert.Equal(2, (await store.LoadAsync("still used", 10, Ct)).Count);
        Assert.Equal(0, await store.DeleteOlderThanAsync(At(5), Ct));
    }
}
