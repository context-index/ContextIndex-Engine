// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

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

    /// <summary>Creates a message from a code and its named values.</summary>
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

    /// <summary>Creates a message; the values are formatted culture-independently.</summary>
    public static EngineMessage Create(string code, params (string Name, object Value)[] args)
    {
        var dictionary = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in args)
        {
            dictionary[name] = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }
        return new EngineMessage(code, dictionary);
    }

    /// <summary>The code and the English text.</summary>
    public override string ToString() => $"{Code}: {EnglishText}";
}

/// <summary>Codes of the messages the engine itself raises.</summary>
public static class EngineMessageCodes
{
    /// <summary>The document key is empty or contains U+0000 or an unpaired surrogate.</summary>
    public const string KeyInvalid = "KeyInvalid";
    /// <summary>The document key is longer than allowed.</summary>
    public const string KeyTooLong = "KeyTooLong";
    /// <summary>The document kind is empty or contains U+0000 or an unpaired surrogate.</summary>
    public const string KindInvalid = "KindInvalid";
    /// <summary>The document kind is longer than allowed.</summary>
    public const string KindTooLong = "KindTooLong";
    /// <summary>The change token contains U+0000 or an unpaired surrogate.</summary>
    public const string ChangeTokenInvalid = "ChangeTokenInvalid";
    /// <summary>The change token is longer than allowed.</summary>
    public const string ChangeTokenTooLong = "ChangeTokenTooLong";
    /// <summary>The collection id is empty, too long or contains invalid characters.</summary>
    public const string CollectionIdInvalid = "CollectionIdInvalid";
    /// <summary>The document is invalid.</summary>
    public const string DocumentInvalid = "DocumentInvalid";
    /// <summary>The chunk ordinals of the document must be non-negative and strictly increasing.</summary>
    public const string ChunkOrdinalsInvalid = "ChunkOrdinalsInvalid";
    /// <summary>The document is larger than the limit.</summary>
    public const string DocumentTooLarge = "DocumentTooLarge";
    /// <summary>The format of the document has no reader.</summary>
    public const string DocumentFormatUnsupported = "DocumentFormatUnsupported";
    /// <summary>The document has more text, parts or nesting than its analyzer reads.</summary>
    public const string DocumentTooComplex = "DocumentTooComplex";
    /// <summary>Reading the document took longer than allowed.</summary>
    public const string DocumentTimeout = "DocumentTimeout";
    /// <summary>The document is damaged, or it is not a document of its format.</summary>
    public const string DocumentDamaged = "DocumentDamaged";
    /// <summary>The document is protected by a password.</summary>
    public const string DocumentEncrypted = "DocumentEncrypted";
    /// <summary>The process that reads the document ended unexpectedly: the document is damaged or hostile.</summary>
    public const string DocumentReaderCrashed = "DocumentReaderCrashed";
    /// <summary>The process that reads documents of this format could not be started. The document itself may be fine.</summary>
    public const string DocumentReaderUnavailable = "DocumentReaderUnavailable";
    /// <summary>The document contains binary data instead of text.</summary>
    public const string DocumentNotText = "DocumentNotText";
    /// <summary>The document was written by a generator and is left out.</summary>
    public const string DocumentGenerated = "DocumentGenerated";
    /// <summary>The source cannot be read at the moment.</summary>
    public const string SourceUnavailable = "SourceUnavailable";
    /// <summary>A folder of the source cannot be read.</summary>
    public const string SourceFolderUnreadable = "SourceFolderUnreadable";
    /// <summary>A document of the source cannot be read.</summary>
    public const string SourceDocumentUnreadable = "SourceDocumentUnreadable";
    /// <summary>The document is not at its place in the source, or a link that is not followed leads to it.</summary>
    public const string SourceDocumentMoved = "SourceDocumentMoved";
    /// <summary>The document changed while it was read.</summary>
    public const string SourceDocumentChanged = "SourceDocumentChanged";
    /// <summary>The content of the document is only in the cloud and the source does not download it.</summary>
    public const string SourceDocumentNotDownloaded = "SourceDocumentNotDownloaded";
    /// <summary>The source does not accept the place where the listing was to go on (any more).</summary>
    public const string SourceCursorRefused = "SourceCursorRefused";
    /// <summary>The key does not name a document of this source.</summary>
    public const string SourceKeyInvalid = "SourceKeyInvalid";
    /// <summary>Two sources overlap: one folder is the other one or lies inside it.</summary>
    public const string SourcesOverlap = "SourcesOverlap";
    /// <summary>An ignore file of the source cannot be read.</summary>
    public const string IgnoreFileUnreadable = "IgnoreFileUnreadable";
    /// <summary>An ignore pattern is invalid and is not applied.</summary>
    public const string IgnorePatternInvalid = "IgnorePatternInvalid";
    /// <summary>The same document key appears more than once in one write.</summary>
    public const string DuplicateKeyInBatch = "DuplicateKeyInBatch";
    /// <summary>A set of facts breaks a rule (<see cref="Facts.FactRules"/>).</summary>
    public const string FactInvalid = "FactInvalid";
    /// <summary>A producer gave more facts for a document than allowed.</summary>
    public const string FactsTooMany = "FactsTooMany";
    /// <summary>The document is too large to look for facts in it.</summary>
    public const string FactsTextTooLarge = "FactsTextTooLarge";
    /// <summary>A producer failed while it looked for facts.</summary>
    public const string FactsFailed = "FactsFailed";
    /// <summary>A producer took longer than allowed.</summary>
    public const string FactsTimeout = "FactsTimeout";
    /// <summary>The document changed since the facts were made, or it is gone.</summary>
    public const string FactsOutdated = "FactsOutdated";
    /// <summary>The index store is open read-only.</summary>
    public const string StoreReadOnly = "StoreReadOnly";
    /// <summary>The index store is not open.</summary>
    public const string StoreNotOpen = "StoreNotOpen";
    /// <summary>The index store does not support the feature.</summary>
    public const string StoreFeatureNotSupported = "StoreFeatureNotSupported";
    /// <summary>A searched collection has no embedding model.</summary>
    public const string SemanticSearchUnavailable = "SemanticSearchUnavailable";
    /// <summary>The semantic search failed.</summary>
    public const string SemanticSearchFailed = "SemanticSearchFailed";
    /// <summary>The index store has no schema and may not create one in this mode.</summary>
    public const string StoreSchemaMissing = "StoreSchemaMissing";
    /// <summary>The index store schema is older than this engine and may not be changed in this mode.</summary>
    public const string StoreSchemaOutdated = "StoreSchemaOutdated";
    /// <summary>The index store was written by a newer engine.</summary>
    public const string StoreSchemaNewer = "StoreSchemaNewer";
    /// <summary>The read snapshot is closed (for example because it was unused for too long).</summary>
    public const string ReadSnapshotExpired = "ReadSnapshotExpired";
    /// <summary>The index store is locked by another process or a long write.</summary>
    public const string StoreBusy = "StoreBusy";
    /// <summary>The index store file is damaged or is not an index store.</summary>
    public const string StoreDamaged = "StoreDamaged";
    /// <summary>The disk of the index store is full.</summary>
    public const string StoreFull = "StoreFull";
    /// <summary>The index store file cannot be read or written.</summary>
    public const string StoreAccessFailed = "StoreAccessFailed";
    /// <summary>The index store failed.</summary>
    public const string StoreFailed = "StoreFailed";
    /// <summary>The index store was built by another engine format and must be rebuilt first.</summary>
    public const string StoreRebuildRequired = "StoreRebuildRequired";
    /// <summary>The index store is a sealed edition and opens only read-only.</summary>
    public const string StoreSealed = "StoreSealed";
    /// <summary>The data is not a sealed edition of an index store.</summary>
    public const string StoreNotSealed = "StoreNotSealed";
    /// <summary>The values of the index store were protected with another key (<see cref="Storage.ValueProtectingIndexStore"/>).</summary>
    public const string StoreKeyMismatch = "StoreKeyMismatch";
    /// <summary>
    /// A stored value cannot be read through <see cref="Storage.ValueProtectingIndexStore"/>: it was written without protection, with another
    /// key, or it is damaged.
    /// </summary>
    public const string StoreValueUnreadable = "StoreValueUnreadable";
    /// <summary>
    /// The index store was made with other settings of <see cref="Storage.ValueProtectingIndexStore"/> (<see cref="Storage.ValueProtectionOptions"/>, or
    /// a keyword index in memory).
    /// </summary>
    public const string StoreProtectionMismatch = "StoreProtectionMismatch";
    /// <summary>
    /// The store keeps its keyword index in memory and the file has one, or the store expects it in the file and the file has none.
    /// </summary>
    public const string StoreKeywordIndexMismatch = "StoreKeywordIndexMismatch";
    /// <summary>A file with the name of the new edition already exists.</summary>
    public const string EditionExists = "EditionExists";
    /// <summary>The edition is larger than the limit for reading from a stream.</summary>
    public const string EditionTooLarge = "EditionTooLarge";
    /// <summary>Another writable store has the same store id; give the copy a new one.</summary>
    public const string StoreIdInUse = "StoreIdInUse";
    /// <summary>The store is not registered in the store set.</summary>
    public const string StoreNotRegistered = "StoreNotRegistered";
    /// <summary>Too many stores are open and in use.</summary>
    public const string StoreSetBusy = "StoreSetBusy";
    /// <summary>The folder for the temporary files does not exist.</summary>
    public const string TemporaryFolderMissing = "TemporaryFolderMissing";
    /// <summary>Another index run writes to the collection.</summary>
    public const string IndexingElsewhere = "IndexingElsewhere";
    /// <summary>The write lease cannot be taken: its folder cannot be written, or its file system does not lock files.</summary>
    public const string WriteLeaseUnavailable = "WriteLeaseUnavailable";
    /// <summary>The model manifest is invalid, or it contradicts the catalog.</summary>
    public const string ModelManifestInvalid = "ModelManifestInvalid";
    /// <summary>The model is not in the catalog.</summary>
    public const string ModelUnknown = "ModelUnknown";
    /// <summary>The licence of the model was not accepted.</summary>
    public const string ModelLicenceNotAccepted = "ModelLicenceNotAccepted";
    /// <summary>This version of the engine cannot use the model.</summary>
    public const string ModelFormatUnsupported = "ModelFormatUnsupported";
    /// <summary>The source does not have a file of the model.</summary>
    public const string ModelFileMissing = "ModelFileMissing";
    /// <summary>A file of the model has another size or checksum than the manifest says.</summary>
    public const string ModelFileCorrupt = "ModelFileCorrupt";
    /// <summary>A <c>.gguf</c> file of the model is not a valid GGUF file.</summary>
    public const string ModelFileNotGguf = "ModelFileNotGguf";
    /// <summary>The transfer of a model file ended early; installing again continues it.</summary>
    public const string ModelTransferInterrupted = "ModelTransferInterrupted";
    /// <summary>The download server did not deliver.</summary>
    public const string ModelDownloadFailed = "ModelDownloadFailed";
    /// <summary>The download server refused access: the model needs an account, or it does not exist.</summary>
    public const string ModelDownloadDenied = "ModelDownloadDenied";
    /// <summary>The download led to a host that is not allowed.</summary>
    public const string ModelDownloadHostRefused = "ModelDownloadHostRefused";
    /// <summary>The disk has not enough space for the model.</summary>
    public const string ModelDiskFull = "ModelDiskFull";
    /// <summary>The models folder cannot be read or written, or a model in it is in use.</summary>
    public const string ModelFolderAccessFailed = "ModelFolderAccessFailed";
    /// <summary>
    /// Another program uses the model, so nothing was done: an installation did not replace it, a removal did not remove it. Try again
    /// later; a download is kept.
    /// </summary>
    public const string ModelInUse = "ModelInUse";
    /// <summary>The place of the model has files of another application, so nothing was done: it was neither removed nor replaced.</summary>
    public const string ModelFolderHasOtherFiles = "ModelFolderHasOtherFiles";
    /// <summary>The embedding model is not installed.</summary>
    public const string EmbeddingModelMissing = "EmbeddingModelMissing";
    /// <summary>The files of the embedding model cannot be used.</summary>
    public const string EmbeddingModelInvalid = "EmbeddingModelInvalid";
    /// <summary>The native inference runtime is missing or does not fit; the application has to ship it.</summary>
    public const string EmbeddingRuntimeMissing = "EmbeddingRuntimeMissing";
    /// <summary>The native inference runtime of the application is older than its managed part needs.</summary>
    public const string EmbeddingRuntimeTooOld = "EmbeddingRuntimeTooOld";
    /// <summary>No chosen device can run the embedding model.</summary>
    public const string EmbeddingDeviceUnavailable = "EmbeddingDeviceUnavailable";
    /// <summary>The device computes other vectors than the ones the index was built with, so it is not used.</summary>
    public const string EmbeddingDeviceMismatch = "EmbeddingDeviceMismatch";
    /// <summary>
    /// The device has nothing stored, imported or lost to be compared with, and its own vectors are all zero, or hold a number that is not
    /// finite; it would otherwise become the reference every later device is measured against, unchecked.
    /// </summary>
    public const string EmbeddingDeviceImplausible = "EmbeddingDeviceImplausible";
    /// <summary>The device stopped working after the model was loaded, for example because its driver was reset or the card was removed.</summary>
    public const string EmbeddingDeviceLost = "EmbeddingDeviceLost";

