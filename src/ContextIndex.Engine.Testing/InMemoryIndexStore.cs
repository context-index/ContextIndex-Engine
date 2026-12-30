// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Testing;

/// <summary>Storage shared by the <see cref="InMemoryIndexStore"/> instances that "reopen" it.</summary>
public sealed class InMemoryStorage
{
    internal readonly Lock Gate = new();
    internal readonly Dictionary<string, string> Meta = new(StringComparer.Ordinal);
    internal readonly SortedDictionary<long, StoredDocument> Documents = [];
    internal readonly SortedDictionary<long, StoredChunk> Chunks = [];
    internal readonly Dictionary<(long ChunkId, string Model), float[]> Vectors = [];
    internal readonly Dictionary<(string Collection, Guid Source, string Key), long> Identities = [];
    internal readonly Dictionary<long, List<long>> ChunksByDocument = [];
    internal readonly Dictionary<long, List<string>> ModelsByChunk = [];
    internal bool SchemaCreated;
    internal bool SchemaOutdated;
    internal string? FormatFingerprint;
    internal long NextDocumentId = 1;
    internal long NextChunkId = 1;

    /// <summary>True once a store opened this storage in a mode that may create the schema.</summary>
    public bool HasSchema
    {
        get
        {
            lock (Gate)
            {
                return SchemaCreated;
            }
        }
    }

    /// <summary>The next open that may upgrade discards the content, as a store does with an older schema.</summary>
    public void MarkSchemaOutdated()
    {
        lock (Gate)
        {
            SchemaOutdated = SchemaCreated;
        }
    }

    /// <summary>
    /// Discards everything but the id counters and the generation counters, which rise by one: a snapshot taken before the reset is
    /// never current again (the rule of the emulated read snapshot). Caller holds the gate.
    /// </summary>
    internal void Reset()
    {
        var generations = Meta.Where(pair => pair.Key.StartsWith(IndexStoreBase.GenerationMetaKeyPrefix, StringComparison.Ordinal)).ToArray();
        var instanceId = Meta.GetValueOrDefault(IndexStoreBase.InstanceIdMetaKey);
        Meta.Clear();
        if (instanceId is not null)
        {
            Meta[IndexStoreBase.InstanceIdMetaKey] = instanceId; // The open that resets reports it and replaces it.
        }
        foreach (var (key, value) in generations)
        {
            Meta[key] = (long.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
        }
        Documents.Clear();
        Chunks.Clear();
        Vectors.Clear();
        Identities.Clear();
        ChunksByDocument.Clear();
        ModelsByChunk.Clear();
        FormatFingerprint = null;
        SchemaOutdated = false;
    }
}

/// <summary>
/// A store that implements only the required (abstract) members of <see cref="IndexStoreBase"/>: every optional feature runs on the
/// engine-shipped default (Emulated, NoOp or NotSupported). It checks that the defaults work and is the test double of engine and
/// host tests.
/// </summary>
public class InMemoryIndexStore(InMemoryStorage storage) : IndexStoreBase
{
    public InMemoryIndexStore()
        : this(new InMemoryStorage())
    {
    }

    public InMemoryStorage Storage { get; } = storage;

