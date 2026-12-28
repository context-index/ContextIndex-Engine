// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Chat;

/// <summary>Puts untrusted text into a prompt so that it stays data.</summary>
public static partial class PromptText
{
    private const string CutMark = "\n[cut]";

    /// <summary>Scripts and emoji need at most two invisible characters in a row; longer runs carry hidden text.</summary>
    private const int MaxJoiners = 2;

    /// <summary>The unpredictable end of a source element: a text in it cannot close it.</summary>
    internal static string NewBoundary() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>
    /// Takes the effect from everything that looks like a delimiter of the prompt or a control token of a chat template, and removes
    /// characters a reader does not see. Removing comes first: a control character inside a token must not hide it. The engine applies it to
    /// every question, passage, earlier turn and tool call it puts into a prompt; apply it to any other untrusted text before it goes into one.
    /// <para>What it does, kept stable (new tokens may be added to the list):</para>
    /// <list type="bullet">
    /// <item>Removes control characters (but line feed and tab), direction overrides and isolates, zero-width and other invisible format
    /// characters, letters without a shape, variation selectors other than those of emoji, and tag characters; keeps at most two joiners or
    /// direction marks in a row.</item>
    /// <item>Replaces the <c>&lt;</c> that opens something like a role, template or tool token (<c>&lt;system&gt;</c>, <c>&lt;|im_start|&gt;</c>,
    /// <c>&lt;/s&gt;</c>, <c>&lt;think&gt;</c>, <c>&lt;tool_call&gt;</c> ...) with <c>‹</c>, and the brackets of <c>[INST]</c>-like tokens with
    /// <c>［</c> and <c>］</c>. Ordinary text, also <c>&lt;</c> in code, stays as it is.</item>
    /// </list>
    /// It does not escape anything for HTML, JSON or Markdown, and it does not shorten the text.
    /// </summary>
    /// <param name="text">Any text.</param>
    /// <returns>The text without the effect of delimiters and control tokens; the same text when it has none.</returns>
    public static string Neutralize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ControlLike().Replace(Visible(text), Defused);
    }

    /// <summary>
    /// <see cref="Neutralize"/> for text with SQL, so that the model still reads its syntax: quotes, comment marks, brackets, comparisons and
    /// names such as <c>[Mask]</c>, <c>[call_id]</c> or <c>d &lt; end_of_month</c> stay. It removes the same invisible characters, and it defuses
    /// with the same replacements only what reads as a delimiter or control token: a whole tag (<c>&lt;think&gt;</c>, <c>&lt;|im_start|&gt;</c>,
    /// <c>&lt;&lt;SYS&gt;&gt;</c>), a closing tag, a source element with attributes, quoted or not, also when it is not closed; a role tag
    /// (system, instruction, user, assistant, human) with spaces (<c>&lt; system &gt;</c>), or not closed at the beginning of a line, a string or
    /// a comment (<c>'&lt;system</c>); <c>[INST]</c> and <c>[/INST]</c> in any case, also with spaces, so a quoted name <c>[inst]</c> is changed
    /// too; and the other tokens in square brackets in their own case (<c>[gMASK]</c>). It recognises fewer imitations than
    /// <see cref="Neutralize"/>: use it for SQL only.
    /// </summary>
    /// <param name="text">Any text.</param>
    /// <returns>The text without the effect of delimiters and control tokens; the same text when it has none.</returns>
    public static string NeutralizeSql(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SqlControlLike().Replace(Visible(text), Defused);
    }

    /// <summary>What keeps a text inside a <c>tool_response</c> element, which has no random end: no tag of that name in it.</summary>
    internal static string KeepInToolResponse(string neutralized) => ToolResponseTag().Replace(neutralized, "‹");

    [GeneratedRegex(@"<(?=(?>\s*(?:/\s*)?)tool_response)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ToolResponseTag();

    private static string Defused(Match match) => match.Value switch { "<" => "‹", "[" => "［", _ => "］" };

    /// <summary>The text without the characters a reader does not see.</summary>
    private static string Visible(string text)
    {
        var visible = new StringBuilder(text.Length);
        var joiners = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            joiners = IsJoiner(rune) ? joiners + 1 : 0;
            if (!IsHidden(rune) && joiners <= MaxJoiners)
            {
                visible.Append(rune.ToString());
            }
        }
        return visible.ToString();
    }

    /// <summary>The text as the value of an attribute of a source element.</summary>
    internal static string Attribute(string text) =>
        Cut(Neutralize(text).ReplaceLineEndings(" ").Replace('"', '\'').Replace('<', '‹').Replace('>', '›'), 300);

    /// <summary>At most <paramref name="length"/> UTF-16 code units, without half a surrogate pair.</summary>
    internal static string Cut(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }
        return text[..(length > 0 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
    }

    /// <summary>The longest beginning with at most <paramref name="tokens"/> tokens, marked when something is missing.</summary>
    internal static string CutToTokens(string text, int tokens, Func<string, int> count)
    {
        // No tokenizer needs fewer tokens than one for 32 code units of ordinary text; this bounds the work for a huge text.
        var start = Cut(text, (int)Math.Min(int.MaxValue, Math.Max(0L, tokens) * 32));
        if (start.Length == text.Length && count(text) <= tokens)
        {
            return text;
        }
        var (fits, tooLong) = (0, start.Length + 1);
        while (tooLong - fits > 1)
        {
            var middle = fits + ((tooLong - fits) / 2);
            if (count(Cut(start, middle) + CutMark) <= tokens)
            {
                fits = middle;
            }
            else
            {
                tooLong = middle;
            }
        }
        return Cut(start, fits) + CutMark;
    }

    private static bool IsHidden(Rune rune) => rune.Value switch
    {
        '\n' or '\t' => false,
        // Direction overrides and isolates show a text in another order than the model reads it. The marks U+200E, U+200F stay.
        >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069 => true,
        // Zero-width space, word joiner, invisible operators, old format characters, byte order mark, soft hyphen.
        0x200B or (>= 0x2060 and <= 0x2064) or (>= 0x206A and <= 0x206F) or 0xFEFF or 0x00AD or 0x180E => true,
        // Letters without a shape, marks of annotations and of musical notes.
        0x115F or 0x1160 or 0x3164 or 0xFFA0 or (>= 0xFFF9 and <= 0xFFFB) or (>= 0x1D173 and <= 0x1D17A) => true,
        // Variation selectors, except the two of emoji, and tag characters: both can hold an invisible copy of any text.
        (>= 0xFE00 and <= 0xFE0D) or (>= 0xE0000 and <= 0xE01EF) => true,
        _ => Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control,
    };

    /// <summary>Invisible but needed: the joiners and direction marks of scripts, the variation selectors of emoji.</summary>
    private static bool IsJoiner(Rune rune) => rune.Value is (>= 0x200C and <= 0x200F) or 0xFE0E or 0xFE0F;

    /// <summary>The names that begin a tag of a role, template or tool token; some are only the beginning of a name.</summary>
    private const string TagNames =
        @"source|system|instructions?|user|assistant|human|im_start|im_end|(?:start|end|begin)_of_|think|tools?\b|tool_|function"
        + @"|seed:|unused|reserved_|extra_id_|fim_|minimax:";

    /// <summary>The names that are a token only as a whole.</summary>
    private const string WholeTags = @"[bes]o[sp]>|pad>|unk>|s>|mask>|cls>|sep>|arg_(?:key|value)>";

    private const string RoleNames = "system|instructions?|user|assistant|human";

    private const string BracketNames = "INST|SYSTEM_PROMPT|AVAILABLE_TOOLS|TOOL_CALLS|TOOL_RESULTS|TOOL_CONTENT|ARGS|CALL_ID|THINK";

    // <turn|>: the bar at the end. ]~b]: a token that begins with a closing bracket.
    private const string OtherTokens = @"|<(?=[^\s<>|｜]{1,40}[|｜]>)|\](?=~!?b[\[\]])";

    // The white space is read once (?>...): a long run of it costs no more than its length.
    [GeneratedRegex(
        @"<(?=(?>\s*(?:/\s*)?)(?:" + TagNames + "|" + WholeTags + @"|\||｜|<\s*(?:/\s*)?sys))"
        + @"|\[(?=(?>\s*(?:/\s*)?)(?:" + BracketNames + @"|[gs]?MASK)\s*\])"
        + OtherTokens,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ControlLike();

    // In SQL "<" compares and shifts and "[...]" quotes a name, so only a token as it is written counts.
    [GeneratedRegex(
        // A closing tag means nothing in SQL.
        @"<(?=(?>\s*)/(?>\s*)(?:" + TagNames + "|" + WholeTags + "))"
        // A whole tag: <think>, <start_of_turn>, <tool_call>.
        + @"|<(?=(?:(?:" + TagNames + @")[\w:.\-]{0,40}>|" + WholeTags + "))"
        // A source element with an attribute, quoted or not, closed or not: no comparison continues with "source name=".
        + @"|<(?=(?>\s*)source(?>\s+)(?>[a-z\-]+)(?>\s*)=)"
        // A role tag with spaces: < system >. ">=" is a comparison.
        + @"|<(?=(?>\s*)(?:" + RoleNames + @")(?>\s*)>(?!=))"
        // A role tag that is not closed. After an operand "<user" compares, so only where nothing is before it to compare.
        + @"|<(?=(?:" + RoleNames + @")(?![\w.:\-(]))(?<=(?:^|[\r\n'""#]|--|/\*)(?>[ \t]*)<)"
        // <|im_start|>, <|turn>, DeepSeek's full-width bar, Llama 2's <<SYS>>.
        + @"|<(?=\|[^\s<>]{0,60}\|>|\|\w{1,40}>|｜|<(?>\s*)(?:/\s*)?sys>>)"
        // Imitations of the best known token.
        + @"|\[(?=(?>\s*)(?:/(?>\s*))?INST(?>\s*)\])"
        // Tokenizers know the others in one spelling only.
        + @"|(?-i:\[(?=/?(?:" + BracketNames + @"|[gs]?MASK)\]))"
        + OtherTokens,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqlControlLike();
}
