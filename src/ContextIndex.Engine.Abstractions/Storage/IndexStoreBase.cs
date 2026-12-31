// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ContextIndex.Engine.Facts;

namespace ContextIndex.Engine.Storage;

/// <summary>
/// The one store contract of the engine. Public members are non-virtual entry points: they validate input
/// (key, kind and change-token rules, read-only mode, cancellation), keep the generation counter and then call protected
/// <c>…Core</c> members. Three tiers:
/// <list type="number">
/// <item>abstract <c>…Core</c> members: required, no default can emulate them;</item>
/// <item>virtual <c>…Core</c> members with a working default (optional behaviour), marked with <see cref="StoreFeatureMemberAttribute"/>;</item>
/// <item><see cref="Capabilities"/>: per feature Native, Emulated, NoOp or NotSupported.</item>
/// </list>
/// Construction and <see cref="OpenAsync"/> never fail because of a capability. Calling a member of a NotSupported feature throws
/// <see cref="StoreFeatureNotSupportedException"/>; the engine never does, because it checks <see cref="Capabilities"/> first.
/// Stores allow concurrent readers; there is one writer per collection (the host's write lease).
/// </summary>
public abstract class IndexStoreBase : IAsyncDisposable
{
    /// <summary>Meta key prefix of the emulated generation counter.</summary>
    public const string GenerationMetaKeyPrefix = "engine.generation.";

    /// <summary>Meta key of the emulated <see cref="StoreInfo.InstanceId"/>.</summary>
    public const string InstanceIdMetaKey = "engine.instance_id";

    /// <summary>Meta key prefix of the vector space <c>VectorSpaceGuard</c> records for a collection.</summary>
    public const string VectorSpaceMetaKeyPrefix = "engine.vector-space.";

    /// <summary>Meta key of the sources <c>CollectionSources</c> remembers for a collection.</summary>
    public static string CollectionSourcesMetaKey(string collectionId) => $"engine.collection.{collectionId}.sources";

    /// <summary>Meta key of the checkpoint <c>RunCheckpoint</c> keeps for one source of a collection.</summary>
    public static string RunCheckpointMetaKey(string collectionId, Guid sourceId) => $"engine.run.{collectionId}.{sourceId:D}.checkpoint";

    /// <summary>Meta key of the write counter and rebuild state <c>CollectionVersions</c> keeps for a collection.</summary>
    public static string CollectionVersionsMetaKey(string collectionId) => $"engine.collection.{collectionId}.versions";

    /// <summary>Largest limit of a list or page request.</summary>
    public const int MaxListLimit = 10_000;
    /// <summary>Largest limit of a search.</summary>
    public const int MaxSearchLimit = 1_000;

    /// <summary>
    /// Above this number of keys the emulated sweep keeps its key sets in temporary files instead of memory.
    /// </summary>
    public const int SweepSpillThreshold = 100_000;

    private const int MaxFactKeys = 1_000;
    private const int StatisticsPageSize = 1_000;
    private const int VectorPageSize = 1_000;

    /// <summary>
    /// Stores of one process read or create the emulated instance id one after the other. With two ids for one storage, two runs would
    /// both get the write lease of a collection.
    /// </summary>
    private static readonly SemaphoreSlim EmulatedInstanceIdGate = new(1, 1);

    private int _openMode = -1;
    private int _disposed;
    private long _emulatedRunCounter;
    private int _sweepSpillThreshold = SweepSpillThreshold;

    /// <summary>
    /// Number of keys above which the emulated sweep spills to temporary files. Default <see cref="SweepSpillThreshold"/>; a store
    /// may lower it to bound memory further.
    /// </summary>
    protected int EmulatedSweepSpillThreshold
    {
        get => _sweepSpillThreshold;
        init => _sweepSpillThreshold = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Folder of the emulated sweep's temporary files; null means the system's temporary folder.</summary>
    protected string? EmulatedSweepSpillDirectory { get; init; }

    /// <summary>What the store does natively, emulated, as a no-op or not at all. Never throws.</summary>
    public virtual StoreCapabilities Capabilities => StoreCapabilities.Defaults;

    /// <summary>Whether the store is open.</summary>
    public bool IsOpen => Volatile.Read(ref _openMode) >= 0;

    /// <summary>The mode the store was opened with, or null before <see cref="OpenAsync"/>.</summary>
    public StoreOpenMode? OpenMode => Volatile.Read(ref _openMode) is var mode and >= 0 ? (StoreOpenMode)mode : null;

    // ---------------------------------------------------------------- lifecycle

    /// <summary>Opens the store. <see cref="StoreOpenMode.ReadOnly"/> implies <see cref="StoreUpgradePolicy.NoUpgrades"/>.</summary>
    public async ValueTask<StoreInfo> OpenAsync(
        StoreOpenMode mode = StoreOpenMode.ReadWrite,
        StoreUpgradePolicy policy = StoreUpgradePolicy.AllowUpgrades,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsOpen)
        {
            throw new InvalidOperationException("The index store is already open.");
        }
        var effectivePolicy = mode == StoreOpenMode.ReadOnly ? StoreUpgradePolicy.NoUpgrades : policy;
        var info = await Guard(() => OpenCoreAsync(mode, effectivePolicy, cancellationToken));
        if (info.InstanceId is null && Capabilities.InstanceId == CapabilityLevel.Emulated)
        {
            info = await Guard(() => WithEmulatedInstanceIdAsync(info, mode, cancellationToken));
        }
        Volatile.Write(ref _openMode, (int)mode);
        return info;
    }

    /// <summary>
    /// Marks a decorator open over an inner store that is already open (the reader of a held read snapshot), without calling
    /// <see cref="OpenCoreAsync"/>.
    /// </summary>
    internal void MarkOpenOver(IndexStoreBase openInner)
    {
        if (openInner.OpenMode is not { } mode)
        {
            throw new InvalidOperationException("The inner index store is not open.");
        }
        Volatile.Write(ref _openMode, (int)mode);
    }

    /// <summary>The engine format the content was built with, or null when none is stored.</summary>
    public ValueTask<string?> GetFormatFingerprintAsync(CancellationToken cancellationToken = default)
    {
        EnsureOpen(cancellationToken);
        return Guard(() => GetFormatFingerprintCoreAsync(cancellationToken));
    }

    /// <summary>Stores the engine format of the content.</summary>
    public ValueTask SetFormatFingerprintAsync(string fingerprint, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(fingerprint);
        EnsureWritable(cancellationToken);
        return Guard(() => SetFormatFingerprintCoreAsync(fingerprint, cancellationToken));
    }

