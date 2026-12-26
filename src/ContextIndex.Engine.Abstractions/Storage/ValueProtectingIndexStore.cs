// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using ContextIndex.Engine.Facts;

namespace ContextIndex.Engine.Storage;

/// <summary>
/// A store decorator that encrypts the values the inner store keeps (encryption at rest) with an <see cref="IStoreValueCodec"/> of the host.
/// It works over any store (SQLite, PostgreSQL, in memory, a host's own) without a change to it, and passes the store contract tests.
/// <list type="bullet">
/// <item>Encrypted, a new random nonce per write: the text of every passage (with its keyword text, see below), document attribute values,
/// values of fact attributes, graph node labels.</item>
/// <item>Encrypted deterministically (equal values give equal cipher texts, because the store compares them): the content hash of a
/// document, the hash of a passage, the title and every heading of the heading path (unless
/// <see cref="ValueProtectionOptions.RandomizeTitlesAndHeadings"/>), and of a fact the key, target, parent, name and the key of
/// its link. A query for a part of a name (<see cref="FactNameMatch.Prefix"/>, <see cref="FactNameMatch.Contains"/>) reads and decrypts all facts
/// that match its other conditions.</item>
/// <item>Replaced by keyed tokens: the keyword text. Every word (letters, digits, marks; lower case) becomes a token of
/// <see cref="IStoreValueCodec.KeywordToken"/>, and the query terms are turned into the same tokens, so the store's own full-text index
/// and its ranking work unchanged, without plain text. Stemming, language rules and prefix terms of the store no longer apply: only whole
/// words match.</item>
/// <item>Plain, because the store filters, joins or orders by them: collection ids, source ids, document keys, kinds, languages, change
/// tokens, analyzer fingerprints, attribute names, ordinals, lines, pages, store ids, meta values, graph node ids and kinds, of a fact the
/// kind, producer, version, problem, certainty and the state and collection of its link, and the vectors (the store and the engine rank
/// them). <see cref="Options"/> protects vectors, meta values and document keys too, and can randomize titles and headings.</item>
/// </list>
/// Over a store that keeps its keyword index in memory (<see cref="IMemoryKeywordIndexStore"/>) no keyword tokens are written: the store builds the
/// index from the decrypted texts, and its own language rules apply.
/// The first writable open stores a check value in meta (<see cref="KeyCheckMetaKey"/>); an open with another key fails with
/// <see cref="EngineMessageCodes.StoreKeyMismatch"/>. A value that cannot be decrypted fails the read with
/// <see cref="EngineMessageCodes.StoreValueUnreadable"/>. Reads through a held read snapshot are decrypted as well. To change the key,
/// or to protect a store that was written without this decorator, copy the collections into a new store (export and import, feature
/// <see cref="StoreFeature.Transfer"/>) or rebuild them from their sources.
/// </summary>
public sealed class ValueProtectingIndexStore : DelegatingIndexStore
{
    /// <summary>Meta key of the check value that tells whether the store's values were protected with the same key.</summary>
    public const string KeyCheckMetaKey = "engine.value_protection.check";

    /// <summary>The prefix of every protected value in the inner store.</summary>
    private const string Prefix = "ev1:";

    /// <summary>Hexadecimal digits written with the letters a to p: a token is one word for every full-text tokenizer and stemmer.</summary>
    private const string TokenDigits = "abcdefghijklmnop";

    private const int TokenBytes = 12;

    /// <summary>Facts read at once to compare their names.</summary>
    private const int NamePageSize = 1_000;
    private const byte Utf8Tag = (byte)'U';
    private const byte Utf16Tag = (byte)'W';
    private const byte HasSearchText = 1;

    private static readonly byte[] KeyCheckValue = Encoding.ASCII.GetBytes("ContextIndex.Engine value protection check");

    private const string KeyContext = "document-key";
    private const string MetaContextPrefix = "meta:";
    private const string VectorContextPrefix = "vector:";

    /// <summary>
    /// Bytes of a protected vector in one number. A whole number below 2^24 is exact in a float32 and always finite, so every store keeps it
    /// unchanged; the raw bytes could be NaN, which PostgreSQL refuses.
    /// </summary>
    private const int BytesPerNumber = 3;
    private const int NumberLimit = 1 << (8 * BytesPerNumber);

    private readonly IStoreValueCodec _codec;

    // The store below whose keyword index is in memory, or null.
    private readonly IMemoryKeywordIndexStore? _memoryKeywords;

    /// <summary>
    /// Decorates <paramref name="inner"/>, which must not be open yet; it is disposed with the decorator unless <paramref
    /// name="leaveInnerOpen"/> is true. The codec is not disposed.
    /// </summary>
    /// <param name="inner">The store that keeps the protected values.</param>
    /// <param name="codec">The host's cipher and key.</param>
    /// <param name="leaveInnerOpen">Whether disposing the decorator leaves the inner store open.</param>
    public ValueProtectingIndexStore(IndexStoreBase inner, IStoreValueCodec codec, bool leaveInnerOpen = false)
        : base(inner, leaveInnerOpen)
    {
        ArgumentNullException.ThrowIfNull(codec);
        _codec = codec;
        for (var store = inner; ; store = ((DelegatingIndexStore)store).Inner)
        {
            if (store is IMemoryKeywordIndexStore { KeepsKeywordIndexInMemory: true } memory)
            {
                _memoryKeywords = memory;
            }
            if (_memoryKeywords is not null || store is not DelegatingIndexStore)
            {
                break;
            }
        }
    }

