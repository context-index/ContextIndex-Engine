// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>Language tags and English names of reply languages: which name a prompt gets, and which tags mean the same language.</summary>
internal static class ReplyLanguages
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["af"] = "Afrikaans", ["am"] = "Amharic", ["ar"] = "Arabic", ["as"] = "Assamese", ["az"] = "Azerbaijani", ["be"] = "Belarusian",
        ["bg"] = "Bulgarian", ["bn"] = "Bengali", ["bo"] = "Tibetan", ["br"] = "Breton", ["bs"] = "Bosnian", ["ca"] = "Catalan",
        ["ckb"] = "Central Kurdish", ["cs"] = "Czech", ["cy"] = "Welsh", ["da"] = "Danish", ["de"] = "German", ["dv"] = "Dhivehi",
        ["el"] = "Greek", ["en"] = "English", ["eo"] = "Esperanto", ["es"] = "Spanish", ["et"] = "Estonian", ["eu"] = "Basque",
        ["fa"] = "Persian", ["fi"] = "Finnish", ["fil"] = "Filipino", ["fo"] = "Faroese", ["fr"] = "French", ["fy"] = "Western Frisian",
        ["ga"] = "Irish", ["gd"] = "Scottish Gaelic", ["gl"] = "Galician", ["gu"] = "Gujarati", ["ha"] = "Hausa", ["he"] = "Hebrew",
        ["hi"] = "Hindi", ["hr"] = "Croatian", ["ht"] = "Haitian Creole", ["hu"] = "Hungarian", ["hy"] = "Armenian", ["id"] = "Indonesian",
        ["ig"] = "Igbo", ["is"] = "Icelandic", ["it"] = "Italian", ["ja"] = "Japanese", ["jv"] = "Javanese", ["ka"] = "Georgian",
        ["kk"] = "Kazakh", ["km"] = "Khmer", ["kn"] = "Kannada", ["ko"] = "Korean", ["ku"] = "Kurdish", ["ky"] = "Kyrgyz", ["la"] = "Latin",
        ["lb"] = "Luxembourgish", ["lo"] = "Lao", ["lt"] = "Lithuanian", ["lv"] = "Latvian", ["mg"] = "Malagasy", ["mi"] = "Maori",
        ["mk"] = "Macedonian", ["ml"] = "Malayalam", ["mn"] = "Mongolian", ["mr"] = "Marathi", ["ms"] = "Malay", ["mt"] = "Maltese",
        ["my"] = "Burmese", ["ne"] = "Nepali", ["nl"] = "Dutch", ["no"] = "Norwegian", ["nb"] = "Norwegian Bokmal", ["nn"] = "Norwegian Nynorsk",
        ["oc"] = "Occitan", ["or"] = "Odia", ["pa"] = "Punjabi", ["pl"] = "Polish", ["ps"] = "Pashto", ["pt"] = "Portuguese",
        ["qu"] = "Quechua", ["rm"] = "Romansh", ["ro"] = "Romanian", ["ru"] = "Russian", ["rw"] = "Kinyarwanda", ["sd"] = "Sindhi",
        ["si"] = "Sinhala", ["sk"] = "Slovak", ["sl"] = "Slovenian", ["sm"] = "Samoan", ["sn"] = "Shona", ["so"] = "Somali",
        ["sq"] = "Albanian", ["sr"] = "Serbian", ["su"] = "Sundanese", ["sv"] = "Swedish", ["sw"] = "Swahili", ["ta"] = "Tamil",
        ["te"] = "Telugu", ["tg"] = "Tajik", ["th"] = "Thai", ["ti"] = "Tigrinya", ["tk"] = "Turkmen", ["tr"] = "Turkish", ["tt"] = "Tatar",
        ["ug"] = "Uyghur", ["uk"] = "Ukrainian", ["ur"] = "Urdu", ["uz"] = "Uzbek", ["vi"] = "Vietnamese", ["wo"] = "Wolof", ["xh"] = "Xhosa",
        ["yi"] = "Yiddish", ["yo"] = "Yoruba", ["yue"] = "Cantonese", ["zh"] = "Chinese", ["zu"] = "Zulu",
        // Variants that are written differently and have a common name.
        ["pt-BR"] = "Portuguese (Brazil)", ["pt-PT"] = "Portuguese (Portugal)",
        ["zh-Hans"] = "Chinese (Simplified)", ["zh-Hant"] = "Chinese (Traditional)",
    };

    private static readonly Dictionary<string, string> Tags = AllNames();

    /// <summary>Older, longer or narrower tags, as the tag they are compared by.</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nb"] = "no-nb", ["nn"] = "no-nn", ["iw"] = "he", ["in"] = "id", ["ji"] = "yi", ["mo"] = "ro", ["tl"] = "fil", ["cmn"] = "zh",
        ["zh-CN"] = "zh-Hans-CN", ["zh-SG"] = "zh-Hans-SG", ["zh-TW"] = "zh-Hant-TW", ["zh-HK"] = "zh-Hant-HK", ["zh-MO"] = "zh-Hant-MO",
    };

    /// <summary>The tag of a reply language that is given as a tag or an English name; null: the engine knows none.</summary>
    public static string? TagOf(string language)
    {
        if (Tags.TryGetValue(language, out var tag))
        {
            return tag;
        }
        // "German (Austria)": a region the table does not name.
        var region = language.IndexOf(" (", StringComparison.Ordinal);
        return region > 0 && Tags.TryGetValue(language[..region], out tag) ? tag : LanguageTags.IsTag(language) ? language : null;
    }

    /// <summary>How a prompt names a reply language: the English name for a tag, everything else as it is.</summary>
    public static string PromptName(string language)
    {
        if (Tags.ContainsKey(language) || !LanguageTags.IsTag(language))
        {
            return language;
        }
        if (Names.TryGetValue(language, out var name))
        {
            return name;
        }
        return Names.TryGetValue(language.Split('-')[0], out name) ? $"{name} ({language})" : language;
    }

    /// <summary>One tag is the other one or its beginning, part by part.</summary>
    public static bool Match(string first, string second)
    {
        var (a, b) = (Parts(first), Parts(second));
        return a.Zip(b).All(pair => string.Equals(pair.First, pair.Second, StringComparison.OrdinalIgnoreCase));
    }

    private static string[] Parts(string tag)
    {
        var parts = tag.Split('-');
        if (parts.Length > 1 && Aliases.TryGetValue(parts[0] + "-" + parts[1], out var region))
        {
            return [.. region.Split('-'), .. parts[2..]];
        }
        return Aliases.TryGetValue(parts[0], out var language) ? [.. language.Split('-'), .. parts[1..]] : parts;
    }

    private static Dictionary<string, string> AllNames()
    {
        var tags = Names.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, tag) in new[]
        {
            ("Farsi", "fa"), ("Mandarin", "zh"), ("Mandarin Chinese", "zh"), ("Simplified Chinese", "zh-Hans"), ("Traditional Chinese", "zh-Hant"),
            ("Brazilian Portuguese", "pt-BR"), ("European Portuguese", "pt-PT"), ("Tagalog", "fil"), ("Slovene", "sl"), ("Sorani", "ckb"),
        })
        {
            tags[name] = tag;
        }
        return tags;
    }
}
