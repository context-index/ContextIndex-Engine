// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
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
            // The ordinal never has a ':': a line (when known) rides along with it, without an ambiguity with a title that starts with digits.
            var ordinal = heading.Line > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{heading.ChunkOrdinal}:{heading.Line}")
                : heading.ChunkOrdinal.ToString(CultureInfo.InvariantCulture);
            value.Append(CultureInfo.InvariantCulture, $"{heading.Level} {ordinal} {heading.Title}\n");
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
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var level) || level < 1)
            {
                return [];
            }
            var ordinalField = parts[1].Split(':', 2);
            if (!int.TryParse(ordinalField[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal))
            {
                return [];
            }
            var headingLine = 0;
            if (ordinalField.Length == 2 && !int.TryParse(ordinalField[1], NumberStyles.None, CultureInfo.InvariantCulture, out headingLine))
            {
                return [];
            }
            headings.Add(new DocumentHeading(headings.Count, level, parts[2], ordinal) { Line = headingLine });
        }
        return headings;
    }
}
