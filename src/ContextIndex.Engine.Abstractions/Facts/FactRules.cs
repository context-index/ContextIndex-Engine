// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Facts;

/// <summary>
/// Limits of facts. A set above a limit, or with one invalid fact, is refused as a whole: half a set looks like a complete answer. Nothing is
/// cut or altered. The texts of a fact must not contain U+0000 or an unpaired surrogate.
/// </summary>
public static class FactRules
{
    /// <summary>Longest kind of a fact, and longest state of a link, in UTF-16 code units.</summary>
    public const int MaxKindLength = 64;

    /// <summary>Longest key, target, parent, name and key of a link in UTF-16 code units.</summary>
    public const int MaxKeyLength = 1024;

    /// <summary>Most attributes of one fact.</summary>
    public const int MaxAttributes = 32;

    /// <summary>Most UTF-16 code units in all attribute names and values of one fact.</summary>
    public const int MaxAttributeCharacters = 16_384;

    /// <summary>Most facts of one set.</summary>
    public const int MaxFactsPerSet = 1_000_000;

    /// <summary>Kinds with this prefix belong to the engine.</summary>
    public const string ReservedKindPrefix = "engine.";

    /// <summary>Longest producer id.</summary>
    internal const int MaxProducerLength = 64;

    /// <summary>Longest version of a producer in UTF-16 code units.</summary>
    internal const int MaxVersionLength = 256;

    private const string BadCharacters = "contains U+0000 or an unpaired surrogate";

    /// <summary>
    /// Why the set is invalid (<see cref="EngineMessageCodes.FactInvalid"/> or <see cref="EngineMessageCodes.FactsTooMany"/>), or null when it is
    /// valid. The message names the broken rule, never a value. The reserved kind prefix is not checked here: a set may come from the engine.
    /// </summary>
    public static EngineMessage? Validate(FactSet? set)
    {
        if (set is null)
        {
            return Invalid(null, "the set is null");
        }
        if (!IsProducer(set.Producer))
        {
            return Invalid(null, "the producer is not 1 to 64 characters of a-z 0-9 . _ -");
        }
        if (CheckText(set.Version, "version", MaxVersionLength) is { } versionReason)
        {
            return Invalid(set.Producer, versionReason);
        }
        if (set.Facts is null)
        {
            return Invalid(set.Producer, "the list of facts is null");
        }
        if (set.Facts.Count > MaxFactsPerSet)
        {
            return EngineMessage.Create(EngineMessageCodes.FactsTooMany, ("Producer", set.Producer), ("Limit", MaxFactsPerSet));
        }
        if (set.Problem is not null && set.Facts.Count > 0)
        {
            return Invalid(set.Producer, "a set with a problem has facts");
        }
        foreach (var fact in set.Facts)
        {
            if (Check(fact) is { } reason)
            {
                return Invalid(set.Producer, reason);
            }
        }
        return null;
    }

    /// <summary>The set of a caller outside the engine: also without a kind of the engine.</summary>
    internal static EngineMessage? ValidateForeign(FactSet? set) =>
        Validate(set) ?? (set!.Facts.Any(fact => fact.Kind.StartsWith(ReservedKindPrefix, StringComparison.Ordinal))
            ? Invalid(set.Producer, "the kind begins with the reserved prefix engine.")
            : null);

    /// <summary>Why the sets of one document are invalid, or null.</summary>
    internal static EngineMessage? ValidateSets(IReadOnlyList<FactSet>? sets)
    {
        if (sets is null)
        {
            return null;
        }
        var producers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var set in sets)
        {
            if (Validate(set) is { } reason)
            {
                return reason;
            }
            if (!producers.Add(set.Producer))
            {
                return Invalid(set.Producer, "the document has two sets of one producer");
            }
        }
        return null;
    }

    internal static bool IsProducer(string? producer) =>
        producer is { Length: >= 1 and <= MaxProducerLength }
        && producer.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-');

    internal static bool IsKind(string? kind) => CheckText(kind, "kind", MaxKindLength) is null;

    internal static bool IsKey(string? key) => CheckText(key, "key", MaxKeyLength) is null;

    internal static bool IsVersion(string? version) => CheckText(version, "version", MaxVersionLength) is null;

    /// <summary>Which rule the link breaks, or null.</summary>
    internal static string? CheckLink(FactLink link) =>
        CheckText(link.State, "state of the link", MaxKindLength)
        ?? CheckOptional(link.Key, "key of the link")
        ?? (link.CollectionId is not null && Engine.CollectionId.Validate(link.CollectionId) is not null
            ? "the collection of the link is empty, too long or has invalid characters"
            : null);

    private static string? Check(DocumentFact? fact)
    {
        if (fact is null)
        {
            return "a fact is null";
        }
        if ((CheckText(fact.Kind, "kind", MaxKindLength)
            ?? CheckText(fact.Key, "key", MaxKeyLength)
            ?? CheckOptional(fact.Target, "target")
            ?? CheckOptional(fact.Name, "name")
            ?? CheckOptional(fact.Parent, "parent")) is { } reason)
        {
            return reason;
        }
        if (fact.Certainty is < 0 or > DocumentFact.MaxCertainty)
        {
            return "the certainty is not between 0 and 100";
        }
        if (fact.Lines is { } lines && (lines.Start < 1 || lines.End < lines.Start))
        {
            return "the lines are not a range that begins at 1 or later";
        }
        if (fact.Page < 1)
        {
            return "the page is less than 1";
        }
        if (fact.PassageOrdinal < 0)
        {
            return "the ordinal of the passage is negative";
        }
        if (fact.Link is { } link && (fact.Target is null ? "a declaration has a link" : CheckLink(link)) is { } linkReason)
        {
            return linkReason;
        }
        return CheckAttributes(fact.Attributes);
    }

    private static string? CheckAttributes(IReadOnlyDictionary<string, string>? attributes)
    {
        if (attributes is null)
        {
            return null;
        }
        if (attributes.Count > MaxAttributes)
        {
            return "a fact has more than 32 attributes";
        }
        long characters = 0;
        foreach (var (name, value) in attributes)
        {
            if (string.IsNullOrEmpty(name) || value is null)
            {
                return "an attribute has no name or no value";
            }
            if (TextRules.HasNulOrUnpairedSurrogate(name) || TextRules.HasNulOrUnpairedSurrogate(value))
            {
                return "an attribute " + BadCharacters;
            }
            characters += name.Length + (long)value.Length;
        }
        return characters > MaxAttributeCharacters ? "the attributes of a fact have more than 16384 characters" : null;
    }

    private static string? CheckOptional(string? value, string what) => value is null ? null : CheckText(value, what, MaxKeyLength);

    private static string? CheckText(string? value, string what, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return $"the {what} is empty";
        }
        if (value.Length > maxLength)
        {
            return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"the {what} is longer than {maxLength} characters");
        }
        return TextRules.HasNulOrUnpairedSurrogate(value) ? $"the {what} {BadCharacters}" : null;
    }

    private static EngineMessage Invalid(string? producer, string reason) =>
        EngineMessage.Create(EngineMessageCodes.FactInvalid, ("Producer", producer ?? "?"), ("Reason", reason));
}
