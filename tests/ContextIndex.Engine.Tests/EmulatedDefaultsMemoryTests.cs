// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Runtime.CompilerServices;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>
/// Memory of the emulated defaults: the sweep spills its key sets to temporary files above the threshold, and the
/// streamed-write probe tells a bounded write from one that collects the stream. The probe measures the whole process, so these tests run alone.
/// </summary>
[CollectionDefinition(nameof(EmulatedDefaultsMemoryTests), DisableParallelization = true)]
[Collection(nameof(EmulatedDefaultsMemoryTests))]
public sealed class EmulatedDefaultsMemoryTests : IDisposable
{
    private static readonly Guid Source = Guid.Parse("9d4e2c1b-3a5f-4e6d-8c7b-0a1b2c3d4e01");

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("contextindex-sweep-tests-");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_spilled_sweep_removes_exactly_the_unseen_keys_and_deletes_its_files()
    {
        await using var store = await OpenAsync(new SpillingStore(_directory.FullName, threshold: 10));
        string[] keys = [.. KeyVectors.Valid.Values, .. Enumerable.Range(0, 40).Select(i => "key " + i)];
        await store.UpsertDocumentsAsync([.. keys.Select(Document)], Ct);

        var run = await store.BeginRunAsync("c", Source, Ct);
        Assert.NotEmpty(_directory.GetFiles());
        var seen = keys.Where((_, i) => i % 3 == 0).ToArray();
        foreach (var batch in seen.Chunk(4))
        {
            await store.MarkSeenAsync(run, batch, Ct);
        }
        await store.MarkSeenAsync(run, ["never existed", seen[0]], Ct);
        await store.UpsertDocumentsAsync([Document("written during the run")], Ct);
        await store.MarkSeenAsync(run, ["written during the run"], Ct);

        Assert.Equal(keys.Length - seen.Length, await store.RemoveUnseenAsync(run, Ct));
        Assert.Empty(await RemainingFilesAsync(collect: false));
        Assert.Equal(
            seen.Append("written during the run").Order(StringComparer.Ordinal),
            (await store.GetDocumentStatesAsync("c", Source, Ct)).Select(s => s.Key).Order(StringComparer.Ordinal));
        Assert.Equal(0, await store.RemoveUnseenAsync(run, Ct));
    }

    [Fact]
    public async Task A_run_at_or_below_the_threshold_stays_in_memory()
    {
        await using var store = await OpenAsync(new SpillingStore(_directory.FullName, threshold: 10));
        await store.UpsertDocumentsAsync([.. Enumerable.Range(0, 10).Select(i => Document("key " + i))], Ct);
        var run = await store.BeginRunAsync("c", Source, Ct);
        Assert.Empty(_directory.GetFiles());
        await store.MarkSeenAsync(run, ["key 1"], Ct);
        Assert.Equal(9, await store.RemoveUnseenAsync(run, Ct));
    }

    [Fact]
    public async Task An_abandoned_spilled_run_leaves_no_file_once_collected()
    {
        await using var store = await OpenAsync(new SpillingStore(_directory.FullName, threshold: 5));
        await store.UpsertDocumentsAsync([.. Enumerable.Range(0, 20).Select(i => Document("key " + i))], Ct);
        await BeginAndAbandonAsync(store);
        Assert.Empty(await RemainingFilesAsync(collect: true));
    }

    [Fact]
    public async Task The_default_threshold_spills_above_100_000_keys()
    {
        Assert.Equal(100_000, IndexStoreBase.SweepSpillThreshold);
        await using var store = await OpenAsync(new SpillingStore(_directory.FullName, threshold: null));
        var keys = Enumerable.Range(0, IndexStoreBase.SweepSpillThreshold + 1).Select(i => "k" + i).ToArray();
        foreach (var batch in keys.Chunk(10_000))
        {
            await store.UpsertDocumentsAsync([.. batch.Select(Document)], Ct);
        }
        var run = await store.BeginRunAsync("c", Source, Ct);
        Assert.NotEmpty(_directory.GetFiles());
        await store.MarkSeenAsync(run, keys[1..], Ct);
        Assert.Equal(1, await store.RemoveUnseenAsync(run, Ct));
        Assert.Null(await store.FindDocumentAsync("c", Source, "k0", Ct));
        Assert.Empty(await RemainingFilesAsync(collect: false));
    }

