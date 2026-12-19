// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine;
using Xunit;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// Data-driven key vectors of the contract tests (design 3.2, 6). Theories take the vector's name: some keys contain characters
/// that cannot travel through test-case serialisation (unpaired surrogates).
/// </summary>
public static class KeyVectors
{
    private static readonly string ControlCharacters =
        new([.. Enumerable.Range(0x01, 0x1F).Select(c => (char)c), .. Enumerable.Range(0x7F, 0x21).Select(c => (char)c)]);

    /// <summary>Keys every store must accept and return unchanged.</summary>
    public static readonly IReadOnlyDictionary<string, string> Valid = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ascii-path"] = "docs/guide/intro.md",
        ["windows-path"] = @"C:\Users\Someone\Documents\Book 1.pdf",
        ["arabic"] = "كتب/الفصل الأول/مقدمة.pdf",
        ["arabic-marks-tatweel"] = "الْكِتَابُ ـــ العربيّة",
        ["cjk"] = "文档/第一章/概述.md",
        ["emoji"] = "📚 shelf/👩‍👩‍👧 family/🇸🇾.txt",
        ["bidi-marks"] = "\u200Fright-to-left\u200E \u202Eoverride\u202C \u2067isolate\u2069",
        ["control-characters"] = "ctl" + ControlCharacters + "end",
        ["tab-newline"] = "line one\nline two\ttabbed\r\n",
        ["leading-space"] = " leading",
        ["trailing-space"] = "trailing ",
        ["only-spaces"] = "   ",
        ["single-character"] = "x",
        ["sql-like"] = "dbo.[Orders]; DROP TABLE x; --'\"",
        ["json-like"] = "{\"a\":[1,2]}\\u0000",
        ["max-length"] = new string('k', DocumentKey.MaxLength),
        ["max-length-ending-in-pair"] = new string('k', DocumentKey.MaxLength - 2) + "😀",
        ["noncharacter"] = "\uFFFE\uFFFF",
        ["mixed-ar-tr-en"] = "Kitap: الكتاب — ğüşıöç İ",
    };

    /// <summary>Keys every store must reject before it is called, with the expected message code.</summary>
    public static readonly IReadOnlyDictionary<string, (string Key, string Code)> Invalid =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["empty"] = (string.Empty, EngineMessageCodes.KeyInvalid),
            ["nul"] = ("a\0b", EngineMessageCodes.KeyInvalid),
            ["nul-only"] = ("\0", EngineMessageCodes.KeyInvalid),
            ["lone-high-surrogate"] = ("ab\uD83D", EngineMessageCodes.KeyInvalid),
            ["lone-low-surrogate"] = ("\uDE00ab", EngineMessageCodes.KeyInvalid),
            ["reversed-pair"] = ("\uDE00\uD83D", EngineMessageCodes.KeyInvalid),
            ["too-long"] = (new string('k', DocumentKey.MaxLength + 1), EngineMessageCodes.KeyTooLong),
            ["too-long-by-pair"] = (new string('k', DocumentKey.MaxLength - 1) + "😀", EngineMessageCodes.KeyTooLong),
        };

    /// <summary>Groups of keys that differ only in case, normalisation or white space: each must stay a distinct document.</summary>
    public static readonly IReadOnlyList<IReadOnlyList<string>> DistinctGroups =
    [
        ["Doc.md", "doc.md", "DOC.MD"],
        ["caf\u00E9", "cafe\u0301"],
        ["\u0130stanbul", "istanbul", "Istanbul", "\u0131stanbul"],
        ["a", "a ", " a"],
        ["\uFB01le", "file"],
        ["\u0627\u0644\u0643\u062A\u0627\u0628", "\u0627\u0644\u0643\u0640\u062A\u0627\u0628", "\u0627\u0644\u0652\u0643\u062A\u0627\u0628"],
        ["key\u200B", "key"],
    ];

    public static TheoryData<string> ValidNames => [.. Valid.Keys];

    public static TheoryData<string> InvalidNames => [.. Invalid.Keys];
}
