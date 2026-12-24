// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Testing;

/// <summary>When a <see cref="FaultyStore"/> fails.</summary>
public enum FaultKind
{
    /// <summary>The process dies before the call reaches the store: this call and every later one fail.</summary>
    DiesBefore,

    /// <summary>The process dies after the store has committed the call: this call and every later one fail.</summary>
    DiesAfter,

    /// <summary>Only this call fails, although the store has committed it.</summary>
    FailsOnceAfter,
}

/// <summary>
/// A store decorator that counts the calls an index run makes, shows each one to the test and fails at a chosen one.
/// </summary>
public sealed class FaultyStore(IndexStoreBase inner) : DelegatingIndexStore(inner)
{
    private int _calls;
    private volatile bool _dead;

    /// <summary>The number of the call that fails, from 1; 0: none.</summary>
    public int FailAt { get; set; }

    public FaultKind Kind { get; init; }

    public int Calls => Volatile.Read(ref _calls);

    public bool HasFailed { get; private set; }

    /// <summary>Called before every counted call with its name.</summary>
    public Func<string, Task>? Before { get; set; }

    public void Reset() => Volatile.Write(ref _calls, 0);

    private static StoreFailureException Failure() => new(EngineMessage.Create(EngineMessageCodes.StoreFailed, ("Error", "Injected")));

    private async ValueTask<T> CallAsync<T>(string name, Func<ValueTask<T>> call)
    {
        if (_dead)
        {
            throw Failure();
        }
        if (Before is not null)
        {
            await Before(name);
        }
        var fails = Interlocked.Increment(ref _calls) == FailAt;
        if (fails && Kind == FaultKind.DiesBefore)
        {
            HasFailed = _dead = true;
            throw Failure();
        }
        var result = await call();
        if (fails)
        {
            HasFailed = true;
            _dead = Kind == FaultKind.DiesAfter;
            throw Failure();
        }
        return result;
    }

    private async ValueTask CallAsync(string name, Func<ValueTask> call) =>
        await CallAsync(name, async () =>
        {
            await call();
            return true;
        });

    protected override ValueTask<string?> GetMetaCoreAsync(string key, CancellationToken cancellationToken) =>
        CallAsync("GetMeta " + key, () => base.GetMetaCoreAsync(key, cancellationToken));

    protected override ValueTask SetMetaCoreAsync(string key, string? value, CancellationToken cancellationToken) =>
        CallAsync("SetMeta " + key, () => base.SetMetaCoreAsync(key, value, cancellationToken));

    protected override ValueTask<string?> GetFormatFingerprintCoreAsync(CancellationToken cancellationToken) =>
        CallAsync("GetFormat", () => base.GetFormatFingerprintCoreAsync(cancellationToken));

    protected override ValueTask SetFormatFingerprintCoreAsync(string fingerprint, CancellationToken cancellationToken) =>
        CallAsync("SetFormat", () => base.SetFormatFingerprintCoreAsync(fingerprint, cancellationToken));

    protected override ValueTask<IReadOnlyList<DocumentState>> GetDocumentStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        CallAsync("States", () => base.GetDocumentStatesCoreAsync(collectionId, sourceId, cancellationToken));

    protected override ValueTask UpsertDocumentsCoreAsync(IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken) =>
        CallAsync("Upsert", () => base.UpsertDocumentsCoreAsync(documents, cancellationToken));

    protected override ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchCoreAsync(
        KeywordQuery query, CancellationToken cancellationToken) =>
        CallAsync("Search", () => base.KeywordSearchCoreAsync(query, cancellationToken));

    protected override ValueTask<IReadOnlyList<VectorHit>> SearchVectorsCoreAsync(
        VectorQuery query, CancellationToken cancellationToken) =>
        CallAsync("VectorSearch", () => base.SearchVectorsCoreAsync(query, cancellationToken));

    protected override ValueTask<IReadOnlyList<StoredChunk>> GetChunksCoreAsync(
        IReadOnlyList<long> chunkIds, CancellationToken cancellationToken) =>
        CallAsync("Chunks", () => base.GetChunksCoreAsync(chunkIds, cancellationToken));

    protected override ValueTask<PendingChunkPage> GetPendingEmbeddingsPageCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken) =>
        CallAsync("Pending", () => base.GetPendingEmbeddingsPageCoreAsync(collectionId, model, afterChunkId, limit, cancellationToken));

    protected override ValueTask StoreEmbeddingsCoreAsync(
        string collectionId, string model, IReadOnlyList<ChunkEmbedding> embeddings, CancellationToken cancellationToken) =>
        CallAsync("Embeddings", () => base.StoreEmbeddingsCoreAsync(collectionId, model, embeddings, cancellationToken));

    protected override ValueTask<long> ReuseEmbeddingsCoreAsync(string collectionId, string model, CancellationToken cancellationToken) =>
        CallAsync("Reuse", () => base.ReuseEmbeddingsCoreAsync(collectionId, model, cancellationToken));

    protected override ValueTask<SweepRun> BeginRunCoreAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        CallAsync("BeginRun", () => base.BeginRunCoreAsync(collectionId, sourceId, cancellationToken));

    protected override ValueTask MarkSeenCoreAsync(SweepRun run, IReadOnlyCollection<string> keys, CancellationToken cancellationToken) =>
        CallAsync("MarkSeen", () => base.MarkSeenCoreAsync(run, keys, cancellationToken));

    protected override ValueTask<int> RemoveUnseenCoreAsync(SweepRun run, CancellationToken cancellationToken) =>
        CallAsync("RemoveUnseen", () => base.RemoveUnseenCoreAsync(run, cancellationToken));

    protected override ValueTask DeleteCollectionCoreAsync(string collectionId, CancellationToken cancellationToken) =>
        CallAsync("DeleteCollection", () => base.DeleteCollectionCoreAsync(collectionId, cancellationToken));

    protected override ValueTask ExportCoreAsync(string collectionId, IStoreExportWriter writer, CancellationToken cancellationToken) =>
        CallAsync("Export", () => base.ExportCoreAsync(collectionId, writer, cancellationToken));

    protected override ValueTask<IReadOnlyList<FactSetState>> GetFactSetStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        CallAsync("FactStates", () => base.GetFactSetStatesCoreAsync(collectionId, sourceId, cancellationToken));

    protected override ValueTask<FactWriteResult> ReplaceFactSetsCoreAsync(
        string collectionId, IReadOnlyList<FactSetWrite> writes, CancellationToken cancellationToken) =>
        CallAsync("WriteFacts", () => base.ReplaceFactSetsCoreAsync(collectionId, writes, cancellationToken));

    protected override ValueTask<int> SetFactLinksCoreAsync(
        string collectionId, IReadOnlyList<FactLinkUpdate> updates, CancellationToken cancellationToken) =>
        CallAsync("Links", () => base.SetFactLinksCoreAsync(collectionId, updates, cancellationToken));

    protected override ValueTask<int> DeleteFactSetsCoreAsync(string collectionId, string producer, CancellationToken cancellationToken) =>
        CallAsync("DeleteFacts", () => base.DeleteFactSetsCoreAsync(collectionId, producer, cancellationToken));
}
