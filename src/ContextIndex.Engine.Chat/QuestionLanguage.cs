// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Chat;

/// <summary>
/// Recognises the language of a question without a model: by its script, then by frequent words and by letters. Made for questions, which are
/// short: it rather says nothing than something wrong.
/// </summary>
internal static partial class QuestionLanguage
{
    /// <summary>Enough to recognise a language; bounds the work for a pasted document.</summary>
    private const int MaxLength = 2000;

    /// <summary>A language with this share of the points of the best one can be meant as well.</summary>
    private const double NearlyAsGood = 0.6;

    /// <summary>The share of the words that must speak for the best language; frequent words are far more than this.</summary>
    private const double LeastShare = 0.15;

    /// <summary>With fewer words the first and the last line do not count on their own.</summary>
    private const int LeastWordsOfLine = 3;

    /// <summary>A question in Chinese characters only can be Japanese as long as it is short.</summary>
    private const int ShortHanText = 8;

    private enum Script
    {
        None, Latin, Cyrillic, Greek, Arabic, Hebrew, Devanagari, Han, Kana, Hangul, Thai, Lao, Khmer, Myanmar, Tibetan, Bengali, Gurmukhi,
        Gujarati, Odia, Tamil, Telugu, Kannada, Malayalam, Sinhala, Georgian, Armenian, Ethiopic,
    }

    private static readonly Scorer Latin = new(LanguageProfile.Latin);

    private static readonly Dictionary<Script, Scorer> Scorers = new()
    {
        [Script.Cyrillic] = new(LanguageProfile.Cyrillic),
        [Script.Arabic] = new(LanguageProfile.Arabic),
        [Script.Devanagari] = new(LanguageProfile.Devanagari),
        [Script.Hebrew] = new(LanguageProfile.Hebrew),
    };

    /// <summary>The languages of the scripts that need no closer look, the most frequent one first.</summary>
    private static readonly Dictionary<Script, string[]> Single = new()
    {
        [Script.Greek] = ["el"], [Script.Thai] = ["th"], [Script.Lao] = ["lo"], [Script.Khmer] = ["km"], [Script.Myanmar] = ["my"],
        [Script.Tibetan] = ["bo"], [Script.Bengali] = ["bn", "as"], [Script.Gurmukhi] = ["pa"], [Script.Gujarati] = ["gu"], [Script.Odia] = ["or"],
        [Script.Tamil] = ["ta"], [Script.Telugu] = ["te"], [Script.Kannada] = ["kn"], [Script.Malayalam] = ["ml"], [Script.Sinhala] = ["si"],
        [Script.Georgian] = ["ka"], [Script.Armenian] = ["hy"], [Script.Ethiopic] = ["am", "ti"],
    };

    /// <summary>
    /// The languages the question can be written in, the most likely one first; more than one when they are too close to tell apart. Empty: not
    /// recognised.
    /// </summary>
    public static IReadOnlyList<string> Recognize(string question)
    {
        // A question about a pasted text stands before or after it.
        var text = Clean(question).Trim();
        var inCapitals = !question.Any(char.IsLower);
        var first = text.IndexOf('\n') is var end and >= 0 ? text[..end] : text;
        var languages = new List<string>(Read(Words(PromptText.Cut(text, MaxLength)), inCapitals));
        if (languages.Count > 0 && first.Length < text.Length)
        {
            foreach (var line in new[] { first, text[(text.LastIndexOf('\n') + 1)..] })
            {
                var words = Words(PromptText.Cut(line, MaxLength));
                if (Count(words) >= LeastWordsOfLine)
                {
                    languages.AddRange(Read(words, inCapitals));
                }
            }
        }
        return [.. languages.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The text without code, addresses, file names and invalid characters.</summary>
    private static string Clean(string question)
    {
        var plain = Part().Replace(Code().Replace(Ends(question), " "), part => IsCodeOrName(part.Value) ? " " : part.Value);
        var text = new StringBuilder(plain.Length);
        // Half a surrogate pair, which cannot be normalised, becomes a replacement character.
        foreach (var rune in plain.EnumerateRunes())
        {
            text.Append(rune.ToString());
        }
        return text.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// The whole question, or the beginning and the end of a very long one: far more than is read, so that code does not hide the question.
    /// </summary>
    private static string Ends(string question) => question.Length <= 20 * MaxLength
        ? question
        : question[..(10 * MaxLength)] + "\n" + question[^(10 * MaxLength)..];

    private static IReadOnlyList<string> Read(List<(Script Script, string Word)> words, bool inCapitals)
    {
        var latin = words.Where(word => word.Script == Script.Latin).Select(word => word.Word).ToList();
        // SQL and abbreviations, unless everything is written in capitals.
        if (!inCapitals)
        {
            latin.RemoveAll(word => word.Length > 1 && !word.Any(char.IsLower));
        }
        var (languages, hits) = Latin.Read(latin);
        var others = words.Where(word => word.Script != Script.Latin).GroupBy(word => word.Script)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)[.. group.Select(word => word.Word)]);
        var (other, count) = ReadOther(others);
        if (count == 0)
        {
            return languages;
        }
        if (hits == 0)
        {
            // Names in Latin letters, or one foreign word in a sentence that was not recognised.
            return count >= 2 || count * 2 >= latin.Count ? other : [];
        }
        return hits > count ? languages : count > 3 * hits ? other : [];
    }

    /// <summary>The languages of the words in other scripts than the Latin one, and the number of these words.</summary>
    private static (IReadOnlyList<string> Languages, int Count) ReadOther(Dictionary<Script, IReadOnlyList<string>> words)
    {
        var counts = new Dictionary<Script, int>();
        foreach (var (script, list) in words)
        {
            var family = script is Script.Kana or Script.Hangul ? Script.Han : script;
            counts[family] = counts.GetValueOrDefault(family) + Count(script, list);
        }
        if (counts.Count == 0)
        {
            return ([], 0);
        }
        var order = counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).ToArray();
        var (best, count) = order[0];
        if (count == 0 || (order.Length > 1 && order[1].Value * 3 >= count))
        {
            return ([], count);
        }
        if (best == Script.Han)
        {
            return (EastAsian(Letters(Script.Han), Letters(Script.Kana), Letters(Script.Hangul)), count);
        }
        return (Single.TryGetValue(best, out var languages) ? languages : Scorers[best].Read(words[best]).Languages is { Count: > 0 } read
            ? read
            // The script is clear although the language is not.
            : Scorers[best].Tags, count);

        int Letters(Script script) => words.TryGetValue(script, out var list) ? list.Sum(word => word.EnumerateRunes().Count()) : 0;
    }

