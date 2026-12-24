// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.RegularExpressions;

namespace ContextIndex.Engine;

/// <summary>
/// The form of language tags (BCP 47), as far as the reply languages of a chat model need it. This file is compiled into every package that
/// takes such a list.
/// </summary>
internal static partial class LanguageTags
{
    private const int MaxLength = 35;
    private const int MaxCount = 500;

    /// <summary>A language of two or three letters, then parts of up to eight letters and digits: <c>de</c>, <c>pt-BR</c>, <c>zh-Hant</c>.</summary>
    public static bool IsTag(string? text) => text is { Length: <= MaxLength } && Tag().IsMatch(text);

    /// <summary>Null, or a list of tags in which none stands twice.</summary>
    public static bool IsList(IReadOnlyList<string>? tags) =>
        tags is null || (tags.Count <= MaxCount && tags.All(IsTag) && tags.Distinct(StringComparer.OrdinalIgnoreCase).Count() == tags.Count);

    /// <summary>Refuses a list that <see cref="IsList"/> does not accept.</summary>
    public static void CheckList(IReadOnlyList<string>? tags, string name)
    {
        if (!IsList(tags))
        {
            throw new ArgumentException("The reply languages are not a list of different language tags such as de or pt-BR.", name);
        }
    }

    [GeneratedRegex(@"^[A-Za-z]{2,3}(-[A-Za-z0-9]{1,8})*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Tag();
}
