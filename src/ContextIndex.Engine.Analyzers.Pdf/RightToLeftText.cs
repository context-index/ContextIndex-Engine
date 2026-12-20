// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace ContextIndex.Engine.Analyzers.Pdf;

/// <summary>
/// Right-to-left text of a PDF page in reading order. A PDF places glyphs, so most producers write a right-to-left line in visual order (the last
/// word first, every word backwards), Arabic often as contextual presentation forms; extracted as it is, no word of it can be searched. Lines with
/// right-to-left characters are put into logical order glyph by glyph (a ligature glyph keeps the order of its letters) and the forms become plain
/// letters again; every other line stays exactly as it is.
/// </summary>
internal static class RightToLeftText
{
    /// <summary>
    /// A glyph of the extracted text (its value and position), or one character the text extractor added. Exact: the value is the text the file
    /// states for the glyph, not what its font makes of it.
    /// </summary>
    private readonly record struct Token(string Value, Letter? Glyph, bool Exact = false);

    /// <summary>The text the file states for a group of glyphs (ActualText). Not a record: two letters in a row can have equal statements.</summary>
    private sealed class Statement(string text)
    {
        public string Text { get; } = text;
    }

    /// <summary>Statements are for a letter, a ligature or a word. A longer one says nothing about the order of the glyphs on the page.</summary>
    private const int MaxStatement = 64;

    /// <summary>
    /// Which letter shapes are folded to the Arabic letters a reader types: Arabic fonts draw yeh, heh and kaf with glyphs that extract as the
    /// Persian and Urdu code points; in Persian and Urdu those are letters of their own.
    /// </summary>
    private enum Folding { None, Persian, Arabic }