    private static string[] EastAsian(int han, int kana, int hangul)
    {
        if (hangul > kana)
        {
            return hangul >= 2 * han ? ["ko"] : hangul >= han ? ["ko", "zh"] : ["zh", "ko"];
        }
        if (kana > 0)
        {
            return kana * 4 >= han ? ["ja"] : ["ja", "zh"];
        }
        return han <= ShortHanText ? ["zh", "ja"] : ["zh"];
    }

    private static int Count(List<(Script Script, string Word)> words) =>
        words.GroupBy(word => word.Script).Sum(group => Count(group.Key, group.Select(word => word.Word)));

    /// <summary>The words of a script; one letter alone can be a symbol, and scripts without spaces are counted by their letters.</summary>
    private static int Count(Script script, IEnumerable<string> words) => script switch
    {
        Script.Han or Script.Kana or Script.Hangul => (words.Sum(word => word.EnumerateRunes().Count()) + 1) / 2,
        Script.Thai or Script.Lao or Script.Khmer or Script.Myanmar or Script.Tibetan => words.Sum(word => (word.Length + 2) / 4),
        Script.Latin => words.Count(),
        _ => words.Count(word => word.Length > 1),
    };

    private static List<(Script Script, string Word)> Words(string text)
    {
        var words = new List<(Script, string)>();
        var word = new StringBuilder();
        var current = Script.None;
        foreach (var rune in text.EnumerateRunes())
        {
            // The joiners shape the letters of a word; between Arabic letters the first one also stands between parts of a word.
            if (rune.Value == 0x200D || (rune.Value == 0x200C && current != Script.Arabic))
            {
                continue;
            }
            var isMark = Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
            if (isMark && current == Script.Arabic)
            {
                // Vowel signs, which most texts leave out.
                continue;
            }
            var script = isMark ? current : Rune.IsLetter(rune) ? ScriptOf(rune.Value) : Script.None;
            if (script != current)
            {
                End();
                current = script;
            }
            if (script != Script.None)
            {
                word.Append(rune.ToString());
            }
        }
        End();
        return words;

        void End()
        {
            if (word.Length > 0)
            {
                words.Add((current, word.ToString()));
                word.Clear();
            }
        }
    }