    protected override ValueTask<StoreInfo> OpenCoreAsync(StoreOpenMode mode, StoreUpgradePolicy policy, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            if (!Storage.SchemaCreated)
            {
                if (policy == StoreUpgradePolicy.NoUpgrades)
                {
                    throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSchemaMissing));
                }
                Storage.SchemaCreated = true;
            }
            var wasReset = Storage.SchemaOutdated;
            if (wasReset)
            {
                if (policy == StoreUpgradePolicy.NoUpgrades)
                {
                    throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSchemaOutdated));
                }
                Storage.Reset();
            }
            return ValueTask.FromResult(new StoreInfo(Storage.FormatFingerprint, 1, wasReset));
        }
    }

    protected override ValueTask<string?> GetFormatFingerprintCoreAsync(CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            return ValueTask.FromResult(Storage.FormatFingerprint);
        }
    }

    protected override ValueTask SetFormatFingerprintCoreAsync(string fingerprint, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            Storage.FormatFingerprint = fingerprint;
        }
        return ValueTask.CompletedTask;
    }

    protected override ValueTask<string?> GetMetaCoreAsync(string key, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            return ValueTask.FromResult(Storage.Meta.GetValueOrDefault(key));
        }
    }

    protected override ValueTask SetMetaCoreAsync(string key, string? value, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            if (value is null)
            {
                Storage.Meta.Remove(key);
            }
            else
            {
                Storage.Meta[key] = value;
            }
        }
        return ValueTask.CompletedTask;
    }

    protected override ValueTask<IReadOnlyList<DocumentState>> GetDocumentStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            IReadOnlyList<DocumentState> states =
            [
                .. Storage.Documents.Values
                    .Where(d => d.CollectionId == collectionId && d.SourceId == sourceId)
                    .Select(d => new DocumentState(d.SourceId, d.Key, d.ChangeToken, d.ContentHash, d.AnalyzerFingerprint)),
            ];
            return ValueTask.FromResult(states);
        }
    }

    protected override ValueTask UpsertDocumentsCoreAsync(IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (Storage.Gate)
        {
            foreach (var document in documents)
            {
                var existing = Find(document.CollectionId, document.SourceId, document.Key);
                var keepChunks = existing is not null
                    && existing.ContentHash == document.ContentHash
                    && existing.AnalyzerFingerprint == document.AnalyzerFingerprint;
                var id = existing?.Id ?? Storage.NextDocumentId++;
                // Same text, only the analyzer fingerprint changed: a new chunk with the same text as an old one keeps its vectors,
                // read here because RemoveChunks below is about to take them from the old chunk.
                Dictionary<string, Queue<List<(string Model, float[] Vector)>>>? carryable = null;
                if (existing is not null && !keepChunks && existing.ContentHash == document.ContentHash)
                {
                    carryable = new(StringComparer.Ordinal);
                    foreach (var chunkId in Storage.ChunksByDocument.GetValueOrDefault(existing.Id, []))
                    {
                        var bundle = Storage.ModelsByChunk.GetValueOrDefault(chunkId, [])
                            .Select(model => (model, Storage.Vectors[(chunkId, model)])).ToList();
                        var hash = Storage.Chunks[chunkId].TextHash;
                        (carryable.TryGetValue(hash, out var bundles) ? bundles : carryable[hash] = []).Enqueue(bundle);
                    }
                }
                if (existing is not null && !keepChunks)
                {
                    RemoveChunks(existing.Id);
                }
                if (!keepChunks)
                {
                    foreach (var chunk in document.Chunks)
                    {
                        var chunkId = Storage.NextChunkId++;
                        if (!Storage.ChunksByDocument.TryGetValue(id, out var list))
                        {
                            Storage.ChunksByDocument[id] = list = [];
                        }
                        list.Add(chunkId);
                        Storage.Chunks[chunkId] = new StoredChunk
                        {
                            Id = chunkId,
                            DocumentId = id,
                            Ordinal = chunk.Ordinal,
                            Text = chunk.Text,
                            SearchText = chunk.SearchText,
                            TextHash = chunk.TextHash,
                            Lines = chunk.Lines,
                            HeadingPath = chunk.HeadingPath is null ? null : [.. chunk.HeadingPath],
                            Page = chunk.Page,
                        };
                        if (carryable is not null && carryable.TryGetValue(chunk.TextHash, out var bundles) && bundles.TryDequeue(out var carried))
                        {
                            foreach (var (model, vector) in carried)
                            {
                                Storage.Vectors[(chunkId, model)] = vector;
                                (Storage.ModelsByChunk.TryGetValue(chunkId, out var models) ? models : Storage.ModelsByChunk[chunkId] = []).Add(model);
                            }
                        }
                    }
                }
                Storage.Identities[(document.CollectionId, document.SourceId, document.Key)] = id;
                Storage.Documents[id] = new StoredDocument
                {
                    Id = id,
                    CollectionId = document.CollectionId,
                    SourceId = document.SourceId,
                    Key = document.Key,
                    Kind = document.Kind,
                    ContentHash = document.ContentHash,
                    ChangeToken = document.ChangeToken,
                    Title = document.Title,
                    Language = document.Language,
                    AnalyzerFingerprint = document.AnalyzerFingerprint,
                    Attributes = new Dictionary<string, string>(
                        document.Attributes ?? new Dictionary<string, string>(), StringComparer.Ordinal),
                    ChunkCount = keepChunks ? existing!.ChunkCount : document.Chunks.Count,
                };
            }
        }
        return ValueTask.CompletedTask;
    }

    protected override ValueTask<int> UpdateRevisionsCoreAsync(
        string collectionId, IReadOnlyList<RevisionUpdate> updates, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            var updated = 0;
            foreach (var update in updates)
            {
                if (Find(collectionId, update.SourceId, update.Key) is { } document)
                {
                    Storage.Documents[document.Id] = document with { ChangeToken = update.ChangeToken };
                    updated++;
                }
            }
            return ValueTask.FromResult(updated);
        }
    }

    protected override ValueTask<IReadOnlyList<StoredDocument>> GetDocumentsCoreAsync(
        IReadOnlyList<long> documentIds, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            IReadOnlyList<StoredDocument> documents =
                [.. documentIds.Where(Storage.Documents.ContainsKey).Select(id => Storage.Documents[id])];
            return ValueTask.FromResult(documents);
        }
    }

    protected override ValueTask<StoredDocument?> FindDocumentCoreAsync(
        string collectionId, Guid sourceId, string key, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            return ValueTask.FromResult(Find(collectionId, sourceId, key));
        }
    }

    protected override ValueTask<DocumentPage> ListDocumentsCoreAsync(DocumentListQuery query, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            var items = Storage.Documents.Values
                .Where(d => d.CollectionId == query.CollectionId && d.Id > (query.AfterId ?? 0))
                .Where(d => query.SourceId is null || d.SourceId == query.SourceId)
                .Where(d => query.Kind is null || d.Kind == query.Kind)
                .Where(d => query.Language is null || d.Language == query.Language)
                .Take(query.Limit + 1)
                .ToList();
            if (items.Count > query.Limit)
            {
                items.RemoveAt(items.Count - 1);
                return ValueTask.FromResult(new DocumentPage(items, items[^1].Id));
            }
            return ValueTask.FromResult(new DocumentPage(items, null));
        }
    }

    protected override ValueTask<IReadOnlyList<StoredChunk>> GetChunksCoreAsync(
        IReadOnlyList<long> chunkIds, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            IReadOnlyList<StoredChunk> chunks = [.. chunkIds.Where(Storage.Chunks.ContainsKey).Select(id => Storage.Chunks[id])];
            return ValueTask.FromResult(chunks);
        }
    }

    protected override ValueTask<IReadOnlyList<StoredChunk>> GetDocumentChunkPageCoreAsync(
        long documentId, int fromOrdinal, int count, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            IReadOnlyList<StoredChunk> chunks =
            [
                .. Storage.Chunks.Values
                    .Where(c => c.DocumentId == documentId && c.Ordinal >= fromOrdinal)
                    .OrderBy(c => c.Ordinal)
                    .Take(count),
            ];
            return ValueTask.FromResult(chunks);
        }
    }

    protected override ValueTask<IReadOnlyList<DocumentSection>> GetSectionsCoreAsync(long documentId, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            return ValueTask.FromResult(CollectSections(
                [.. Storage.Chunks.Values.Where(c => c.DocumentId == documentId).OrderBy(c => c.Ordinal).Select(c => (c.Ordinal, c.HeadingPath, c.Lines))]));
        }
    }

    protected override ValueTask<string?> GetDocumentContentCoreAsync(long documentId, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            if (!Storage.Documents.ContainsKey(documentId))
            {
                return ValueTask.FromResult<string?>(null);
            }
            return ValueTask.FromResult<string?>(string.Join('\n',
                Storage.Chunks.Values.Where(c => c.DocumentId == documentId).OrderBy(c => c.Ordinal).Select(c => c.Text)));
        }
    }

    protected override ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchCoreAsync(KeywordQuery query, CancellationToken cancellationToken)
    {
        var terms = query.Terms.Where(t => !string.IsNullOrWhiteSpace(t)).ToHashSet(StringComparer.Ordinal);
        string[] prefixes = [.. query.PrefixTerms.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal)];
        lock (Storage.Gate)
        {
            if (query.LeaveOutCommonTerms)
            {
                var passages = Storage.Chunks.Values.Select(c => Tokenize(c.SearchText ?? c.Text).ToHashSet(StringComparer.Ordinal)).ToList();
                var limit = KeywordQuery.CommonTermLimit(passages.Count);
                var rare = terms.Where(term => passages.Count(words => words.Contains(term)) <= limit).ToHashSet(StringComparer.Ordinal);
                string[] rarePrefixes =
                    [.. prefixes.Where(prefix => passages.Count(words => words.Any(word => word.StartsWith(prefix, StringComparison.Ordinal))) <= limit)];
                (terms, prefixes) = rare.Count + rarePrefixes.Length == 0 ? (terms, prefixes) : (rare, rarePrefixes);
            }
            var hits = new List<KeywordHit>();
            foreach (var chunk in Storage.Chunks.Values)
            {
                var document = Storage.Documents[chunk.DocumentId];
                if (!Matches(document, query.Filter))
                {
                    continue;
                }
                var score = Tokenize(chunk.SearchText ?? chunk.Text)
                    .Sum(word => (terms.Contains(word) ? 1 : 0) + prefixes.Count(prefix => word.StartsWith(prefix, StringComparison.Ordinal)));
                if (score > 0)
                {
                    hits.Add(new KeywordHit(chunk.Id, document.Id, document.SourceId, document.Key, document.Kind, score));
                }
            }
            IReadOnlyList<KeywordHit> ranked =
                [.. hits.OrderByDescending(h => h.Score).ThenBy(h => h.ChunkId).Take(query.Limit)];
            return ValueTask.FromResult(ranked);
        }
    }

    protected override ValueTask<PendingChunkPage> GetPendingEmbeddingsPageCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            var items = Storage.Chunks.Values
                .Where(c => c.Id > (afterChunkId ?? 0)
                    && Storage.Documents[c.DocumentId].CollectionId == collectionId
                    && !Storage.Vectors.ContainsKey((c.Id, model)))
                .Take(limit + 1)
                .Select(c => new PendingChunk(c.Id, c.DocumentId, c.Text, c.SearchText, c.TextHash)
                {
                    Title = Storage.Documents[c.DocumentId].Title,
                    HeadingPath = c.HeadingPath,
                })
                .ToList();
            if (items.Count > limit)
            {
                items.RemoveAt(items.Count - 1);
                return ValueTask.FromResult(new PendingChunkPage(items, items[^1].ChunkId));
            }
            return ValueTask.FromResult(new PendingChunkPage(items, null));
        }
    }

    protected override ValueTask StoreEmbeddingsCoreAsync(
        string collectionId, string model, IReadOnlyList<ChunkEmbedding> embeddings, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            foreach (var embedding in embeddings)
            {
                if (Storage.Chunks.TryGetValue(embedding.ChunkId, out var chunk)
                    && Storage.Documents[chunk.DocumentId].CollectionId == collectionId)
                {
                    Storage.Vectors[(embedding.ChunkId, model)] = embedding.Vector.ToArray();
                    if (!Storage.ModelsByChunk.TryGetValue(embedding.ChunkId, out var models))
                    {
                        Storage.ModelsByChunk[embedding.ChunkId] = models = [];
                    }
                    if (!models.Contains(model, StringComparer.Ordinal))
                    {
                        models.Add(model);
                    }
                }
            }
        }
        return ValueTask.CompletedTask;
    }

    protected override ValueTask<VectorPage> ReadVectorsCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            var items = Storage.Chunks.Values
                .Where(c => c.Id > (afterChunkId ?? 0) && Storage.Documents[c.DocumentId].CollectionId == collectionId)
                .Where(c => Storage.Vectors.ContainsKey((c.Id, model)))
                .Take(limit + 1)
                .Select(c =>
                {
                    var document = Storage.Documents[c.DocumentId];
                    return new StoredVector(c.Id, c.DocumentId, document.SourceId, document.Kind, document.Language,
                        Storage.Vectors[(c.Id, model)].ToArray());
                })
                .ToList();
            if (items.Count > limit)
            {
                items.RemoveAt(items.Count - 1);
                return ValueTask.FromResult(new VectorPage(items, items[^1].ChunkId));
            }
            return ValueTask.FromResult(new VectorPage(items, null));
        }
    }

    protected override ValueTask<int> DeleteDocumentsCoreAsync(
        string collectionId, Guid sourceId, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var keySet = keys.ToHashSet(StringComparer.Ordinal);
        lock (Storage.Gate)
        {
            return ValueTask.FromResult(RemoveDocuments(d =>
                d.CollectionId == collectionId && d.SourceId == sourceId && keySet.Contains(d.Key)));
        }
    }

    protected override ValueTask<int> DeleteSourceCoreAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            return ValueTask.FromResult(RemoveDocuments(d => d.CollectionId == collectionId && d.SourceId == sourceId));
        }
    }

    protected override ValueTask DeleteCollectionCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        lock (Storage.Gate)
        {
            RemoveDocuments(d => d.CollectionId == collectionId);
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>Words: maximal runs of letters, digits and combining marks.</summary>
    internal static IEnumerable<string> Tokenize(string text)
    {
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var inWord = i < text.Length && IsWordCharacter(text, i);
            if (inWord && start < 0)
            {
                start = i;
            }
            else if (!inWord && start >= 0)
            {
                yield return text[start..i];
                start = -1;
            }
        }
    }

    private static bool IsWordCharacter(string text, int index) => CharUnicodeInfo.GetUnicodeCategory(text, index) switch
    {
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber
            or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber or UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Surrogate => true,
        _ => false,
    };

    private static bool Matches(StoredDocument document, SearchFilter filter) =>
        filter.CollectionIds.Contains(document.CollectionId, StringComparer.Ordinal)
        && (filter.SourceIds is null || filter.SourceIds.Contains(document.SourceId))
        && (filter.KeyPrefix is null || document.Key.StartsWith(filter.KeyPrefix, StringComparison.Ordinal))
        && (filter.Kinds is null || filter.Kinds.Contains(document.Kind, StringComparer.Ordinal))
        && (filter.Languages is null || (document.Language is { } language && filter.Languages.Contains(language, StringComparer.Ordinal)));

    private StoredDocument? Find(string collectionId, Guid sourceId, string key) =>
        Storage.Identities.TryGetValue((collectionId, sourceId, key), out var id) ? Storage.Documents[id] : null;

    private int RemoveDocuments(Func<StoredDocument, bool> predicate)
    {
        var doomed = Storage.Documents.Values.Where(predicate).Select(d => d.Id).ToList();
        foreach (var id in doomed)
        {
            RemoveChunks(id);
            var document = Storage.Documents[id];
            Storage.Identities.Remove((document.CollectionId, document.SourceId, document.Key));
            Storage.Documents.Remove(id);
        }
        return doomed.Count;
    }

    private void RemoveChunks(long documentId)
    {
        if (!Storage.ChunksByDocument.Remove(documentId, out var chunkIds))
        {
            return;
        }
        foreach (var chunkId in chunkIds)
        {
            Storage.Chunks.Remove(chunkId);
            if (Storage.ModelsByChunk.Remove(chunkId, out var models))
            {
                foreach (var model in models)
                {
                    Storage.Vectors.Remove((chunkId, model));
                }
            }
        }
    }
}
