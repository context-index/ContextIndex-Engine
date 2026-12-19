// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Analyzers.Code;

/// <summary>
/// Dart: types and their members. Declarations are recognised from the tokens outside bodies and brackets; bodies are passed over by
/// counting brackets, so nesting costs no stack.
/// </summary>
internal sealed class DartAnalyzer(CodeAnalyzerOptions options) : CodeAnalyzer("dart", "1", options, "dart")
{
    private const int MaxHead = 200;

    private static readonly string[] Leading = ["///", "//", "/*", "*", "@"];

    private static readonly HashSet<string> Modifiers = new(StringComparer.Ordinal)
    {
        "abstract", "base", "final", "sealed", "interface", "external", "static", "const", "late", "var", "covariant", "factory", "augment",
    };

    private static readonly HashSet<string> TypeWords = new(StringComparer.Ordinal) { "class", "mixin", "enum", "extension", "typedef" };

    private static readonly HashSet<string> Directives = new(StringComparer.Ordinal) { "import", "export", "part", "library" };

    protected override void Read(string kind, string text, Outline outline, CancellationToken cancellationToken)
    {
        var tokens = new DartTokens(text, cancellationToken);
        var head = new List<(string Text, int Start)>();
        var level = 1;
        while (tokens.Next())
        {
            var token = tokens.Text;
            if (token is "}")
            {
                // Only the end of a type gets here.
                level = Math.Max(1, level - 1);
                head.Clear();
            }
            else if (token is ";")
            {
                Declare(outline, text, head, level);
                head.Clear();
            }
            else if (token is "{")
            {
                var isType = Declare(outline, text, head, level);
                var isEnum = head.Any(part => part.Text == "enum");
                head.Clear();
                if (isType && !isEnum)
                {
                    level++;
                }
                else
                {
                    tokens.SkipBrackets();
                }
            }
            else if (token is "=" or "=>" && !head.Any(part => part.Text == "operator" && part.Start == head[^1].Start))
            {
                Declare(outline, text, head, level);
                head.Clear();
                tokens.SkipToSemicolon();
            }
            else
            {
                if (head.Count < MaxHead)
                {
                    head.Add((token[..Math.Min(token.Length, 200)].ToString(), tokens.Start));
                }
                if (token is "(" or "[")
                {
                    tokens.SkipBrackets();
                    head.Add((")", tokens.Start));
                }
            }
        }
    }

    /// <summary>Adds the heading of the declaration whose first tokens were collected. True for a type.</summary>
    private static bool Declare(Outline outline, string text, List<(string Text, int Start)> head, int level)
    {
        var first = 0;
        // Annotations: @override, @JsonKey(...)
        while (first + 1 < head.Count && head[first].Text == "@")
        {
            first += 2;
            while (first + 1 < head.Count && head[first].Text == ".")
            {
                first += 2;
            }
            first += first < head.Count && head[first].Text == "(" ? 2 : 0;
        }
        if (first >= head.Count || !IsIdentifier(head[first].Text) || Directives.Contains(head[first].Text))
        {
            return false;
        }
        var start = first;
        while (first < head.Count - 1 && Modifiers.Contains(head[first].Text) && IsIdentifier(head[first + 1].Text))
        {
            first++;
        }
        var line = outline.WithLeading(outline.LineOf(head[start].Start), Leading);
        if (TypeWords.Contains(head[first].Text) && first + 1 < head.Count)
        {
            var word = head[first].Text;
            // mixin class A, extension type B
            var name = first + 1;
            while (name < head.Count - 1 && head[name].Text is "class" or "type" && IsIdentifier(head[name + 1].Text))
            {
                name++;
            }
            outline.Add(line, level, $"{word} {(IsIdentifier(head[name].Text) ? head[name].Text : "")}");
            outline.Title ??= word is "typedef" || !IsIdentifier(head[name].Text) ? null : head[name].Text;
            return word != "typedef";
        }
        var open = head.FindIndex(first, part => part.Text == "(");
        var getter = head.FindIndex(first, part => part.Text == "get");
        if (getter >= 0 && getter + 1 < head.Count && IsIdentifier(head[getter + 1].Text))
        {
            outline.Add(line, level, head[getter + 1].Text);
        }
        else if (open > first && open + 1 < head.Count)
        {
            var close = Math.Min(text.Length, head[open + 1].Start + 1);
            outline.Add(line, level, NameBefore(head, open) + text[head[open].Start..Math.Min(close, head[open].Start + 2000)]);
        }
        else if (open < 0 && IsIdentifier(head[^1].Text))
        {
            outline.Add(line, level, head[^1].Text);
        }
        return false;
    }