    /// <summary>
    /// <paramref name="text"/> (the extracted text of a page with the glyphs <paramref name="glyphs"/>, in the same order) in reading order.
    /// <paramref name="contents"/> is the marked content of the page.
    /// </summary>
    public static string ToLogical(string text, IReadOnlyList<Letter> glyphs, IReadOnlyList<MarkedContentElement> contents)
    {
        var statements = Statements(contents);
        if (statements.Count == 0 && !text.Any(IsRtl)) return text;
        var lines = Tokenize(text.ReplaceLineEndings("\n"), glyphs, statements);
        if (statements.Count > 0) text = string.Join('\n', lines.Select(line => string.Concat(line.Select(t => t.Value))));
        var visual = IsVisualOrder(lines);
        var pageRtl = text.Count(c => IsRtl(c) && char.IsLetter(c)) >= text.Count(c => !IsRtl(c) && char.IsLetter(c));
        var folding = FoldingFor(text);
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) result.Append('\n');
            var line = lines[i];
            var hasRtl = line.Exists(t => t.Value.Any(IsRtl));
            if (visual) line = SeparateCells(line, sort: hasRtl);
            if (!hasRtl)
            {
                foreach (var token in line) result.Append(token.Value);
                continue;
            }
            RemoveFalseSpaces(line);
            var repair = visual || line.Exists(t => t.Value.Any(IsPresentationForm));
            foreach (var token in visual ? Reorder(line, pageRtl) : line)
                result.Append(repair ? Plain(token.Value, token.Exact ? Folding.None : folding) : token.Value);
        }
        return result.ToString();
    }

    /// <summary>
    /// The glyphs for which the file states right-to-left text. Browsers do that for every letter the font draws with several glyphs (the dots
    /// beside the letter) or with a glyph that other letters share. The outermost statement counts.
    /// </summary>
    private static Dictionary<Letter, Statement> Statements(IReadOnlyList<MarkedContentElement> contents)
    {
        var result = new Dictionary<Letter, Statement>(ReferenceEqualityComparer.Instance);
        // Not recursive: a file can nest them as deep as it likes.
        var open = new Stack<(MarkedContentElement Element, Statement? Outer)>(contents.Select(c => (c, (Statement?)null)));
        while (open.TryPop(out var next))
        {
            var (element, statement) = next;
            if (statement is null && element.ActualText is { Length: > 0 and <= MaxStatement } text && text.Any(c => IsRtl(c) || IsJoiner(c)))
                statement = new Statement(text);
            if (statement is not null)
                foreach (var glyph in element.Letters) result.TryAdd(glyph, statement);
            foreach (var child in element.Children) open.Push((child, statement));
        }
        return result;
    }

    /// <summary>The lines of the text as tokens: the extractor appends the glyphs in their order, with spaces and line breaks of its own between.</summary>
    private static List<List<Token>> Tokenize(string text, IReadOnlyList<Letter> glyphs, Dictionary<Letter, Statement> statements)
    {
        var starts = new Dictionary<int, (string Value, Letter Glyph)>();
        var cursor = 0;
        foreach (var glyph in glyphs)
        {
            var value = glyph.Value.Trim();
            if (value.Length == 0)
            {
                // A space that stands for something else, as a browser draws the zero width non-joiner.
                if (glyph.Value.Length > 0 && statements.ContainsKey(glyph) && cursor < text.Length && text[cursor] == ' ') starts[cursor++] = (" ", glyph);
                continue;
            }
            // Only whitespace lies between two glyphs; the short window keeps a glyph that is not in the text from matching far ahead.
            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
            var at = text.IndexOf(value, cursor, Math.Min(text.Length - cursor, value.Length + 8), StringComparison.Ordinal);
            if (at < 0) continue;
            starts[at] = (value, glyph);
            cursor = at + value.Length;
        }
        List<List<Token>> lines = [[]];
        // The token of the statement that is being read. Its other glyphs, and spaces between them, add nothing.
        Statement? current = null;
        var token = 0;
        for (var i = 0; i < text.Length;)
        {
            if (starts.TryGetValue(i, out var glyph))
            {
                i += glyph.Value.Length;
                if (!statements.TryGetValue(glyph.Glyph, out var statement))
                {
                    current = null;
                    lines[^1].Add(new Token(glyph.Value, glyph.Glyph));
                }
                else if (statement != current)
                {
                    current = statement;
                    token = lines[^1].Count;
                    lines[^1].Add(new Token(statement.Text, glyph.Glyph, Exact: true));
                }
                else
                {
                    lines[^1].RemoveRange(token + 1, lines[^1].Count - token - 1);
                    // The letter itself is the widest glyph; dots and marks have no width.
                    if (Right(glyph.Glyph) - Left(glyph.Glyph) > Right(lines[^1][token].Glyph!) - Left(lines[^1][token].Glyph!))
                        lines[^1][token] = lines[^1][token] with { Glyph = glyph.Glyph };
                }
                continue;
            }
            if (text[i] == '\n')
            {
                current = null;
                lines.Add([]);
            }
            else
            {
                lines[^1].Add(new Token(text[i].ToString(), null));
            }
            i++;
        }
        return lines;
    }

    /// <summary>
    /// Cells of a table and other parts of a line that are drawn from right to left: the extractor puts no space where the next glyph lies before
    /// the last one. They get one, and with <paramref name="sort"/> the parts are put into visual order.
    /// </summary>
    private static List<Token> SeparateCells(List<Token> line, bool sort)
    {
        List<(double X, List<Token> Tokens)> parts = [(0, [])];
        Letter? previous = null;
        foreach (var token in line)
        {
            if (token.Glyph is { } glyph && !IsAttached(token.Value))
            {
                if (previous is not null && Right(glyph) < Left(previous) - (0.15 * glyph.PointSize)) parts.Add((Left(glyph), []));
                else if (previous is null) parts[0] = (Left(glyph), parts[0].Tokens);
                previous = glyph;
            }
            parts[^1].Tokens.Add(token);
        }
        if (parts.Count == 1) return line;
        List<Token> result = [];
        foreach (var (_, tokens) in sort ? parts.OrderBy(p => p.X) : parts.AsEnumerable())
        {
            if (result.Count > 0 && result[^1].Value != " " && tokens[0].Value != " ") result.Add(new Token(" ", null));
            result.AddRange(tokens);
        }
        return result;
    }

    /// <summary>
    /// True when the right-to-left letters of the page follow each other from left to right: the file stores them in visual order. Invisible text
    /// (a text layer behind a scan) is placed freely by its producer, so only presentation forms count there.
    /// </summary>
    private static bool IsVisualOrder(List<List<Token>> lines)
    {
        var balance = 0;
        foreach (var line in lines)
        {
            Letter? previous = null;
            foreach (var (value, glyph, _) in line)
            {
                // Spaces and punctuation between two right-to-left letters keep their direction; a Latin word or a number ends the run.
                if (IsAttached(value)) continue;
                if (char.IsDigit(value[0]) || (char.IsLetter(value[0]) && !IsRtl(value[0]))) previous = null;
                if (glyph is null || !IsRtl(value[0]) || !char.IsLetter(value[0])) continue;
                if (previous is not null && (glyph.RenderingMode != TextRenderingMode.Neither || IsPresentationForm(value[0])))
                    balance += Math.Sign(glyph.StartBaseLine.X - previous.StartBaseLine.X);
                previous = glyph;
            }
        }
        return balance > 0;
    }

    /// <summary>
    /// A vowel mark or dots drawn beside their letter make the extractor see a gap: a space next to them is removed when the letters on both sides
    /// of it touch on the page.
    /// </summary>
    private static void RemoveFalseSpaces(List<Token> line)
    {
        for (var i = line.Count - 2; i > 0; i--)
        {
            if (line[i] is not { Value: " " } || !(IsDrawnApart(line[i - 1]) || IsDrawnApart(line[i + 1]))) continue;
            var before = i - 1;
            while (before > 0 && IsAttached(line[before].Value)) before--;
            var after = i + 1;
            while (after < line.Count - 1 && IsAttached(line[after].Value)) after++;
            if (line[before].Glyph is not { } a || line[after].Glyph is not { } b) continue;
            var gap = Math.Max(Left(b) - Right(a), Left(a) - Right(b));
            if (gap < 0.15 * a.PointSize) line.RemoveAt(i);
        }

        static bool IsDrawnApart(Token token) => token.Exact || IsAttached(token.Value);
    }

    private static double Left(Letter glyph) => Math.Min(glyph.StartBaseLine.X, glyph.EndBaseLine.X);

    private static double Right(Letter glyph) => Math.Max(glyph.StartBaseLine.X, glyph.EndBaseLine.X);

    /// <summary>
    /// Visual to logical order for one line, after the Unicode bidirectional algorithm in reverse: right-to-left runs are reversed (brackets
    /// mirrored back), and in a right-to-left line the order of the runs too. Latin words and numbers keep their order.
    /// </summary>
    private static IEnumerable<Token> Reorder(List<Token> line, bool pageRtl)
    {
        // R right-to-left, L left-to-right, D digit, N neutral.
        var types = line.Select(t => Direction(t.Value)).ToArray();
        var rtl = IsRtlLine(line, types, pageRtl);
        var arabic = line.Exists(t => t.Value.Any(c => IsRtl(c) && c >= '\u0600'));

        // A separator inside a number belongs to it (in Arabic text a hyphen does not: the two numbers of a range are drawn swapped).
        for (var i = 1; i < types.Length - 1; i++)
            if (types[i] == 'N' && types[i - 1] == 'D' && types[i + 1] == 'D'
                && (line[i].Value is "." or "," or ":" or "/" or "\u066B" or "\u066C" || (!arabic && line[i].Value is "-" or "+" or "%")))
                types[i] = 'D';

        // A number after a Latin word, or in a left-to-right line, is part of the left-to-right text.
        var strong = rtl ? 'R' : 'L';
        for (var i = 0; i < types.Length; i++)
            if (types[i] is 'R' or 'L') strong = types[i];
            else if (types[i] == 'D' && strong == 'L') types[i] = 'L';

        // Neutrals between two runs of one direction join them (a number counts as right-to-left), others take the line's direction.
        var baseType = rtl ? 'R' : 'L';
        for (var i = 0; i < types.Length;)
        {
            if (types[i] != 'N') { i++; continue; }
            var end = i;
            while (end < types.Length && types[end] == 'N') end++;
            var before = i == 0 ? baseType : types[i - 1] == 'L' ? 'L' : 'R';
            var after = end == types.Length ? baseType : types[end] == 'L' ? 'L' : 'R';
            Array.Fill(types, before == after ? before : baseType, i, end - i);
            i = end;
        }

        var runs = new List<IEnumerable<Token>>();
        for (var start = 0; start < line.Count;)
        {
            var reversed = types[start] == 'R';
            var end = start + 1;
            while (end < line.Count && types[end] == 'R' == reversed) end++;
            var run = line.GetRange(start, end - start);
            if (reversed)
            {
                run.Reverse();
                runs.Add(run.Select(t => t with { Value = Mirror(t.Value) }));
            }
            else runs.Add(run);
            start = end;
        }
        if (rtl) runs.Reverse();
        return runs.SelectMany(r => r);
    }

    /// <summary>
    /// The paragraph direction of a line: its sentence punctuation (in a right-to-left line the final full stop is drawn first), else the direction
    /// of the words at both its ends, else the page's.
    /// </summary>
    private static bool IsRtlLine(List<Token> line, char[] types, bool pageRtl)
    {
        if (line.Count > 1 && line[0].Value is "." or "!" or ":" or "\u060C" or "\u061B" or "\u061F" or "\u06D4" && types[1] != 'L') return true;
        if (line[^1].Value is "." or "!" or "?" or ":") return false;
        var first = Array.Find(types, t => t is 'R' or 'L');
        return first == Array.FindLast(types, t => t is 'R' or 'L') ? first == 'R' : pageRtl;
    }

    private static char Direction(string value)
    {
        var c = value[0];
        if (value.Length > 1 && value.Any(l => IsRtl(l) && char.IsLetter(l))) return 'R';
        if (char.IsDigit(c)) return 'D';
        if (IsRtl(c)) return char.IsLetter(c) || IsMark(value) || c == '\u0640' ? 'R' : 'N';
        return char.IsLetter(c) ? 'L' : 'N';
    }

    private static string Mirror(string value) => value switch
    {
        "(" => ")", ")" => "(", "[" => "]", "]" => "[", "{" => "}", "}" => "{", "<" => ">", ">" => "<",
        "\u00AB" => "\u00BB", "\u00BB" => "\u00AB",
        _ => value,
    };

    // The language is decided per page from its letters; a Persian page with none of the Persian letters and no final yeh would be folded
    // as Arabic. Decide per document if such pages turn up.
    private static Folding FoldingFor(string text)
    {
        int letters = 0, persian = 0, other = 0;
        foreach (var raw in text)
        {
            if (!IsRtl(raw) || !char.IsLetter(raw)) continue;
            letters++;
            var c = IsPresentationForm(raw) ? raw.ToString().Normalize(NormalizationForm.FormKC)[0] : raw;
            // Peh, tcheh, jeh, gaf.
            if (c is '\u067E' or '\u0686' or '\u0698' or '\u06AF') persian++;
            // Letters of Urdu, Pashto, Kurdish, Sindhi, Uyghur (not the shapes Arabic fonts share: veh, keheh, heh variants, Farsi yeh).
            else if (c is >= '\u0672' and <= '\u06D5' and not ('\u06A4' or '\u06A9' or '\u06BE' or '\u06C1' or '\u06CC')) other++;
        }
        // Final Farsi yeh: Arabic fonts draw the Arabic yeh with its dots at the end of a word.
        var farsiYeh = text.Contains('\uFBFC') || text.Contains('\uFBFD');
        if (other * 100 >= letters && other > 0) return Folding.None;
        return farsiYeh || (persian > 0 && persian * 100 >= letters) ? Folding.Persian : Folding.Arabic;
    }

    /// <summary>Presentation forms back to their letters (a ligature to its letters), letter shapes folded as <paramref name="folding"/> says.</summary>
    private static string Plain(string value, Folding folding)
    {
        if (value.Any(IsPresentationForm))
        {
            value = value.Normalize(NormalizationForm.FormKC);
            // A mark drawn on its own decomposes to a space and the mark: the space would cut the word.
            if (value.StartsWith(' ')) value = value.Replace(" ", "", StringComparison.Ordinal);
        }
        if (folding == Folding.None) return value;
        value = value.Replace('\u06BE', '\u0647').Replace('\u06C1', '\u0647'); // heh doachashmee, heh goal: heh
        return folding == Folding.Persian ? value : value.Replace('\u06CC', '\u064A').Replace('\u06A9', '\u0643'); // Farsi yeh, keheh
    }

    /// <summary>Hebrew to Arabic Extended (U+0590 to U+08FF) and the presentation forms of Hebrew and Arabic.</summary>
    private static bool IsRtl(char c) => c is (>= '\u0590' and <= '\u08FF') or (>= '\uFB1D' and <= '\uFB4F') || IsPresentationForm(c);

    private static bool IsPresentationForm(char c) => c is (>= '\uFB50' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFC');

    /// <summary>A nonspacing mark, or the presentation form of one (which decomposes to a space and the mark).</summary>
    private static bool IsMark(string value) => CharUnicodeInfo.GetUnicodeCategory(value[0]) == UnicodeCategory.NonSpacingMark
        || (IsPresentationForm(value[0]) && value[..1].Normalize(NormalizationForm.FormKC).StartsWith(' '));

    private static bool IsJoiner(char c) => c is '\u200C' or '\u200D';

    /// <summary>A mark or a joining character: it belongs to the letter beside it.</summary>
    private static bool IsAttached(string value) => IsJoiner(value[0]) || IsMark(value);
}
