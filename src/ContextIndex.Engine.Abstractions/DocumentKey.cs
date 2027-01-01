// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine;

/// <summary>
/// Rules of document keys. A key is an opaque string, unique per source, compared ordinal and case-sensitive and never
/// normalised: no trimming, no Unicode normalisation, no case folding. Length 1 to <see cref="MaxLength"/> UTF-16 code units. Every
/// character is allowed (control characters, bidi marks, Arabic, CJK, emoji, leading and trailing spaces) except U+0000 and unpaired
/// surrogates, which are rejected with <see cref="EngineMessageCodes.KeyInvalid"/>. An invalid key is never truncated or altered.
/// </summary>
public static class DocumentKey
{
    /// <summary>Maximum key length in UTF-16 code units.</summary>
    public const int MaxLength = 1024;

    /// <summary>The only comparer for keys: ordinal, case-sensitive.</summary>
    public static StringComparer Comparer => StringComparer.Ordinal;

    /// <summary>Returns null when <paramref name="key"/> is valid, otherwise the reason.</summary>
    public static EngineMessage? Validate(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return new EngineMessage(EngineMessageCodes.KeyInvalid);
        }
        if (key.Length > MaxLength)
        {
            return EngineMessage.Create(EngineMessageCodes.KeyTooLong, ("Length", key.Length), ("MaxLength", MaxLength));
        }
        return TextRules.HasNulOrUnpairedSurrogate(key) ? new EngineMessage(EngineMessageCodes.KeyInvalid) : null;
    }

    /// <summary>Whether the key keeps the rules.</summary>
    public static bool IsValid(string? key) => Validate(key) is null;

    /// <summary>Throws <see cref="EngineValidationException"/> when <paramref name="key"/> is invalid.</summary>
    public static void ThrowIfInvalid(string? key)
    {
        if (Validate(key) is { } message)
        {
            throw new EngineValidationException(message);
        }
    }

    /// <summary>
    /// Whether <paramref name="key"/> begins with <paramref name="prefix"/> (<see cref="SearchFilter.KeyPrefix"/>); with
    /// <paramref name="recursive"/> false (<see cref="SearchFilter.KeyPrefixRecursive"/>), only when the remainder after the prefix has
    /// no further <c>/</c> (a direct child, not a grandchild).
    /// </summary>
    public static bool MatchesPrefix(string key, string prefix, bool recursive = true) =>
        key.StartsWith(prefix, StringComparison.Ordinal)
        && (recursive || !key.AsSpan(prefix.Length).Contains('/'));
}

/// <summary>
/// Rules of document kinds: an open string end to end, 1 to <see cref="MaxLength"/> UTF-16 code units, compared ordinal.
/// The engine's own kinds are constants here; hosts add their own (for example <c>table</c>, <c>row-sample</c>, <c>view</c>).
/// </summary>
public static class DocumentKind
{
    /// <summary>Longest kind in UTF-16 code units.</summary>
    public const int MaxLength = 64;

    /// <summary>Plain text.</summary>
    public const string Text = "text";
    /// <summary>Markdown.</summary>
    public const string Markdown = "markdown";
    /// <summary>HTML.</summary>
    public const string Html = "html";
    /// <summary>PDF.</summary>
    public const string Pdf = "pdf";
    /// <summary>A word-processing document.</summary>
    public const string Word = "word";
    /// <summary>A presentation.</summary>
    public const string Presentation = "presentation";
    /// <summary>A spreadsheet.</summary>
    public const string Spreadsheet = "spreadsheet";
    /// <summary>Source code.</summary>
    public const string Code = "code";
    /// <summary>JSON.</summary>
    public const string Json = "json";

    /// <summary>Why the kind is invalid, or null when it is valid.</summary>
    public static EngineMessage? Validate(string? kind)
    {
        if (string.IsNullOrEmpty(kind))
        {
            return new EngineMessage(EngineMessageCodes.KindInvalid);
        }
        if (kind.Length > MaxLength)
        {
            return EngineMessage.Create(EngineMessageCodes.KindTooLong, ("Length", kind.Length), ("MaxLength", MaxLength));
        }
        return TextRules.HasNulOrUnpairedSurrogate(kind) ? new EngineMessage(EngineMessageCodes.KindInvalid) : null;
    }
}

/// <summary>
/// Rules of change tokens: an opaque string from the connector (file time and size, a database modify date, a book
/// revision), up to <see cref="MaxLength"/> UTF-16 code units, or null when the connector has none.
/// </summary>
public static class ChangeToken
{
    /// <summary>Longest change token in UTF-16 code units.</summary>
    public const int MaxLength = 256;

    /// <summary>Why the token is invalid, or null when it is valid.</summary>
    public static EngineMessage? Validate(string? token)
    {
        if (token is null)
        {
            return null;
        }
        if (token.Length > MaxLength)
        {
            return EngineMessage.Create(EngineMessageCodes.ChangeTokenTooLong, ("Length", token.Length), ("MaxLength", MaxLength));
        }
        return TextRules.HasNulOrUnpairedSurrogate(token) ? new EngineMessage(EngineMessageCodes.ChangeTokenInvalid) : null;
    }
}

/// <summary>Rules of collection ids (CI project, database index, shelf).</summary>
public static class CollectionId
{
    /// <summary>Longest collection id in UTF-16 code units.</summary>
    public const int MaxLength = 256;

    /// <summary>Why the collection id is invalid, or null when it is valid.</summary>
    public static EngineMessage? Validate(string? collectionId) =>
        string.IsNullOrEmpty(collectionId) || collectionId.Length > MaxLength || TextRules.HasNulOrUnpairedSurrogate(collectionId)
            ? EngineMessage.Create(EngineMessageCodes.CollectionIdInvalid, ("MaxLength", MaxLength))
            : null;

    /// <summary>Throws <see cref="EngineValidationException"/> when the collection id is invalid.</summary>
    public static void ThrowIfInvalid(string? collectionId)
    {
        if (Validate(collectionId) is { } message)
        {
            throw new EngineValidationException(message);
        }
    }
}

internal static class TextRules
{
    /// <summary>True when <paramref name="value"/> contains U+0000 or a surrogate that is not part of a valid pair.</summary>
    public static bool HasNulOrUnpairedSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\0')
            {
                return true;
            }
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    i++;
                    continue;
                }
                return true;
            }
            if (char.IsLowSurrogate(c))
            {
                return true;
            }
        }
        return false;
    }
}
