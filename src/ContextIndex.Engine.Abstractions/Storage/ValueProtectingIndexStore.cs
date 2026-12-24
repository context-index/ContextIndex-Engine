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
/// document, the hash of a passage, the title, every heading of the heading path, and of a fact the key, target, parent, name and the key of
/// its link. A query for a part of a name (<see cref="FactNameMatch.Prefix"/>, <see cref="FactNameMatch.Contains"/>) reads and decrypts all facts
/// that match its other conditions.</item>
/// <item>Replaced by keyed tokens: the keyword text. Every word (letters, digits, marks; lower case) becomes a token of
/// <see cref="IStoreValueCodec.KeywordToken"/>, and the query terms are turned into the same tokens, so the store's own full-text index
/// and its ranking work unchanged, without plain text. Stemming, language rules and prefix terms of the store no longer apply: only whole
/// words match.</item>
/// <item>Plain, because the store filters, joins or orders by them: collection ids, source ids, document keys, kinds, languages, change
/// tokens, analyzer fingerprints, attribute names, ordinals, lines, pages, store ids, meta values, graph node ids and kinds, of a fact the
/// kind, producer, version, problem, certainty and the state and collection of its link, and the vectors (the store and the engine rank
/// them).</item>
/// </list>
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

    private readonly IStoreValueCodec _codec;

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
    }

    // ---------------------------------------------------------------- open

    /// <summary>Opens the inner store and checks the key against the stored check value; the first writable open stores it.</summary>
    protected internal override async ValueTask<StoreInfo> OpenCoreAsync(
        StoreOpenMode mode, StoreUpgradePolicy policy, CancellationToken cancellationToken)
    {
        var info = await base.OpenCoreAsync(mode, policy, cancellationToken);
        var check = await Inner.GetMetaCoreAsync(KeyCheckMetaKey, cancellationToken);
        if (check is null)
        {
            if (mode == StoreOpenMode.ReadWrite)
            {
                await Inner.SetMetaCoreAsync(KeyCheckMetaKey, ToText(_codec.Protect(KeyCheckValue, deterministic: false)), cancellationToken);
            }
            return info;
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
        return plain.AsSpan().SequenceEqual(KeyCheckValue)
            ? info
            : throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreKeyMismatch));
    }

    // ---------------------------------------------------------------- writes

    /// <inheritdoc/>
    protected internal override ValueTask UpsertDocumentsCoreAsync(IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken) =>
        base.UpsertDocumentsCoreAsync([.. documents.Select(document => ProtectDocument(document, withChunks: true))], cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<UpsertResult> UpsertStreamedDocumentCoreAsync(
        IndexDocument document, IAsyncEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken) =>
        base.UpsertStreamedDocumentCoreAsync(ProtectDocument(document, withChunks: false), ProtectChunks(chunks, cancellationToken), cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<ImportResult> ImportCoreAsync(IStoreImportReader reader, CancellationToken cancellationToken) =>
        base.ImportCoreAsync(new ProtectingImportReader(this, reader), cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask ReplaceGraphCoreAsync(string collectionId, GraphData graph, CancellationToken cancellationToken) =>
        base.ReplaceGraphCoreAsync(collectionId, graph with
        {
            Nodes = [.. graph.Nodes.Select(node => node is null ? node! : node with { Label = Protect(node.Label, deterministic: false) })],
        }, cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<FactWriteResult> ReplaceFactSetsCoreAsync(
        string collectionId, IReadOnlyList<FactSetWrite> writes, CancellationToken cancellationToken) =>
        base.ReplaceFactSetsCoreAsync(
            collectionId,
            [.. writes.Select(write => write with { ContentHash = Protect(write.ContentHash, deterministic: true), Set = ProtectSet(write.Set) })],
            cancellationToken);

    /// <inheritdoc/>
    protected internal override ValueTask<int> SetFactLinksCoreAsync(
        string collectionId, IReadOnlyList<FactLinkUpdate> updates, CancellationToken cancellationToken) =>
        base.SetFactLinksCoreAsync(collectionId, [.. updates.Select(update => update with { Link = ProtectLink(update.Link) })], cancellationToken);

    // ---------------------------------------------------------------- reads

    /// <inheritdoc/>
    protected internal override async ValueTask<IReadOnlyList<DocumentState>> GetDocumentStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        [.. (await base.GetDocumentStatesCoreAsync(collectionId, sourceId, cancellationToken))
            .Select(state => state with { ContentHash = Unprotect(state.ContentHash) })];

    /// <inheritdoc/>
    protected internal override async ValueTask<IReadOnlyList<StoredDocument>> GetDocumentsCoreAsync(
        IReadOnlyList<long> documentIds, CancellationToken cancellationToken) =>
        [.. (await base.GetDocumentsCoreAsync(documentIds, cancellationToken)).Select(UnprotectDocument)];

    /// <inheritdoc/>
    protected internal override async ValueTask<StoredDocument?> FindDocumentCoreAsync(
        string collectionId, Guid sourceId, string key, CancellationToken cancellationToken) =>
        await base.FindDocumentCoreAsync(collectionId, sourceId, key, cancellationToken) is { } document ? UnprotectDocument(document) : null;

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

    /// <summary>The store groups the sections by the deterministic cipher texts of the headings; they are decrypted here.</summary>
    protected internal override async ValueTask<IReadOnlyList<DocumentSection>> GetSectionsCoreAsync(
        long documentId, CancellationToken cancellationToken) =>
        [.. (await base.GetSectionsCoreAsync(documentId, cancellationToken))
            .Select(section => section with { HeadingPath = UnprotectPath(section.HeadingPath)! })];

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
    /// The terms are turned into keyword tokens; the store never sees the words of the query. The token of a word says nothing about its
    /// beginning, so a term of <see cref="KeywordQuery.PrefixTerms"/> is searched as a whole word.
    /// </summary>
    protected internal override ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchCoreAsync(KeywordQuery query, CancellationToken cancellationToken)
    {
        var terms = new List<string>(query.Terms.Count + query.PrefixTerms.Count);
        foreach (var term in query.Terms.Concat(query.PrefixTerms))
        {
            if (term is not null && Tokens(term) is { Length: > 0 } tokens)
            {
                terms.Add(tokens);
            }
        }
        return base.KeywordSearchCoreAsync(query with { OriginalText = string.Join(' ', terms), Terms = terms, PrefixTerms = [] }, cancellationToken);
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
        return graph.Nodes.Count == 0 ? graph : graph with { Nodes = [.. graph.Nodes.Select(node => node with { Label = Unprotect(node.Label) })] };
    }

    /// <inheritdoc/>
    protected internal override async ValueTask<PendingFactPage> GetPendingFactsPageCoreAsync(
        string collectionId, string producer, string version, long? afterDocumentId, int limit, CancellationToken cancellationToken)
    {
        var page = await base.GetPendingFactsPageCoreAsync(collectionId, producer, version, afterDocumentId, limit, cancellationToken);
        return page with { Items = [.. page.Items.Select(pending => pending with { ContentHash = Unprotect(pending.ContentHash) })] };
    }

    /// <summary>
    /// The store compares the deterministic cipher texts. It cannot compare a part of a name: then every fact that matches the other
    /// conditions is read and its name compared here.
    /// </summary>
    protected internal override async ValueTask<FactPage> FindFactsCoreAsync(FactQuery query, CancellationToken cancellationToken)
    {
        var stored = query with
        {
            Keys = query.Keys?.Select(key => Protect(key, deterministic: true)).ToArray(),
            Targets = query.Targets?.Select(key => Protect(key, deterministic: true)).ToArray(),
            Parent = ProtectNullable(query.Parent),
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
        var reader = new ValueProtectingIndexStore(snapshot.Reader, _codec, leaveInnerOpen: true);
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
            ContentHash = Protect(document.ContentHash, deterministic: true),
            Title = document.Title is null ? null : Protect(document.Title, deterministic: true),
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

    private StoredFact UnprotectFact(StoredFact stored) => stored with { Fact = UnprotectFact(stored.Fact) };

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
        chunk.Ordinal, ProtectPassage(chunk.Text, chunk.SearchText), Tokens(chunk.SearchText ?? chunk.Text), Protect(chunk.TextHash, deterministic: true))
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
        path is null ? null : [.. path.Select(heading => Protect(heading, deterministic: true))];

    private List<string>? UnprotectPath(IReadOnlyList<string>? path) => path is null ? null : [.. path.Select(Unprotect)];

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

    private byte[] UnprotectBytes(string stored)
    {
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw Unreadable();
        }
        try
        {
            return _codec.Unprotect(Convert.FromBase64String(stored[Prefix.Length..]));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreValueUnreadable));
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
                yield return exported?.Document is null ? exported! : exported with { Document = owner.ProtectDocument(exported.Document, withChunks: true) };
            }
        }
    }

    private sealed class UnprotectingExportWriter(ValueProtectingIndexStore owner, IStoreExportWriter inner) : IStoreExportWriter
    {
        public ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken) =>
            inner.WriteAsync(document with { Document = owner.UnprotectExported(document.Document) }, cancellationToken);
    }
}
