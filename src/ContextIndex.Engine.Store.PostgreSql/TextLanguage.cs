// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>
/// A language whose words the server can reduce to a stem: the Snowball dictionary of PostgreSQL's text search configuration with the
/// same name (<c>german</c> uses <c>german_stem</c>). Chosen by the language code of a document or a query, never guessed from the
/// text. A stem is indexed as <c>de/haus</c>: the slash is in no word, so stems meet neither exact words nor stems of another language.
/// </summary>
/// <param name="Code">The ISO 639-1 code.</param>
/// <param name="Dictionary">The dictionary in <c>pg_catalog</c>.</param>
internal sealed record TextLanguage(string Code, string Dictionary)
{
    /// <summary>Between the language and the stem of an index term; in no word.</summary>
    public const string Separator = "/";

    private static readonly Dictionary<string, TextLanguage> All = new (string Code, string Name)[]
    {
        ("ar", "arabic"), ("hy", "armenian"), ("eu", "basque"), ("ca", "catalan"), ("da", "danish"), ("nl", "dutch"), ("en", "english"),
        ("et", "estonian"), ("fi", "finnish"), ("fr", "french"), ("de", "german"), ("el", "greek"), ("hi", "hindi"), ("hu", "hungarian"),
        ("id", "indonesian"), ("ga", "irish"), ("it", "italian"), ("lt", "lithuanian"), ("ne", "nepali"), ("no", "norwegian"),
        ("nb", "norwegian"), ("nn", "norwegian"), ("pt", "portuguese"), ("ro", "romanian"), ("ru", "russian"), ("sr", "serbian"),
        ("es", "spanish"), ("sv", "swedish"), ("ta", "tamil"), ("tr", "turkish"), ("yi", "yiddish"),
    }.ToDictionary(
        language => language.Code,
        // The written forms of Norwegian share their stems.
        language => new TextLanguage(language.Code is "nb" or "nn" ? "no" : language.Code, language.Name + "_stem"),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The language of a tag such as <c>de</c> or <c>de-AT</c> (its first part, in any case); null for an unknown one and for one whose
    /// dictionary this server does not have. Such texts are indexed and searched by their exact words only.
    /// </summary>
    public static TextLanguage? Find(string? tag, IReadOnlySet<string> dictionaries)
    {
        if (tag is null)
        {
            return null;
        }
        var end = tag.AsSpan().IndexOfAny('-', '_');
        return All.TryGetValue(end < 0 ? tag : tag[..end], out var language) && dictionaries.Contains(language.Dictionary) ? language : null;
    }

    /// <summary>The text search dictionaries of the server (older versions have fewer).</summary>
    public static async Task<IReadOnlySet<string>> ReadDictionariesAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.Command(
            "SELECT dictname::text FROM pg_catalog.pg_ts_dict WHERE dictnamespace = 'pg_catalog'::regnamespace");
        var names = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            names.Add(reader.GetString(0));
        }
        return names;
    }

    /// <summary>The index term of a stem.</summary>
    public string Term(string stem) => Code + Separator + stem;

    /// <summary>
    /// Whether index terms of stems begin with <paramref name="word"/>: "de" is the beginning of every German one (<c>de/haus</c>), "d" of
    /// the Danish ones too. No longer word is, because the separator is in no word.
    /// </summary>
    public static bool BeginsStems(string word) => All.Values.Any(language => language.Code.StartsWith(word, StringComparison.Ordinal));

    /// <summary>The index terms of the stems of <paramref name="words"/>; words without a stem (stop words) are missing.</summary>
    public async Task<IReadOnlyDictionary<string, string>> StemsAsync(
        NpgsqlConnection connection, IEnumerable<string> words, CancellationToken cancellationToken)
    {
        var distinct = words.Distinct(StringComparer.Ordinal).ToArray();
        var stems = new Dictionary<string, string>(distinct.Length, StringComparer.Ordinal);
        if (distinct.Length == 0)
        {
            return stems;
        }
        await using var command = connection.Command(
            "SELECT pg_catalog.ts_lexize($1::regdictionary, word) FROM unnest($2::text[]) WITH ORDINALITY AS w(word, no) ORDER BY no",
            "pg_catalog." + Dictionary, distinct);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        for (var i = 0; await reader.ReadAsync(cancellationToken); i++)
        {
            // A stem is one word again; anything else could not be written as a term.
            if (!reader.IsDBNull(0) && reader.GetFieldValue<string[]>(0) is [var stem, ..] && FullText.Words(stem) is [var word] && word == stem)
            {
                stems[distinct[i]] = Term(stem);
            }
        }
        return stems;
    }
}
