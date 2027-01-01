// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Facts;

namespace ContextIndex.Engine.Storage;

/// <summary>
/// Base class of store decorators (logging, metrics, caching). Every <c>…Core</c> member and
/// <see cref="Capabilities"/> forward to <see cref="Inner"/>; a decorator overrides the members it wants to observe and calls
/// <c>base</c>. A reflection test fails if a member of <see cref="IndexStoreBase"/> is not forwarded.
/// <para>
/// The rules of <see cref="IndexStoreBase"/> are applied once, by the decorator's own public entry points: input validation, the
/// read-only mode and the emulated generation counter (raised through the forwarded meta members). The decorator then calls the
/// inner store's <c>…Core</c> members directly, so the inner store does not validate a second time and the generation is raised
/// exactly once. <see cref="IndexStoreBase.OpenAsync"/> opens the inner store with the same mode and policy (it must not be open
/// yet); disposing the decorator disposes the inner store unless <c>leaveInnerOpen</c> was set.
/// </para>
/// </summary>
public abstract class DelegatingIndexStore : IndexStoreBase
{
    private readonly bool _leaveInnerOpen;

    /// <summary>
    /// Decorates <paramref name="inner"/>, which must not be open yet; it is disposed with the decorator unless <paramref
    /// name="leaveInnerOpen"/> is true.
    /// </summary>
    protected DelegatingIndexStore(IndexStoreBase inner, bool leaveInnerOpen = false)
    {
        ArgumentNullException.ThrowIfNull(inner);
        Inner = inner;
        _leaveInnerOpen = leaveInnerOpen;
    }

    /// <summary>The decorated store.</summary>
    public IndexStoreBase Inner { get; }

    /// <summary>The innermost store of a chain of decorators.</summary>
    public IndexStoreBase Innermost
    {
        get
        {
            var store = Inner;
            while (store is DelegatingIndexStore delegating)
            {
                store = delegating.Inner;
            }
            return store;
        }
    }

    /// <inheritdoc/>
    public override StoreCapabilities Capabilities => Inner.Capabilities;

    // ---------------------------------------------------------------- required