    private static Script ScriptOf(int c) => c switch
    {
        < 0x0250 or (>= 0x1E00 and <= 0x1EFF) => Script.Latin,
        (>= 0x0370 and <= 0x03FF) or (>= 0x1F00 and <= 0x1FFF) => Script.Greek,
        >= 0x0400 and <= 0x052F => Script.Cyrillic,
        >= 0x0530 and <= 0x058F => Script.Armenian,
        (>= 0x0590 and <= 0x05FF) or (>= 0xFB1D and <= 0xFB4F) => Script.Hebrew,
        (>= 0x0600 and <= 0x06FF) or (>= 0x0750 and <= 0x077F) or (>= 0x08A0 and <= 0x08FF) or (>= 0xFB50 and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFE)
            => Script.Arabic,
        >= 0x0900 and <= 0x097F => Script.Devanagari,
        >= 0x0980 and <= 0x09FF => Script.Bengali,
        >= 0x0A00 and <= 0x0A7F => Script.Gurmukhi,
        >= 0x0A80 and <= 0x0AFF => Script.Gujarati,
        >= 0x0B00 and <= 0x0B7F => Script.Odia,
        >= 0x0B80 and <= 0x0BFF => Script.Tamil,
        >= 0x0C00 and <= 0x0C7F => Script.Telugu,
        >= 0x0C80 and <= 0x0CFF => Script.Kannada,
        >= 0x0D00 and <= 0x0D7F => Script.Malayalam,
        >= 0x0D80 and <= 0x0DFF => Script.Sinhala,
        >= 0x0E00 and <= 0x0E7F => Script.Thai,
        >= 0x0E80 and <= 0x0EFF => Script.Lao,
        >= 0x0F00 and <= 0x0FFF => Script.Tibetan,
        >= 0x1000 and <= 0x109F => Script.Myanmar,
        (>= 0x10A0 and <= 0x10FF) or (>= 0x1C90 and <= 0x1CBF) => Script.Georgian,
        (>= 0x1100 and <= 0x11FF) or (>= 0x3130 and <= 0x318F) or (>= 0xAC00 and <= 0xD7AF) => Script.Hangul,
        >= 0x1200 and <= 0x137F => Script.Ethiopic,
        >= 0x1780 and <= 0x17FF => Script.Khmer,
        (>= 0x3041 and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF) or (>= 0xFF66 and <= 0xFF9F) => Script.Kana,
        (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x323AF) => Script.Han,
        _ => Script.None,
    };

    /// <summary>An address, a path, a name in code or a file name: ASCII only, so that a text without spaces before it is not lost.</summary>
    private static bool IsCodeOrName(string part)
    {
        if (!part.All(char.IsAscii))
        {
            return false;
        }
        var dot = part.IndexOf('.');
        return part.Contains("://", StringComparison.Ordinal) || part.AsSpan().ContainsAny('\\', '_', '@')
            || (dot >= 0 && dot + 1 < part.Length && char.IsAsciiLetter(part[dot + 1]));
    }

    [GeneratedRegex(@"```[\s\S]*?(?:```|\z)|`[^`\r\n]+`", RegexOptions.CultureInvariant)]
    private static partial Regex Code();

    [GeneratedRegex(@"\S+", RegexOptions.CultureInvariant)]
    private static partial Regex Part();

    /// <summary>Compares words with the profiles of one script.</summary>
    private sealed class Scorer
    {
        private readonly Dictionary<string, int[]> _words;
        private readonly Dictionary<char, int[]> _letters;

        public Scorer(LanguageProfile[] profiles)
        {
            Tags = [.. profiles.Select(profile => profile.Tag)];
            _words = Index(profiles, profile => profile.Words.Split(' '), StringComparer.Ordinal);
            _letters = Index(profiles, profile => profile.Letters, EqualityComparer<char>.Default);
        }

        public IReadOnlyList<string> Tags { get; }

        /// <summary>The languages that fit, the best one first, and the number of words that speak for the best one.</summary>
        public (IReadOnlyList<string> Languages, int Hits) Read(IReadOnlyList<string> words)
        {
            var points = new double[Tags.Count];
            var hits = new int[Tags.Count];
            var ofWord = new double[Tags.Count];
            foreach (var word in words)
            {
                Array.Clear(ofWord);
                var lower = word.ToLowerInvariant();
                Add(_words.GetValueOrDefault(lower), ofWord);
                foreach (var letter in lower)
                {
                    Add(_letters.GetValueOrDefault(letter), ofWord);
                }
                for (var i = 0; i < points.Length; i++)
                {
                    points[i] += ofWord[i];
                    hits[i] += ofWord[i] > 0 ? 1 : 0;
                }
            }
            var best = Array.IndexOf(points, points.Max());
            if (points[best] < 1 || hits[best] < words.Count * LeastShare)
            {
                return ([], hits[best]);
            }
            var languages = Enumerable.Range(0, points.Length).Where(i => points[i] >= points[best] * NearlyAsGood)
                .OrderByDescending(i => points[i]).Select(i => Tags[i]).ToList();
            // Written nearly alike: a question does not tell them apart.
            languages.AddRange(languages[0] switch { "hr" => ["bs", "sr"], "id" => ["ms"], _ => (string[])[] });
            return (languages, hits[best]);
        }

        /// <summary>A word counts once for a language: the strongest of its signs.</summary>
        private static void Add(int[]? languages, double[] points)
        {
            foreach (var language in languages ?? [])
            {
                points[language] = Math.Max(points[language], 1.0 / languages!.Length);
            }
        }

        private static Dictionary<TKey, int[]> Index<TKey>(
            LanguageProfile[] profiles, Func<LanguageProfile, IEnumerable<TKey>> signs, IEqualityComparer<TKey> comparer)
            where TKey : notnull =>
            profiles.SelectMany((profile, i) => signs(profile).Distinct(comparer).Select(sign => (sign, i)))
                .GroupBy(pair => pair.sign, pair => pair.i, comparer)
                .ToDictionary(group => group.Key, group => group.ToArray(), comparer);
    }
}