    [Fact]
    public async Task The_streamed_write_probe_flags_the_collecting_default_and_passes_a_bounded_write()
    {
        await using var collecting = await OpenAsync(new DiscardingStore(native: false));
        Assert.Equal(CapabilityLevel.Emulated, collecting.Capabilities.StreamedWrite);
        var unbounded = await StreamedWriteProbe.MeasureAsync(collecting, Header(), 6_000, 4_000, Ct);
        Assert.Equal(1, unbounded.Result.Written);
        Assert.False(unbounded.IsBounded(), unbounded.ToString());
        Assert.True(unbounded.EarlyChunksStillAlive > 0);

        await using var streaming = await OpenAsync(new DiscardingStore(native: true));
        var bounded = await StreamedWriteProbe.MeasureAsync(streaming, Header(), 6_000, 4_000, Ct);
        Assert.Equal(1, bounded.Result.Written);
        Assert.True(bounded.IsBounded(), bounded.ToString());
    }

    public void Dispose()
    {
        try
        {
            _directory.Delete(recursive: true);
        }
        catch (IOException)
        {
            // A file still open on Windows: the temporary folder is cleaned up later.
        }
    }

    /// <summary>
    /// The files left in the spill folder, after waiting up to 30 seconds: Windows removes a delete-on-close file only when the
    /// last handle to it closes, and another process (a virus scanner) may hold one for a moment. A file that is being removed can be
    /// missing in one listing and be back under another name in the next, so only two empty listings in a row count.
    /// </summary>
    private async Task<FileInfo[]> RemainingFilesAsync(bool collect)
    {
        var files = _directory.GetFiles();
        var empty = 0;
        for (var started = Stopwatch.StartNew(); started.Elapsed < TimeSpan.FromSeconds(30) && empty < 2;)
        {
            if (collect)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            await Task.Delay(50, Ct);
            files = _directory.GetFiles();
            empty = files.Length == 0 ? empty + 1 : 0;
        }
        return files;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task BeginAndAbandonAsync(IndexStoreBase store)
    {
        var run = await store.BeginRunAsync("c", Source, Ct);
        await store.MarkSeenAsync(run, ["key 1"], Ct);
    }

    private static async Task<T> OpenAsync<T>(T store)
        where T : IndexStoreBase
    {
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }

    private static IndexDocument Document(string key) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = "hash",
        Chunks = [],
    };

    private static IndexDocument Header() => Document("streamed");

    /// <summary>The in-memory store with a configurable spill threshold and folder for the emulated sweep.</summary>
    private sealed class SpillingStore : InMemoryIndexStore
    {
        public SpillingStore(string directory, int? threshold)
        {
            EmulatedSweepSpillDirectory = directory;
            if (threshold is { } value)
            {
                EmulatedSweepSpillThreshold = value;
            }
        }
    }

    /// <summary>
    /// Stores documents without their chunks, so only the streamed write itself can hold chunks: with <c>native: false</c> the
    /// engine default collects the stream; with <c>native: true</c> the store consumes and drops every chunk.
    /// </summary>
    private sealed class DiscardingStore(bool native) : InMemoryIndexStore
    {
        public override StoreCapabilities Capabilities =>
            native ? StoreCapabilities.Defaults with { StreamedWrite = CapabilityLevel.Native } : StoreCapabilities.Defaults;

        protected override ValueTask UpsertDocumentsCoreAsync(IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken) =>
            base.UpsertDocumentsCoreAsync([.. documents.Select(d => d with { Chunks = [] })], cancellationToken);

        protected override async ValueTask<UpsertResult> UpsertStreamedDocumentCoreAsync(
            IndexDocument document, IAsyncEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken)
        {
            if (!native)
            {
                return await base.UpsertStreamedDocumentCoreAsync(document, chunks, cancellationToken);
            }
            int? previous = null;
            await foreach (var chunk in chunks.WithCancellation(cancellationToken))
            {
                if (ValidateNextChunk(previous, chunk) is { } reason)
                {
                    return new UpsertResult(0, [new DocumentRejection(document.CollectionId, document.SourceId, document.Key, reason)]);
                }
                previous = chunk.Ordinal;
            }
            await base.UpsertDocumentsCoreAsync([document], cancellationToken);
            return new UpsertResult(1, []);
        }
    }
}
