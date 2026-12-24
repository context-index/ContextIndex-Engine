// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>Embedding the pending passages of a collection, and the guard against mixed models.</summary>
public sealed class CollectionEmbedderTests : StoreTestBase<InMemoryStoreFactory>
{
    private static VectorSpace Space(string model = "m", int dimensions = 2) =>
        new(model, "1", dimensions, EmbeddingPooling.Mean, EmbeddingNormalization.L2);

    /// <summary>Gives every text the same vector; a text "bad" fails.</summary>
    private sealed class FakeProvider(VectorSpace space) : IEmbeddingProvider
    {
        public VectorSpace Space => space;

        public int MaxInputTokens => 512;

        public int PreferredBatchSize { get; init; } = 2;

        public List<string[]> Calls { get; } = [];

        public Action<int>? BeforeCall { get; init; }

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
            IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken)
        {
            BeforeCall?.Invoke(Calls.Count);
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add([.. inputs]);
            return ValueTask.FromResult<IReadOnlyList<EmbeddingResult>>(
            [
                .. inputs.Select(input => input == "bad"
                    ? EmbeddingResult.Failure(new EngineMessage(EngineMessageCodes.EmbeddingTextFailed))
                    : EmbeddingResult.Success(new float[] { 1, 0 }, 3)),
            ]);
        }
    }

    private static async Task<long> PendingAsync(IndexStoreBase store, VectorSpace space) =>
        (await store.GetPendingEmbeddingsPageAsync(CollectionA, space.Id, null, 1_000, Ct)).Items.Count;

    [Fact]
    public async Task Every_pending_passage_gets_a_vector_and_a_second_run_has_nothing_to_do()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["one", "two", "three"]), Doc("b", ["four", "five"]), Doc("c", ["other"], CollectionB));
        var events = new RecordingEventSink();
        var provider = new FakeProvider(Space());
        var embedder = new CollectionEmbedder(store, provider, new CollectionEmbedderOptions { Events = events });

        var run = await embedder.RunAsync(CollectionA, cancellationToken: Ct);

        Assert.Equal((5L, 0L, 15L), (run.Embedded, run.Failed, run.Tokens));
        Assert.Equal(0, await PendingAsync(store, Space()));
        Assert.All(provider.Calls, call => Assert.InRange(call.Length, 1, 2));
        Assert.Equal(5, Assert.Single(events.OfType<StageMeasured>()).Count);

        Assert.Equal(0, (await embedder.RunAsync(CollectionA, cancellationToken: Ct)).Embedded);
        Assert.Single(events.Events);
    }

    [Fact]
    public async Task A_failed_passage_stays_pending_and_does_not_stop_the_run()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["one", "bad", "bad", "two"]));
        var run = await new CollectionEmbedder(store, new FakeProvider(Space())).RunAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal((2L, 2L), (run.Embedded, run.Failed));
        Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, run.FirstError!.Code);
        Assert.Equal(2, await PendingAsync(store, Space()));
    }

    [Fact]
    public async Task A_cancelled_run_keeps_the_finished_pages()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["1", "2", "3", "4", "5"]));
        using var cancel = new CancellationTokenSource();
        var provider = new FakeProvider(Space()) { BeforeCall = call => { if (call == 1) { cancel.Cancel(); } } };
        var events = new RecordingEventSink();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new CollectionEmbedder(store, provider, new CollectionEmbedderOptions { Events = events }).RunAsync(CollectionA, cancellationToken: cancel.Token));
        Assert.Equal(3, await PendingAsync(store, Space()));
        Assert.Equal(2, Assert.Single(events.OfType<StageMeasured>()).Count);
        Assert.Equal(3, (await new CollectionEmbedder(store, new FakeProvider(Space())).RunAsync(CollectionA, cancellationToken: Ct)).Embedded);
    }

    [Fact]
    public async Task Another_model_is_refused_until_the_host_allows_the_change()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "one"));
        await new CollectionEmbedder(store, new FakeProvider(Space("old"))).RunAsync(CollectionA, cancellationToken: Ct);
        var other = new FakeProvider(Space("new"));

        var exception = await Assert.ThrowsAsync<EmbeddingException>(() =>
            new CollectionEmbedder(store, other).RunAsync(CollectionA, cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.VectorSpaceMismatch, exception.ErrorCode);
        Assert.Empty(other.Calls);

        var run = await new CollectionEmbedder(store, other, new CollectionEmbedderOptions { AllowSpaceChange = true })
            .RunAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal(1, run.Embedded);
        Assert.Equal(Space("new").Id, await VectorSpaceGuard.ReadAsync(store, CollectionA, Ct));
        await VectorSpaceGuard.CheckAsync(store, CollectionB, Space("any"), Ct);
    }

    [Fact]
    public async Task The_space_an_application_knows_is_recorded_once_and_never_in_place_of_another_one()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "alpha"));

        Assert.True(await VectorSpaceGuard.ImportAsync(store, CollectionA, Space("old"), Ct));
        Assert.False(await VectorSpaceGuard.ImportAsync(store, CollectionA, Space("old"), Ct));
        var failure = await Assert.ThrowsAsync<EmbeddingException>(async () => await VectorSpaceGuard.ImportAsync(store, CollectionA, Space("new"), Ct));

        Assert.Equal(EngineMessageCodes.VectorSpaceMismatch, failure.ErrorCode);
        Assert.Equal(Space("old").Id, await VectorSpaceGuard.ReadAsync(store, CollectionA, Ct));
        Assert.Null(await VectorSpaceGuard.ReadAsync(store, CollectionB, Ct));
        // The guard works as if the engine had made the vectors: another model is refused.
        await Assert.ThrowsAsync<EmbeddingException>(
            () => new CollectionEmbedder(store, new FakeProvider(Space("new"))).RunAsync(CollectionA, cancellationToken: Ct));
    }

    [Fact]
    public async Task A_search_with_another_model_says_so_and_still_answers_by_words()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "alpha"));
        await new CollectionEmbedder(store, new FakeProvider(Space("old"))).RunAsync(CollectionA, cancellationToken: Ct);
        using var searcher = new HybridSearcher(store, new HybridSearchOptions { EmbedderFor = _ => new FakeProvider(Space("new")).ToQueryEmbedder() });
        var result = await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA]), Ct);
        Assert.Single(result.Hits);
        Assert.Equal(SearchMode.Keyword, result.ModeUsed);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(EngineMessageCodes.SemanticSearchFailed, warning.Code);
        Assert.Equal(EngineMessageCodes.VectorSpaceMismatch, warning.Args["Error"]);
    }

    [Fact]
    public async Task A_query_the_model_cannot_embed_becomes_a_warning()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "bad"));
        using var searcher = new HybridSearcher(store, new HybridSearchOptions { EmbedderFor = _ => new FakeProvider(Space()).ToQueryEmbedder() });
        var result = await searcher.SearchAsync(new SearchQuery("bad", [CollectionA]), Ct);
        Assert.Single(result.Hits);
        Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, Assert.Single(result.Warnings).Args["Error"]);
    }

    [Fact]
    public async Task A_provider_that_breaks_its_contract_stores_nothing()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "one"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new CollectionEmbedder(store, new FakeProvider(Space(dimensions: 3))).RunAsync(CollectionA, cancellationToken: Ct));
        Assert.Equal(1, await PendingAsync(store, Space(dimensions: 3)));
    }

    [Theory]
    [InlineData("دليل الشحن", new[] { "الطلبات", "مواعيد التسليم" }, "تُشحن الطلبات بعد الدفع.", "دليل الشحن > الطلبات > مواعيد التسليم\nتُشحن الطلبات بعد الدفع.")]
    [InlineData("Versandhandbuch", new[] { "Größen & Maße" }, "Bis 30 kg.", "Versandhandbuch > Größen & Maße\nBis 30 kg.")]
    [InlineData(" Guide ", new[] { "Guide" }, "text", "Guide\ntext")]
    [InlineData("Guide", new[] { "Guide", "Orders" }, "text", "Guide > Guide > Orders\ntext")]
    [InlineData(null, new[] { "Orders", " " }, "text", "Orders\ntext")]
    [InlineData("Guide", null, "text", "Guide\ntext")]
    [InlineData(" ", new string[0], " text", " text")]
    public async Task Title_headings_and_passage_are_embedded_together(string? title, string[]? headings, string text, string expected)
    {
        Assert.Equal(expected, EmbeddingText.Compose(title, headings, text));

        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a") with { Title = title, Chunks = [new DocumentChunk(0, text) { HeadingPath = headings }] });
        var provider = new FakeProvider(Space());
        await new CollectionEmbedder(store, provider).RunAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal([expected], Assert.Single(provider.Calls));
    }

    [Fact]
    public void A_long_text_is_cut_between_characters()
    {
        Assert.Equal(EmbeddingText.MaxLength, EmbeddingText.Compose("t", null, new string('x', 5_000)).Length);
        var cut = EmbeddingText.Compose(null, null, new string('x', EmbeddingText.MaxLength - 1) + "😀");
        Assert.Equal(new string('x', EmbeddingText.MaxLength - 1), cut);
    }

    [Fact]
    public async Task Another_text_format_is_another_space()
    {
        var current = Space();
        var changed = new VectorSpace("m", "1", 2, EmbeddingPooling.Mean, EmbeddingNormalization.L2, textFormat: "txt3");
        Assert.Equal(EmbeddingText.Format, current.TextFormat);
        Assert.NotEqual(current.Id, changed.Id);

        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "one"));
        await new CollectionEmbedder(store, new FakeProvider(current)).RunAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal(1, await PendingAsync(store, changed));
        await Assert.ThrowsAsync<EmbeddingException>(async () => await VectorSpaceGuard.CheckAsync(store, CollectionA, changed, Ct));
        Assert.Throws<ArgumentException>(() => new CollectionEmbedder(store, new FakeProvider(changed)));
    }

    [Fact]
    public void The_id_of_a_space_is_stable_and_unambiguous()
    {
        Assert.Equal("m|1|2|Mean|L2|default|txt2", Space().Id);
        Assert.Equal(Space(), Space());
        Assert.Throws<ArgumentException>(() => Space("a|b"));
        Assert.Throws<ArgumentException>(() => Space("a\n"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Space(dimensions: 0));
    }
}