    /// <summary>What is protected besides the texts. The store must always be opened with the options it was made with.</summary>
    public ValueProtectionOptions Options
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = ValueProtectionOptions.Default;

    /// <summary>
    /// Those of the inner store; without <see cref="StoreFeature.VectorSearch"/> when the vectors are protected, and without
    /// <see cref="StoreFeature.KeyPrefixSearch"/> when the document keys are.
    /// </summary>
    public override StoreCapabilities Capabilities => Inner.Capabilities with
    {
        VectorSearch = Options.ProtectVectors ? CapabilityLevel.NotSupported : Inner.Capabilities.VectorSearch,
        KeyPrefixSearch = Options.ProtectDocumentKeys ? CapabilityLevel.NotSupported : Inner.Capabilities.KeyPrefixSearch,
    };

    // ---------------------------------------------------------------- open

    /// <summary>
    /// Opens the inner store and checks the key and the options against the stored check value; the first writable open stores it. A keyword index
    /// in memory is built after the check, so a wrong key is reported as one.
    /// </summary>
    protected internal override async ValueTask<StoreInfo> OpenCoreAsync(
        StoreOpenMode mode, StoreUpgradePolicy policy, CancellationToken cancellationToken)
    {
        _memoryKeywords?.UseKeywordTextReader((text, _) =>
        {
            var (plain, searchText) = UnprotectPassage(text);
            return searchText ?? plain;
        });
        var info = await base.OpenCoreAsync(mode, policy, cancellationToken);
        await CheckKeyAsync(mode, cancellationToken);
        if (_memoryKeywords is not null)
        {
            await _memoryKeywords.LoadKeywordIndexAsync(cancellationToken);
        }
        return info;
    }

