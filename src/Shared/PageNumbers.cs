// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;

namespace ContextIndex.Engine;

/// <summary>The page numbers a document attribute holds, as ranges: <c>1-3,7</c>.</summary>
internal static class PageNumbers
{
    /// <summary>The attribute of <see cref="StoredDocument.PagesWithoutTextLayer"/>.</summary>
    public const string WithoutTextLayerAttribute = "engine.pages_without_text_layer";

    /// <summary>More pages than any document the engine reads; a longer list in a store is not believed.</summary>
    private const int MaxPages = 100_000;

    public static string Write(IEnumerable<int> pages)
    {
        var ranges = new List<(int First, int Last)>();
        foreach (var page in pages.Where(page => page > 0).Distinct().Order().Take(MaxPages))
        {
            if (ranges.Count > 0 && ranges[^1].Last == page - 1)
            {
                ranges[^1] = (ranges[^1].First, page);
            }
            else
            {
                ranges.Add((page, page));
            }
        }
        return string.Join(',', ranges.Select(range => range.First == range.Last
            ? range.First.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{range.First}-{range.Last}")));
    }

    /// <summary>The pages of the attribute; empty when the document has none or the value is not one of <see cref="Write"/>.</summary>
    public static IReadOnlyList<int> Read(IReadOnlyDictionary<string, string> attributes)
    {
        if (!attributes.TryGetValue(WithoutTextLayerAttribute, out var value))
        {
            return [];
        }
        var pages = new List<int>();
        foreach (var range in value.Split(','))
        {
            var dash = range.IndexOf('-', StringComparison.Ordinal);
            if (!int.TryParse(dash < 0 ? range : range[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out var first)
                || !int.TryParse(dash < 0 ? range : range[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var last)
                || first <= (pages.Count == 0 ? 0 : pages[^1]) || last < first || last - first >= MaxPages - pages.Count)
            {
                return [];
            }
            for (var page = first; ; page++)
            {
                pages.Add(page);
                if (page == last)
                {
                    break;
                }
            }
        }
        return pages;
    }
}