    /// <summary><c>Point.zero</c>, <c>operator ==</c> or a plain name with its type parameters left out.</summary>
    private static string NameBefore(List<(string Text, int Start)> head, int open)
    {
        var operatorWord = head.FindLastIndex(open - 1, part => part.Text == "operator");
        if (operatorWord >= 0)
        {
            return "operator " + string.Concat(head.Skip(operatorWord + 1).Take(open - operatorWord - 1).Where(part => part.Text != ")").Select(part => part.Text));
        }
        var last = open - 1;
        if (head[last].Text == ">")
        {
            var depth = 0;
            do
            {
                depth += head[last].Text == ">" ? 1 : head[last].Text == "<" ? -1 : 0;
                last--;
            }
            while (last > 0 && depth > 0);
        }
        return last >= 2 && head[last - 1].Text == "." ? $"{head[last - 2].Text}.{head[last].Text}" : head[last].Text;
    }

    private static bool IsIdentifier(string text) => text.Length > 0 && (char.IsLetter(text[0]) || text[0] is '_' or '$');
}

/// <summary>The tokens of a Dart file without comments and strings. The strings inside a string's <c>${…}</c> are kept in a list.</summary>
internal sealed class DartTokens(string text, CancellationToken cancellationToken)
{
    /// <summary>The strings that are open around the current <c>${…}</c>: their quotation mark, and the braces open in the expression.</summary>
    private readonly Stack<(string Quote, int Braces)> _strings = new();

    private int _position;
    private int _count;

    public int Start { get; private set; }

    public ReadOnlySpan<char> Text => text.AsSpan(Start, _position - Start);

    public bool Next()
    {
        while (_position < text.Length)
        {
            if ((++_count & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            var c = text[_position];
            var next = _position + 1 < text.Length ? text[_position + 1] : '\0';
            Start = _position;
            if (char.IsWhiteSpace(c))
            {
                _position++;
            }
            else if (c == '/' && next == '/')
            {
                var end = text.AsSpan(_position).IndexOf('\n');
                _position = end < 0 ? text.Length : _position + end;
            }
            else if (c == '/' && next == '*')
            {
                SkipComment();
            }
            else if (c is '"' or '\'' || (c == 'r' && next is '"' or '\''))
            {
                SkipString();
            }
            else if (char.IsLetterOrDigit(c) || c is '_' or '$')
            {
                while (_position < text.Length && (char.IsLetterOrDigit(text[_position]) || text[_position] is '_' or '$'))
                {
                    _position++;
                }
                return true;
            }
            else
            {
                _position += c == '=' && next is '>' or '=' ? 2 : 1;
                return true;
            }
        }
        Start = _position;
        return false;
    }

    /// <summary>Goes behind the bracket that closes the current one.</summary>
    public void SkipBrackets()
    {
        for (var depth = 1; depth > 0 && Next();)
        {
            depth += Text is "(" or "[" or "{" ? 1 : Text is ")" or "]" or "}" ? -1 : 0;
        }
    }

    public void SkipToSemicolon()
    {
        while (Next() && Text is not ";")
        {
            if (Text is "(" or "[" or "{")
            {
                SkipBrackets();
            }
            else if (Text is "}")
            {
                // The semicolon is missing: the brace belongs to the type around the member.
                _position = Start;
                return;
            }
        }
    }

    private void SkipComment()
    {
        var depth = 0;
        while (_position + 1 < text.Length)
        {
            var pair = (text[_position], text[_position + 1]);
            if (pair == ('/', '*'))
            {
                depth++;
                _position += 2;
            }
            else if (pair == ('*', '/'))
            {
                _position += 2;
                if (--depth == 0)
                {
                    return;
                }
            }
            else
            {
                _position++;
            }
        }
        _position = text.Length;
    }

    /// <summary>Passes over a string with everything its <c>${…}</c> contain, also further strings.</summary>
    private void SkipString()
    {
        var raw = text[_position] == 'r';
        _position += raw ? 1 : 0;
        var quote = OpenQuote();
        _strings.Clear();
        while (_position < text.Length)
        {
            if ((++_count & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            var c = text[_position];
            if (quote.Length == 0)
            {
                // In an expression.
                var (outer, braces) = _strings.Pop();
                if (c is '"' or '\'')
                {
                    _strings.Push((outer, braces));
                    quote = OpenQuote();
                    continue;
                }
                _position++;
                braces += c == '{' ? 1 : c == '}' ? -1 : 0;
                if (braces == 0)
                {
                    quote = outer;
                }
                else
                {
                    _strings.Push((outer, braces));
                }
            }
            else if (text.AsSpan(_position).StartsWith(quote))
            {
                _position += quote.Length;
                if (_strings.Count == 0)
                {
                    return;
                }
                quote = "";
            }
            else if (c == '\n' && quote.Length == 1)
            {
                // The string is not closed: go on with the next line.
                return;
            }
            else if (c == '\\' && !raw)
            {
                _position = Math.Min(text.Length, _position + 2);
            }
            else if (c == '$' && !raw && _position + 1 < text.Length && text[_position + 1] == '{')
            {
                _strings.Push((quote, 1));
                quote = "";
                _position += 2;
            }
            else
            {
                _position++;
            }
        }
    }

    private string OpenQuote()
    {
        var length = text.AsSpan(_position).StartsWith("\"\"\"") || text.AsSpan(_position).StartsWith("'''") ? 3 : 1;
        _position += length;
        return text.Substring(_position - length, length);
    }
}
