// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;

namespace ContextIndex.Engine;

/// <summary>The headings a document attribute holds, one per line: <c>level ordinal title</c>.</summary>
internal static class HeadingList
{
    /// <summary>The attribute of <see cref="StoredDocument.Headings"/>.</summary>
    public const string Attribute = "engine.headings";

    /// <summary>A document with more headings keeps the first ones: the list is read with the document, so it has to stay bounded.</summary>
    public const int MaxHeadings = 20_000;

    /// <summary>The longest title, in characters.</summary>
    public const int MaxTitleLength = 300;

    public static string Write(IReadOnlyList<DocumentHeading> headings)
    {
        var value = new StringBuilder();
        foreach (var heading in headings.Take(MaxHeadings))
        {
            value.Append(CultureInfo.InvariantCulture, $"{heading.Level} {heading.ChunkOrdinal} {heading.Title}\n");
        }
        return value.ToString();
    }

    /// <summary>The headings of the attribute; empty when the document has none or the value is not one of <see cref="Write"/>.</summary>
    public static IReadOnlyList<DocumentHeading> Read(IReadOnlyDictionary<string, string> attributes)
    {
        if (!attributes.TryGetValue(Attribute, out var value))
        {
            return [];
        }
        var headings = new List<DocumentHeading>();
        foreach (var line in value.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', 3);
            if (parts.Length != 3 || headings.Count >= MaxHeadings
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var level) || level < 1
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal))
            {
                return [];
            }
            headings.Add(new DocumentHeading(headings.Count, level, parts[2], ordinal));
        }
        return headings;
    }
}