    private async ValueTask CheckKeyAsync(StoreOpenMode mode, CancellationToken cancellationToken)
    {
        var expected = CheckValue();
        var check = await Inner.GetMetaCoreAsync(KeyCheckMetaKey, cancellationToken);
        if (check is null)
        {
            if (mode == StoreOpenMode.ReadWrite)
            {
                await Inner.SetMetaCoreAsync(KeyCheckMetaKey, ToText(_codec.Protect(expected, deterministic: false)), cancellationToken);
            }
            return;
        }
        byte[] plain;
        try
        {
            plain = check.StartsWith(Prefix, StringComparison.Ordinal)
                ? _codec.Unprotect(Convert.FromBase64String(check[Prefix.Length..]))
                : [];
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreKeyMismatch));
        }
        if (!plain.AsSpan().SequenceEqual(expected))
        {
            throw new StoreUnavailableException(new EngineMessage(plain.AsSpan().StartsWith(KeyCheckValue)
                ? EngineMessageCodes.StoreProtectionMismatch
                : EngineMessageCodes.StoreKeyMismatch));
        }
    }

    /// <summary>
    /// The check value with the names of the options that are on. Without one it is the value of an engine that has no options; such an engine
    /// refuses a store with options because of its key check.
    /// </summary>
    private byte[] CheckValue() =>
    [
        .. KeyCheckValue,
        .. Encoding.ASCII.GetBytes(string.Concat(
            Options.ProtectVectors ? " vectors" : "",
            Options.ProtectMetaValues ? " meta" : "",
            Options.ProtectDocumentKeys ? " keys" : "",
            Options.RandomizeTitlesAndHeadings ? " random-headings" : "",
            _memoryKeywords is not null ? " memory-keywords" : "")),
    ];

    // ---------------------------------------------------------------- meta

    /// <inheritdoc/>
    protected internal override async ValueTask<string?> GetMetaCoreAsync(string key, CancellationToken cancellationToken)
    {
        var value = await base.GetMetaCoreAsync(key, cancellationToken);
        return value is not null && IsProtectedMeta(key) ? Decode(UnprotectBytes(value, MetaContextPrefix + key)) : value;
    }

    /// <inheritdoc/>
    protected internal override ValueTask SetMetaCoreAsync(string key, string? value, CancellationToken cancellationToken) =>
        base.SetMetaCoreAsync(
            key,
            value is not null && IsProtectedMeta(key)
                ? ToText(_codec.Protect(Encode(value), deterministic: false, MetaContextPrefix + key))
                : value,
            cancellationToken);

    /// <summary>The defaults of the inner store read the generations and the store id themselves.</summary>
    private bool IsProtectedMeta(string key) =>
        Options.ProtectMetaValues && key != KeyCheckMetaKey && key != InstanceIdMetaKey
        && !key.StartsWith(GenerationMetaKeyPrefix, StringComparison.Ordinal);

    // ---------------------------------------------------------------- writes

    /// <inheritdoc/>
    protected internal override ValueTask UpsertDocumentsCoreAsync(IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken) =>
        base.UpsertDocumentsCoreAsync([.. documents.Select(document => ProtectDocument(document, withChunks: true))], cancellationToken);

    /// <inheritdoc/>
    protected internal override async ValueTask<UpsertResult> UpsertStreamedDocumentCoreAsync(
        IndexDocument document, IAsyncEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken)
    {
        var result = await base.UpsertStreamedDocumentCoreAsync(
            ProtectDocument(document, withChunks: false), ProtectChunks(chunks, cancellationToken), cancellationToken);
        return result with { Rejected = UnprotectRejected(result.Rejected) };
    }

    /// <inheritdoc/>
    protected internal override ValueTask<int> UpdateRevisionsCoreAsync(
        string collectionId, IReadOnlyList<RevisionUpdate> updates, CancellationToken cancellationToken) =>
        base.UpdateRevisionsCoreAsync(
            collectionId,
            Options.ProtectDocumentKeys ? [.. updates.Select(update => update with { Key = ProtectKey(update.Key) })] : updates,
            cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<int> DeleteDocumentsCoreAsync(
        string collectionId, Guid sourceId, IReadOnlyCollection<string> keys, CancellationToken cancellationToken) =>
        base.DeleteDocumentsCoreAsync(collectionId, sourceId, ProtectKeys(keys), cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask MarkSeenCoreAsync(SweepRun run, IReadOnlyCollection<string> keys, CancellationToken cancellationToken) =>
        base.MarkSeenCoreAsync(run, ProtectKeys(keys), cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask StoreEmbeddingsCoreAsync(
        string collectionId, string model, IReadOnlyList<ChunkEmbedding> embeddings, CancellationToken cancellationToken) =>
        base.StoreEmbeddingsCoreAsync(
            collectionId, model,
            Options.ProtectVectors ? [.. embeddings.Select(embedding => embedding with { Vector = ProtectVector(model, embedding.Vector) })] : embeddings,
            cancellationToken);

    /// <inheritdoc/>
    protected internal override async ValueTask<ImportResult> ImportCoreAsync(IStoreImportReader reader, CancellationToken cancellationToken)
    {
        var result = await base.ImportCoreAsync(new ProtectingImportReader(this, reader), cancellationToken);
        return result with { Rejected = UnprotectRejected(result.Rejected) };
    }

    /// <inheritdoc/>
    protected internal override ValueTask ReplaceGraphCoreAsync(string collectionId, GraphData graph, CancellationToken cancellationToken) =>
        base.ReplaceGraphCoreAsync(collectionId, graph with
        {
            Nodes = [.. graph.Nodes.Select(node => node is null ? node! : node with
            {
                Label = Protect(node.Label, deterministic: false),
                DocumentKey = node.DocumentKey is null ? null : ProtectKey(node.DocumentKey),
            })],
        }, cancellationToken);

    /// <inheritdoc/>
    protected internal override async ValueTask<FactWriteResult> ReplaceFactSetsCoreAsync(
        string collectionId, IReadOnlyList<FactSetWrite> writes, CancellationToken cancellationToken)
    {
        var result = await base.ReplaceFactSetsCoreAsync(
            collectionId,
            [.. writes.Select(write => write with
            {
                Key = ProtectKey(write.Key),
                ContentHash = Protect(write.ContentHash, deterministic: true),
                Set = ProtectSet(write.Set),
            })],
            cancellationToken);
        return result with { Rejected = UnprotectRejected(result.Rejected) };
    }

    /// <inheritdoc/>
    protected internal override ValueTask<int> SetFactLinksCoreAsync(
        string collectionId, IReadOnlyList<FactLinkUpdate> updates, CancellationToken cancellationToken) =>
        base.SetFactLinksCoreAsync(collectionId, [.. updates.Select(update => update with { Link = ProtectLink(update.Link) })], cancellationToken);

    // ---------------------------------------------------------------- reads

    /// <inheritdoc/>
    protected internal override async ValueTask<IReadOnlyList<DocumentState>> GetDocumentStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        [.. (await base.GetDocumentStatesCoreAsync(collectionId, sourceId, cancellationToken))
            .Select(state => state with { Key = UnprotectKey(state.Key), ContentHash = Unprotect(state.ContentHash) })];

    /// <inheritdoc/>
    protected internal override async ValueTask<IReadOnlyList<StoredDocument>> GetDocumentsCoreAsync(
        IReadOnlyList<long> documentIds, CancellationToken cancellationToken) =>
        [.. (await base.GetDocumentsCoreAsync(documentIds, cancellationToken)).Select(UnprotectDocument)];

    /// <inheritdoc/>
    protected internal override async ValueTask<StoredDocument?> FindDocumentCoreAsync(
        string collectionId, Guid sourceId, string key, CancellationToken cancellationToken) =>
        await base.FindDocumentCoreAsync(collectionId, sourceId, ProtectKey(key), cancellationToken) is { } document ? UnprotectDocument(document) : null;

    /// <inheritdoc/>
    protected internal override async ValueTask<DocumentPage> ListDocumentsCoreAsync(DocumentListQuery query, CancellationToken cancellationToken)
    {
        var page = await base.ListDocumentsCoreAsync(query, cancellationToken);
        return page with { Items = [.. page.Items.Select(UnprotectDocument)] };
    }

    /// <inheritdoc/>
    protected internal override async ValueTask<IReadOnlyList<StoredChunk>> GetChunksCoreAsync(
        IReadOnlyList<long> chunkIds, CancellationToken cancellationToken) =>
        [.. (await base.GetChunksCoreAsync(chunkIds, cancellationToken)).Select(UnprotectChunk)];

    /// <inheritdoc/>
    protected internal override async ValueTask<IReadOnlyList<StoredChunk>> GetDocumentChunkPageCoreAsync(
        long documentId, int fromOrdinal, int count, CancellationToken cancellationToken) =>
        [.. (await base.GetDocumentChunkPageCoreAsync(documentId, fromOrdinal, count, cancellationToken)).Select(UnprotectChunk)];

    /// <summary>
    /// The store groups the sections by the deterministic cipher texts of the headings; they are decrypted here. Randomized headings it cannot
    /// group: then the passages are read page by page and grouped here.
    /// </summary>
    protected internal override async ValueTask<IReadOnlyList<DocumentSection>> GetSectionsCoreAsync(
        long documentId, CancellationToken cancellationToken)
    {
        if (!Options.RandomizeTitlesAndHeadings)
        {
            return [.. (await base.GetSectionsCoreAsync(documentId, cancellationToken))
                .Select(section => section with { HeadingPath = UnprotectPath(section.HeadingPath)! })];
        }
        var chunks = new List<(int Ordinal, IReadOnlyList<string>? HeadingPath, LineRange? Lines)>();
        var from = 0;
        while (true)
        {
            var page = await Inner.GetDocumentChunkPageCoreAsync(documentId, from, MaxListLimit, cancellationToken);
            foreach (var chunk in page)
            {
                chunks.Add((chunk.Ordinal, UnprotectPath(chunk.HeadingPath), chunk.Lines));
            }
            if (page.Count < MaxListLimit)
            {
                return CollectSections(chunks);
            }
            from = page[^1].Ordinal + 1;
        }
    }

    /// <summary>The passages are decrypted one page after the other and joined with a line feed, as the stores do.</summary>
    protected internal override async ValueTask<string?> GetDocumentContentCoreAsync(long documentId, CancellationToken cancellationToken)
    {
        if ((await Inner.GetDocumentsCoreAsync([documentId], cancellationToken)).Count == 0)
        {
            return null;
        }
        var content = new StringBuilder();
        var first = true;
        var from = 0;
        while (true)
        {
            var page = await Inner.GetDocumentChunkPageCoreAsync(documentId, from, MaxListLimit, cancellationToken);
            foreach (var chunk in page)
            {
                if (!first)
                {
                    content.Append('\n');
                }
                first = false;
                content.Append(UnprotectPassage(chunk.Text).Text);
            }
            if (page.Count < MaxListLimit)
            {
                return content.ToString();
            }
            from = page[^1].Ordinal + 1;
        }
    }

    /// <summary>
    /// The terms are turned into keyword tokens; the store never sees the words of the query. A store with its keyword index in memory has the
    /// words themselves and gets the query as it is.
    /// </summary>
    protected internal override async ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchCoreAsync(
        KeywordQuery query, CancellationToken cancellationToken)
    {
        ThrowIfKeyPrefixIsProtected(query.Filter);
        var hits = await base.KeywordSearchCoreAsync(_memoryKeywords is null ? ProtectQuery(query) : query, cancellationToken);
        return Options.ProtectDocumentKeys ? [.. hits.Select(hit => hit with { DocumentKey = UnprotectKey(hit.DocumentKey) })] : hits;
    }

    /// <summary>A protected key begins with nothing of its plain text, so the inner store cannot filter by a prefix.</summary>
    private void ThrowIfKeyPrefixIsProtected(SearchFilter filter)
    {
        if (filter.KeyPrefix is not null && Options.ProtectDocumentKeys)
        {
            throw new StoreFeatureNotSupportedException(StoreFeature.KeyPrefixSearch);
        }
    }

    /// <summary>
    /// The token of a word says nothing about its beginning, so a term of <see cref="KeywordQuery.PrefixTerms"/> is searched as a whole word.
    /// </summary>
    private KeywordQuery ProtectQuery(KeywordQuery query)
    {
        var terms = new List<string>(query.Terms.Count + query.PrefixTerms.Count);
        foreach (var term in query.Terms.Concat(query.PrefixTerms))
        {
            if (term is not null && Tokens(term) is { Length: > 0 } tokens)
            {
                terms.Add(tokens);
            }
        }
        return query with { OriginalText = string.Join(' ', terms), Terms = terms, PrefixTerms = [] };
    }

    /// <inheritdoc/>
    protected internal override async ValueTask<VectorPage> ReadVectorsCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken)
    {
        var page = await base.ReadVectorsCoreAsync(collectionId, model, afterChunkId, limit, cancellationToken);
        return Options.ProtectVectors ? page with { Items = [.. page.Items.Select(vector => UnprotectVector(model, vector))] } : page;
    }

    /// <inheritdoc/>
    protected internal override async ValueTask<IReadOnlyList<StoredVector>> GetVectorsCoreAsync(
        string collectionId, string model, IReadOnlyList<long> chunkIds, CancellationToken cancellationToken)
    {
        var vectors = await base.GetVectorsCoreAsync(collectionId, model, chunkIds, cancellationToken);
        return Options.ProtectVectors ? [.. vectors.Select(vector => UnprotectVector(model, vector))] : vectors;
    }

    /// <inheritdoc/>
    protected internal override async IAsyncEnumerable<StoredVector> LoadVectorsCoreAsync(
        string collectionId, string model, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var vector in base.LoadVectorsCoreAsync(collectionId, model, cancellationToken).WithCancellation(cancellationToken))
        {
            yield return Options.ProtectVectors ? UnprotectVector(model, vector) : vector;
        }
    }

    /// <summary>Not available with protected vectors: the inner store would rank cipher texts.</summary>
    protected internal override ValueTask<IReadOnlyList<VectorHit>> SearchVectorsCoreAsync(
        VectorQuery query, CancellationToken cancellationToken)
    {
        ThrowIfKeyPrefixIsProtected(query.Filter);
        return Options.ProtectVectors
            ? throw new StoreFeatureNotSupportedException(StoreFeature.VectorSearch)
            : base.SearchVectorsCoreAsync(query, cancellationToken);
    }

    /// <inheritdoc/>
    protected internal override async ValueTask<PendingChunkPage> GetPendingEmbeddingsPageCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken)
    {
        var page = await base.GetPendingEmbeddingsPageCoreAsync(collectionId, model, afterChunkId, limit, cancellationToken);
        return page with
        {
            Items = [.. page.Items.Select(pending =>
            {
                var (text, searchText) = UnprotectPassage(pending.Text);
                return pending with
                {
                    Text = text,
                    SearchText = searchText,
                    TextHash = Unprotect(pending.TextHash),
                    Title = UnprotectNullable(pending.Title),
                    HeadingPath = UnprotectPath(pending.HeadingPath),
                };
            })],
        };
    }

    /// <inheritdoc/>
    protected internal override ValueTask ExportCoreAsync(string collectionId, IStoreExportWriter writer, CancellationToken cancellationToken) =>
        base.ExportCoreAsync(collectionId, new UnprotectingExportWriter(this, writer), cancellationToken);

    /// <inheritdoc/>
    protected internal override async ValueTask<GraphData> GetGraphCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        var graph = await base.GetGraphCoreAsync(collectionId, cancellationToken);
        return graph.Nodes.Count == 0 ? graph : graph with
        {
            Nodes = [.. graph.Nodes.Select(node => node with
            {
                Label = Unprotect(node.Label),
                DocumentKey = node.DocumentKey is null ? null : UnprotectKey(node.DocumentKey),
            })],
        };
    }

    /// <inheritdoc/>
    protected internal override async ValueTask<IReadOnlyList<FactSetState>> GetFactSetStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        var states = await base.GetFactSetStatesCoreAsync(collectionId, sourceId, cancellationToken);
        return Options.ProtectDocumentKeys ? [.. states.Select(state => state with { Key = UnprotectKey(state.Key) })] : states;
    }

    /// <inheritdoc/>
    protected internal override async ValueTask<PendingFactPage> GetPendingFactsPageCoreAsync(
        string collectionId, string producer, string version, long? afterDocumentId, int limit, CancellationToken cancellationToken)
    {
        var page = await base.GetPendingFactsPageCoreAsync(collectionId, producer, version, afterDocumentId, limit, cancellationToken);
        return page with { Items = [.. page.Items.Select(pending => pending with
        {
            Key = UnprotectKey(pending.Key),
            ContentHash = Unprotect(pending.ContentHash),
        })] };
    }

    /// <summary>
    /// The store compares the deterministic cipher texts. It cannot compare a part of a name: then every fact that matches the other
    /// conditions is read and its name compared here.
    /// </summary>
    protected internal override async ValueTask<FactPage> FindFactsCoreAsync(FactQuery query, CancellationToken cancellationToken)
    {
        ThrowIfKeyPrefixIsProtected(query.Filter);
        var stored = query with
        {
            Keys = query.Keys?.Select(key => Protect(key, deterministic: true)).ToArray(),
            Targets = query.Targets?.Select(key => Protect(key, deterministic: true)).ToArray(),
            Parent = ProtectNullable(query.Parent),
            Document = query.Document is { } document ? document with { Key = ProtectKey(document.Key) } : null,
        };
        if (query.Name is null || query.NameMatch == FactNameMatch.Exact)
        {
            var name = ProtectNullable(query.Name?.ToLowerInvariant());
            var page = await base.FindFactsCoreAsync(stored with { Name = name, StoredFoldedName = name }, cancellationToken);
            return page with { Items = [.. page.Items.Select(UnprotectFact)] };
        }

        var asked = query.Name.ToLowerInvariant();
        var found = new List<StoredFact>();
        var after = query.AfterId;
        do
        {
            var page = await base.FindFactsCoreAsync(stored with { Name = null, AfterId = after, Limit = NamePageSize }, cancellationToken);
            foreach (var item in page.Items)
            {
                if (item.Fact.Name is null)
                {
                    continue;
                }
                var name = Unprotect(item.Fact.Name).ToLowerInvariant();
                if (query.NameMatch == FactNameMatch.Prefix ? name.StartsWith(asked, StringComparison.Ordinal) : name.Contains(asked, StringComparison.Ordinal))
                {
                    if (found.Count == query.Limit)
                    {
                        return new FactPage(found, found[^1].Id);
                    }
                    found.Add(UnprotectFact(item));
                }
            }
            after = page.NextCursor;
        }
        while (after is not null);
        return new FactPage(found, null);
    }

    /// <summary>
    /// Forwards. The reader of a held snapshot (the inner store's own) is wrapped in a decorator with the same codec, so reads inside the
    /// snapshot are decrypted too; disposing the snapshot closes the wrapper, then ends the inner snapshot.
    /// </summary>
    protected internal override async ValueTask<ReadSnapshot> BeginReadSnapshotCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        var snapshot = await Inner.BeginReadSnapshotCoreAsync(collectionId, cancellationToken);
        if (ReferenceEquals(snapshot.Reader, Inner))
        {
            return snapshot.WithReader(this);
        }
        var reader = new ValueProtectingIndexStore(snapshot.Reader, _codec, leaveInnerOpen: true) { Options = Options };
        reader.MarkOpenOver(snapshot.Reader);
        return new ReadSnapshot(snapshot.CollectionId, snapshot.Generation, reader, snapshot.IsCurrentAsync, async () =>
        {
            await reader.DisposeAsync();
            await snapshot.DisposeAsync();
        });
    }

    // ---------------------------------------------------------------- documents and passages

    private IndexDocument ProtectDocument(IndexDocument document, bool withChunks)
    {
        // A document that breaks the rules goes to the inner store unchanged, which rejects it.
        if (ValidateDocument(document, requireNoChunks: !withChunks) is not null)
        {
            return document;
        }
        return document with
        {
            Key = ProtectKey(document.Key),
            IsKeyProtected = Options.ProtectDocumentKeys,
            ContentHash = Protect(document.ContentHash, deterministic: true),
            Title = document.Title is null ? null : Protect(document.Title, DeterministicHeadings),
            Attributes = document.Attributes?.ToDictionary(pair => pair.Key, pair => pair.Value is null ? pair.Value! : Protect(pair.Value, deterministic: false), StringComparer.Ordinal),
            Chunks = withChunks ? [.. document.Chunks.Select(ProtectChunk)] : document.Chunks,
            FactSets = document.FactSets?.Select(ProtectSet).ToArray(),
        };
    }

    private FactSet ProtectSet(FactSet set) => set with { Facts = [.. set.Facts.Select(ProtectFact)] };

    private DocumentFact ProtectFact(DocumentFact fact) => fact with
    {
        Key = Protect(fact.Key, deterministic: true),
        Target = ProtectNullable(fact.Target),
        Name = ProtectNullable(fact.Name),
        StoredFoldedName = ProtectNullable(fact.Name?.ToLowerInvariant()),
        Parent = ProtectNullable(fact.Parent),
        Attributes = fact.Attributes?.ToDictionary(pair => pair.Key, pair => Protect(pair.Value, deterministic: false), StringComparer.Ordinal),
        Link = ProtectLink(fact.Link),
    };

    private FactLink? ProtectLink(FactLink? link) => link is null ? null : link with { Key = ProtectNullable(link.Key) };

    private StoredFact UnprotectFact(StoredFact stored) =>
        stored with { DocumentKey = UnprotectKey(stored.DocumentKey), Fact = UnprotectFact(stored.Fact) };

    private DocumentFact UnprotectFact(DocumentFact fact) => fact with
    {
        Key = Unprotect(fact.Key),
        Target = UnprotectNullable(fact.Target),
        Name = UnprotectNullable(fact.Name),
        Parent = UnprotectNullable(fact.Parent),
        Attributes = fact.Attributes?.ToDictionary(pair => pair.Key, pair => Unprotect(pair.Value), StringComparer.Ordinal),
        Link = fact.Link is { } link ? link with { Key = UnprotectNullable(link.Key) } : null,
    };

    private DocumentChunk ProtectChunk(DocumentChunk chunk) => new(
        chunk.Ordinal,
        ProtectPassage(chunk.Text, chunk.SearchText),
        _memoryKeywords is null ? Tokens(chunk.SearchText ?? chunk.Text) : null,
        Protect(chunk.TextHash, deterministic: true))
    {
        Lines = chunk.Lines,
        Page = chunk.Page,
        HeadingPath = ProtectPath(chunk.HeadingPath),
    };

    private async IAsyncEnumerable<DocumentChunk> ProtectChunks(
        IAsyncEnumerable<DocumentChunk> chunks, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var chunk in chunks.WithCancellation(cancellationToken))
        {
            // An invalid chunk goes on unchanged: the inner store rejects the document.
            yield return chunk is null || chunk.Text is null || string.IsNullOrEmpty(chunk.TextHash) ? chunk! : ProtectChunk(chunk);
        }
    }

    private StoredDocument UnprotectDocument(StoredDocument document) => document with
    {
        Key = UnprotectKey(document.Key),
        ContentHash = Unprotect(document.ContentHash),
        Title = UnprotectNullable(document.Title),
        Attributes = document.Attributes.ToDictionary(pair => pair.Key, pair => Unprotect(pair.Value), StringComparer.Ordinal),
    };

    private StoredChunk UnprotectChunk(StoredChunk chunk)
    {
        var (text, searchText) = UnprotectPassage(chunk.Text);
        return chunk with
        {
            Text = text,
            SearchText = searchText,
            TextHash = Unprotect(chunk.TextHash),
            HeadingPath = UnprotectPath(chunk.HeadingPath),
        };
    }

    private IndexDocument UnprotectExported(IndexDocument document) => document with
    {
        Key = UnprotectKey(document.Key),
        ContentHash = Unprotect(document.ContentHash),
        Title = UnprotectNullable(document.Title),
        Attributes = document.Attributes?.ToDictionary(pair => pair.Key, pair => Unprotect(pair.Value), StringComparer.Ordinal),
        Chunks = [.. document.Chunks.Select(chunk =>
        {
            var (text, searchText) = UnprotectPassage(chunk.Text);
            return new DocumentChunk(chunk.Ordinal, text, searchText, Unprotect(chunk.TextHash))
            {
                Lines = chunk.Lines,
                Page = chunk.Page,
                HeadingPath = UnprotectPath(chunk.HeadingPath),
            };
        })],
        FactSets = document.FactSets?.Select(set => set with { Facts = [.. set.Facts.Select(UnprotectFact)] }).ToArray(),
    };

    private List<string>? ProtectPath(IReadOnlyList<string>? path) =>
        path is null ? null : [.. path.Select(heading => Protect(heading, DeterministicHeadings))];

    private List<string>? UnprotectPath(IReadOnlyList<string>? path) => path is null ? null : [.. path.Select(Unprotect)];

    /// <summary>Whether the inner store may compare titles and headings.</summary>
    private bool DeterministicHeadings => !Options.RandomizeTitlesAndHeadings;

    // ---------------------------------------------------------------- document keys

    private string ProtectKey(string key) =>
        Options.ProtectDocumentKeys ? ToText(_codec.Protect(Encode(key), deterministic: true, KeyContext)) : key;

    private IReadOnlyCollection<string> ProtectKeys(IReadOnlyCollection<string> keys) =>
        Options.ProtectDocumentKeys ? [.. keys.Select(ProtectKey)] : keys;

    private string UnprotectKey(string stored) => Options.ProtectDocumentKeys ? Decode(UnprotectBytes(stored, KeyContext)) : stored;

    /// <summary>A document that broke the rules went to the inner store with its plain key, so a key that is no cipher text stays as it is.</summary>
    private IReadOnlyList<DocumentRejection> UnprotectRejected(IReadOnlyList<DocumentRejection> rejected)
    {
        if (!Options.ProtectDocumentKeys || rejected.Count == 0)
        {
            return rejected;
        }
        return [.. rejected.Select(rejection =>
        {
            try
            {
                return rejection.Key is null ? rejection : rejection with { Key = UnprotectKey(rejection.Key) };
            }
            catch (StoreUnavailableException)
            {
                return rejection;
            }
        })];
    }

    // ---------------------------------------------------------------- vectors

    /// <summary>
    /// The protected bytes of a vector as numbers: first the count of bytes, then <see cref="BytesPerNumber"/> bytes in each. It has about 1.4 times
    /// as many numbers as the vector.
    /// </summary>
    private float[] ProtectVector(string model, ReadOnlyMemory<float> vector)
    {
        var plain = new byte[vector.Length * sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(plain.AsSpan(i * sizeof(float)), vector.Span[i]);
        }
        var bytes = _codec.Protect(plain, deterministic: false, VectorContextPrefix + model);
        if (bytes.Length >= NumberLimit)
        {
            throw new ArgumentException("The vector is too long to be protected.", nameof(vector));
        }
        var numbers = new float[1 + (bytes.Length + BytesPerNumber - 1) / BytesPerNumber];
        numbers[0] = bytes.Length;
        for (var i = 0; i < bytes.Length; i += BytesPerNumber)
        {
            numbers[1 + i / BytesPerNumber] =
                bytes[i] | (i + 1 < bytes.Length ? bytes[i + 1] << 8 : 0) | (i + 2 < bytes.Length ? bytes[i + 2] << 16 : 0);
        }
        return numbers;
    }

    private StoredVector UnprotectVector(string model, StoredVector stored) => stored with { Vector = UnprotectVector(model, stored.Vector.Span) };

    private float[] UnprotectVector(string model, ReadOnlySpan<float> numbers)
    {
        if (numbers.IsEmpty || !IsNumber(numbers[0]) || numbers.Length != 1 + ((int)numbers[0] + BytesPerNumber - 1) / BytesPerNumber)
        {
            throw Unreadable();
        }
        var bytes = new byte[(int)numbers[0]];
        for (var i = 0; i < bytes.Length; i++)
        {
            var number = numbers[1 + i / BytesPerNumber];
            if (!IsNumber(number))
            {
                throw Unreadable();
            }
            bytes[i] = (byte)((int)number >> (8 * (i % BytesPerNumber)));
        }
        var plain = UnprotectBytes(bytes, VectorContextPrefix + model);
        if (plain.Length % sizeof(float) != 0)
        {
            throw Unreadable();
        }
        var vector = new float[plain.Length / sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = BinaryPrimitives.ReadSingleLittleEndian(plain.AsSpan(i * sizeof(float)));
        }
        return vector;
    }

    /// <summary>Whether <see cref="ProtectVector"/> writes such a number. False for NaN.</summary>
    private static bool IsNumber(float value) => value is >= 0 and < NumberLimit && value == MathF.Truncate(value);

    // ---------------------------------------------------------------- values

    /// <summary>The text of a passage and its keyword text (or none) as one protected value.</summary>
    private string ProtectPassage(string text, string? searchText)
    {
        var textBytes = Encode(text);
        var searchBytes = searchText is null ? [] : Encode(searchText);
        var plain = new byte[1 + sizeof(int) + textBytes.Length + searchBytes.Length];
        plain[0] = searchText is null ? (byte)0 : HasSearchText;
        BinaryPrimitives.WriteInt32LittleEndian(plain.AsSpan(1), textBytes.Length);
        textBytes.CopyTo(plain, 1 + sizeof(int));
        searchBytes.CopyTo(plain, 1 + sizeof(int) + textBytes.Length);
        return ToText(_codec.Protect(plain, deterministic: false));
    }

    private (string Text, string? SearchText) UnprotectPassage(string stored)
    {
        var plain = UnprotectBytes(stored);
        if (plain.Length < 1 + sizeof(int) || plain[0] > HasSearchText)
        {
            throw Unreadable();
        }
        var length = BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(1));
        if (length < 0 || length > plain.Length - 1 - sizeof(int))
        {
            throw Unreadable();
        }
        var text = Decode(plain.AsSpan(1 + sizeof(int), length));
        return (text, plain[0] == HasSearchText ? Decode(plain.AsSpan(1 + sizeof(int) + length)) : null);
    }

    private string Protect(string value, bool deterministic) => ToText(_codec.Protect(Encode(value), deterministic));

    private string? ProtectNullable(string? value) => value is null ? null : Protect(value, deterministic: true);

    private string Unprotect(string stored) => Decode(UnprotectBytes(stored));

    private string? UnprotectNullable(string? stored) => stored is null ? null : Unprotect(stored);

    private byte[] UnprotectBytes(string stored, string? context = null)
    {
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw Unreadable();
        }
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(stored[Prefix.Length..]);
        }
        catch (FormatException)
        {
            throw Unreadable();
        }
        return UnprotectBytes(bytes, context);
    }

    private byte[] UnprotectBytes(byte[] stored, string? context)
    {
        try
        {
            return context is null ? _codec.Unprotect(stored) : _codec.Unprotect(stored, context);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            throw Unreadable();
        }
    }

    /// <summary>The error of a value that cannot be read. The cause is not attached: it would only say which check failed.</summary>
    private static StoreUnavailableException Unreadable() => new(new EngineMessage(EngineMessageCodes.StoreValueUnreadable));

    private static string ToText(byte[] protectedValue) => Prefix + Convert.ToBase64String(protectedValue);

    /// <summary>UTF-8, or UTF-16 for a string with an unpaired surrogate (which UTF-8 cannot carry), so every string round-trips exactly.</summary>
    private static byte[] Encode(string value)
    {
        if (IsWellFormed(value))
        {
            var bytes = new byte[1 + Encoding.UTF8.GetByteCount(value)];
            bytes[0] = Utf8Tag;
            Encoding.UTF8.GetBytes(value, bytes.AsSpan(1));
            return bytes;
        }
        var utf16 = new byte[1 + value.Length * 2];
        utf16[0] = Utf16Tag;
        for (var i = 0; i < value.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(utf16.AsSpan(1 + i * 2), value[i]);
        }
        return utf16;
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 1 && bytes[0] == Utf8Tag)
        {
            return Encoding.UTF8.GetString(bytes[1..]);
        }
        if (bytes.Length >= 1 && bytes[0] == Utf16Tag && (bytes.Length - 1) % 2 == 0)
        {
            var chars = new char[(bytes.Length - 1) / 2];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes[(1 + i * 2)..]);
            }
            return new string(chars);
        }
        throw Unreadable();
    }

    private static bool IsWellFormed(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(value[i]))
            {
                return false;
            }
        }
        return true;
    }

    // ---------------------------------------------------------------- keyword tokens

    /// <summary>
    /// The keyword tokens of a text, separated by spaces, in the order of its words. A word is a run of letters, digits, marks and private
    /// use characters (the word characters of the stores' tokenizers), compared in lower case.
    /// </summary>
    private string Tokens(string text)
    {
        var tokens = new StringBuilder();
        var word = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsWordCharacter(Rune.GetUnicodeCategory(rune)))
            {
                AppendRune(word, rune);
                continue;
            }
            AppendToken(tokens, word);
        }
        AppendToken(tokens, word);
        return tokens.ToString();
    }

    private static void AppendRune(StringBuilder word, Rune rune)
    {
        var lower = Rune.ToLowerInvariant(rune);
        Span<char> buffer = stackalloc char[2];
        var length = lower.EncodeToUtf16(buffer);
        word.Append(buffer[..length]);
    }

    private void AppendToken(StringBuilder tokens, StringBuilder word)
    {
        if (word.Length == 0)
        {
            return;
        }
        var token = _codec.KeywordToken(Encoding.UTF8.GetBytes(word.ToString()));
        if (token.Length < TokenBytes)
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture, $"The codec returned a keyword token of {token.Length} bytes; at least {TokenBytes} are needed."));
        }
        if (tokens.Length > 0)
        {
            tokens.Append(' ');
        }
        for (var i = 0; i < TokenBytes; i++)
        {
            tokens.Append(TokenDigits[token[i] >> 4]).Append(TokenDigits[token[i] & 0xF]);
        }
        word.Clear();
    }

    private static bool IsWordCharacter(UnicodeCategory category) => category is <= UnicodeCategory.OtherNumber or UnicodeCategory.PrivateUse;

    // ---------------------------------------------------------------- transfer

    private sealed class ProtectingImportReader(ValueProtectingIndexStore owner, IStoreImportReader inner) : IStoreImportReader
    {
        public async IAsyncEnumerable<ExportedDocument> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var exported in inner.ReadAsync(cancellationToken).WithCancellation(cancellationToken))
            {
                yield return exported?.Document is null ? exported! : exported with
                {
                    Document = owner.ProtectDocument(exported.Document, withChunks: true),
                    Vectors = owner.Options.ProtectVectors ? [.. exported.Vectors.Select(Protect)] : exported.Vectors,
                };
            }
        }

        /// <summary>A vector without numbers or without a model goes on unchanged: the inner store leaves it out.</summary>
        private ExportedVector Protect(ExportedVector vector) => vector.Vector.IsEmpty || string.IsNullOrEmpty(vector.Model)
            ? vector
            : vector with { Vector = owner.ProtectVector(vector.Model, vector.Vector) };
    }

    private sealed class UnprotectingExportWriter(ValueProtectingIndexStore owner, IStoreExportWriter inner) : IStoreExportWriter
    {
        public ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken) =>
            inner.WriteAsync(document with
            {
                Document = owner.UnprotectExported(document.Document),
                Vectors = owner.Options.ProtectVectors
                    ? [.. document.Vectors.Select(vector => vector with { Vector = owner.UnprotectVector(vector.Model, vector.Vector.Span) })]
                    : document.Vectors,
            }, cancellationToken);
    }
}