    /// <inheritdoc/>
    protected internal override ValueTask<StoreInfo> OpenCoreAsync(
        StoreOpenMode mode, StoreUpgradePolicy policy, CancellationToken cancellationToken) =>
        Inner.OpenAsync(mode, policy, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<string?> GetFormatFingerprintCoreAsync(CancellationToken cancellationToken) =>
        Inner.GetFormatFingerprintCoreAsync(cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask SetFormatFingerprintCoreAsync(string fingerprint, CancellationToken cancellationToken) =>
        Inner.SetFormatFingerprintCoreAsync(fingerprint, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<string?> GetMetaCoreAsync(string key, CancellationToken cancellationToken) =>
        Inner.GetMetaCoreAsync(key, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask SetMetaCoreAsync(string key, string? value, CancellationToken cancellationToken) =>
        Inner.SetMetaCoreAsync(key, value, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<IReadOnlyList<DocumentState>> GetDocumentStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        Inner.GetDocumentStatesCoreAsync(collectionId, sourceId, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask UpsertDocumentsCoreAsync(
        IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken) =>
        Inner.UpsertDocumentsCoreAsync(documents, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<int> UpdateRevisionsCoreAsync(
        string collectionId, IReadOnlyList<RevisionUpdate> updates, CancellationToken cancellationToken) =>
        Inner.UpdateRevisionsCoreAsync(collectionId, updates, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<IReadOnlyList<StoredDocument>> GetDocumentsCoreAsync(
        IReadOnlyList<long> documentIds, CancellationToken cancellationToken) =>
        Inner.GetDocumentsCoreAsync(documentIds, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<StoredDocument?> FindDocumentCoreAsync(
        string collectionId, Guid sourceId, string key, CancellationToken cancellationToken) =>
        Inner.FindDocumentCoreAsync(collectionId, sourceId, key, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<DocumentPage> ListDocumentsCoreAsync(
        DocumentListQuery query, CancellationToken cancellationToken) =>
        Inner.ListDocumentsCoreAsync(query, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<IReadOnlyList<StoredChunk>> GetChunksCoreAsync(
        IReadOnlyList<long> chunkIds, CancellationToken cancellationToken) =>
        Inner.GetChunksCoreAsync(chunkIds, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<IReadOnlyList<StoredChunk>> GetDocumentChunkPageCoreAsync(
        long documentId, int fromOrdinal, int count, CancellationToken cancellationToken) =>
        Inner.GetDocumentChunkPageCoreAsync(documentId, fromOrdinal, count, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<IReadOnlyList<DocumentSection>> GetSectionsCoreAsync(
        long documentId, CancellationToken cancellationToken) =>
        Inner.GetSectionsCoreAsync(documentId, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<string?> GetDocumentContentCoreAsync(long documentId, CancellationToken cancellationToken) =>
        Inner.GetDocumentContentCoreAsync(documentId, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<IReadOnlyList<long>> FindDocumentIdsCoreAsync(
        string collectionId, string keyPrefix, bool recursive, CancellationToken cancellationToken) =>
        Inner.FindDocumentIdsCoreAsync(collectionId, keyPrefix, recursive, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchCoreAsync(
        KeywordQuery query, CancellationToken cancellationToken) =>
        Inner.KeywordSearchCoreAsync(query, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<PendingChunkPage> GetPendingEmbeddingsPageCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken) =>
        Inner.GetPendingEmbeddingsPageCoreAsync(collectionId, model, afterChunkId, limit, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask StoreEmbeddingsCoreAsync(
        string collectionId, string model, IReadOnlyList<ChunkEmbedding> embeddings, CancellationToken cancellationToken) =>
        Inner.StoreEmbeddingsCoreAsync(collectionId, model, embeddings, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<VectorPage> ReadVectorsCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken) =>
        Inner.ReadVectorsCoreAsync(collectionId, model, afterChunkId, limit, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<int> DeleteDocumentsCoreAsync(
        string collectionId, Guid sourceId, IReadOnlyCollection<string> keys, CancellationToken cancellationToken) =>
        Inner.DeleteDocumentsCoreAsync(collectionId, sourceId, keys, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<int> DeleteSourceCoreAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        Inner.DeleteSourceCoreAsync(collectionId, sourceId, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask DeleteCollectionCoreAsync(string collectionId, CancellationToken cancellationToken) =>
        Inner.DeleteCollectionCoreAsync(collectionId, cancellationToken);

    // ---------------------------------------------------------------- optional

    /// <inheritdoc/>
    protected internal override ValueTask<UpsertResult> UpsertStreamedDocumentCoreAsync(
        IndexDocument document, IAsyncEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken) =>
        Inner.UpsertStreamedDocumentCoreAsync(document, chunks, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<IReadOnlyList<StoredVector>> GetVectorsCoreAsync(
        string collectionId, string model, IReadOnlyList<long> chunkIds, CancellationToken cancellationToken) =>
        Inner.GetVectorsCoreAsync(collectionId, model, chunkIds, cancellationToken);

    /// <inheritdoc/>
    protected internal override IAsyncEnumerable<StoredVector> LoadVectorsCoreAsync(
        string collectionId, string model, CancellationToken cancellationToken) =>
        Inner.LoadVectorsCoreAsync(collectionId, model, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<IReadOnlyList<VectorHit>> SearchVectorsCoreAsync(
        VectorQuery query, CancellationToken cancellationToken) =>
        Inner.SearchVectorsCoreAsync(query, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask MaintainVectorIndexCoreAsync(string collectionId, string model, CancellationToken cancellationToken) =>
        Inner.MaintainVectorIndexCoreAsync(collectionId, model, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<long> PruneEmbeddingsCoreAsync(
        IReadOnlyCollection<string> activeModels, CancellationToken cancellationToken) =>
        Inner.PruneEmbeddingsCoreAsync(activeModels, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<long> PruneModelEmbeddingsCoreAsync(
        string collectionId, string model, CancellationToken cancellationToken) =>
        Inner.PruneModelEmbeddingsCoreAsync(collectionId, model, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<IReadOnlyList<string>> ListCollectionsCoreAsync(CancellationToken cancellationToken) =>
        Inner.ListCollectionsCoreAsync(cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<long> ReuseEmbeddingsCoreAsync(string collectionId, string model, CancellationToken cancellationToken) =>
        Inner.ReuseEmbeddingsCoreAsync(collectionId, model, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<long> GetGenerationCoreAsync(string collectionId, CancellationToken cancellationToken) =>
        Inner.GetGenerationCoreAsync(collectionId, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<SweepRun> BeginRunCoreAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        Inner.BeginRunCoreAsync(collectionId, sourceId, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<SweepRun> ContinueRunCoreAsync(
        string collectionId, Guid sourceId, long runId, CancellationToken cancellationToken) =>
        Inner.ContinueRunCoreAsync(collectionId, sourceId, runId, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask MarkSeenCoreAsync(SweepRun run, IReadOnlyCollection<string> keys, CancellationToken cancellationToken) =>
        Inner.MarkSeenCoreAsync(run, keys, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<int> RemoveUnseenCoreAsync(SweepRun run, CancellationToken cancellationToken) =>
        Inner.RemoveUnseenCoreAsync(run, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<StoreStatistics> GetStatisticsCoreAsync(string collectionId, CancellationToken cancellationToken) =>
        Inner.GetStatisticsCoreAsync(collectionId, cancellationToken);

    /// <summary>
    /// Forwards. When the inner store holds nothing (its snapshot's reader is the inner store itself), the reader becomes this
    /// decorator, so reads stay observed. The reader of a held snapshot is the inner store's own: its reads bypass the decorator.
    /// </summary>
    protected internal override async ValueTask<ReadSnapshot> BeginReadSnapshotCoreAsync(
        string collectionId, CancellationToken cancellationToken)
    {
        var snapshot = await Inner.BeginReadSnapshotCoreAsync(collectionId, cancellationToken);
        return ReferenceEquals(snapshot.Reader, Inner) ? snapshot.WithReader(this) : snapshot;
    }

    /// <inheritdoc/>
    protected internal override ValueTask ExportCoreAsync(string collectionId, IStoreExportWriter writer, CancellationToken cancellationToken) =>
        Inner.ExportCoreAsync(collectionId, writer, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<ImportResult> ImportCoreAsync(IStoreImportReader reader, CancellationToken cancellationToken) =>
        Inner.ImportCoreAsync(reader, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask ReplaceGraphCoreAsync(string collectionId, GraphData graph, CancellationToken cancellationToken) =>
        Inner.ReplaceGraphCoreAsync(collectionId, graph, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<GraphData> GetGraphCoreAsync(string collectionId, CancellationToken cancellationToken) =>
        Inner.GetGraphCoreAsync(collectionId, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<FactWriteResult> ReplaceFactSetsCoreAsync(
        string collectionId, IReadOnlyList<FactSetWrite> writes, CancellationToken cancellationToken) =>
        Inner.ReplaceFactSetsCoreAsync(collectionId, writes, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<int> DeleteFactSetsCoreAsync(string collectionId, string producer, CancellationToken cancellationToken) =>
        Inner.DeleteFactSetsCoreAsync(collectionId, producer, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<IReadOnlyList<FactSetState>> GetFactSetStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        Inner.GetFactSetStatesCoreAsync(collectionId, sourceId, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<PendingFactPage> GetPendingFactsPageCoreAsync(
        string collectionId, string producer, string version, long? afterDocumentId, int limit, CancellationToken cancellationToken) =>
        Inner.GetPendingFactsPageCoreAsync(collectionId, producer, version, afterDocumentId, limit, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<FactPage> FindFactsCoreAsync(FactQuery query, CancellationToken cancellationToken) =>
        Inner.FindFactsCoreAsync(query, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<int> SetFactLinksCoreAsync(
        string collectionId, IReadOnlyList<FactLinkUpdate> updates, CancellationToken cancellationToken) =>
        Inner.SetFactLinksCoreAsync(collectionId, updates, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<string> RenewInstanceIdCoreAsync(CancellationToken cancellationToken) =>
        Inner.RenewInstanceIdCoreAsync(cancellationToken);

    /// <inheritdoc/>
    protected internal override Exception? TranslateFailure(Exception exception) => Inner.TranslateFailure(exception);

    /// <inheritdoc/>
    protected internal override ValueTask DisposeCoreAsync() => _leaveInnerOpen ? ValueTask.CompletedTask : Inner.DisposeAsync();
}
