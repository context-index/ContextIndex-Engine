// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using System.Globalization;

namespace ContextIndex.Engine;

/// <summary>
/// A message the engine reports to its host: a stable <see cref="Code"/> plus named arguments. The engine never localises messages; it
/// only provides an English default text (<see cref="EnglishText"/>). Hosts translate by <see cref="Code"/>.
/// Arguments never contain document keys or document text (keys can be sensitive, for example database object names).
/// </summary>
public sealed record EngineMessage
{
    private static readonly IReadOnlyDictionary<string, string> NoArgs = new Dictionary<string, string>(StringComparer.Ordinal);

    public EngineMessage(string code, IReadOnlyDictionary<string, string>? args = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        Code = code;
        Args = args ?? NoArgs;
    }

    /// <summary>Stable code, one of <see cref="EngineMessageCodes"/> or a host/extension code.</summary>
    public string Code { get; }

    /// <summary>Named arguments of the message (ordinal names).</summary>
    public IReadOnlyDictionary<string, string> Args { get; }

    /// <summary>The English default text. Hosts show their own translation of <see cref="Code"/> instead.</summary>
    public string EnglishText => EngineMessageTexts.Format(this);

    public static EngineMessage Create(string code, params (string Name, object Value)[] args)
    {
        var dictionary = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in args)
        {
            dictionary[name] = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }
        return new EngineMessage(code, dictionary);
    }

    public override string ToString() => $"{Code}: {EnglishText}";
}

/// <summary>Codes of the messages the engine itself raises.</summary>
public static class EngineMessageCodes
{
    public const string KeyInvalid = "KeyInvalid";
    public const string KeyTooLong = "KeyTooLong";
    public const string KindInvalid = "KindInvalid";
    public const string KindTooLong = "KindTooLong";
    public const string ChangeTokenInvalid = "ChangeTokenInvalid";
    public const string ChangeTokenTooLong = "ChangeTokenTooLong";
    public const string CollectionIdInvalid = "CollectionIdInvalid";
    public const string DocumentInvalid = "DocumentInvalid";
    public const string ChunkOrdinalsInvalid = "ChunkOrdinalsInvalid";
    public const string DocumentTooLarge = "DocumentTooLarge";
    public const string DocumentFormatUnsupported = "DocumentFormatUnsupported";
    public const string DocumentTooComplex = "DocumentTooComplex";
    public const string DocumentTimeout = "DocumentTimeout";
    public const string DocumentDamaged = "DocumentDamaged";
    public const string DocumentEncrypted = "DocumentEncrypted";
    public const string DocumentNotText = "DocumentNotText";
    public const string DocumentGenerated = "DocumentGenerated";
    public const string SourceUnavailable = "SourceUnavailable";
    public const string SourceFolderUnreadable = "SourceFolderUnreadable";
    public const string SourceDocumentUnreadable = "SourceDocumentUnreadable";
    public const string SourceDocumentMoved = "SourceDocumentMoved";
    public const string SourceDocumentChanged = "SourceDocumentChanged";
    public const string SourceDocumentNotDownloaded = "SourceDocumentNotDownloaded";
    public const string SourceKeyInvalid = "SourceKeyInvalid";
    public const string SourcesOverlap = "SourcesOverlap";
    public const string IgnoreFileUnreadable = "IgnoreFileUnreadable";
    public const string IgnorePatternInvalid = "IgnorePatternInvalid";
    public const string DuplicateKeyInBatch = "DuplicateKeyInBatch";
    public const string StoreReadOnly = "StoreReadOnly";
    public const string StoreNotOpen = "StoreNotOpen";
    public const string StoreFeatureNotSupported = "StoreFeatureNotSupported";
    public const string SemanticSearchUnavailable = "SemanticSearchUnavailable";
    public const string SemanticSearchFailed = "SemanticSearchFailed";
    public const string StoreSchemaMissing = "StoreSchemaMissing";
    public const string StoreSchemaOutdated = "StoreSchemaOutdated";
    public const string StoreSchemaNewer = "StoreSchemaNewer";
    public const string ReadSnapshotExpired = "ReadSnapshotExpired";
    public const string StoreBusy = "StoreBusy";
    public const string StoreDamaged = "StoreDamaged";
    public const string StoreFull = "StoreFull";
    public const string StoreAccessFailed = "StoreAccessFailed";
    public const string StoreFailed = "StoreFailed";
    public const string StoreRebuildRequired = "StoreRebuildRequired";
    public const string StoreSealed = "StoreSealed";
    public const string StoreNotSealed = "StoreNotSealed";
    public const string EditionExists = "EditionExists";
    public const string EditionTooLarge = "EditionTooLarge";
    public const string StoreIdInUse = "StoreIdInUse";
    public const string StoreNotRegistered = "StoreNotRegistered";
    public const string StoreSetBusy = "StoreSetBusy";
    public const string TemporaryFolderMissing = "TemporaryFolderMissing";
    public const string IndexingElsewhere = "IndexingElsewhere";
}

