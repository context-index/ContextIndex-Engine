// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Stores;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// <see cref="IndexBuilder"/> and the rebuild of a collection next to the version in use: crashes at every store call, cancellation, two
/// builders, the guard against mixed models, Arabic and German text.
/// </summary>
public abstract class RebuildTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    private const string OldFormat = "an older format";

    /// <summary>Gives every text a vector of its length; a text with the word "bad" fails.</summary>
    private sealed class FakeProvider(string model) : IEmbeddingProvider
    {
        public VectorSpace Space { get; } = new(model, "1", 2, EmbeddingPooling.Mean, EmbeddingNormalization.L2);

        public int MaxInputTokens => 512;

        public int PreferredBatchSize => 2;

        public int Texts { get; private set; }

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
            IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Texts += inputs.Count;
            return ValueTask.FromResult<IReadOnlyList<EmbeddingResult>>(
            [
                .. inputs.Select(input => input.Contains("bad", StringComparison.Ordinal)
                    ? EmbeddingResult.Failure(new EngineMessage(EngineMessageCodes.EmbeddingTextFailed))
                    : EmbeddingResult.Success(new float[] { 1, input.Length })),
            ]);
        }
    }

    private sealed class Progress(Action<RebuildProgress> report) : IProgress<RebuildProgress>
    {
        public void Report(RebuildProgress value) => report(value);
    }

    private readonly ScriptedConnector _connector = new();
    private readonly InMemoryRunJournal _journal = new();
    private readonly RecordingEventSink _events = new();

    private ConnectorSource Source => ConnectorSource.Create(SourceA, _connector);

    private void SetDocuments(string version, int count = 5)
    {
        for (var i = 0; i < count; i++)
        {
            _connector.Set("doc " + i, $"common {version} number{i}", version);
        }
    }

    private async Task<IndexEngine> OpenAsync(IndexStoreBase store, RebuildOptions? rebuild = null, IEmbeddingProvider? queries = null)
    {
        var engine = await EngineBuilder.Create(new EngineOptions
            {
                Indexing = new IndexPipelineOptions { BatchSize = 2 },
                Rebuild = rebuild ?? new RebuildOptions(),
                Search = new HybridSearchOptions { EmbedderFor = _ => queries?.ToQueryEmbedder() },
            })
            .UseStore(store).UseRunJournal(_journal).UseEvents(_events).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [Source]));
        return engine;
    }

    private static async Task<string[]> FindAsync(IndexEngine engine, string text, SearchMode mode = SearchMode.Keyword) =>
        [.. (await engine.SearchAsync(new SearchQuery(text, [CollectionA], mode), Ct)).Hits.Select(hit => hit.Citation.Passage.DocumentKey)];

    /// <summary>An index of version "old" built by another engine format.</summary>
    private async Task CreateOldIndexAsync(string storage = "main", IEmbeddingProvider? provider = null)
    {
        await using var store = Factory.Create(storage);
        await using (var engine = await OpenAsync(store))
        {
            SetDocuments("old");
            AssertCompleted((await engine.SyncAsync(CollectionA, cancellationToken: Ct)));
            if (provider is not null)
            {
                await new CollectionEmbedder(store, provider).RunAsync(CollectionA, cancellationToken: Ct);
            }
            await store.SetFormatFingerprintAsync(OldFormat, Ct);
            // As an engine of that format would have recorded it.
            await RecordFormatAsync(store, CollectionA, OldFormat);
        }
        _connector.TakeReads();
    }

    private static void AssertCompleted(IndexRunResult run)
    {
        Assert.Null(run.Exception);
        Assert.Equal(IndexRunState.Completed, run.Run.State);
    }

    private static void AssertSwapped(RebuildResult result)
    {
        AssertCompleted(result.Run);
        Assert.Null(result.CleanupException);
        Assert.True(result.IsSwapped);
    }

    /// <summary>The documents in the store under a stored id, without asking which version is in use.</summary>
    private static async Task<int> CountAsync(IndexStoreBase store, string storedId) =>
        (await store.GetDocumentStatesAsync(storedId, SourceA, Ct)).Count;

    /// <summary>The stored form of the versions; a change of it needs a new engine format.</summary>
    private sealed record Version(string StoredId, string? Format);

    private sealed record Versions(Version Live, Version? Building, Version? Previous, string[] Obsolete, long LastNumber);

    private static string VersionsKey(string collectionId) => $"engine.collection.{collectionId}.versions";

    private static async Task<Versions> VersionsAsync(IndexStoreBase store) =>
        JsonSerializer.Deserialize<Versions>((await store.GetMetaAsync(VersionsKey(CollectionA), Ct))!)!;

    private static ValueTask RecordFormatAsync(IndexStoreBase store, string collectionId, string format) =>
        store.SetMetaAsync(
            VersionsKey(collectionId), JsonSerializer.Serialize(new Versions(new Version(collectionId, format), null, null, [], 0)), Ct);

    [Fact]
    public async Task The_builder_builds_a_searchable_index_in_one_call()
    {
        _connector.Set("arabic", "# درس\n\nكَتَبَ الولدُ الرسالة إلى المدرسة.\n");
        _connector.Set("german", "# Prüfung\n\nDie Straße über den Fluß ist größer als früher.\n");
        _connector.Set("long", string.Concat(Enumerable.Repeat("A line of forty characters in the text.\n", 50)));
        var provider = new FakeProvider("m");
        var steps = new List<RebuildProgress>();
        await using var store = Factory.Create("main");
        var result = await IndexBuilder.Create(CollectionA)
            .AddSource(Source)
            .AddAnalyzers([new ScriptedAnalyzer("unused", (content, _) => throw new InvalidOperationException())])
            .UseChunking(new ChunkerOptions { TargetCharacters = 200, MaxCharacters = 400 })
            .UseEmbeddings(provider)
            .UseStore(store)
            .UseRunJournal(_journal)
            .UseEvents(_events)
            .BuildAsync(new Progress(steps.Add), Ct);

        AssertSwapped(result);
        Assert.Equal(3, result.Run.Run.Counts.Reindexed);
        Assert.Equal((provider.Texts, 0L), ((int)result.Embeddings!.Embedded, result.Embeddings.Failed));
        Assert.True(provider.Texts > 5); // The chunk size of the builder cut the long document.
        Assert.Equal(
            [RebuildPhase.Documents, RebuildPhase.Embeddings, RebuildPhase.Validation, RebuildPhase.Cleanup],
            steps.Select(step => step.Phase).Distinct());
        Assert.Contains(steps, step => step is { Phase: RebuildPhase.Documents, Done: 3, Total: 3 } && step.SourceId == SourceA);
        Assert.All(steps, step => Assert.Equal((result.Run.Run.Id, CollectionA), (step.RunId, step.CollectionId)));
        Assert.Equal(steps, _events.OfType<RebuildProgress>());
        Assert.False(Assert.Single(_events.OfType<IndexSwapped>()).IsReverted);
        Assert.Equal(IndexRunState.Completed, Assert.Single(await _journal.ListAsync(new RunListQuery(), Ct)).State);
        Assert.Contains(result.Run.Run.Stages, stage => stage.Stage == EngineStage.Embed && stage.Count == provider.Texts);

        using var searcher = new HybridSearcher(store, new HybridSearchOptions { EmbedderFor = _ => provider.ToQueryEmbedder() });
        async Task<string> First(string text, SearchMode mode) =>
            (await searcher.SearchAsync(new SearchQuery(text, [CollectionA], mode), Ct)).Hits[0].Citation.Passage is var passage
                && passage.CollectionId == CollectionA ? passage.DocumentKey : "another collection";
        Assert.Equal("arabic", await First("كتب", SearchMode.Keyword));
        Assert.Equal("arabic", await First("المدرسة", SearchMode.Hybrid));
        Assert.Equal("german", await First("Straße", SearchMode.Keyword));
        Assert.Equal("german", await First("größer", SearchMode.Hybrid));
        var semantic = await searcher.SearchAsync(new SearchQuery("x", [CollectionA], SearchMode.Semantic), Ct);
        Assert.Equal((3, 0), (semantic.Hits.Count, semantic.Warnings.Count));
    }

    [Fact]
    public async Task Two_builds_of_the_same_sources_have_the_same_content_in_the_same_order()
    {
        SetDocuments("v1", 30);
        async Task<string[]> BuildAsync(string storage)
        {
            var store = CreateStore(storage);
            AssertSwapped(await IndexBuilder.Create(CollectionA).AddSource(Source).UseStore(store).BuildAsync(cancellationToken: Ct));
            var documents = await ListAllAsync(store, new DocumentListQuery((await VersionsAsync(store)).Live.StoredId));
            var content = new List<string>();
            foreach (var document in documents)
            {
                var chunks = (await ChunksOfAsync(store, document.Id)).Select(chunk => $"{chunk.Id} {chunk.Ordinal} {chunk.Text}");
                content.Add($"{document.Id} {document.Key} {document.Kind} {document.ContentHash} {string.Join('|', chunks)}");
            }
            return [.. content];
        }
        var first = await BuildAsync("one");
        Assert.Equal(30, first.Length);
        Assert.Equal(first, await BuildAsync("two"));
    }

    [Fact]
    public async Task A_builder_needs_sources_and_a_store_and_builds_once()
    {
        Assert.Throws<EngineValidationException>(() => IndexBuilder.Create(""));
        await Assert.ThrowsAsync<ArgumentException>(
            async () => await IndexBuilder.Create(CollectionA).UseStore(CreateStore()).BuildAsync(cancellationToken: Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await IndexBuilder.Create(CollectionA).AddSource(Source).BuildAsync(cancellationToken: Ct));
        var builder = IndexBuilder.Create(CollectionA).AddSource(Source).UseStore(CreateStore());
        AssertSwapped(await builder.BuildAsync(cancellationToken: Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await builder.BuildAsync(cancellationToken: Ct));
    }

    [Fact]
    public async Task An_index_of_another_format_is_searched_until_its_rebuild_is_complete()
    {
        await CreateOldIndexAsync();
        await using var store = Factory.Create("main");
        await using var engine = await OpenAsync(store);
        Assert.True(engine.RebuildRequired);
        SetDocuments("new");
        var refused = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal((IndexRunState.Failed, EngineMessageCodes.StoreRebuildRequired), (refused.Run.State, refused.Run.ReasonCode));

        var seen = new List<(RebuildPhase Phase, int Old, int New, IndexState State)>();
        var result = await engine.RebuildAsync(CollectionA, progress: new Progress(step =>
        {
            var found = engine.SearchAsync(new SearchQuery("old", [CollectionA]), Ct).AsTask().GetAwaiter().GetResult();
            var fresh = engine.SearchAsync(new SearchQuery("new", [CollectionA]), Ct).AsTask().GetAwaiter().GetResult();
            seen.Add((step.Phase, found.Hits.Count, fresh.Hits.Count, found.State));
        }), cancellationToken: Ct);

        AssertSwapped(result);
        Assert.All(seen, step => Assert.Equal(
            step.Phase == RebuildPhase.Cleanup ? (0, 5, IndexState.Current) : (5, 0, IndexState.Rebuilding), (step.Old, step.New, step.State)));
        Assert.Contains(seen, step => step.Phase == RebuildPhase.Validation);
        Assert.False(engine.RebuildRequired);
        Assert.Equal(EngineFormat.Current, await store.GetFormatFingerprintAsync(Ct));
        Assert.Equal(0, await CountAsync(store, CollectionA));

        // Normal runs go on in the new version.
        _connector.Set("doc 0", "common newest", "newest");
        _connector.Remove("doc 1");
        var run = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        AssertCompleted(run);
        Assert.Equal((3L, 1L, 1L), (run.Run.Counts.Skipped, run.Run.Counts.Reindexed, run.Run.Counts.Removed));
        Assert.Equal(["doc 0"], await FindAsync(engine, "newest"));
        Assert.Equal(4, (await FindAsync(engine, "common")).Length);
        var storedId = await engine.GetStoredCollectionIdAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal(4, (await store.ListDocumentsAsync(new DocumentListQuery(storedId), Ct)).Items.Count);
    }

    /// <summary>
    /// The process dies at every single store call of a rebuild, before and after the store has committed it. A new process always finds
    /// one complete version, the next rebuild finishes the work, and nothing is left behind.
    /// </summary>
    [Theory]
    [InlineData(FaultKind.DiesBefore, false)]
    [InlineData(FaultKind.DiesAfter, false)]
    [InlineData(FaultKind.DiesAfter, true)]
    [InlineData(FaultKind.FailsOnceAfter, false)]
    public async Task A_crash_at_any_step_leaves_one_complete_version_and_the_next_rebuild_finishes(FaultKind kind, bool keepPrevious)
    {
        var rebuild = new RebuildOptions { Embeddings = new FakeProvider("m"), KeepPrevious = keepPrevious };
        bool sawOld = false, sawNew = false;
        var failAt = 1;
        for (var finished = false; !finished; failAt++)
        {
            Assert.InRange(failAt, 1, 500);
            var storage = $"crash-{failAt}";
            await CreateOldIndexAsync(storage, rebuild.Embeddings);
            SetDocuments("new");
            await using (var store = new FaultyStore(Factory.Create(storage)) { Kind = kind })
            await using (var engine = await OpenAsync(store, rebuild))
            {
                store.Reset();
                store.FailAt = failAt;
                var result = await engine.RebuildAsync(CollectionA, cancellationToken: Ct);
                finished = !store.HasFailed;
                Assert.Equal(result.IsSwapped ? IndexRunState.Completed : IndexRunState.Failed, result.Run.Run.State);
                if (finished)
                {
                    AssertSwapped(result);
                }
            }

            await using (var store = Factory.Create(storage))
            await using (var engine = await OpenAsync(store, rebuild, rebuild.Embeddings))
            {
                var step = $"call {failAt}";
                int old = (await FindAsync(engine, "old")).Length, fresh = (await FindAsync(engine, "new")).Length;
                Assert.True((old, fresh) is (5, 0) or (0, 5), $"{step}: {old} old and {fresh} new documents.");
                Assert.Equal(5, (await FindAsync(engine, "x", SearchMode.Semantic)).Length);
                sawOld |= old == 5;
                sawNew |= fresh == 5;

                AssertSwapped(await engine.RebuildAsync(CollectionA, cancellationToken: Ct));
                Assert.Equal((0, 5), ((await FindAsync(engine, "old")).Length, (await FindAsync(engine, "new")).Length));
                var versions = await VersionsAsync(store);
                Assert.Equal((null, 0), (versions.Building, versions.Obsolete.Length));
                // The versions that are neither in use nor kept are gone.
                string[] ids = [CollectionA, .. Enumerable.Range(1, (int)versions.LastNumber)
                    .Select(number => $"engine.version.{ContentHash.Compute(CollectionA)}.{number}")];
                foreach (var id in ids)
                {
                    var known = id == versions.Live.StoredId || id == versions.Previous?.StoredId;
                    Assert.Equal((step, id, known ? 5 : 0), (step, id, await CountAsync(store, id)));
                }
                Assert.Equal(keepPrevious ? CollectionA : null, versions.Previous?.StoredId);
            }
        }
        Assert.True(sawOld && sawNew);
        Assert.True(failAt > 20, $"Only {failAt} calls were tried.");
    }

    [Fact]
    public async Task A_swap_that_was_stored_although_the_store_reported_a_failure_counts()
    {
        await CreateOldIndexAsync();
        SetDocuments("new");
        var swaps = 0;
        await using var store = new FaultyStore(Factory.Create("main")) { Kind = FaultKind.FailsOnceAfter };
        await using var engine = await OpenAsync(store);
        store.Reset();
        store.Before = name =>
        {
            // The second write of the versions is the swap; the first one starts the build.
            if (name.StartsWith("SetMeta", StringComparison.Ordinal) && name.EndsWith(".versions", StringComparison.Ordinal) && ++swaps == 2)
            {
                store.FailAt = store.Calls + 1;
            }
            return Task.CompletedTask;
        };
        AssertSwapped(await engine.RebuildAsync(CollectionA, cancellationToken: Ct));
        Assert.True(store.HasFailed);
        Assert.Equal(5, (await FindAsync(engine, "new")).Length);
    }

    [Theory]
    [InlineData(RebuildPhase.Documents)]
    [InlineData(RebuildPhase.Embeddings)]
    [InlineData(RebuildPhase.Validation)]
    [InlineData(RebuildPhase.Cleanup)]
    public async Task A_cancelled_rebuild_keeps_the_version_in_use_and_goes_on_later(RebuildPhase phase)
    {
        await CreateOldIndexAsync();
        SetDocuments("new");
        var provider = new FakeProvider("m");
        await using var store = Factory.Create("main");
        await using var engine = await OpenAsync(store, new RebuildOptions { Embeddings = provider });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var result = await engine.RebuildAsync(CollectionA, progress: new Progress(step =>
        {
            if (step.Phase == phase && (step.Done >= 2 || phase is RebuildPhase.Validation or RebuildPhase.Cleanup))
            {
                cancel.Cancel();
            }
        }), cancellationToken: cancel.Token);

        if (phase == RebuildPhase.Cleanup)
        {
            // Too late to cancel: the new version is in use, and only the deletion of the old one is left.
            Assert.True(result.IsSwapped);
            Assert.Equal(IndexRunState.Completed, result.Run.Run.State);
            Assert.IsType<OperationCanceledException>(result.CleanupException, exactMatch: false);
            Assert.Equal(5, (await FindAsync(engine, "new")).Length);
            Assert.Equal(5, await CountAsync(store, CollectionA));
            AssertCompleted(await engine.SyncAsync(CollectionA, cancellationToken: Ct));
            Assert.Equal(0, await CountAsync(store, CollectionA));
            return;
        }
        Assert.False(result.IsSwapped);
        Assert.Equal(IndexRunState.Cancelled, result.Run.Run.State);
        Assert.Equal((5, 0), ((await FindAsync(engine, "old")).Length, (await FindAsync(engine, "new")).Length));
        var embedded = provider.Texts;

        _connector.TakeReads();
        AssertSwapped(await engine.RebuildAsync(CollectionA, cancellationToken: Ct));
        Assert.True(_connector.TakeReads().Length < 5); // What was committed is not read again.
        Assert.True(provider.Texts <= embedded + 5);
        Assert.Equal((0, 5), ((await FindAsync(engine, "old")).Length, (await FindAsync(engine, "new")).Length));
    }

    [Fact]
    public async Task Of_two_builders_one_gets_the_lease_and_the_other_changes_nothing()
    {
        SetDocuments("v1");
        var building = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _connector.BeforeRead = _ =>
        {
            building.TrySetResult();
            goOn.Task.GetAwaiter().GetResult();
        };
        IndexBuilder Builder() => IndexBuilder.Create(CollectionA).AddSource(Source).UseStore(CreateStore()).UseRunJournal(_journal).UseEvents(_events);
        var first = Builder().BuildAsync(cancellationToken: Ct).AsTask();
        await building.Task.WaitAsync(Ct);
        try
        {
            var second = await Builder().BuildAsync(cancellationToken: Ct);
            Assert.False(second.IsSwapped);
            Assert.Equal((IndexRunState.Cancelled, EngineMessageCodes.IndexingElsewhere), (second.Run.Run.State, second.Run.Run.ReasonCode));
            Assert.Single(_events.OfType<IndexingElsewhere>());

            await using var engine = await OpenAsync(Factory.Create("main"));
            Assert.Equal(IndexRunState.Cancelled, (await engine.SyncAsync(CollectionA, cancellationToken: Ct)).Run.State);
            var busy = await Assert.ThrowsAnyAsync<InvalidOperationException>(async () => await engine.RevertRebuildAsync(CollectionA, cancellationToken: Ct));
            Assert.Equal(EngineMessageCodes.IndexingElsewhere, ((IEngineMessageException)busy).ErrorCode);
            Assert.Empty(await FindAsync(engine, "common"));
        }
        finally
        {
            goOn.SetResult();
        }
        AssertSwapped(await first);
    }

    [Fact]
    public async Task Builders_that_start_at_the_same_time_leave_one_complete_index()
    {
        SetDocuments("v1", 20);
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
        {
            var store = CreateStore();
            return Task.Run(async () => await IndexBuilder.Create(CollectionA).AddSource(Source).UseStore(store).BuildAsync(cancellationToken: Ct));
        }));
        Assert.Contains(results, result => result.IsSwapped);
        Assert.All(results, result => Assert.True(
            result.IsSwapped || result.Run.Run.ReasonCode == EngineMessageCodes.IndexingElsewhere, result.Run.Exception?.ToString()));
        await using var engine = await OpenAsync(Factory.Create("main"));
        Assert.Equal(20, (await FindAsync(engine, "common")).Length);
    }

    [Fact]
    public async Task Another_embedding_model_or_none_is_refused_until_the_host_allows_it()
    {
        var old = new FakeProvider("old");
        await CreateOldIndexAsync(provider: old);
        SetDocuments("new");
        await using var store = Factory.Create("main");
        await using var engine = await OpenAsync(store, queries: old);
        var other = new FakeProvider("other");
        foreach (var provider in new FakeProvider?[] { other, null })
        {
            var refused = await engine.RebuildAsync(CollectionA, rebuild: new RebuildOptions { Embeddings = provider }, cancellationToken: Ct);
            Assert.Equal((false, EngineMessageCodes.VectorSpaceMismatch), (refused.IsSwapped, refused.Run.Run.ReasonCode));
        }
        Assert.Equal(0, other.Texts);
        Assert.Empty(_connector.TakeReads());
        Assert.Equal(5, (await FindAsync(engine, "x", SearchMode.Semantic)).Length);

        AssertSwapped(await engine.RebuildAsync(
            CollectionA, rebuild: new RebuildOptions { Embeddings = other, AllowSpaceChange = true }, cancellationToken: Ct));
        Assert.Equal(other.Space.Id, await VectorSpaceGuard.ReadAsync(store, CollectionA, Ct));
        // The queries still use the old model: the search says so instead of comparing two models.
        var result = await engine.SearchAsync(new SearchQuery("x", [CollectionA], SearchMode.Semantic), Ct);
        Assert.Empty(result.Hits);
        Assert.Equal(EngineMessageCodes.SemanticSearchFailed, Assert.Single(result.Warnings).Code);

        // New passages of the rebuilt collection get their vectors from the embedder as usual.
        _connector.Set("doc 9", "common later", "1");
        AssertCompleted(await engine.SyncAsync(CollectionA, cancellationToken: Ct));
        Assert.Equal(1, (await new CollectionEmbedder(store, other).RunAsync(CollectionA, cancellationToken: Ct)).Embedded);
        await Assert.ThrowsAsync<EmbeddingException>(() => new CollectionEmbedder(store, old).RunAsync(CollectionA, cancellationToken: Ct));
    }

    [Fact]
    public async Task A_rebuild_started_with_another_model_is_not_continued()
    {
        await CreateOldIndexAsync();
        SetDocuments("new");
        await using var store = Factory.Create("main");
        await using var engine = await OpenAsync(store);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var first = await engine.RebuildAsync(
            CollectionA,
            rebuild: new RebuildOptions { Embeddings = new FakeProvider("one") },
            progress: new Progress(step =>
            {
                if (step is { Phase: RebuildPhase.Embeddings, Done: > 0 })
                {
                    cancel.Cancel();
                }
            }),
            cancellationToken: cancel.Token);
        Assert.Equal(IndexRunState.Cancelled, first.Run.Run.State);
        var started = (await VersionsAsync(store)).Building!.StoredId;
        Assert.Equal(5, await CountAsync(store, started));

        var two = new FakeProvider("two");
        AssertSwapped(await engine.RebuildAsync(CollectionA, rebuild: new RebuildOptions { Embeddings = two }, cancellationToken: Ct));
        Assert.Equal(0, await CountAsync(store, started));
        Assert.Equal(5, two.Texts);
    }

    [Fact]
    public async Task A_semantic_search_survives_a_swap_while_it_reads_the_vectors()
    {
        var provider = new FakeProvider("m");
        await CreateOldIndexAsync(provider: provider);
        SetDocuments("new");
        await using var store = new FaultyStore(Factory.Create("main"));
        await using var engine = await OpenAsync(store, new RebuildOptions { Embeddings = provider }, provider);
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // A store without its own vector search loads the vectors first, which starts with the pending passages.
        store.Before = name => name is "Pending" or "VectorSearch" && loading.TrySetResult() ? proceed.Task : Task.CompletedTask;
        var early = FindAsync(engine, "x", SearchMode.Semantic);
        await loading.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        AssertSwapped(await engine.RebuildAsync(CollectionA, cancellationToken: Ct));
        // This search releases loaded vectors of the old version while the first one still needs them.
        Assert.Equal(5, (await FindAsync(engine, "x", SearchMode.Semantic)).Length);
        proceed.SetResult();
        Assert.Equal(5, (await early.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Length);
    }

    [Fact]
    public async Task An_incomplete_new_version_is_not_used()
    {
        await CreateOldIndexAsync();
        SetDocuments("new");
        await using var store = Factory.Create("main");
        await using var engine = await OpenAsync(store);

        async Task<RebuildResult> RefusedAsync(string code, RebuildOptions? options = null)
        {
            var result = await engine.RebuildAsync(CollectionA, rebuild: options, cancellationToken: Ct);
            Assert.Equal((false, IndexRunState.Failed, code), (result.IsSwapped, result.Run.Run.State, result.Run.Run.ReasonCode));
            Assert.Equal((5, 0), ((await FindAsync(engine, "old")).Length, (await FindAsync(engine, "new")).Length));
            return result;
        }

        // A drive that is gone must not empty the index, whatever the host allows.
        var lenient = new RebuildOptions { AllowMissingContent = true };
        _connector.Problems = [new SourceProblem("folder", new EngineMessage(EngineMessageCodes.SourceFolderUnreadable))];
        await RefusedAsync(EngineMessageCodes.RebuildSourceIncomplete, lenient);
        _connector.Problems = [];
        _connector.ScanFailure = new SourceReadException(new EngineMessage(EngineMessageCodes.SourceUnavailable));
        await RefusedAsync(EngineMessageCodes.SourceUnavailable, lenient);
        _connector.ScanFailure = null;

        // The attempts have built every document; without that work, the next one depends on what it can read itself.
        Assert.True(await engine.RevertRebuildAsync(CollectionA, cancellationToken: Ct));

        // A document the old version has cannot be read, another one is only listed as skipped.
        _connector.BeforeRead = key =>
        {
            if (key == "doc 1")
            {
                throw new IOException();
            }
        };
        _connector.Remove("doc 2");
        _connector.Skipped = [new SkippedSourceEntry("doc 2", SourceSkipReason.CloudPlaceholder), new SkippedSourceEntry("never there", SourceSkipReason.TooLarge)];
        var missing = await RefusedAsync(EngineMessageCodes.RebuildIncomplete);
        Assert.Equal("2", Assert.IsType<RebuildException>(missing.Run.Exception).EngineMessage.Args["Documents"]);

        // A passage without a vector.
        _connector.BeforeRead = null;
        _connector.Skipped = [];
        _connector.Set("doc 2", "common new bad", "new");
        var provider = new FakeProvider("m");
        var unembedded = await RefusedAsync(EngineMessageCodes.RebuildIncomplete, new RebuildOptions { Embeddings = provider });
        Assert.Equal("1", ((RebuildException)unembedded.Run.Exception!).EngineMessage.Args["Passages"]);
        AssertSwapped(await engine.RebuildAsync(
            CollectionA, rebuild: new RebuildOptions { Embeddings = provider, AllowMissingContent = true }, cancellationToken: Ct));
        Assert.Equal(5, (await FindAsync(engine, "new")).Length);
    }

    [Fact]
    public async Task The_old_version_can_be_kept_until_the_host_confirms_or_takes_the_rebuild_back()
    {
        await CreateOldIndexAsync();
        SetDocuments("new");
        await using var store = Factory.Create("main");
        await using var engine = await OpenAsync(store, new RebuildOptions { KeepPrevious = true });
        Assert.False(await engine.ConfirmRebuildAsync(CollectionA, cancellationToken: Ct));
        Assert.False(await engine.RevertRebuildAsync(CollectionA, cancellationToken: Ct));

        AssertSwapped(await engine.RebuildAsync(CollectionA, cancellationToken: Ct));
        Assert.Equal(5, await CountAsync(store, CollectionA));
        Assert.True(await engine.RevertRebuildAsync(CollectionA, cancellationToken: Ct));
        Assert.True(_events.OfType<IndexSwapped>().Last().IsReverted);
        Assert.Equal((5, 0), ((await FindAsync(engine, "old")).Length, (await FindAsync(engine, "new")).Length));
        // The version in use has the old format again.
        Assert.Equal(EngineMessageCodes.StoreRebuildRequired, (await engine.SyncAsync(CollectionA, cancellationToken: Ct)).Run.ReasonCode);

        // A second rebuild before the confirmation keeps the version that was confirmed last.
        AssertSwapped(await engine.RebuildAsync(CollectionA, cancellationToken: Ct));
        var unconfirmed = (await VersionsAsync(store)).Live.StoredId;
        AssertSwapped(await engine.RebuildAsync(CollectionA, cancellationToken: Ct));
        Assert.Equal((0, 5), (await CountAsync(store, unconfirmed), await CountAsync(store, CollectionA)));

        Assert.True(await engine.ConfirmRebuildAsync(CollectionA, cancellationToken: Ct));
        Assert.Equal(0, await CountAsync(store, CollectionA));
        Assert.False(await engine.RevertRebuildAsync(CollectionA, cancellationToken: Ct));
        Assert.Equal(5, (await FindAsync(engine, "new")).Length);
    }

    [Fact]
    public async Task An_unfinished_rebuild_can_be_discarded()
    {
        await CreateOldIndexAsync();
        SetDocuments("new");
        await using var store = Factory.Create("main");
        await using var engine = await OpenAsync(store);
        _connector.Problems = [new SourceProblem("folder", new EngineMessage(EngineMessageCodes.SourceFolderUnreadable))];
        Assert.False((await engine.RebuildAsync(CollectionA, cancellationToken: Ct)).IsSwapped);
        var started = (await VersionsAsync(store)).Building!.StoredId;
        Assert.Equal(5, await CountAsync(store, started));
        Assert.Equal(IndexState.Rebuilding, (await engine.SearchAsync(new SearchQuery("old", [CollectionA]), Ct)).State);

        Assert.True(await engine.RevertRebuildAsync(CollectionA, cancellationToken: Ct));
        Assert.Equal(0, await CountAsync(store, started));
        var result = await engine.SearchAsync(new SearchQuery("old", [CollectionA]), Ct);
        Assert.Equal((5, IndexState.Current), (result.Hits.Count, result.State));
    }

    [Fact]
    public async Task With_the_automatic_policy_a_normal_run_rebuilds_an_old_collection_once()
    {
        await CreateOldIndexAsync();
        SetDocuments("new");
        await using var engine = await OpenAsync(Factory.Create("main"), new RebuildOptions { Policy = RebuildPolicy.Automatic });
        AssertCompleted(await engine.SyncAsync(CollectionA, cancellationToken: Ct));
        Assert.Single(_events.OfType<IndexSwapped>());
        Assert.Equal(5, (await FindAsync(engine, "new")).Length);
        Assert.Equal(5, (await engine.SyncAsync(CollectionA, cancellationToken: Ct)).Run.Counts.Skipped);
        Assert.Single(_events.OfType<IndexSwapped>());
    }

    [Theory]
    [InlineData(RebuildPolicy.Automatic)]
    [InlineData(RebuildPolicy.AskHost)]
    public async Task A_rebuild_uses_the_embedding_provider_of_the_engine(RebuildPolicy policy)
    {
        var provider = new FakeProvider("model");
        await CreateOldIndexAsync(provider: provider);
        SetDocuments("new");
        await using var engine = await EngineBuilder
            .Create(new EngineOptions { Rebuild = new RebuildOptions { Policy = policy } })
            .UseStore(Factory.Create("main")).UseEmbeddings(provider).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [Source]));

        CollectionEmbeddingResult? embedded;
        if (policy == RebuildPolicy.Automatic)
        {
            var run = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
            AssertCompleted(run);
            Assert.Empty(run.Warnings);
            embedded = run.Embeddings;
        }
        else
        {
            var result = await engine.RebuildAsync(CollectionA, cancellationToken: Ct);
            AssertSwapped(result);
            embedded = result.Embeddings;
        }
        Assert.Equal(5, embedded!.Embedded);
        Assert.Equal(5, (await FindAsync(engine, "x", SearchMode.Semantic)).Length);

        // A normal run after the swap embeds into the version in use.
        _connector.Set("doc 9", "common later", "1");
        Assert.Equal(1, (await engine.SyncAsync(CollectionA, cancellationToken: Ct)).Embeddings!.Embedded);
        Assert.Equal(6, (await FindAsync(engine, "x", SearchMode.Semantic)).Length);
    }

    [Fact]
    public async Task The_engine_can_change_the_embedding_model_in_a_rebuild_when_the_host_allowed_it()
    {
        await CreateOldIndexAsync(provider: new FakeProvider("old"));
        var other = new FakeProvider("other");
        foreach (var allow in new[] { false, true })
        {
            await using var engine = await EngineBuilder.Create()
                .UseStore(Factory.Create("main")).UseEmbeddings(other, allow).OpenAsync(Ct);
            engine.SetCollection(new CollectionSpec(CollectionA, [Source]));
            var result = await engine.RebuildAsync(CollectionA, cancellationToken: Ct);
            Assert.Equal((allow, allow ? null : EngineMessageCodes.VectorSpaceMismatch), (result.IsSwapped, result.Run.Run.ReasonCode));
        }
    }

    [Fact]
    public async Task The_store_has_the_new_format_only_when_all_collections_of_the_host_have_it()
    {
        await using (var engine = await OpenAsync(Factory.Create("main")))
        {
            SetDocuments("v1");
            foreach (var (collection, source) in new[] { (CollectionA, SourceA), (CollectionB, SourceB), ("forgotten", Guid.NewGuid()) })
            {
                engine.SetCollection(new CollectionSpec(collection, [ConnectorSource.Create(source, _connector)]));
                AssertCompleted(await engine.SyncAsync(collection, cancellationToken: Ct));
                await RecordFormatAsync(engine.Store!, collection, OldFormat);
            }
            await engine.Store!.SetFormatFingerprintAsync(OldFormat, Ct);
        }
        await using (var engine = await OpenAsync(Factory.Create("main")))
        {
            engine.SetCollection(new CollectionSpec(CollectionB, [ConnectorSource.Create(SourceB, _connector)]));
            AssertSwapped(await engine.RebuildAsync(CollectionA, cancellationToken: Ct));
            Assert.True(engine.RebuildRequired);
            AssertCompleted(await engine.SyncAsync(CollectionA, cancellationToken: Ct));
            Assert.Equal(EngineMessageCodes.StoreRebuildRequired, (await engine.SyncAsync(CollectionB, cancellationToken: Ct)).Run.ReasonCode);
            AssertSwapped(await engine.RebuildAsync(CollectionB, cancellationToken: Ct));
            Assert.False(engine.RebuildRequired);

            // The host had not named it, so the engine could not see it; its own record still protects it.
            engine.SetCollection(new CollectionSpec("forgotten", [Source]));
            Assert.Equal(EngineMessageCodes.StoreRebuildRequired, (await engine.SyncAsync("forgotten", cancellationToken: Ct)).Run.ReasonCode);
            engine.SetCollection(new CollectionSpec("new one", [Source]));
            AssertCompleted(await engine.SyncAsync("new one", cancellationToken: Ct));
        }
    }

    [Fact]
    public async Task A_search_during_the_swap_runs_again_instead_of_mixing_versions()
    {
        await CreateOldIndexAsync();
        SetDocuments("new");
        await using var writer = await OpenAsync(Factory.Create("main"));
        await using var store = new FaultyStore(Factory.Create("main"));
        await store.OpenAsync(cancellationToken: Ct);
        using var searcher = new HybridSearcher(store);
        foreach (var swapBefore in new[] { "Search", "Chunks" })
        {
            var swaps = 0;
            store.Before = async name =>
            {
                if (name == swapBefore && Interlocked.Increment(ref swaps) == 1)
                {
                    // The old version is replaced and deleted between two steps of the search.
                    AssertSwapped(await writer.RebuildAsync(CollectionA, cancellationToken: Ct));
                }
            };
            var result = await searcher.SearchAsync(new SearchQuery("common", [CollectionA]), Ct);
            Assert.Equal(5, result.Hits.Count);
            Assert.All(result.Hits, hit => Assert.Contains("new", hit.Text, StringComparison.Ordinal));
            Assert.True(swaps > 1);
        }
    }

    [Theory]
    [InlineData("Search", false)]
    [InlineData("Chunks", false)]
    [InlineData("Search", true)]
    [InlineData("Chunks", true)]
    public async Task A_search_during_several_swaps_in_a_row_answers_from_the_version_in_use(string swapBefore, bool storeSet)
    {
        const int Swaps = 5;
        SetDocuments("v0");
        await using var writer = await OpenAsync(Factory.Create("main"));
        AssertCompleted(await writer.SyncAsync(CollectionA, cancellationToken: Ct));
        var calls = 0;
        async Task SwapAsync(string name)
        {
            if (name == swapBefore && Interlocked.Increment(ref calls) is var call and <= Swaps)
            {
                // Each attempt finds the version it ranked replaced and deleted before it reads it, as on a busy computer.
                SetDocuments("v" + call);
                AssertSwapped(await writer.RebuildAsync(CollectionA, cancellationToken: Ct));
            }
        }
        var query = new SearchQuery("common", [CollectionA]);
        IReadOnlyList<SearchHit> hits;
        if (storeSet)
        {
            var set = new StoreSet(new StoreSetOptions { IdleTimeout = Timeout.InfiniteTimeSpan });
            set.Register(new StoreRegistration("one", _ => new FaultyStore(Factory.Create("main")) { Before = SwapAsync }));
            await using var engine = await EngineBuilder.Create().UseStores(set).OpenAsync(Ct);
            hits = [.. (await engine.SearchStoresAsync(query, cancellationToken: Ct)).Hits.Select(hit => hit.Hit)];
        }
        else
        {
            await using var store = new FaultyStore(Factory.Create("main")) { Before = SwapAsync };
            await store.OpenAsync(cancellationToken: Ct);
            using var searcher = new HybridSearcher(store);
            hits = (await searcher.SearchAsync(query, Ct)).Hits;
        }
        Assert.Equal(Swaps + 1, calls);
        Assert.Equal(5, hits.Count);
        Assert.All(hits, hit => Assert.Equal("v" + Swaps, hit.Text.Split(' ')[1]));
    }

    [Fact]
    public async Task Searches_never_see_anything_but_one_complete_version()
    {
        SetDocuments("v0", 12);
        var store = Factory.Create("main");
        await using var engine = await OpenAsync(store);
        AssertCompleted(await engine.SyncAsync(CollectionA, cancellationToken: Ct));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var searched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var searching = Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var hits = (await engine.SearchAsync(new SearchQuery("common", [CollectionA]), Ct)).Hits;
                Assert.Equal(12, hits.Count);
                Assert.Single(hits.Select(hit => hit.Text.Split(' ')[1]).Distinct());
                searched.TrySetResult();
            }
        }, Ct)).ToArray();
        try
        {
            // A busy computer may start the search tasks only after all rebuilds are done: wait for the first completed search. A search
            // that fails ends the wait with its exception; the limit is only against a hang.
            await (await Task.WhenAny([searched.Task, .. searching]).WaitAsync(TimeSpan.FromMinutes(2), Ct));
            for (var version = 1; version <= 8; version++)
            {
                SetDocuments("v" + version, 12);
                AssertSwapped(await engine.RebuildAsync(CollectionA, cancellationToken: Ct));
            }
        }
        finally
        {
            await stop.CancelAsync();
        }
        await Task.WhenAll(searching);
        Assert.True(searched.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Stored_passage_references_are_found_again_after_a_rebuild()
    {
        static string Text(params string[] sections) => string.Join('\n', sections.Select(name => $"# {name}\n\n{new string(name[0], 1300)}\n"));
        _connector.Set("a", Text("one", "two", "three"), "1");
        _connector.Set("b", Text("gone"), "1");
        await using var engine = await OpenAsync(Factory.Create("main"));
        AssertCompleted(await engine.SyncAsync(CollectionA, cancellationToken: Ct));
        async Task<PassageRef> ReferenceAsync(string text) =>
            Assert.Single((await engine.SearchAsync(new SearchQuery(text, [CollectionA], SearchMode.Keyword), Ct)).Hits).Citation.Passage;
        PassageRef one = await ReferenceAsync("one"), three = await ReferenceAsync("three"), gone = await ReferenceAsync("gone");
        Assert.Equal(new PassageResolution(PassageMatch.Exact, three), await engine.ResolvePassageAsync(three, cancellationToken: Ct));

        _connector.Set("a", Text("one", "three"), "2");
        _connector.Remove("b");
        AssertSwapped(await engine.RebuildAsync(CollectionA, cancellationToken: Ct));
        Assert.Equal(new PassageResolution(PassageMatch.Exact, one), await engine.ResolvePassageAsync(one, cancellationToken: Ct));
        var moved = await engine.ResolvePassageAsync(three, cancellationToken: Ct);
        Assert.Equal(PassageMatch.Moved, moved.Match);
        Assert.Equal(await ReferenceAsync("three"), moved.Passage);
        Assert.Equal(new PassageResolution(PassageMatch.Missing, null), await engine.ResolvePassageAsync(gone, cancellationToken: Ct));
    }

    [Fact]
    public async Task A_store_of_a_set_is_rebuilt_while_the_set_is_searched()
    {
        await CreateOldIndexAsync("one");
        SetDocuments("new");
        var set = new StoreSet(new StoreSetOptions { IdleTimeout = Timeout.InfiniteTimeSpan });
        set.Register(new StoreRegistration("one", _ => Factory.Create("one")));
        set.Register(new StoreRegistration("two", _ => Factory.Create("two")));
        await using var engine = await EngineBuilder.Create().UseStores(set).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [Source]) { StoreId = "one" });
        async Task<StoreSetSearchResult> SearchAsync(string text) =>
            await engine.SearchStoresAsync(new SearchQuery(text, [CollectionA]), cancellationToken: Ct);
        Assert.Equal(5, (await SearchAsync("old")).Hits.Count);
        Assert.True(set.Stores[0].RebuildRequired);

        var states = new List<IndexState>();
        AssertSwapped(await engine.RebuildAsync(CollectionA, "one", progress: new Progress(_ =>
            states.Add(SearchAsync("common").GetAwaiter().GetResult() is { Hits.Count: 5 } result ? result.State : throw new InvalidOperationException())),
            cancellationToken: Ct));
        Assert.Equal([IndexState.Rebuilding, IndexState.Current], states.Distinct());
        Assert.Equal((0, 5), ((await SearchAsync("old")).Hits.Count, (await SearchAsync("new")).Hits.Count));
        Assert.Equal(CollectionA, (await SearchAsync("new")).Hits[0].Hit.Citation.Passage.CollectionId);
        Assert.False(set.Stores[0].RebuildRequired);
    }

    [Fact]
    public async Task A_damaged_record_of_the_versions_fails_instead_of_guessing()
    {
        var store = await OpenStoreAsync();
        await store.SetMetaAsync(VersionsKey(CollectionA), "{\"Live\":null}", Ct);
        using var searcher = new HybridSearcher(store);
        var failure = await Assert.ThrowsAsync<StoreFailureException>(
            async () => await searcher.SearchAsync(new SearchQuery("x", [CollectionA]), Ct));
        Assert.Equal(EngineMessageCodes.StoreDamaged, failure.ErrorCode);
    }

    [Fact]
    public async Task A_read_only_store_is_not_rebuilt()
    {
        await CreateOldIndexAsync();
        await using var engine = await EngineBuilder.Create(new EngineOptions { Rebuild = new RebuildOptions { Policy = RebuildPolicy.Automatic } })
            .UseStore(Factory.Create("main"), StoreOpenMode.ReadOnly).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [Source]));
        Assert.Equal(EngineMessageCodes.StoreReadOnly, (await engine.RebuildAsync(CollectionA, cancellationToken: Ct)).Run.Run.ReasonCode);
        Assert.Equal(5, (await FindAsync(engine, "old")).Length);
    }
}
