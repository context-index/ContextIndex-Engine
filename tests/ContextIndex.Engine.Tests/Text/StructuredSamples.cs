// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Tests.Text;

/// <summary>Invented structured documents: every name is made of syllables and unique, so a keyword query finds one record.</summary>
internal static class StructuredSamples
{
    public const string CsvHeader = "id,name,email,city,balance,notes";

    private static readonly string[] Syllables =
        ["ka", "lo", "mi", "ne", "ru", "sa", "ti", "vo", "ze", "pa", "do", "fe", "gu", "hi", "ja", "ko", "lu", "ma", "no", "pe"];

    private static readonly string[] Cities = ["Arden", "Belmora", "Corvel", "Dunmere", "Estory", "Falbrook", "Garnet Bay", "Holloway"];

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>A unique invented word for <paramref name="index"/> (below 8,000) with a <paramref name="prefix"/> syllable.</summary>
    public static string Name(string prefix, int index)
    {
        var name = new StringBuilder(prefix);
        for (var i = 0; i < 3; i++)
        {
            name.Append(Syllables[index % Syllables.Length]);
            index /= Syllables.Length;
        }
        return char.ToUpperInvariant(name[0]) + name.ToString(1, name.Length - 1);
    }

    /// <summary>A customer table: every 7th note is quoted with a comma, every 50th spans two lines.</summary>
    public static (string Text, string[] Rows) Csv(int rows)
    {
        var lines = new string[rows];
        for (var i = 0; i < rows; i++)
        {
            var name = Name("Ce", i);
            var notes = i % 50 == 0 ? $"\"called twice,\nprefers mail about the {name} account\""
                : i % 7 == 0 ? $"\"late payer, asks for {Cities[i % 3]}\""
                : "regular";
            lines[i] = string.Join(',', $"C{i:00000}", name, name.ToLowerInvariant() + "@example.org", Cities[i % Cities.Length],
                (i * 37 % 10_000).ToString(CultureInfo.InvariantCulture), notes);
        }
        return (CsvHeader + "\n" + string.Join('\n', lines) + "\n", lines);
    }

    /// <summary>A store with settings, customers and orders; pretty-printed with two spaces.</summary>
    public static string NestedJson(int customers, int orders) => JsonSerializer.Serialize(new
    {
        store = new
        {
            name = "Invented Goods",
            settings = new { currency = "EUR", region = "north", features = new[] { "returns", "gift-wrap" } },
            customers = Enumerable.Range(0, customers).Select(i => new
            {
                id = $"C{i:00000}",
                name = Name("Jo", i),
                email = Name("Jo", i).ToLowerInvariant() + "@example.org",
                city = Cities[i % Cities.Length],
                notes = i % 9 == 0 ? "asks for invoices by post and a call before every delivery" : "none",
            }),
            orders = Enumerable.Range(0, orders).Select(i => new
            {
                id = $"O{i:00000}",
                reference = Name("Or", i),
                customer = $"C{i * 3 % customers:00000}",
                items = Enumerable.Range(0, 1 + i % 6).Select(k => new { sku = $"S{k}{i % 97:00}", quantity = 1 + k, price = 3.5 + k }),
            }),
        },
    }, Indented);

    /// <summary>An event log in JSON Lines.</summary>
    public static (string Text, string[] Records) JsonLines(int records)
    {
        var lines = Enumerable.Range(0, records).Select(i => JsonSerializer.Serialize(new
        {
            @event = i % 4 == 0 ? "refund" : "purchase",
            user = Name("Ev", i),
            amount = i * 13 % 500,
            tags = Enumerable.Range(0, i % 5).Select(t => "tag" + t),
        })).ToArray();
        return (string.Join('\n', lines) + "\n", lines);
    }

    /// <summary>The spans <c>[start, end)</c> of the objects in the array of property <paramref name="arrayName"/> (ASCII text only).</summary>
    public static List<(int Start, int End)> ElementSpans(string json, string arrayName)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
        var spans = new List<(int Start, int End)>();
        string? property = null;
        var arrayDepth = -1;
        var start = -1;
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.PropertyName:
                    property = reader.GetString();
                    break;
                case JsonTokenType.StartArray when arrayDepth < 0 && property == arrayName:
                    arrayDepth = reader.CurrentDepth;
                    break;
                case JsonTokenType.StartObject when arrayDepth >= 0 && reader.CurrentDepth == arrayDepth + 1:
                    start = (int)reader.TokenStartIndex;
                    break;
                case JsonTokenType.EndObject when arrayDepth >= 0 && reader.CurrentDepth == arrayDepth + 1:
                    spans.Add((start, (int)reader.BytesConsumed));
                    break;
                case JsonTokenType.EndArray when reader.CurrentDepth == arrayDepth:
                    arrayDepth = -1;
                    break;
            }
        }
        return spans;
    }

    /// <summary>The offsets where one chunk ends and the next begins.</summary>
    public static HashSet<int> Boundaries(IReadOnlyList<DocumentChunk> chunks)
    {
        var boundaries = new HashSet<int>();
        var offset = 0;
        foreach (var chunk in chunks.SkipLast(1))
        {
            offset += chunk.Text.Length;
            boundaries.Add(offset);
        }
        return boundaries;
    }

    /// <summary>How many of the spans no longer than <paramref name="max"/> have a chunk boundary inside them.</summary>
    public static int CutSpans(IReadOnlyList<DocumentChunk> chunks, IEnumerable<(int Start, int End)> spans, int max)
    {
        var boundaries = Boundaries(chunks);
        return spans.Count(span => span.End - span.Start <= max && boundaries.Any(b => b > span.Start && b < span.End));
    }

    /// <summary>The spans of the given records in the text, in order.</summary>
    public static List<(int Start, int End)> SpansOf(string text, IEnumerable<string> records)
    {
        var spans = new List<(int Start, int End)>();
        var from = 0;
        foreach (var record in records)
        {
            var start = text.IndexOf(record, from, StringComparison.Ordinal);
            spans.Add((start, start + record.Length));
            from = start + record.Length;
        }
        return spans;
    }
}
