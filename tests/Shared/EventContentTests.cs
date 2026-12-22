// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// The event sink receives no content: a whole index run over folders and files named by a marker, with the marker in texts, titles,
/// queries and error messages, also when documents are refused, skipped or fail, when the embedder throws and when a run fails.
/// </summary>
public abstract class EventContentTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    /// <summary>In every name, text and message of these tests. Not a hexadecimal digit, so no Guid contains it.</summary>
    private const string Marker = "QX7Z";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ci-events-" + Guid.NewGuid().ToString("N"), Marker + "folder");

    [Fact]
    public async Task A_whole_run_with_its_errors_and_searches_sends_no_content_to_the_sink()
    {
        // The base class is disposed asynchronously only, so the folder is removed here.
        try
        {
            await RunAndCheckAsync();
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(_root)!, recursive: true);
        }
    }

    private async Task RunAndCheckAsync()
    {
        Write($"{Marker}file-one.md", $"# {Marker}title\n\nThe cat sleeps on {Marker}text one.\n");
        Write($"sub {Marker}/{Marker}file-two.txt", $"An invoice for {Marker}text two.\n");
        Write($"{Marker}too-large.txt", new string('x', 4096) + Marker);
        Write($"{Marker}broken.docx", $"not a document {Marker}");
        var refusing = new ScriptedAnalyzer("docx", (_, _) => throw new InvalidDataException($"{Marker}error in {_root}"));
        var policy = ScanPolicy.Documents with { MaxFileSizeBytes = 1024 };

        var unreadable = new ScriptedConnector();
        unreadable.Set($"{Marker}key-read.txt", $"{Marker}text three");
        unreadable.Set($"{Marker}key-fine.txt", $"{Marker}text four, a cat");
        unreadable.BeforeRead = key =>
        {
            if (key.Contains("read", StringComparison.Ordinal))
            {
                throw new IOException($"{Marker}error: cannot read {key} in {_root}");
            }
        };
        var failing = new ScriptedConnector { ScanFailure = new UnauthorizedAccessException($"{Marker}error: access to {_root} denied") };

        var sink = new ContentScanningEventSink(Marker, _root);
        var provider = new MarkerProvider();
        await using var engine = await EngineBuilder.Create()
            .UseStore(Factory.Create("main"))
            .AddAnalyzers([refusing])
            .UseEmbeddings(provider)
            .UseEvents(sink)
            .OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [FileSource.Create(SourceA, _root, policy), ConnectorSource.Create(SourceB, unreadable)]));
        engine.SetCollection(new CollectionSpec(CollectionB, [ConnectorSource.Create(SourceA, failing)]));

        // The embedder throws with the marker first, then works.
        provider.Failure = new IOException($"{Marker}error of the model at {_root}");
        var first = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        provider.Failure = null;
        var second = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        var failed = await engine.SyncAsync(CollectionB, cancellationToken: Ct);

        Assert.Equal(IndexRunState.Completed, first.Run.State);
        Assert.NotEmpty(first.Warnings);
        Assert.True(first.Run.Counts.Reindexed >= 3, $"{first.Run.Counts}");
        Assert.True(first.Run.Counts.Rejected >= 2, $"{first.Run.Counts}");
        Assert.True(second.Embeddings!.Embedded > 0);
        Assert.Equal(IndexRunState.Failed, failed.Run.State);

        Assert.NotEmpty((await engine.SearchAsync(new SearchQuery($"{Marker}text cat", [CollectionA], SearchMode.Keyword), Ct)).Hits);
        Assert.NotEmpty((await engine.SearchAsync(new SearchQuery($"cat {Marker}query", [CollectionA]), Ct)).Hits);
        Assert.Empty((await engine.SearchAsync(new SearchQuery($"{Marker}nothing", [CollectionA], SearchMode.Keyword), Ct)).Hits);

        // The proof is not empty: the sink saw the runs, their stages, their counts, the failure and the searches.
        var ends = sink.Events.OfType<IndexRunFinished>().ToList();
        Assert.Equal([first.Run.Id, second.Run.Id, failed.Run.Id], ends.Select(end => end.RunId));
        Assert.Equal(first.Run.Counts, ends[0].Counts);
        Assert.Equal((IndexRunState.Failed, nameof(UnauthorizedAccessException)), (ends[2].State, ends[2].ReasonCode));
        var stages = sink.Events.OfType<StageMeasured>().Select(stage => stage.Stage).ToHashSet();
        Assert.Superset(new HashSet<EngineStage> { EngineStage.Parse, EngineStage.Chunk, EngineStage.Embed, EngineStage.Write, EngineStage.Search }, stages);
        Assert.Empty(sink.Findings);
    }

    [Fact]
    public void The_scanning_sink_finds_a_marker_that_an_event_carries()
    {
        // A collection id is the host's own id and comes back as given: a host that must not send names gives opaque ids.
        var sink = new ContentScanningEventSink(Marker);
        sink.Publish(new IndexingElsewhere("collection-" + Marker.ToLowerInvariant(), Holder: null));
        sink.Publish(new IndexRunFinished(Guid.NewGuid(), IndexRunState.Completed, TimeSpan.FromSeconds(1)));
        Assert.Equal(
            ["IndexingElsewhere.ToString(): QX7Z", "IndexingElsewhere.CollectionId: QX7Z"],
            sink.Findings);
    }

    private void Write(string relativePath, string text)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Texts with "cat" point one way, all others the other way. <see cref="Failure"/>: thrown instead.</summary>
    private sealed class MarkerProvider : IEmbeddingProvider
    {
        public VectorSpace Space { get; } = new("marker-model", "1", 2, EmbeddingPooling.Mean, EmbeddingNormalization.L2);

        public int MaxInputTokens => 512;

        public int PreferredBatchSize => 4;

        public Exception? Failure { get; set; }

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
            IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken)
        {
            if (Failure is not null)
            {
                throw Failure;
            }
            return ValueTask.FromResult<IReadOnlyList<EmbeddingResult>>([.. inputs.Select(input => EmbeddingResult.Success(
                input.Contains("cat", StringComparison.Ordinal) ? new float[] { 1, 0 } : new float[] { 0, 1 }))]);
        }
    }
}
