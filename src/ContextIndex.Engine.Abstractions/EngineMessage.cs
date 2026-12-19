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