internal static class EngineMessageTexts
{
    private static readonly Dictionary<string, string> Templates = new(StringComparer.Ordinal)
    {
        [EngineMessageCodes.KeyInvalid] = "The document key is empty or contains U+0000 or an unpaired surrogate.",
        [EngineMessageCodes.KeyTooLong] = "The document key has {Length} UTF-16 code units; the maximum is {MaxLength}.",
        [EngineMessageCodes.KindInvalid] = "The document kind is empty or contains U+0000 or an unpaired surrogate.",
        [EngineMessageCodes.KindTooLong] = "The document kind has {Length} UTF-16 code units; the maximum is {MaxLength}.",
        [EngineMessageCodes.ChangeTokenInvalid] = "The change token contains U+0000 or an unpaired surrogate.",
        [EngineMessageCodes.ChangeTokenTooLong] = "The change token has {Length} UTF-16 code units; the maximum is {MaxLength}.",
        [EngineMessageCodes.CollectionIdInvalid] = "The collection id is empty, longer than {MaxLength} code units or contains invalid characters.",
        [EngineMessageCodes.DocumentInvalid] = "The document is invalid: {Reason}.",
        [EngineMessageCodes.ChunkOrdinalsInvalid] = "The chunk ordinals of the document must be non-negative and strictly increasing.",
        [EngineMessageCodes.DocumentTooLarge] = "The document is larger than the limit of {LimitBytes} bytes.",
        [EngineMessageCodes.DocumentFormatUnsupported] = "The format of the document has no reader.",
        [EngineMessageCodes.DocumentTooComplex] = "The content of the document ({Format}) exceeds the limit {Limit} of {Maximum}.",
        [EngineMessageCodes.DocumentTimeout] = "Reading the document ({Format}) took longer than {LimitSeconds} seconds.",
        [EngineMessageCodes.DocumentDamaged] = "The document is damaged or is no {Format} document.",
        [EngineMessageCodes.DocumentEncrypted] = "The document ({Format}) is protected with a password.",
        [EngineMessageCodes.DocumentNotText] = "The document contains binary data instead of text.",
        [EngineMessageCodes.DocumentGenerated] = "The document was written by a generator and is left out.",
        [EngineMessageCodes.SourceUnavailable] = "The source cannot be read at the moment.",
        [EngineMessageCodes.SourceFolderUnreadable] = "A folder of the source cannot be read.",
        [EngineMessageCodes.SourceDocumentUnreadable] = "A document of the source cannot be read.",
        [EngineMessageCodes.SourceDocumentMoved] = "The document is not at its place in the source, or a link that is not followed leads to it.",
        [EngineMessageCodes.SourceDocumentChanged] = "The document changed while it was read.",
        [EngineMessageCodes.SourceDocumentNotDownloaded] = "The content of the document is only in the cloud and the source does not download it.",
        [EngineMessageCodes.SourceKeyInvalid] = "The key does not name a document of this source.",
        [EngineMessageCodes.SourcesOverlap] = "Two sources overlap: one folder is the other one or lies inside it.",
        [EngineMessageCodes.IgnoreFileUnreadable] = "An ignore file of the source cannot be read.",
        [EngineMessageCodes.IgnorePatternInvalid] = "The ignore pattern in line {Line} is invalid and is not applied.",
        [EngineMessageCodes.DuplicateKeyInBatch] = "The same document key appears more than once in one write.",
        [EngineMessageCodes.StoreReadOnly] = "The index store is open read-only.",
        [EngineMessageCodes.StoreNotOpen] = "The index store is not open.",
        [EngineMessageCodes.StoreFeatureNotSupported] = "The index store does not support {Feature}.",
        [EngineMessageCodes.SemanticSearchUnavailable] = "Searched collections without an embedding model: {Count}.",
        [EngineMessageCodes.SemanticSearchFailed] = "Semantic search with the model {Model} failed ({Error}).",
        [EngineMessageCodes.StoreSchemaMissing] = "The index store has no schema and may not create one in this mode.",
        [EngineMessageCodes.StoreSchemaOutdated] = "The index store schema is older than this engine and may not be changed in this mode.",
        [EngineMessageCodes.StoreSchemaNewer] = "The index store was written by a newer engine.",
        [EngineMessageCodes.ReadSnapshotExpired] = "The read snapshot is closed (for example because it was unused for too long).",
        [EngineMessageCodes.StoreBusy] = "The index store is locked by another process or a long write.",
        [EngineMessageCodes.StoreDamaged] = "The index store file is damaged or is not an index store.",
        [EngineMessageCodes.StoreFull] = "The disk of the index store is full.",
        [EngineMessageCodes.StoreAccessFailed] = "The index store file cannot be read or written.",
        [EngineMessageCodes.StoreFailed] = "The index store failed ({Error}).",
        [EngineMessageCodes.StoreRebuildRequired] = "The index store was built by another engine format and must be rebuilt first.",
        [EngineMessageCodes.StoreSealed] = "The index store is a sealed edition and opens only read-only.",
        [EngineMessageCodes.StoreNotSealed] = "The data is not a sealed edition of an index store.",
        [EngineMessageCodes.EditionExists] = "A file with the name of the new edition already exists.",
        [EngineMessageCodes.EditionTooLarge] = "The edition is larger than the limit of {MaxBytes} bytes for reading from a stream.",
        [EngineMessageCodes.StoreIdInUse] = "Another writable store has the same store id; give the copy a new one.",
        [EngineMessageCodes.StoreNotRegistered] = "The store is not registered in the store set.",
        [EngineMessageCodes.StoreSetBusy] = "Too many stores are open and in use.",
        [EngineMessageCodes.TemporaryFolderMissing] = "The folder for the temporary files does not exist.",
        [EngineMessageCodes.IndexingElsewhere] = "Another index run writes to the collection.",
    };

    public static string Format(EngineMessage message)
    {
        if (!Templates.TryGetValue(message.Code, out var template))
        {
            return message.Code;
        }
        foreach (var (name, value) in message.Args)
        {
            template = template.Replace("{" + name + "}", value, StringComparison.Ordinal);
        }
        return template;
    }
}
