// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Analyzers.Code;

/// <summary>
/// SQL of any dialect: the objects that <c>CREATE</c> and <c>ALTER</c> statements name. Only tokens are read, one after the other, so
/// nesting costs no stack and an unknown statement is passed over.
/// </summary>
internal sealed class SqlAnalyzer(CodeAnalyzerOptions options) : CodeAnalyzer("sql", "1", options, "sql")
{
    private const int MaxWordsBeforeKind = 24;

    private static readonly string[] Leading = ["--", "/*", "*", "#"];

    private static readonly HashSet<string> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "TABLE", "VIEW", "PROCEDURE", "PROC", "FUNCTION", "TRIGGER", "INDEX", "SEQUENCE", "TYPE", "SCHEMA", "SYNONYM", "DATABASE", "ROLE",
        "USER", "LOGIN", "EXTENSION", "PACKAGE", "EVENT", "DOMAIN", "POLICY",
    };

    /// <summary>Their body may contain statements of its own.</summary>
    private static readonly HashSet<string> Modules = new(StringComparer.Ordinal) { "procedure", "function", "trigger", "package", "event" };

    protected override void Read(string kind, string text, Outline outline, CancellationToken cancellationToken)
    {
        var tokens = new SqlTokens(text, cancellationToken);
        var insideModule = false;
        var previousEnd = 0;
        while (tokens.Next())
        {
            var firstOfLine = previousEnd == 0 || text.AsSpan(previousEnd, tokens.Start - previousEnd).Contains('\n');
            previousEnd = tokens.End;
            if (!firstOfLine || !tokens.IsWord)
            {
                continue;
            }
            if (tokens.Is("GO"))
            {
                insideModule = false;
                continue;
            }
            // In a body without quotation marks around it, only a statement at the very beginning of a line starts something new.
            var atMargin = tokens.Start == 0 || text[tokens.Start - 1] == '\n';
            if ((insideModule && !atMargin) || !(tokens.Is("CREATE") || tokens.Is("ALTER")))
            {
                continue;
            }
            var start = tokens.Start;
            var verb = tokens.Is("ALTER") ? "alter " : "";
            if (ReadName(tokens) is { } found)
            {
                outline.Add(outline.WithLeading(outline.LineOf(start), Leading), 1, $"{verb}{found.Kind} {found.Name}");
                outline.Title ??= Outline.Clean(found.Name);
                insideModule = Modules.Contains(found.Kind);
            }
            previousEnd = tokens.End;
        }
    }

    /// <summary>Reads <c>OR REPLACE UNIQUE INDEX IF NOT EXISTS "a"."b" ON c</c> behind the verb.</summary>
    private static (string Kind, string Name)? ReadName(SqlTokens tokens)
    {
        string? kind = null;
        for (var i = 0; kind is null; i++)
        {
            if (i == MaxWordsBeforeKind || !tokens.Next() || tokens.Is(";"))
            {
                return null;
            }
            var word = tokens.IsWord && tokens.Length <= 32 ? tokens.Text.ToString() : "";
            kind = Kinds.Contains(word) ? word.ToLowerInvariant() : null;
        }
        kind = kind == "proc" ? "procedure" : kind;
        do
        {
            if (!tokens.Next())
            {
                return null;
            }
        }
        while (tokens.Is("IF") || tokens.Is("NOT") || tokens.Is("EXISTS") || tokens.Is("CONCURRENTLY") || tokens.Is("BODY"));
        var name = QualifiedName(tokens);
        if (name.Length == 0)
        {
            return null;
        }
        if (kind == "index" && tokens.Is("ON") && tokens.Next())
        {
            var table = QualifiedName(tokens);
            name = table.Length > 0 ? $"{name} on {table}" : name;
        }
        return (kind, name);
    }

    /// <summary>A name with its parts, without quotation marks; the current token is then the one behind it.</summary>
    private static string QualifiedName(SqlTokens tokens)
    {
        var name = "";
        var expectPart = true;
        while (name.Length < 400)
        {
            if (expectPart && tokens.IsName)
            {
                name += tokens.Name;
            }
            else if (!expectPart && tokens.Is("."))
            {
                name += ".";
            }
            else
            {
                break;
            }
            expectPart = !expectPart;
            if (!tokens.Next())
            {
                break;
            }
        }
        return name.TrimEnd('.');
    }
}

/// <summary>The tokens of a script without comments, strings and dollar-quoted bodies. It never goes back, so its time is linear.</summary>
internal sealed class SqlTokens(string text, CancellationToken cancellationToken)
{
    private int _position;
    private int _count;

    public int Start { get; private set; }

    public int End => _position;

    public int Length => _position - Start;

    public bool IsWord { get; private set; }

    /// <summary>A word or a quoted name.</summary>
    public bool IsName { get; private set; }

    public ReadOnlySpan<char> Text => text.AsSpan(Start, Length);

    /// <summary>The name without its quotation marks, at most 300 characters of it.</summary>
    public string Name
    {
        get
        {
            var name = IsWord || Length < 2 ? Text : Text[1..^1];
            return name[..Math.Min(name.Length, 300)].ToString();
        }
    }

    public bool Is(string word) => Text.Equals(word, StringComparison.OrdinalIgnoreCase);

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
            IsWord = IsName = false;
            if (char.IsWhiteSpace(c))
            {
                _position++;
            }
            else if (c == '-' && next == '-')
            {
                var end = text.AsSpan(_position).IndexOf('\n');
                _position = end < 0 ? text.Length : _position + end;
            }
            else if (c == '/' && next == '*')
            {
                SkipComment();
            }
            else if (c == '\'')
            {
                SkipQuoted('\'');
            }
            else if (c == '$' && DollarTag() is { } tag)
            {
                var close = text.IndexOf(tag, _position + tag.Length, StringComparison.Ordinal);
                _position = close < 0 ? text.Length : close + tag.Length;
            }
            else if (c is '"' or '`' or '[')
            {
                SkipQuoted(c == '[' ? ']' : c);
                return IsName = true;
            }
            else if (IsWordCharacter(c))
            {
                while (_position < text.Length && IsWordCharacter(text[_position]))
                {
                    _position++;
                }
                return IsWord = IsName = true;
            }
            else
            {
                _position++;
                return true;
            }
        }
        Start = _position;
        IsWord = IsName = false;
        return false;
    }

    private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$';

    /// <summary>Comments nest in SQL Server and PostgreSQL.</summary>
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

    /// <summary>A doubled quotation mark is a part of the text.</summary>
    private void SkipQuoted(char close)
    {
        _position++;
        while (_position < text.Length)
        {
            var found = text.AsSpan(_position).IndexOf(close);
            if (found < 0)
            {
                break;
            }
            _position += found + 1;
            if (_position >= text.Length || text[_position] != close)
            {
                return;
            }
            _position++;
        }
        _position = text.Length;
    }

    /// <summary><c>$$</c> or <c>$body$</c> of PostgreSQL, else null.</summary>
    private string? DollarTag()
    {
        var end = _position + 1;
        while (end < text.Length && end - _position < 64 && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
        {
            end++;
        }
        return end < text.Length && text[end] == '$' ? text[_position..(end + 1)] : null;
    }
}