    /// <summary>
    /// The tokenizer cannot encode some or all of the short texts that devices are checked with. Arguments: <c>Failed</c>, <c>Total</c>.
    /// </summary>
    public const string EmbeddingProbeTextsFailed = "EmbeddingProbeTextsFailed";
    /// <summary>The scheduler of a device pool threw or named a device that cannot take the work; the run went on without its answer.</summary>
    public const string EmbeddingSchedulerFailed = "EmbeddingSchedulerFailed";
    /// <summary>The device has fixed input sizes, and the longest one is shorter than the texts the model takes; the application can give it a longer one.</summary>
    public const string EmbeddingDeviceShapesTooShort = "EmbeddingDeviceShapesTooShort";
    /// <summary>
    /// The device loads only a model that was prepared for it, and there is none that fits; the application can offer the preparation. Reason:
    /// <c>missing</c> (not prepared, or for another model file, library, version or setting), <c>changed</c> (a prepared file is damaged or gone) or
    /// <c>unsuitable</c> (the preparation found that the model does not fit the device).
    /// </summary>
    public const string EmbeddingDeviceNotPrepared = "EmbeddingDeviceNotPrepared";
    /// <summary>
    /// A model could not be prepared for a device. The helper process: <c>start</c> (it did not start), <c>crash</c>, <c>time</c> (it took too long) or
    /// <c>answer</c> (its result is damaged). The model on this device: <c>input</c> (an input cannot have a fixed size), <c>not-compiled</c> (the provider
    /// compiled nothing), <c>vectors</c> (they differ from those of the processor), <c>provider-share</c> (the processor did most of the work) or
    /// <c>shapes</c> (a text has another vector in another shape).
    /// </summary>
    public const string EmbeddingPreparationFailed = "EmbeddingPreparationFailed";
    /// <summary>The DirectML library of the computer or the application is too old; the application can bring a newer one.</summary>
    public const string EmbeddingDirectMlTooOld = "EmbeddingDirectMlTooOld";
    /// <summary>The process uses another DirectML library already; the application has to restart to use a different one.</summary>
    public const string EmbeddingDirectMlInUse = "EmbeddingDirectMlInUse";
    /// <summary>
    /// A provider library cannot be used. Reason: <c>missing</c> (no such file), <c>name</c> (its name belongs to another file already) or
    /// <c>load</c> (ONNX Runtime did not accept it).
    /// </summary>
    public const string EmbeddingProviderLibraryFailed = "EmbeddingProviderLibraryFailed";
    /// <summary>The graphics adapter with the chosen id is not present, or its driver does not offer it.</summary>
    public const string GpuAdapterMissing = "GpuAdapterMissing";
    /// <summary>The embedding model could not process a text.</summary>
    public const string EmbeddingTextFailed = "EmbeddingTextFailed";
    /// <summary>Passages could not be embedded; they stay pending and the next run tries them again.</summary>
    public const string EmbeddingIncomplete = "EmbeddingIncomplete";
    /// <summary>The collection has vectors of another embedding model.</summary>
    public const string VectorSpaceMismatch = "VectorSpaceMismatch";
    /// <summary>A rebuild could not list all documents of a source, so the old index stays in use.</summary>
    public const string RebuildSourceIncomplete = "RebuildSourceIncomplete";
    /// <summary>A rebuilt index would lack documents or vectors, so the old index stays in use.</summary>
    public const string RebuildIncomplete = "RebuildIncomplete";
    /// <summary>The question does not fit into the context window of the chat model.</summary>
    public const string ChatPromptTooLong = "ChatPromptTooLong";
    /// <summary>The search for a chat question failed.</summary>
    public const string ChatRetrievalFailed = "ChatRetrievalFailed";
    /// <summary>The chat model failed.</summary>
    public const string ChatModelFailed = "ChatModelFailed";
    /// <summary>The file of the chat model does not exist.</summary>
    public const string ChatModelNotFound = "ChatModelNotFound";
    /// <summary>The chat model cannot be loaded: the file is damaged, not readable or of an unknown kind.</summary>
    public const string ChatModelLoadFailed = "ChatModelLoadFailed";
    /// <summary>There is not enough memory for the chat model or its context window.</summary>
    public const string ChatModelOutOfMemory = "ChatModelOutOfMemory";
    /// <summary>The native runtime of the chat model is not installed or cannot be loaded.</summary>
    public const string ChatRuntimeMissing = "ChatRuntimeMissing";
    /// <summary>A folder or library the application named for the native runtime of the chat model cannot be used.</summary>
    public const string ChatNativeFolderInvalid = "ChatNativeFolderInvalid";
    /// <summary>The folders or the library for the native runtime of the chat model were named after this process had loaded it, or had tried to.</summary>
    public const string ChatNativeFolderTooLate = "ChatNativeFolderTooLate";
    /// <summary>The chat model has no chat template, or one its runtime does not know.</summary>
    public const string ChatTemplateUnsupported = "ChatTemplateUnsupported";
    /// <summary>No graphics processor is available to the chat model; it runs on the processor.</summary>
    public const string ChatGpuUnavailable = "ChatGpuUnavailable";
    /// <summary>A graphics processor of the chat model failed while loading or computing; the model runs on another device.</summary>
    public const string ChatGpuFailed = "ChatGpuFailed";
    /// <summary>
    /// The process ended while a model started on a graphics processor, before it said whether the start succeeded; distinct from
    /// <see cref="ChatModelLoadFailed"/> so that a support text can tell the two apart (<see cref="ChatModelLoadFailed"/> also covers a
    /// damaged or unreadable file).
    /// </summary>
    public const string ChatGpuProcessEnded = "ChatGpuProcessEnded";
    /// <summary>The resource budget keeps layers of the chat model, or all of them, off the graphics processor.</summary>
    public const string ChatGpuLimited = "ChatGpuLimited";
    /// <summary>The chat model asked for more tool calls than allowed; they did not run.</summary>
    public const string ChatToolLimitReached = "ChatToolLimitReached";
    /// <summary>The audit of a tool call failed.</summary>
    public const string ChatToolAuditFailed = "ChatToolAuditFailed";
    /// <summary>The chat model cannot read images, or not this one.</summary>
    public const string ChatImageUnsupported = "ChatImageUnsupported";
    /// <summary>An image is not a PNG, JPEG, GIF or BMP file of its stated media type, or it is damaged.</summary>
    public const string ChatImageInvalid = "ChatImageInvalid";
    /// <summary>An image has more bytes or pixels than allowed.</summary>
    public const string ChatImageTooLarge = "ChatImageTooLarge";
    /// <summary>A question has more images than allowed.</summary>
    public const string ChatTooManyImages = "ChatTooManyImages";
    /// <summary>The chat model does not support the language of the question, or the reply language that was asked for.</summary>
    public const string ChatLanguageUnsupported = "ChatLanguageUnsupported";
    /// <summary>The image projector file of the chat model does not exist.</summary>
    public const string ChatProjectorNotFound = "ChatProjectorNotFound";
    /// <summary>The image projector of the chat model cannot be loaded: the file is damaged, of another kind or does not fit the model.</summary>
    public const string ChatProjectorLoadFailed = "ChatProjectorLoadFailed";
    /// <summary>The server of the chat model refused the API key, or needs one.</summary>
    public const string ChatServerKeyRefused = "ChatServerKeyRefused";
    /// <summary>The server of the chat model does not know the model, or its address is wrong.</summary>
    public const string ChatServerModelNotFound = "ChatServerModelNotFound";
    /// <summary>The server of the chat model sent an answer that is not of its protocol; often the address is wrong.</summary>
    public const string ChatServerAnswerInvalid = "ChatServerAnswerInvalid";
    /// <summary>The web address may not be requested: scheme, port, sign-in data or length.</summary>
    public const string WebUrlNotAllowed = "WebUrlNotAllowed";
    /// <summary>The web address leads to this computer, a private network or another address that is not public.</summary>
    public const string WebAddressBlocked = "WebAddressBlocked";
    /// <summary>The web server redirected too often.</summary>
    public const string WebTooManyRedirects = "WebTooManyRedirects";
    /// <summary>The web server sent a content type that is not read.</summary>
    public const string WebContentTypeNotAllowed = "WebContentTypeNotAllowed";
    /// <summary>The web server did not answer completely in time.</summary>
    public const string WebTimeout = "WebTimeout";
    /// <summary>The web server answered with an error.</summary>
    public const string WebHttpError = "WebHttpError";
    /// <summary>The web server cannot be reached or the connection failed.</summary>
    public const string WebRequestFailed = "WebRequestFailed";
    /// <summary>The answer of the search provider is larger than the limit.</summary>
    public const string WebResponseTooLarge = "WebResponseTooLarge";
    /// <summary>The web server refuses more requests for now.</summary>
    public const string WebRateLimited = "WebRateLimited";
    /// <summary>Too many requests to one web server wait already.</summary>
    public const string WebHostBusy = "WebHostBusy";
    /// <summary>The search provider does not offer its results as JSON.</summary>
    public const string WebSearchFormatDisabled = "WebSearchFormatDisabled";
    /// <summary>The answer of the search provider cannot be read.</summary>
    public const string WebSearchResponseInvalid = "WebSearchResponseInvalid";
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
        [EngineMessageCodes.DocumentReaderCrashed] = "The process that read the document ({Format}) ended unexpectedly.",
        [EngineMessageCodes.DocumentReaderUnavailable] = "The process that reads documents ({Format}) could not be started.",
        [EngineMessageCodes.DocumentNotText] = "The document contains binary data instead of text.",
        [EngineMessageCodes.DocumentGenerated] = "The document was written by a generator and is left out.",
        [EngineMessageCodes.SourceUnavailable] = "The source cannot be read at the moment.",
        [EngineMessageCodes.SourceFolderUnreadable] = "A folder of the source cannot be read.",
        [EngineMessageCodes.SourceDocumentUnreadable] = "A document of the source cannot be read.",
        [EngineMessageCodes.SourceDocumentMoved] = "The document is not at its place in the source, or a link that is not followed leads to it.",
        [EngineMessageCodes.SourceDocumentChanged] = "The document changed while it was read.",
        [EngineMessageCodes.SourceDocumentNotDownloaded] = "The content of the document is only in the cloud and the source does not download it.",
        [EngineMessageCodes.SourceCursorRefused] = "The source does not accept the place where the listing was to go on (any more).",
        [EngineMessageCodes.SourceKeyInvalid] = "The key does not name a document of this source.",
        [EngineMessageCodes.SourcesOverlap] = "Two sources overlap: one folder is the other one or lies inside it.",
        [EngineMessageCodes.IgnoreFileUnreadable] = "An ignore file of the source cannot be read.",
        [EngineMessageCodes.IgnorePatternInvalid] = "The ignore pattern in line {Line} is invalid and is not applied.",
        [EngineMessageCodes.DuplicateKeyInBatch] = "The same document key appears more than once in one write.",
        [EngineMessageCodes.FactInvalid] = "The facts of {Producer} are invalid: {Reason}.",
        [EngineMessageCodes.FactsTooMany] = "{Producer} gave more than {Limit} facts for the document.",
        [EngineMessageCodes.FactsTextTooLarge] = "The document is larger than {LimitBytes} bytes; {Producer} did not look for facts in it.",
        [EngineMessageCodes.FactsFailed] = "{Producer} failed to find the facts of the document.",
        [EngineMessageCodes.FactsTimeout] = "{Producer} took longer than {LimitSeconds} seconds to find the facts of the document.",
        [EngineMessageCodes.FactsOutdated] = "The document changed since the facts were made, or it is gone.",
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
        [EngineMessageCodes.StoreKeyMismatch] = "The values of the index store were protected with another key.",
        [EngineMessageCodes.StoreValueUnreadable] = "A stored value cannot be read: it was written without protection or with another key, or it is damaged.",
        [EngineMessageCodes.StoreProtectionMismatch] = "The index store was made with other settings for the protection of its values.",
        [EngineMessageCodes.StoreKeywordIndexMismatch] = "The index store keeps its keyword index in another place (file or memory) than this setting says.",
        [EngineMessageCodes.EditionExists] = "A file with the name of the new edition already exists.",
        [EngineMessageCodes.EditionTooLarge] = "The edition is larger than the limit of {MaxBytes} bytes for reading from a stream.",
        [EngineMessageCodes.StoreIdInUse] = "Another writable store has the same store id; give the copy a new one.",
        [EngineMessageCodes.StoreNotRegistered] = "The store is not registered in the store set.",
        [EngineMessageCodes.StoreSetBusy] = "Too many stores are open and in use.",
        [EngineMessageCodes.TemporaryFolderMissing] = "The folder for the temporary files does not exist.",
        [EngineMessageCodes.IndexingElsewhere] = "Another index run writes to the collection.",
        [EngineMessageCodes.WriteLeaseUnavailable] = "The write lease cannot be taken: its folder cannot be written, or its file system does not lock files.",
        [EngineMessageCodes.ModelManifestInvalid] = "The model manifest is invalid: {Reason}.",
        [EngineMessageCodes.ModelUnknown] = "The model is not in the catalog.",
        [EngineMessageCodes.ModelLicenceNotAccepted] = "The licence of the model was not accepted.",
        [EngineMessageCodes.ModelFormatUnsupported] = "The model needs the engine format {EngineFormat}, which this version does not have.",
        [EngineMessageCodes.ModelFileMissing] = "The source does not have the model file {File}.",
        [EngineMessageCodes.ModelFileCorrupt] = "The model file {File} has another size or checksum than expected.",
        [EngineMessageCodes.ModelFileNotGguf] = "The model file {File} is not a valid GGUF file.",
        [EngineMessageCodes.ModelTransferInterrupted] = "The transfer of the model file {File} ended early. Installing again continues it.",
        [EngineMessageCodes.ModelDownloadFailed] = "The download server did not deliver ({Reason}).",
        [EngineMessageCodes.ModelDownloadDenied] = "The download server refused access: the model needs an account, or it does not exist.",
        [EngineMessageCodes.ModelDownloadHostRefused] = "The download led to the host {Host}, which is not allowed.",
        [EngineMessageCodes.ModelDiskFull] = "The disk has not enough space for the model; {RequiredBytes} bytes are needed.",
        [EngineMessageCodes.ModelFolderAccessFailed] = "The models folder cannot be read or written, or a model in it is in use.",
        [EngineMessageCodes.ModelInUse] = "Another program uses the model, so nothing was done: it was neither removed nor replaced.",
        [EngineMessageCodes.ModelFolderHasOtherFiles] =
            "The folder of the model has files of another application, so nothing was done: it was neither removed nor replaced.",
        [EngineMessageCodes.EmbeddingModelMissing] = "The embedding model is not installed.",
        [EngineMessageCodes.EmbeddingModelInvalid] = "The files of the embedding model cannot be used ({Reason}).",
        [EngineMessageCodes.EmbeddingRuntimeMissing] = "The native inference runtime is missing or does not fit; the application has to ship it.",
        [EngineMessageCodes.EmbeddingRuntimeTooOld] =
            "The native ONNX Runtime {Native} is too old for its managed part {Managed}; the application has to ship {Managed} or newer.",
        [EngineMessageCodes.EmbeddingDeviceUnavailable] = "No chosen device can run the embedding model ({Error}).",
        [EngineMessageCodes.GpuAdapterMissing] = "The chosen graphics adapter is not available.",
        [EngineMessageCodes.EmbeddingDeviceMismatch] = "The device {Device} computes other vectors than the ones the index was built with (cosine {Cosine}).",
        [EngineMessageCodes.EmbeddingDeviceImplausible] =
            "The device computes vectors that are all zero or not a number, and there is nothing else to compare them with.",
        [EngineMessageCodes.EmbeddingDeviceLost] = "The device that computes the vectors stopped working.",
        [EngineMessageCodes.EmbeddingProbeTextsFailed] = "The tokenizer of the model cannot encode {Failed} of the {Total} test texts for devices.",
        [EngineMessageCodes.EmbeddingSchedulerFailed] = "The scheduler of the embedding devices made a mistake; the run went on without its answer.",
        [EngineMessageCodes.EmbeddingDeviceShapesTooShort] =
            "The device {Device} computes at most {Longest} tokens per text, but the embedding model takes {Needed}.",
        [EngineMessageCodes.EmbeddingDeviceNotPrepared] = "The embedding model is not prepared for the device {Device} ({Reason}).",
        [EngineMessageCodes.EmbeddingPreparationFailed] = "The embedding model could not be prepared for the device ({Reason}).",
        [EngineMessageCodes.EmbeddingDirectMlTooOld] = "The DirectML library {Version} is too old; the version {Lowest} or a newer one is needed.",
        [EngineMessageCodes.EmbeddingDirectMlInUse] =
            "Another DirectML library is in use already; the application has to restart before it can use a different one.",
        [EngineMessageCodes.EmbeddingProviderLibraryFailed] = "The provider library for the device cannot be used ({Reason}).",
        [EngineMessageCodes.EmbeddingTextFailed] = "The embedding model could not process a text ({Error}).",
        [EngineMessageCodes.EmbeddingIncomplete] = "Not all passages could be embedded ({Error}); they stay pending and the next run tries them again.",
        [EngineMessageCodes.VectorSpaceMismatch] = "The collection has vectors of another embedding model ({Stored} instead of {Requested}).",
        [EngineMessageCodes.RebuildSourceIncomplete] = "A source could not be listed completely. The old index stays in use.",
        [EngineMessageCodes.RebuildIncomplete] =
            "The rebuilt index lacks {Documents} documents and the vectors of at least {Passages} passages. The old index stays in use.",
        [EngineMessageCodes.ChatPromptTooLong] = "The question and the rules need {Tokens} tokens; the chat model has room for {MaxTokens}.",
        [EngineMessageCodes.ChatRetrievalFailed] = "The search for the chat question failed ({Error}).",
        [EngineMessageCodes.ChatModelFailed] = "The chat model failed ({Error}).",
        [EngineMessageCodes.ChatModelNotFound] = "The file of the chat model does not exist.",
        [EngineMessageCodes.ChatModelLoadFailed] = "The chat model cannot be loaded ({Error}).",
        [EngineMessageCodes.ChatModelOutOfMemory] = "There is not enough memory for the chat model or its context window.",
        [EngineMessageCodes.ChatRuntimeMissing] = "The native runtime of the chat model is not installed or cannot be loaded.",
        [EngineMessageCodes.ChatNativeFolderInvalid] = "A folder for the native runtime of the chat model cannot be used: {Reason}.",
        [EngineMessageCodes.ChatNativeFolderTooLate] = "The folders for the native runtime of the chat model cannot change any more; restart the application.",
        [EngineMessageCodes.ChatTemplateUnsupported] = "The chat model has no chat template that its runtime knows.",
        [EngineMessageCodes.ChatGpuUnavailable] = "No graphics processor is available to the chat model; it runs on the processor.",
        [EngineMessageCodes.ChatGpuFailed] = "A graphics processor of the chat model failed ({Error}); the model runs on another device.",
        [EngineMessageCodes.ChatGpuProcessEnded] = "The process ended while the chat model started on a graphics processor.",
        [EngineMessageCodes.ChatGpuLimited] = "The resource budget leaves the chat model too little memory of the graphics processor; the rest of it, or all of it, runs on the processor.",
        [EngineMessageCodes.ChatToolLimitReached] = "The chat model asked for more tool calls than allowed; {Count} did not run.",
        [EngineMessageCodes.ChatToolAuditFailed] = "The audit of a tool call failed ({Error}).",
        [EngineMessageCodes.ChatImageUnsupported] = "The chat model cannot read this image.",
        [EngineMessageCodes.ChatImageInvalid] = "The image is not a PNG, JPEG, GIF or BMP file of the stated type, or it is damaged.",
        [EngineMessageCodes.ChatImageTooLarge] = "The image is too large: at most {MaxBytes} bytes and {MaxPixels} pixels are allowed.",
        [EngineMessageCodes.ChatTooManyImages] = "A question can have at most {MaxImages} images.",
        [EngineMessageCodes.ChatLanguageUnsupported] = "The chat model does not support the language {Language}.",
        [EngineMessageCodes.ChatProjectorNotFound] = "The image projector file of the chat model does not exist.",
        [EngineMessageCodes.ChatProjectorLoadFailed] = "The image projector of the chat model cannot be loaded ({Error}).",
        [EngineMessageCodes.ChatServerKeyRefused] = "The server of the chat model refused the API key, or needs one.",
        [EngineMessageCodes.ChatServerModelNotFound] = "The server of the chat model does not know the model, or its address is wrong.",
        [EngineMessageCodes.ChatServerAnswerInvalid] = "The answer of the server of the chat model cannot be read.",
        [EngineMessageCodes.WebUrlNotAllowed] = "The web address is not allowed: {Reason}.",
        [EngineMessageCodes.WebAddressBlocked] = "The web address does not lead to a public internet address.",
        [EngineMessageCodes.WebTooManyRedirects] = "The web server redirected more than {MaxRedirects} times.",
        [EngineMessageCodes.WebContentTypeNotAllowed] = "The web server sent a content type that is not read.",
        [EngineMessageCodes.WebTimeout] = "The web request took longer than {Seconds} seconds.",
        [EngineMessageCodes.WebHttpError] = "The web server answered with the status {Status}.",
        [EngineMessageCodes.WebRequestFailed] = "The web request failed ({Error}).",
        [EngineMessageCodes.WebResponseTooLarge] = "The answer is larger than the limit of {MaxBytes} bytes.",
        [EngineMessageCodes.WebRateLimited] = "The web server refuses more requests for now.",
        [EngineMessageCodes.WebHostBusy] = "Too many requests to one web server wait already.",
        [EngineMessageCodes.WebSearchFormatDisabled] = "The search provider does not offer its results as JSON.",
        [EngineMessageCodes.WebSearchResponseInvalid] = "The answer of the search provider cannot be read.",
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
