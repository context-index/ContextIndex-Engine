// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>
/// The words of the keyword index, equal to those of the SQLite store (FTS5's <c>unicode61</c> with the categories L*, N*, M* and Co,
/// marks kept): a word is a run of letters, numbers, marks and private-use characters, case-folded.
/// <para>The words are found here and written as <c>tsvector</c> and <c>tsquery</c> literals. PostgreSQL's own parser keeps paths, host
/// names and versions as one word, drops what looks like an HTML tag, and folds only ASCII letters in a database with the language
/// <c>C</c>. Only the stems come from the server (<see cref="TextLanguage"/>).</para>
/// </summary>
internal static class FullText
{
    /// <summary>Longest word PostgreSQL accepts (UTF-8 bytes). Longer words are not indexed.</summary>
    private const int MaxWordBytes = 2046;

    /// <summary>Highest position in a tsvector; later words share it.</summary>
    private const int MaxPosition = 16383;

    /// <summary>Positions PostgreSQL keeps per word.</summary>
    private const int MaxPositionsPerWord = 255;

    /// <summary>
    /// Limit of the words and positions of one tsvector; PostgreSQL refuses more than 1 MB. Further different words of such a chunk are
    /// not indexed (an ordinary chunk has a few KB).
    /// </summary>
    private const int MaxVectorBytes = 1_000_000;

    /// <summary>
    /// Folds of FTS5 that differ from the simple lower-case letter. Letters that are newer than its table (Unicode 6.1, for example the
    /// small Cherokee letters) are folded here and not there.
    /// </summary>
    private static readonly Dictionary<char, char> SpecialFolds = new()
    {
        ['\u00B5'] = '\u03BC', ['\u017F'] = 's', ['\u1E9B'] = '\u1E61', ['\u0130'] = '\u0130', ['\u0345'] = '\u03B9', ['\u03C2'] = '\u03C3', ['\u03D0'] = '\u03B2',
        ['\u03D1'] = '\u03B8', ['\u03D5'] = '\u03C6', ['\u03D6'] = '\u03C0', ['\u03F0'] = '\u03BA', ['\u03F1'] = '\u03C1',
        ['\u03F5'] = '\u03B5', ['\u1FBE'] = '\u03B9',
    };

    /// <summary>The folded words of a text, in order.</summary>
    public static List<string> Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsWordCharacter(Rune.GetUnicodeCategory(rune)))
            {
                _ = rune.IsBmp && SpecialFolds.TryGetValue((char)rune.Value, out var fold)
                    ? word.Append(fold)
                    : word.Append(Rune.ToLowerInvariant(rune).ToString());
            }
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }
        if (word.Length > 0)
        {
            words.Add(word.ToString());
        }
        return words;
    }

    /// <summary>
    /// The tsvector literal of a chunk: every word at its positions, and every stem at the positions of its words.
    /// <paramref name="stems"/> maps words to index terms (<see cref="TextLanguage.Term"/>); exact words are written first, so they
    /// are kept when the limit is reached.
    /// </summary>
    public static string Vector(List<string> words, IReadOnlyDictionary<string, string> stems)
    {
        var vector = new StringBuilder();
        var bytes = 0;
        Write(static word => word);
        if (stems.Count > 0)
        {
            Write(word => stems.GetValueOrDefault(word));
        }
        return vector.ToString();

        void Write(Func<string, string?> termOf)
        {
            var positions = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (var i = 0; i < words.Count; i++)
            {
                if (termOf(words[i]) is not { } term || !IsIndexable(term))
                {
                    continue;
                }
                if (!positions.TryGetValue(term, out var list))
                {
                    positions[term] = list = [];
                }
                var position = Math.Min(i + 1, MaxPosition);
                if (list.Count < MaxPositionsPerWord && (list.Count == 0 || list[^1] != position))
                {
                    list.Add(position);
                }
            }
            foreach (var (term, list) in positions)
            {
                // In the server: the word, up to one byte of padding, a count and the positions, two bytes each.
                bytes += Encoding.UTF8.GetByteCount(term) + 3 + list.Count * 2;
                if (bytes > MaxVectorBytes)
                {
                    return;
                }
                vector.Append(vector.Length > 0 ? " '" : "'").Append(term).Append("':").AppendJoin(',', list);
            }
        }
    }

    /// <summary>
    /// The tsquery literal of one query term: its word, or its words as a phrase. With <paramref name="prefix"/> the last word is the
    /// beginning of a word. Null when it has none, or when one of them is not in the index or has no stem.
    /// </summary>
    public static string? Phrase(List<string> words, IReadOnlyDictionary<string, string>? stems, bool prefix = false)
    {
        var terms = new List<string>(words.Count);
        foreach (var word in words)
        {
            var term = stems is null ? word : stems.GetValueOrDefault(word);
            if (term is null || !IsIndexable(term))
            {
                return null;
            }
            // A term holds only word characters and the separator of TextLanguage: nothing to escape.
            terms.Add("'" + term + "'");
        }
        return terms.Count == 0 ? null : string.Join(" <-> ", terms) + (prefix ? ":*" : "");
    }

    private static bool IsIndexable(string term) =>
        term.Length <= MaxWordBytes / 3 || Encoding.UTF8.GetByteCount(term) <= MaxWordBytes;

    private static bool IsWordCharacter(UnicodeCategory category) => category
        is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
        or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
        or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber
        or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
        or UnicodeCategory.PrivateUse;
}