    /// <summary>
    /// Gives the store a new <see cref="StoreInfo.InstanceId"/> and returns it. For a writable copy of a store: a copied file has the
    /// id of its original, and <c>StoreSet</c> refuses two writable stores with the same id. Read snapshots taken before may stop
    /// being current.
    /// </summary>
    public ValueTask<string> RenewInstanceIdAsync(CancellationToken cancellationToken = default)
    {
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.InstanceId);
        return Guard(() => RenewInstanceIdCoreAsync(cancellationToken));
    }

    /// <summary>Closes the store. Calling it again does nothing.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        await Guard(() => DisposeCoreAsync());
        GC.SuppressFinalize(this);
    }

    // ---------------------------------------------------------------- meta

    /// <summary>Reads a free-form meta value, or null.</summary>
    public ValueTask<string?> GetMetaAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        EnsureOpen(cancellationToken);
        return Guard(() => GetMetaCoreAsync(key, cancellationToken));
    }

    /// <summary>Writes a free-form meta value; null removes the key.</summary>
    public ValueTask SetMetaAsync(string key, string? value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        EnsureWritable(cancellationToken);
        return Guard(() => SetMetaCoreAsync(key, value, cancellationToken));
    }

    // ---------------------------------------------------------------- document write

    /// <summary>Key, change token, content hash and analyzer fingerprint of every document of a source.</summary>
    public ValueTask<IReadOnlyList<DocumentState>> GetDocumentStatesAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        EnsureOpen(cancellationToken);
        return Guard(() => GetDocumentStatesCoreAsync(collectionId, sourceId, cancellationToken));
    }

    /// <summary>
    /// Writes documents with their chunks. Each document becomes visible with all its chunks or not at all. Invalid documents are
    /// rejected before the store is called and reported in the result; they are never truncated or altered.
    /// </summary>
    public async ValueTask<UpsertResult> UpsertDocumentsAsync(
        IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documents);
        EnsureWritable(cancellationToken);
        var valid = new List<IndexDocument>(documents.Count);
        var rejected = new List<DocumentRejection>();
        var identities = new HashSet<(string, Guid, string)>();
        foreach (var document in documents)
        {
            ArgumentNullException.ThrowIfNull(document, nameof(documents));
            EnsureFactsCallable(document);
        }
        foreach (var document in documents)
        {
            var reason = ValidateDocument(document, requireNoChunks: false) ?? FactRules.ValidateSets(document.FactSets);
            if (reason is null && !identities.Add((document.CollectionId, document.SourceId, document.Key)))
            {
                reason = new EngineMessage(EngineMessageCodes.DuplicateKeyInBatch);
            }
            if (reason is null)
            {
                valid.Add(document);
            }
            else
            {
                rejected.Add(new DocumentRejection(document.CollectionId, document.SourceId, document.Key, reason));
            }
        }
        if (valid.Count > 0)
        {
            await Guard(() => UpsertDocumentsCoreAsync(valid, cancellationToken));
            await AdvanceGenerationAsync(valid.Select(d => d.CollectionId));
        }
        return new UpsertResult(valid.Count, rejected);
    }

    /// <summary>Updates only the change tokens of stored documents (their content hash is unchanged). Returns the number updated.</summary>
    public async ValueTask<int> UpdateRevisionsAsync(
        string collectionId, IReadOnlyList<RevisionUpdate> updates, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentNullException.ThrowIfNull(updates);
        foreach (var update in updates)
        {
            DocumentKey.ThrowIfInvalid(update.Key);
            if (ChangeToken.Validate(update.ChangeToken) is { } reason)
            {
                throw new EngineValidationException(reason);
            }
        }
        EnsureWritable(cancellationToken);
        if (updates.Count == 0)
        {
            return 0;
        }
        var updated = await Guard(() => UpdateRevisionsCoreAsync(collectionId, updates, cancellationToken));
        await AdvanceGenerationAsync([collectionId]);
        return updated;
    }

    /// <summary>Writes one document whose chunks arrive as a stream. <paramref name="document"/> must have no chunks itself.</summary>
    public async ValueTask<UpsertResult> UpsertStreamedDocumentAsync(
        IndexDocument document, IAsyncEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(chunks);
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.StreamedWrite);
        EnsureFactsCallable(document);
        if ((ValidateDocument(document, requireNoChunks: true) ?? FactRules.ValidateSets(document.FactSets)) is { } reason)
        {
            return new UpsertResult(0, [new DocumentRejection(document.CollectionId, document.SourceId, document.Key, reason)]);
        }
        var result = await Guard(() => UpsertStreamedDocumentCoreAsync(document, chunks, cancellationToken));
        if (result.Written > 0)
        {
            await AdvanceGenerationAsync([document.CollectionId]);
        }
        return result;
    }

    // ---------------------------------------------------------------- read

    /// <summary>The document with this id, or null.</summary>
    public async ValueTask<StoredDocument?> GetDocumentAsync(long documentId, CancellationToken cancellationToken = default)
    {
        EnsureOpen(cancellationToken);
        var documents = await Guard(() => GetDocumentsCoreAsync([documentId], cancellationToken));
        return documents.Count == 0 ? null : documents[0];
    }

    /// <summary>The documents with the given ids that exist, in the order of <paramref name="documentIds"/>.</summary>
    public ValueTask<IReadOnlyList<StoredDocument>> GetDocumentsAsync(
        IReadOnlyList<long> documentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        EnsureOpen(cancellationToken);
        return Guard(() => GetDocumentsCoreAsync(documentIds, cancellationToken));
    }

    /// <summary>The document with this key, or null.</summary>
    public ValueTask<StoredDocument?> FindDocumentAsync(
        string collectionId, Guid sourceId, string key, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        DocumentKey.ThrowIfInvalid(key);
        EnsureOpen(cancellationToken);
        return Guard(() => FindDocumentCoreAsync(collectionId, sourceId, key, cancellationToken));
    }

    /// <summary>A page of the documents of a collection.</summary>
    public ValueTask<DocumentPage> ListDocumentsAsync(DocumentListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        CollectionId.ThrowIfInvalid(query.CollectionId);
        if (query.Kind is not null && DocumentKind.Validate(query.Kind) is { } reason)
        {
            throw new EngineValidationException(reason);
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, MaxListLimit, nameof(query));
        EnsureOpen(cancellationToken);
        return Guard(() => ListDocumentsCoreAsync(query, cancellationToken));
    }

    /// <summary>
    /// The ids of the documents of a collection whose key begins with <paramref name="keyPrefix"/> (<see cref="SearchFilter.KeyPrefix"/>),
    /// in ascending order. The engine narrows its in-memory vector ranking with them.
    /// </summary>
    public ValueTask<IReadOnlyList<long>> FindDocumentIdsAsync(
        string collectionId, string keyPrefix, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        DocumentKey.ThrowIfInvalid(keyPrefix);
        EnsureCallable(StoreFeature.KeyPrefixSearch);
        EnsureOpen(cancellationToken);
        return Guard(() => FindDocumentIdsCoreAsync(collectionId, keyPrefix, cancellationToken));
    }

    /// <summary>The chunks with the given ids that exist, in the order of <paramref name="chunkIds"/>.</summary>
    public ValueTask<IReadOnlyList<StoredChunk>> GetChunksAsync(
        IReadOnlyList<long> chunkIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunkIds);
        EnsureOpen(cancellationToken);
        return Guard(() => GetChunksCoreAsync(chunkIds, cancellationToken));
    }

    /// <summary>Up to <paramref name="count"/> chunks of a document with ordinal ≥ <paramref name="fromOrdinal"/>, ordered by ordinal.</summary>
    public ValueTask<IReadOnlyList<StoredChunk>> GetDocumentChunkPageAsync(
        long documentId, int fromOrdinal, int count, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxListLimit);
        EnsureOpen(cancellationToken);
        return Guard(() => GetDocumentChunkPageCoreAsync(documentId, fromOrdinal, count, cancellationToken));
    }

    /// <summary>The distinct heading paths of a document in reading order, with the ordinal of their first chunk.</summary>
    public ValueTask<IReadOnlyList<DocumentSection>> GetSectionsAsync(long documentId, CancellationToken cancellationToken = default)
    {
        EnsureOpen(cancellationToken);
        return Guard(() => GetSectionsCoreAsync(documentId, cancellationToken));
    }

    /// <summary>The text of a document: its chunk texts in ordinal order, or null when the document does not exist.</summary>
    public ValueTask<string?> GetDocumentContentAsync(long documentId, CancellationToken cancellationToken = default)
    {
        EnsureOpen(cancellationToken);
        return Guard(() => GetDocumentContentCoreAsync(documentId, cancellationToken));
    }

    // ---------------------------------------------------------------- keyword search

    /// <summary>Searches passages by keyword; best hits first.</summary>
    public ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchAsync(KeywordQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(query.OriginalText, nameof(query));
        ArgumentNullException.ThrowIfNull(query.Terms, nameof(query));
        ArgumentNullException.ThrowIfNull(query.PrefixTerms, nameof(query));
        ValidateFilter(query.Filter);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, MaxSearchLimit, nameof(query));
        EnsureOpen(cancellationToken);
        return Guard(() => KeywordSearchCoreAsync(query, cancellationToken));
    }

    // ---------------------------------------------------------------- vectors

    /// <summary>Chunks of a collection without a vector for <paramref name="model"/>, ordered by chunk id.</summary>
    public ValueTask<PendingChunkPage> GetPendingEmbeddingsPageAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentException.ThrowIfNullOrEmpty(model);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxListLimit);
        EnsureOpen(cancellationToken);
        return Guard(() => GetPendingEmbeddingsPageCoreAsync(collectionId, model, afterChunkId, limit, cancellationToken));
    }

    /// <summary>Stores the vectors of passages for <paramref name="model"/>.</summary>
    public async ValueTask StoreEmbeddingsAsync(
        string collectionId, string model, IReadOnlyList<ChunkEmbedding> embeddings, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentException.ThrowIfNullOrEmpty(model);
        ArgumentNullException.ThrowIfNull(embeddings);
        foreach (var embedding in embeddings)
        {
            if (embedding.Vector.IsEmpty)
            {
                throw new ArgumentException("An embedding vector is empty.", nameof(embeddings));
            }
        }
        EnsureWritable(cancellationToken);
        if (embeddings.Count == 0)
        {
            return;
        }
        await Guard(() => StoreEmbeddingsCoreAsync(collectionId, model, embeddings, cancellationToken));
        await AdvanceGenerationAsync([collectionId]);
    }

    /// <summary>One page of the vectors of a model, ordered by chunk id, without gaps or duplicates.</summary>
    public ValueTask<VectorPage> ReadVectorsAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentException.ThrowIfNullOrEmpty(model);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxListLimit);
        EnsureOpen(cancellationToken);
        return Guard(() => ReadVectorsCoreAsync(collectionId, model, afterChunkId, limit, cancellationToken));
    }

    /// <summary>
    /// The vectors of <paramref name="chunkIds"/> for a model that exist in the collection, in the order of
    /// <paramref name="chunkIds"/> (the in-memory ranker re-ranks its candidates with them).
    /// </summary>
    public ValueTask<IReadOnlyList<StoredVector>> GetVectorsAsync(
        string collectionId, string model, IReadOnlyList<long> chunkIds, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentException.ThrowIfNullOrEmpty(model);
        ArgumentNullException.ThrowIfNull(chunkIds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(chunkIds.Count, MaxListLimit, nameof(chunkIds));
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.VectorRead);
        return chunkIds.Count == 0
            ? ValueTask.FromResult<IReadOnlyList<StoredVector>>([])
            : Guard(() => GetVectorsCoreAsync(collectionId, model, chunkIds, cancellationToken));
    }

    /// <summary>All vectors of a model as one stream (bulk load for the in-memory ranker).</summary>
    public IAsyncEnumerable<StoredVector> LoadVectorsAsync(
        string collectionId, string model, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentException.ThrowIfNullOrEmpty(model);
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.BulkVectorLoad);
        return GuardStream(LoadVectorsCoreAsync(collectionId, model, cancellationToken), cancellationToken);
    }

    /// <summary>Native vector search. NotSupported by default: the engine then ranks in memory.</summary>
    public ValueTask<IReadOnlyList<VectorHit>> SearchVectorsAsync(VectorQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrEmpty(query.Model, nameof(query));
        if (query.Vector.IsEmpty)
        {
            throw new ArgumentException("The query vector is empty.", nameof(query));
        }
        ValidateFilter(query.Filter);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, MaxSearchLimit, nameof(query));
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.VectorSearch);
        return Guard(() => SearchVectorsCoreAsync(query, cancellationToken));
    }

    /// <summary>Lets the store build or optimise its vector index after a larger write.</summary>
    public ValueTask MaintainVectorIndexAsync(string collectionId, string model, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentException.ThrowIfNullOrEmpty(model);
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.VectorIndexMaintenance);
        return Guard(() => MaintainVectorIndexCoreAsync(collectionId, model, cancellationToken));
    }

    /// <summary>Removes the vectors of every model not in <paramref name="activeModels"/>. Returns the number removed.</summary>
    public ValueTask<long> PruneEmbeddingsAsync(IReadOnlyCollection<string> activeModels, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(activeModels);
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.PruneEmbeddings);
        return Guard(() => PruneEmbeddingsCoreAsync(activeModels, cancellationToken));
    }

    /// <summary>
    /// Removes the vectors of <paramref name="model"/> from one collection, for example those of the old model after a change of the
    /// embedding model, which otherwise stay until the text of their passage changes. <paramref name="model"/> is the exact name the
    /// vectors were stored under (with the engine's embedders: <c>VectorSpace.Id</c>, so another revision of a model is another name).
    /// Passages, other collections and vectors of other models stay. The passages are pending for <paramref name="model"/> again, so
    /// naming the model in use makes the next run embed them anew. Returns the number removed. The collection id is the one in the
    /// store, as for <see cref="ListCollectionsAsync"/>.
    /// </summary>
    public async ValueTask<long> PruneModelEmbeddingsAsync(string collectionId, string model, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentException.ThrowIfNullOrEmpty(model);
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.CollectionEmbeddingPrune);
        var removed = await Guard(() => PruneModelEmbeddingsCoreAsync(collectionId, model, cancellationToken));
        if (removed > 0)
        {
            await AdvanceGenerationAsync([collectionId]);
        }
        return removed;
    }

    /// <summary>
    /// Deduplication: gives pending chunks of a collection the vector of another chunk with the same model, text hash, heading path and
    /// document title (all of them are embedded), so they need no embedding run. Returns the number of chunks that received a vector.
    /// </summary>
    public async ValueTask<long> ReuseEmbeddingsAsync(string collectionId, string model, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentException.ThrowIfNullOrEmpty(model);
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.Deduplication);
        var reused = await Guard(() => ReuseEmbeddingsCoreAsync(collectionId, model, cancellationToken));
        if (reused > 0)
        {
            await AdvanceGenerationAsync([collectionId]);
        }
        return reused;
    }

    // ---------------------------------------------------------------- generation

    /// <summary>
    /// A counter raised on every committed write or delete of the collection. It never returns to an earlier value, also when
    /// the store discards its content (schema reset): loaded vector indexes compare only this number. Chunk ids continue over a
    /// reset as well.
    /// </summary>
    public ValueTask<long> GetGenerationAsync(string collectionId, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.Generation);
        return Guard(() => GetGenerationCoreAsync(collectionId, cancellationToken));
    }

    // ---------------------------------------------------------------- deletion

    /// <summary>Deletes documents by key in one transaction, whatever the number of keys. Returns the number deleted.</summary>
    public async ValueTask<int> DeleteDocumentsAsync(
        string collectionId, Guid sourceId, IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys)
        {
            DocumentKey.ThrowIfInvalid(key);
        }
        EnsureWritable(cancellationToken);
        if (keys.Count == 0)
        {
            return 0;
        }
        var deleted = await Guard(() => DeleteDocumentsCoreAsync(collectionId, sourceId, keys, cancellationToken));
        await AdvanceGenerationAsync([collectionId]);
        return deleted;
    }

    /// <summary>Deletes every document of a source. Returns the number deleted.</summary>
    public async ValueTask<int> DeleteSourceAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        EnsureWritable(cancellationToken);
        var deleted = await Guard(() => DeleteSourceCoreAsync(collectionId, sourceId, cancellationToken));
        await AdvanceGenerationAsync([collectionId]);
        return deleted;
    }

    /// <summary>
    /// Deletes every document, chunk, vector, fact and graph entry of a collection, together with its checkpoint
    /// (<see cref="RunCheckpointMetaKey"/>, one per source <c>CollectionSources</c> remembers) and its recorded vector space
    /// (<see cref="VectorSpaceMetaKeyPrefix"/>). The collection's write counters (<c>CollectionVersions</c>, under
    /// <see cref="CollectionVersionsMetaKey"/>) are a different key and are left alone by default: their number must never go
    /// backward, even across a delete, so a collection set again under the same id never reuses a stored id of the one just
    /// removed. Probe vectors are not collection-scoped (one vector space's probes may serve several collections) and are left
    /// alone too.
    /// </summary>
    /// <param name="collectionId">The collection to delete.</param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    /// <param name="purgeVersions">
    /// True: also deletes <see cref="CollectionVersionsMetaKey"/>, so the write counter resets and a future collection of the same
    /// id may reuse a stored id this one used. Only for a collection id being retired for good: the engine relies on the counter
    /// never going back while an id stays in use.
    /// </param>
    public async ValueTask DeleteCollectionAsync(
        string collectionId, CancellationToken cancellationToken = default, bool purgeVersions = false)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        EnsureWritable(cancellationToken);
        await Guard(() => DeleteCollectionCoreAsync(collectionId, cancellationToken));
        await DeleteCollectionMetaAsync(collectionId, cancellationToken);
        if (purgeVersions)
        {
            await Guard(() => SetMetaCoreAsync(CollectionVersionsMetaKey(collectionId), null, cancellationToken));
        }
        await AdvanceGenerationAsync([collectionId]);
    }

    /// <summary>The checkpoint and vector-space keys <see cref="DeleteCollectionAsync"/> deletes by their exact name.</summary>
    private async ValueTask DeleteCollectionMetaAsync(string collectionId, CancellationToken cancellationToken)
    {
        if (await Guard(() => GetMetaCoreAsync(CollectionSourcesMetaKey(collectionId), cancellationToken)) is { } sourcesJson)
        {
            Guid[]? sourceIds;
            try
            {
                sourceIds = JsonSerializer.Deserialize<Guid[]>(sourcesJson);
            }
            catch (JsonException)
            {
                sourceIds = null;
            }
            foreach (var sourceId in sourceIds ?? [])
            {
                await Guard(() => SetMetaCoreAsync(RunCheckpointMetaKey(collectionId, sourceId), null, cancellationToken));
            }
        }
        await Guard(() => SetMetaCoreAsync(VectorSpaceMetaKeyPrefix + collectionId, null, cancellationToken));
    }

    // ---------------------------------------------------------------- collections

    /// <summary>
    /// The ids of the collections the store holds content of: at least one document or a graph. In ordinal order, each once.
    /// <list type="bullet">
    /// <item>A collection without any is not listed: one whose documents and graph were deleted, or whose sources had no document.</item>
    /// <item>The ids are those of the store. A collection that the engine rebuilt is stored under another id, which begins with
    /// <c>engine.version.</c> and does not tell the application's id; while a rebuild runs or its previous version is kept, a
    /// collection has two or three ids. <c>IndexEngine.GetStoredCollectionIdAsync</c> gives the stored id of an id the application
    /// knows.</item>
    /// </list>
    /// </summary>
    public async ValueTask<IReadOnlyList<string>> ListCollectionsAsync(CancellationToken cancellationToken = default)
    {
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.CollectionList);
        var collectionIds = await Guard(() => ListCollectionsCoreAsync(cancellationToken));
        return [.. collectionIds.Order(StringComparer.Ordinal)];
    }

    // ---------------------------------------------------------------- sweep

    /// <summary>Starts a sweep over a source: documents not marked seen before <see cref="RemoveUnseenAsync"/> are deleted.</summary>
    public ValueTask<SweepRun> BeginRunAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.Sweep);
        return Guard(() => BeginRunCoreAsync(collectionId, sourceId, cancellationToken));
    }

    /// <summary>
    /// Continues a sweep run <see cref="BeginRunAsync"/> started earlier, by the id it returned (<see cref="SweepRun.RunId"/>): what it
    /// already marked seen still counts, so a run resumed after a crash need not visit again what an earlier page of it already committed,
    /// to still remove what neither run offers. Meaningful only with a native sweep (<see cref="StoreCapabilities.Sweep"/>), whose seen marks
    /// survive the crash; default (not native): begins a new run instead, since this store's sweep keeps nothing between calls.
    /// </summary>
    public ValueTask<SweepRun> ContinueRunAsync(string collectionId, Guid sourceId, long runId, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.Sweep);
        return Guard(() => ContinueRunCoreAsync(collectionId, sourceId, runId, cancellationToken));
    }

    /// <summary>Marks documents of a sweep as still existing.</summary>
    public ValueTask MarkSeenAsync(SweepRun run, IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys)
        {
            DocumentKey.ThrowIfInvalid(key);
        }
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.Sweep);
        return keys.Count == 0 ? ValueTask.CompletedTask : Guard(() => MarkSeenCoreAsync(run, keys, cancellationToken));
    }

    /// <summary>Deletes the documents of the run's source that were not marked seen. Returns the number deleted.</summary>
    public async ValueTask<int> RemoveUnseenAsync(SweepRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.Sweep);
        var removed = await Guard(() => RemoveUnseenCoreAsync(run, cancellationToken));
        if (removed > 0)
        {
            await AdvanceGenerationAsync([run.CollectionId]);
        }
        return removed;
    }

    // ---------------------------------------------------------------- statistics, snapshot

    /// <summary>Counts and size of a collection.</summary>
    public ValueTask<StoreStatistics> GetStatisticsAsync(string collectionId, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.Statistics);
        return Guard(() => GetStatisticsCoreAsync(collectionId, cancellationToken));
    }

    /// <summary>
    /// Begins a read snapshot: read through <see cref="ReadSnapshot.Reader"/> and dispose the snapshot soon. With a Native store the
    /// reader sees the whole store as it was at this moment; <paramref name="collectionId"/> selects the generation the snapshot
    /// reports and watches.
    /// </summary>
    public ValueTask<ReadSnapshot> BeginReadSnapshotAsync(string collectionId, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.ReadSnapshot);
        return Guard(() => BeginReadSnapshotCoreAsync(collectionId, cancellationToken));
    }

    // ---------------------------------------------------------------- transfer

    /// <summary>Writes every document of a collection, with chunks, vectors and facts, in the neutral transfer format.</summary>
    public ValueTask ExportAsync(string collectionId, IStoreExportWriter writer, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentNullException.ThrowIfNull(writer);
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.Transfer);
        return Guard(() => ExportCoreAsync(collectionId, writer, cancellationToken));
    }

    /// <summary>
    /// Writes the documents of an export in the neutral transfer format. A store without <see cref="StoreFeature.Facts"/> imports the
    /// documents without their facts; ask <see cref="Capabilities"/> before to tell the user.
    /// </summary>
    public async ValueTask<ImportResult> ImportAsync(IStoreImportReader reader, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.Transfer);
        var facts = new FactCheckingReader(reader, Capabilities.IsCallable(StoreFeature.Facts));
        var result = await Guard(() => ImportCoreAsync(facts, cancellationToken));
        await AdvanceGenerationAsync(result.CollectionIds);
        return facts.Rejected.Count == 0 ? result : result with { Rejected = [.. result.Rejected, .. facts.Rejected] };
    }

    // ---------------------------------------------------------------- facts

    /// <summary>
    /// Writes facts for stored documents. Every set replaces the older one of its producer for its document; other sets stay. A set that is
    /// invalid (<see cref="FactRules"/>), has a kind of the engine, or was made from another content than the stored one is refused and
    /// reported, and the older set stays. All accepted sets become visible together. Write in batches of documents: every write makes
    /// readers look for changes.
    /// </summary>
    public async ValueTask<FactWriteResult> ReplaceFactSetsAsync(
        string collectionId, IReadOnlyList<FactSetWrite> writes, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentNullException.ThrowIfNull(writes);
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.Facts);
        var valid = new List<FactSetWrite>(writes.Count);
        var rejected = new List<DocumentRejection>();
        var identities = new HashSet<(Guid, string, string)>();
        foreach (var write in writes)
        {
            ArgumentNullException.ThrowIfNull(write, nameof(writes));
            var reason = DocumentKey.Validate(write.Key) ?? FactRules.ValidateForeign(write.Set);
            if (reason is null && string.IsNullOrEmpty(write.ContentHash))
            {
                reason = EngineMessage.Create(EngineMessageCodes.DocumentInvalid, ("Reason", "the content hash is empty"));
            }
            if (reason is null && !identities.Add((write.SourceId, write.Key, write.Set.Producer)))
            {
                reason = new EngineMessage(EngineMessageCodes.DuplicateKeyInBatch);
            }
            if (reason is null)
            {
                valid.Add(write);
            }
            else
            {
                rejected.Add(new DocumentRejection(collectionId, write.SourceId, write.Key, reason));
            }
        }
        if (valid.Count == 0)
        {
            return new FactWriteResult(0, rejected);
        }
        var result = await Guard(() => ReplaceFactSetsCoreAsync(collectionId, valid, cancellationToken));
        if (result.Written > 0)
        {
            await AdvanceGenerationAsync([collectionId]);
        }
        return result with { Rejected = [.. rejected, .. result.Rejected] };
    }

    /// <summary>Deletes all sets of one producer in a collection. Returns the number of sets.</summary>
    public async ValueTask<int> DeleteFactSetsAsync(string collectionId, string producer, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ThrowIfNoProducer(producer, nameof(producer));
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.Facts);
        var deleted = await Guard(() => DeleteFactSetsCoreAsync(collectionId, producer, cancellationToken));
        if (deleted > 0)
        {
            await AdvanceGenerationAsync([collectionId]);
        }
        return deleted;
    }

    /// <summary>Producer and version of every set of a source.</summary>
    public ValueTask<IReadOnlyList<FactSetState>> GetFactSetStatesAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.Facts);
        return Guard(() => GetFactSetStatesCoreAsync(collectionId, sourceId, cancellationToken));
    }

    /// <summary>
    /// The documents of a collection without a set of <paramref name="producer"/> in this <paramref name="version"/>, ordered by document id:
    /// the work list for <see cref="ReplaceFactSetsAsync"/>. A set with a problem counts as present.
    /// </summary>
    public ValueTask<PendingFactPage> GetPendingFactsPageAsync(
        string collectionId, string producer, string version, long? afterDocumentId, int limit, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ThrowIfNoProducer(producer, nameof(producer));
        ThrowIfInvalid(FactRules.IsVersion(version), nameof(version));
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxListLimit);
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.Facts);
        return Guard(() => GetPendingFactsPageCoreAsync(collectionId, producer, version, afterDocumentId, limit, cancellationToken));
    }

    /// <summary>One page of the facts that match a query, ordered by id.</summary>
    public ValueTask<FactPage> FindFactsAsync(FactQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateFilter(query.Filter);
        ValidateFactQuery(query);
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.Facts);
        return Guard(() => FindFactsCoreAsync(query, cancellationToken));
    }

    /// <summary>
    /// Records what relations lead to. An id that no longer exists, belongs to another collection or to a declaration is left out. Returns
    /// the number of links written or removed.
    /// </summary>
    public async ValueTask<int> SetFactLinksAsync(
        string collectionId, IReadOnlyList<FactLinkUpdate> updates, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentNullException.ThrowIfNull(updates);
        foreach (var update in updates)
        {
            ArgumentNullException.ThrowIfNull(update, nameof(updates));
            if (update.Link is { } link && FactRules.CheckLink(link) is { } reason)
            {
                throw new ArgumentException($"A link is invalid: {reason}.", nameof(updates));
            }
        }
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.Facts);
        if (updates.Count == 0)
        {
            return 0;
        }
        // The last one of several updates for the same fact counts.
        FactLinkUpdate[] distinct = [.. updates.Reverse().DistinctBy(update => update.FactId)];
        var updated = await Guard(() => SetFactLinksCoreAsync(collectionId, distinct, cancellationToken));
        if (updated > 0)
        {
            await AdvanceGenerationAsync([collectionId]);
        }
        return updated;
    }

    // ---------------------------------------------------------------- graph

    /// <summary>Replaces the whole graph of a collection.</summary>
    public async ValueTask ReplaceGraphAsync(string collectionId, GraphData graph, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentNullException.ThrowIfNull(graph);
        EnsureWritable(cancellationToken);
        EnsureCallable(StoreFeature.Graph);
        await Guard(() => ReplaceGraphCoreAsync(collectionId, graph, cancellationToken));
        await AdvanceGenerationAsync([collectionId]);
    }

    /// <summary>The graph of a collection; empty when the store keeps none.</summary>
    public ValueTask<GraphData> GetGraphAsync(string collectionId, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        EnsureOpen(cancellationToken);
        EnsureCallable(StoreFeature.Graph);
        return Guard(() => GetGraphCoreAsync(collectionId, cancellationToken));
    }

    // ================================================================ tier 1: required (abstract)

    /// <summary>Opens or creates the storage. Must not fail because of a capability.</summary>
    protected internal abstract ValueTask<StoreInfo> OpenCoreAsync(
        StoreOpenMode mode, StoreUpgradePolicy policy, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="GetFormatFingerprintAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<string?> GetFormatFingerprintCoreAsync(CancellationToken cancellationToken);

    /// <summary>Implements <see cref="SetFormatFingerprintAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask SetFormatFingerprintCoreAsync(string fingerprint, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="GetMetaAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<string?> GetMetaCoreAsync(string key, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="SetMetaAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask SetMetaCoreAsync(string key, string? value, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="GetDocumentStatesAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<IReadOnlyList<DocumentState>> GetDocumentStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken);

    /// <summary>
    /// Writes validated documents. Each document is atomic (all chunks or nothing). New chunks get positive ids greater than every
    /// chunk id the store has handed out before; ids are never reused, also after deletions (the in-memory ranker refreshes
    /// incrementally by reading the vectors after its highest loaded id). A document whose content hash and analyzer
    /// fingerprint equal the stored ones keeps its chunks and vectors (only its other fields change). Otherwise its chunks are
    /// replaced and its old vectors removed.
    /// </summary>
    protected internal abstract ValueTask UpsertDocumentsCoreAsync(IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="UpdateRevisionsAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<int> UpdateRevisionsCoreAsync(
        string collectionId, IReadOnlyList<RevisionUpdate> updates, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="GetDocumentsAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<IReadOnlyList<StoredDocument>> GetDocumentsCoreAsync(
        IReadOnlyList<long> documentIds, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="FindDocumentAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<StoredDocument?> FindDocumentCoreAsync(
        string collectionId, Guid sourceId, string key, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="ListDocumentsAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<DocumentPage> ListDocumentsCoreAsync(DocumentListQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Implements <see cref="FindDocumentIdsAsync"/>; the arguments are already validated. Default: reads every document of the collection;
    /// a store with an index of the keys overrides it.
    /// </summary>
    [StoreFeatureMember(StoreFeature.KeyPrefixSearch)]
    protected internal virtual async ValueTask<IReadOnlyList<long>> FindDocumentIdsCoreAsync(
        string collectionId, string keyPrefix, CancellationToken cancellationToken)
    {
        var ids = new List<long>();
        long? cursor = null;
        do
        {
            var page = await ListDocumentsCoreAsync(
                new DocumentListQuery(collectionId) { AfterId = cursor, Limit = MaxListLimit }, cancellationToken);
            ids.AddRange(page.Items.Where(document => document.Key.StartsWith(keyPrefix, StringComparison.Ordinal)).Select(document => document.Id));
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return ids;
    }

    /// <summary>Implements <see cref="GetChunksAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<IReadOnlyList<StoredChunk>> GetChunksCoreAsync(
        IReadOnlyList<long> chunkIds, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="GetDocumentChunkPageAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<IReadOnlyList<StoredChunk>> GetDocumentChunkPageCoreAsync(
        long documentId, int fromOrdinal, int count, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="GetSectionsAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<IReadOnlyList<DocumentSection>> GetSectionsCoreAsync(long documentId, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="GetDocumentContentAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<string?> GetDocumentContentCoreAsync(long documentId, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="KeywordSearchAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchCoreAsync(KeywordQuery query, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="GetPendingEmbeddingsPageAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<PendingChunkPage> GetPendingEmbeddingsPageCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="StoreEmbeddingsAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask StoreEmbeddingsCoreAsync(
        string collectionId, string model, IReadOnlyList<ChunkEmbedding> embeddings, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="ReadVectorsAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<VectorPage> ReadVectorsCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken);

    /// <summary>Deletes documents by key in one transaction (the store batches internally).</summary>
    protected internal abstract ValueTask<int> DeleteDocumentsCoreAsync(
        string collectionId, Guid sourceId, IReadOnlyCollection<string> keys, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="DeleteSourceAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask<int> DeleteSourceCoreAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken);

    /// <summary>Implements <see cref="DeleteCollectionAsync"/>; the arguments are already validated.</summary>
    protected internal abstract ValueTask DeleteCollectionCoreAsync(string collectionId, CancellationToken cancellationToken);

    // ================================================================ tier 2: optional (virtual, engine-shipped defaults)

    /// <summary>Default (Emulated): collects the chunks, then one <see cref="UpsertDocumentsCoreAsync"/>. Memory is not bounded.</summary>
    [StoreFeatureMember(StoreFeature.StreamedWrite)]
    protected internal virtual async ValueTask<UpsertResult> UpsertStreamedDocumentCoreAsync(
        IndexDocument document, IAsyncEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken)
    {
        var collected = new List<DocumentChunk>();
        int? previous = null;
        await foreach (var chunk in chunks.WithCancellation(cancellationToken))
        {
            if (ValidateNextChunk(previous, chunk) is { } reason)
            {
                return new UpsertResult(0, [new DocumentRejection(document.CollectionId, document.SourceId, document.Key, reason)]);
            }
            previous = chunk.Ordinal;
            collected.Add(chunk);
        }
        cancellationToken.ThrowIfCancellationRequested();
        await UpsertDocumentsCoreAsync([document with { Chunks = collected }], cancellationToken);
        return new UpsertResult(1, []);
    }

    /// <summary>Default (Emulated): pages through <see cref="ReadVectorsCoreAsync"/>.</summary>
    [StoreFeatureMember(StoreFeature.BulkVectorLoad)]
    protected internal virtual async IAsyncEnumerable<StoredVector> LoadVectorsCoreAsync(
        string collectionId, string model, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long? cursor = null;
        do
        {
            var page = await ReadVectorsCoreAsync(collectionId, model, cursor, VectorPageSize, cancellationToken);
            foreach (var vector in page.Items)
            {
                yield return vector;
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
    }

    /// <summary>
    /// Default (Emulated): one <see cref="ReadVectorsCoreAsync"/> call per chunk id (the first vector after <c>id - 1</c>).
    /// </summary>
    [StoreFeatureMember(StoreFeature.VectorRead)]
    protected internal virtual async ValueTask<IReadOnlyList<StoredVector>> GetVectorsCoreAsync(
        string collectionId, string model, IReadOnlyList<long> chunkIds, CancellationToken cancellationToken)
    {
        var vectors = new List<StoredVector>(chunkIds.Count);
        foreach (var chunkId in chunkIds)
        {
            if (chunkId <= 0)
            {
                continue;
            }
            var page = await ReadVectorsCoreAsync(collectionId, model, chunkId - 1, 1, cancellationToken);
            if (page.Items.Count > 0 && page.Items[0].ChunkId == chunkId)
            {
                vectors.Add(page.Items[0]);
            }
        }
        return vectors;
    }

    /// <summary>Default (NotSupported): the engine ranks vectors in memory.</summary>
    [StoreFeatureMember(StoreFeature.VectorSearch)]
    protected internal virtual ValueTask<IReadOnlyList<VectorHit>> SearchVectorsCoreAsync(
        VectorQuery query, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.VectorSearch);

    /// <summary>Default (NoOp): nothing to maintain.</summary>
    [StoreFeatureMember(StoreFeature.VectorIndexMaintenance)]
    protected internal virtual ValueTask MaintainVectorIndexCoreAsync(string collectionId, string model, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    /// <summary>Default (NoOp): vectors of inactive models are kept.</summary>
    [StoreFeatureMember(StoreFeature.PruneEmbeddings)]
    protected internal virtual ValueTask<long> PruneEmbeddingsCoreAsync(
        IReadOnlyCollection<string> activeModels, CancellationToken cancellationToken) => ValueTask.FromResult(0L);

    /// <summary>
    /// Implements <see cref="PruneModelEmbeddingsAsync"/>; the arguments are already validated. A store that declares Generation Native
    /// raises the collection's counter in the same transaction when it removed a vector. Default (NotSupported).
    /// </summary>
    [StoreFeatureMember(StoreFeature.CollectionEmbeddingPrune)]
    protected internal virtual ValueTask<long> PruneModelEmbeddingsCoreAsync(
        string collectionId, string model, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.CollectionEmbeddingPrune);

    /// <summary>
    /// Implements <see cref="ListCollectionsAsync"/>: every collection with a document or a graph, each once, in any order. Default
    /// (NotSupported).
    /// </summary>
    [StoreFeatureMember(StoreFeature.CollectionList)]
    protected internal virtual ValueTask<IReadOnlyList<string>> ListCollectionsCoreAsync(CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.CollectionList);

    /// <summary>Default (NotSupported): vectors are per chunk.</summary>
    [StoreFeatureMember(StoreFeature.Deduplication)]
    protected internal virtual ValueTask<long> ReuseEmbeddingsCoreAsync(string collectionId, string model, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.Deduplication);

    /// <summary>
    /// Default (Emulated): the counter <c>engine.generation.&lt;collection&gt;</c> in meta, raised by the entry points after every
    /// committed write. A store that declares Generation Native raises its own counter inside its write transactions.
    /// </summary>
    [StoreFeatureMember(StoreFeature.Generation)]
    protected internal virtual async ValueTask<long> GetGenerationCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        var value = await GetMetaCoreAsync(GenerationMetaKeyPrefix + collectionId, cancellationToken);
        return value is null ? 0 : long.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Default (Emulated): takes the keys of <see cref="GetDocumentStatesCoreAsync"/> as the unseen set. Documents written after
    /// <c>BeginRun</c> are not in the set and survive. Not atomic with the last write: a crash leaves old documents for the next run.
    /// Above <see cref="EmulatedSweepSpillThreshold"/> keys the unseen and seen sets live in temporary files (deleted when the run
    /// ends or is abandoned), so memory stays bounded during a long run.
    /// </summary>
    [StoreFeatureMember(StoreFeature.Sweep)]
    protected internal virtual async ValueTask<SweepRun> BeginRunCoreAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        var states = await GetDocumentStatesCoreAsync(collectionId, sourceId, cancellationToken);
        EmulatedSweep sweep;
        if (states.Count > _sweepSpillThreshold)
        {
            var keys = new string[states.Count];
            for (var i = 0; i < keys.Length; i++)
            {
                keys[i] = states[i].Key;
            }
            sweep = new EmulatedSweep(this, SpilledKeySet.Create(keys, _sweepSpillThreshold, SpillDirectory()));
        }
        else
        {
            var unseen = new HashSet<string>(states.Count, StringComparer.Ordinal);
            foreach (var state in states)
            {
                unseen.Add(state.Key);
            }
            sweep = new EmulatedSweep(this, unseen);
        }
        return new SweepRun(collectionId, sourceId, Interlocked.Increment(ref _emulatedRunCounter), sweep);
    }

    /// <summary>Implements <see cref="ContinueRunAsync"/>; the arguments are already validated. Default: begins a new run instead.</summary>
    [StoreFeatureMember(StoreFeature.Sweep)]
    protected internal virtual ValueTask<SweepRun> ContinueRunCoreAsync(
        string collectionId, Guid sourceId, long runId, CancellationToken cancellationToken) =>
        BeginRunCoreAsync(collectionId, sourceId, cancellationToken);

    /// <summary>Implements <see cref="MarkSeenAsync"/>; the arguments are already validated.</summary>
    [StoreFeatureMember(StoreFeature.Sweep)]
    protected internal virtual ValueTask MarkSeenCoreAsync(SweepRun run, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var sweep = EmulatedSweep.Of(this, run);
        lock (sweep.Gate)
        {
            if (sweep.Spilled is { } spilled)
            {
                spilled.MarkSeen(keys);
            }
            else
            {
                foreach (var key in keys)
                {
                    sweep.Unseen?.Remove(key);
                }
            }
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>Implements <see cref="RemoveUnseenAsync"/>; the arguments are already validated.</summary>
    [StoreFeatureMember(StoreFeature.Sweep)]
    protected internal virtual async ValueTask<int> RemoveUnseenCoreAsync(SweepRun run, CancellationToken cancellationToken)
    {
        var sweep = EmulatedSweep.Of(this, run);
        IReadOnlyCollection<string> unseen;
        lock (sweep.Gate)
        {
            unseen = sweep.TakeUnseen();
        }
        try
        {
            return unseen.Count == 0 ? 0 : await DeleteDocumentsCoreAsync(run.CollectionId, run.SourceId, unseen, cancellationToken);
        }
        finally
        {
            (unseen as IDisposable)?.Dispose();
        }
    }

    /// <summary>Default (Emulated): counts by paging through the document list; vector count and sizes unknown.</summary>
    [StoreFeatureMember(StoreFeature.Statistics)]
    protected internal virtual async ValueTask<StoreStatistics> GetStatisticsCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        long documents = 0, chunks = 0;
        long? cursor = null;
        do
        {
            var page = await ListDocumentsCoreAsync(
                new DocumentListQuery(collectionId) { AfterId = cursor, Limit = StatisticsPageSize }, cancellationToken);
            foreach (var document in page.Items)
            {
                documents++;
                chunks += document.ChunkCount;
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return new StoreStatistics(documents, chunks, Vectors: null, SizeBytes: null);
    }

    /// <summary>
    /// Default (Emulated): nothing is held. The snapshot's reader is this store, and a multi-call read is repeated when the
    /// generation moved. A store that discards its content when it opens (schema reset) must keep the generation metas rising, so
    /// that a snapshot taken before the reset is never current again, or override this member.
    /// </summary>
    [StoreFeatureMember(StoreFeature.ReadSnapshot)]
    protected internal virtual async ValueTask<ReadSnapshot> BeginReadSnapshotCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        EnsureCallable(StoreFeature.Generation);
        var generation = await GetGenerationCoreAsync(collectionId, cancellationToken);
        return new ReadSnapshot(
            collectionId, generation, this, async ct => await Guard(() => GetGenerationCoreAsync(collectionId, ct)) == generation);
    }

    /// <summary>Default (NotSupported).</summary>
    [StoreFeatureMember(StoreFeature.Transfer)]
    protected internal virtual ValueTask ExportCoreAsync(string collectionId, IStoreExportWriter writer, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.Transfer);

    /// <summary>Default (NotSupported). Implementations validate every document with <see cref="ValidateDocument"/>.</summary>
    [StoreFeatureMember(StoreFeature.Transfer)]
    protected internal virtual ValueTask<ImportResult> ImportCoreAsync(IStoreImportReader reader, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.Transfer);

    /// <summary>Default (NotSupported).</summary>
    [StoreFeatureMember(StoreFeature.Graph)]
    protected internal virtual ValueTask ReplaceGraphCoreAsync(string collectionId, GraphData graph, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.Graph);

    /// <summary>Default (NotSupported).</summary>
    [StoreFeatureMember(StoreFeature.Graph)]
    protected internal virtual ValueTask<GraphData> GetGraphCoreAsync(string collectionId, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.Graph);

    /// <summary>
    /// Implements <see cref="ReplaceFactSetsAsync"/>; every set is already validated. Refuses a set with
    /// <see cref="EngineMessageCodes.FactsOutdated"/> when the document is gone or has another content hash, and writes the others in one
    /// transaction. Default (NotSupported).
    /// </summary>
    [StoreFeatureMember(StoreFeature.Facts)]
    protected internal virtual ValueTask<FactWriteResult> ReplaceFactSetsCoreAsync(
        string collectionId, IReadOnlyList<FactSetWrite> writes, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.Facts);

    /// <summary>Default (NotSupported).</summary>
    [StoreFeatureMember(StoreFeature.Facts)]
    protected internal virtual ValueTask<int> DeleteFactSetsCoreAsync(string collectionId, string producer, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.Facts);

    /// <summary>Default (NotSupported).</summary>
    [StoreFeatureMember(StoreFeature.Facts)]
    protected internal virtual ValueTask<IReadOnlyList<FactSetState>> GetFactSetStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.Facts);

    /// <summary>Default (NotSupported).</summary>
    [StoreFeatureMember(StoreFeature.Facts)]
    protected internal virtual ValueTask<PendingFactPage> GetPendingFactsPageCoreAsync(
        string collectionId, string producer, string version, long? afterDocumentId, int limit, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.Facts);

    /// <summary>Implements <see cref="FindFactsAsync"/>. Compare names with <see cref="FoldedName(FactQuery)"/>. Default (NotSupported).</summary>
    [StoreFeatureMember(StoreFeature.Facts)]
    protected internal virtual ValueTask<FactPage> FindFactsCoreAsync(FactQuery query, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.Facts);

    /// <summary>Default (NotSupported).</summary>
    [StoreFeatureMember(StoreFeature.Facts)]
    protected internal virtual ValueTask<int> SetFactLinksCoreAsync(
        string collectionId, IReadOnlyList<FactLinkUpdate> updates, CancellationToken cancellationToken) =>
        throw new StoreFeatureNotSupportedException(StoreFeature.Facts);

    /// <summary>Default (Emulated): a new random id under <see cref="InstanceIdMetaKey"/> in meta.</summary>
    [StoreFeatureMember(StoreFeature.InstanceId)]
    protected internal virtual async ValueTask<string> RenewInstanceIdCoreAsync(CancellationToken cancellationToken)
    {
        var id = NewInstanceId();
        await SetMetaCoreAsync(InstanceIdMetaKey, id, cancellationToken);
        return id;
    }

    /// <summary>
    /// Turns an exception of the store's technology (for example a database error) into an engine exception with an
    /// <see cref="IEngineMessageException.ErrorCode"/>; null leaves it as it is. The entry points call it for everything a
    /// <c>…Core</c> member throws. Default: null.
    /// </summary>
    protected internal virtual Exception? TranslateFailure(Exception exception) => null;

    /// <summary>Releases the store's resources. Default: nothing to release.</summary>
    protected internal virtual ValueTask DisposeCoreAsync() => ValueTask.CompletedTask;

    // ================================================================ helpers for stores

    /// <summary>A new random <see cref="StoreInfo.InstanceId"/>: 32 lower-case hexadecimal digits.</summary>
    protected internal static string NewInstanceId() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// The form of <see cref="DocumentFact.Name"/> that a store keeps beside the name and compares with <see cref="FoldedName(FactQuery)"/>: the
    /// invariant lower case of .NET, so that every store finds the same names. Null without a name.
    /// </summary>
    protected internal static string? FoldedName(DocumentFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        return fact.StoredFoldedName ?? fact.Name?.ToLowerInvariant();
    }

    /// <summary>The asked name in the form of <see cref="FoldedName(DocumentFact)"/>. Null when the query names none.</summary>
    protected internal static string? FoldedName(FactQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return query.StoredFoldedName ?? query.Name?.ToLowerInvariant();
    }

    /// <summary>
    /// The result of <see cref="GetSectionsAsync"/> from the chunks of a document: one section per distinct heading path in reading order, with
    /// the ordinal of its first chunk, its level and its line range (<see cref="DocumentSection.Lines"/>). A section reaches to the last chunk
    /// before a chunk outside it (a heading path that does not start with its own, or none); a heading path that comes again later adds no
    /// second section and does not extend the first one.
    /// </summary>
    /// <param name="chunks">Ordinal, heading path and lines of every chunk of the document, ordered by ordinal.</param>
    protected internal static IReadOnlyList<DocumentSection> CollectSections(
        IEnumerable<(int Ordinal, IReadOnlyList<string>? HeadingPath, LineRange? Lines)> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var sections = new List<SectionBuilder>();
        var seen = new HashSet<IReadOnlyList<string>>(HeadingPathComparer.Instance);
        var open = new List<SectionBuilder>();
        foreach (var (ordinal, path, lines) in chunks)
        {
            open.RemoveAll(section => path is null || !StartsWith(path, section.Path));
            if (path is not null && seen.Add(path))
            {
                var section = new SectionBuilder(path, ordinal);
                sections.Add(section);
                open.Add(section);
            }
            foreach (var section in open)
            {
                section.Add(lines);
            }
        }
        return [.. sections.Select(section => section.Build())];
    }

    private static bool StartsWith(IReadOnlyList<string> path, IReadOnlyList<string> start)
    {
        if (start.Count > path.Count)
        {
            return false;
        }
        for (var i = 0; i < start.Count; i++)
        {
            if (!string.Equals(path[i], start[i], StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Validates a document against the document rules; returns null when valid.</summary>
    protected internal static EngineMessage? ValidateDocument(IndexDocument document, bool requireNoChunks)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (CollectionId.Validate(document.CollectionId) is { } collectionReason)
        {
            return collectionReason;
        }
        if (!document.IsKeyProtected && DocumentKey.Validate(document.Key) is { } keyReason)
        {
            return keyReason;
        }
        if (DocumentKind.Validate(document.Kind) is { } kindReason)
        {
            return kindReason;
        }
        if (ChangeToken.Validate(document.ChangeToken) is { } tokenReason)
        {
            return tokenReason;
        }
        if (string.IsNullOrEmpty(document.ContentHash))
        {
            return EngineMessage.Create(EngineMessageCodes.DocumentInvalid, ("Reason", "the content hash is empty"));
        }
        if (document.Chunks is null)
        {
            return EngineMessage.Create(EngineMessageCodes.DocumentInvalid, ("Reason", "the chunk list is null"));
        }
        if (requireNoChunks && document.Chunks.Count > 0)
        {
            return EngineMessage.Create(EngineMessageCodes.DocumentInvalid, ("Reason", "a streamed document carries its chunks in the stream"));
        }
        int? previous = null;
        foreach (var chunk in document.Chunks)
        {
            if (ValidateNextChunk(previous, chunk) is { } chunkReason)
            {
                return chunkReason;
            }
            previous = chunk.Ordinal;
        }
        return null;
    }

    /// <summary>Validates the next chunk of a document: non-null, ordinal non-negative and greater than the previous one.</summary>
    protected internal static EngineMessage? ValidateNextChunk(int? previousOrdinal, DocumentChunk? chunk)
    {
        if (chunk is null || chunk.Text is null || string.IsNullOrEmpty(chunk.TextHash))
        {
            return EngineMessage.Create(EngineMessageCodes.DocumentInvalid, ("Reason", "a chunk is null or has no text"));
        }
        return chunk.Ordinal < 0 || (previousOrdinal is { } previous && chunk.Ordinal <= previous)
            ? new EngineMessage(EngineMessageCodes.ChunkOrdinalsInvalid)
            : null;
    }

    private static void ValidateFilter(SearchFilter? filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(filter.CollectionIds, nameof(filter));
        if (filter.CollectionIds.Count == 0)
        {
            throw new ArgumentException("A search needs at least one collection.", nameof(filter));
        }
        foreach (var collectionId in filter.CollectionIds)
        {
            CollectionId.ThrowIfInvalid(collectionId);
        }
        if (filter.KeyPrefix is not null)
        {
            DocumentKey.ThrowIfInvalid(filter.KeyPrefix);
        }
        if (filter.Kinds is not null)
        {
            foreach (var kind in filter.Kinds)
            {
                if (DocumentKind.Validate(kind) is { } reason)
                {
                    throw new EngineValidationException(reason);
                }
            }
        }
    }

    private static void ValidateFactQuery(FactQuery query)
    {
        ThrowIfInvalid(query.Kinds?.All(FactRules.IsKind) ?? true, nameof(query.Kinds));
        ThrowIfInvalid(query.Producers?.All(FactRules.IsProducer) ?? true, nameof(query.Producers));
        ValidateFactKeys(query.Keys, nameof(query.Keys));
        ValidateFactKeys(query.Targets, nameof(query.Targets));
        ThrowIfInvalid(query.Parent is null || FactRules.IsKey(query.Parent), nameof(query.Parent));
        ThrowIfInvalid(query.Name is null || FactRules.IsKey(query.Name), nameof(query.Name));
        ThrowIfInvalid(Enum.IsDefined(query.Shape), nameof(query.Shape));
        ThrowIfInvalid(Enum.IsDefined(query.NameMatch), nameof(query.NameMatch));
        if (query.Document is { } document)
        {
            CollectionId.ThrowIfInvalid(document.CollectionId);
            DocumentKey.ThrowIfInvalid(document.Key);
        }
        foreach (var collectionId in (query.LinkedCollectionIds ?? []).Concat(query.LinkScope ?? []))
        {
            CollectionId.ThrowIfInvalid(collectionId);
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(query.MinCertainty, 0, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.MinCertainty, DocumentFact.MaxCertainty, nameof(query));
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, MaxListLimit, nameof(query));
    }

    private static void ValidateFactKeys(IReadOnlyList<string>? keys, string member)
    {
        if (keys is not null)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(keys.Count, MaxFactKeys, member);
            ThrowIfInvalid(keys.All(FactRules.IsKey), member);
        }
    }

    private static void ThrowIfNoProducer(string producer, string parameter)
    {
        ArgumentNullException.ThrowIfNull(producer, parameter);
        ThrowIfInvalid(FactRules.IsProducer(producer), parameter);
    }

    private static void ThrowIfInvalid(bool isValid, string name)
    {
        if (!isValid)
        {
            throw new ArgumentException($"A value of {name} breaks the rules of facts (FactRules).", name);
        }
    }

    private void EnsureOpen(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsOpen)
        {
            throw new StoreNotOpenException();
        }
    }

    private void EnsureWritable(CancellationToken cancellationToken)
    {
        EnsureOpen(cancellationToken);
        if (OpenMode == StoreOpenMode.ReadOnly)
        {
            throw new StoreReadOnlyException();
        }
    }

    private void EnsureCallable(StoreFeature feature)
    {
        if (!Capabilities.IsCallable(feature))
        {
            throw new StoreFeatureNotSupportedException(feature);
        }
    }

    /// <summary>A write must not lose facts silently.</summary>
    private void EnsureFactsCallable(IndexDocument document)
    {
        if (document.FactSets is { Count: > 0 })
        {
            EnsureCallable(StoreFeature.Facts);
        }
    }

    /// <summary>
    /// Raises the emulated generation counter after a committed write. Runs without cancellation: the write is already committed and
    /// readers must see that the generation moved.
    /// </summary>
    private async ValueTask AdvanceGenerationAsync(IEnumerable<string> collectionIds)
    {
        if (Capabilities.Generation != CapabilityLevel.Emulated)
        {
            return;
        }
        foreach (var collectionId in collectionIds.Distinct(StringComparer.Ordinal))
        {
            var key = GenerationMetaKeyPrefix + collectionId;
            var current = await Guard(() => GetMetaCoreAsync(key, CancellationToken.None));
            var next = (current is null ? 0 : long.Parse(current, NumberStyles.None, CultureInfo.InvariantCulture)) + 1;
            await Guard(() => SetMetaCoreAsync(key, next.ToString(CultureInfo.InvariantCulture), CancellationToken.None));
        }
    }

    /// <summary>The id from meta. A store that has none, or was just reset, gets a new one when it is writable.</summary>
    private async ValueTask<StoreInfo> WithEmulatedInstanceIdAsync(StoreInfo info, StoreOpenMode mode, CancellationToken cancellationToken)
    {
        await EmulatedInstanceIdGate.WaitAsync(cancellationToken);
        try
        {
            var stored = await GetMetaCoreAsync(InstanceIdMetaKey, cancellationToken);
            if (mode == StoreOpenMode.ReadOnly || (stored is not null && !info.WasReset))
            {
                return info with { InstanceId = stored };
            }
            return info with
            {
                InstanceId = await RenewInstanceIdCoreAsync(cancellationToken),
                PreviousInstanceId = info.PreviousInstanceId ?? stored,
            };
        }
        finally
        {
            EmulatedInstanceIdGate.Release();
        }
    }

    private async ValueTask Guard(Func<ValueTask> core)
    {
        try
        {
            await core();
        }
        catch (Exception exception) when (TranslateFailure(exception) is { } translated)
        {
            throw translated;
        }
    }

    private async ValueTask<T> Guard<T>(Func<ValueTask<T>> core)
    {
        try
        {
            return await core();
        }
        catch (Exception exception) when (TranslateFailure(exception) is { } translated)
        {
            throw translated;
        }
    }

    private async IAsyncEnumerable<T> GuardStream<T>(IAsyncEnumerable<T> items, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var enumerator = items.GetAsyncEnumerator(cancellationToken);
        while (await Guard(enumerator.MoveNextAsync))
        {
            yield return enumerator.Current;
        }
    }

    private string SpillDirectory()
    {
        // Only a folder the store's code chose (never input data); confined to an existing absolute folder.
        var directory = Path.GetFullPath(EmulatedSweepSpillDirectory ?? Path.GetTempPath());
        return Directory.Exists(directory)
            ? directory
            : throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.TemporaryFolderMissing));
    }

    /// <summary>
    /// Checks the facts of an import by the same rules as those of a write, except the reserved kind prefix: an export may have facts of the
    /// engine. For a store without facts they are left out.
    /// </summary>
    private sealed class FactCheckingReader(IStoreImportReader inner, bool hasFacts) : IStoreImportReader
    {
        public List<DocumentRejection> Rejected { get; } = [];

        public async IAsyncEnumerable<ExportedDocument> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var exported in inner.ReadAsync(cancellationToken).WithCancellation(cancellationToken))
            {
                if (exported?.Document is not { FactSets: { } sets } document)
                {
                    yield return exported!;
                }
                else if (!hasFacts)
                {
                    yield return exported with { Document = document with { FactSets = null } };
                }
                else if (FactRules.ValidateSets(sets) is { } reason)
                {
                    Rejected.Add(new DocumentRejection(document.CollectionId, document.SourceId, document.Key, reason));
                }
                else
                {
                    yield return exported;
                }
            }
        }
    }

    /// <summary>The state of one emulated sweep run: the unseen keys in memory, or spilled to temporary files.</summary>
    private sealed class EmulatedSweep
    {
        public EmulatedSweep(IndexStoreBase owner, HashSet<string> unseen)
        {
            Owner = owner;
            Unseen = unseen;
        }

        public EmulatedSweep(IndexStoreBase owner, SpilledKeySet spilled)
        {
            Owner = owner;
            Spilled = spilled;
        }

        public Lock Gate { get; } = new();

        public HashSet<string>? Unseen { get; private set; }

        public SpilledKeySet? Spilled { get; private set; }

        private IndexStoreBase Owner { get; }

        public static EmulatedSweep Of(IndexStoreBase store, SweepRun run) =>
            run.StoreState is EmulatedSweep sweep && ReferenceEquals(sweep.Owner, store)
                ? sweep
                : throw new ArgumentException("The sweep run was not started by this store.", nameof(run));

        /// <summary>The keys never marked seen; the run is finished afterwards (a second call returns none). Caller holds the gate.</summary>
        public IReadOnlyCollection<string> TakeUnseen()
        {
            if (Spilled is { } spilled)
            {
                Spilled = null;
                using (spilled)
                {
                    return spilled.TakeUnseen();
                }
            }
            string[] unseen = Unseen is null ? [] : [.. Unseen];
            Unseen = null;
            return unseen;
        }
    }

    private sealed class SectionBuilder(IReadOnlyList<string> path, int firstOrdinal)
    {
        private int? _start;
        private int _end;
        private bool _hasAllLines = true;

        public IReadOnlyList<string> Path => path;

        public void Add(LineRange? lines)
        {
            if (lines is not { } range)
            {
                _hasAllLines = false;
                return;
            }
            _start ??= range.Start;
            _end = Math.Max(_end, range.End);
        }

        public DocumentSection Build() => new(path, firstOrdinal)
        {
            Lines = _hasAllLines && _start is { } start ? new LineRange(start, Math.Max(start, _end)) : null,
        };
    }

    private sealed class HeadingPathComparer : IEqualityComparer<IReadOnlyList<string>>
    {
        public static readonly HeadingPathComparer Instance = new();

        public bool Equals(IReadOnlyList<string>? x, IReadOnlyList<string>? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && x.Count == y.Count && StartsWith(x, y));

        public int GetHashCode(IReadOnlyList<string> obj)
        {
            var hash = new HashCode();
            foreach (var heading in obj)
            {
                hash.Add(heading, StringComparer.Ordinal);
            }
            return hash.ToHashCode();
        }
    }
}
