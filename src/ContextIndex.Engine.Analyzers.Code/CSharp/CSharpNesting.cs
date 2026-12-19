// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using Microsoft.CodeAnalysis.CSharp;

namespace ContextIndex.Engine.Analyzers.Code.CSharp;

/// <summary>
/// Refuses a C# file before it is parsed when it could overflow the stack, which ends the process and cannot be caught. Roslyn watches its
/// stack in expressions and statements, but not in types, patterns, nested interpolated strings and <c>#if</c> directives. The check counts
/// upwards: what it lets pass is never nested deeper than it says, but it may refuse a file that is not.
/// </summary>
internal static class CSharpNesting
{
    /// <summary>Open brackets. The time of the parser grows with the square of their number.</summary>
    public const int MaxDepth = 1000;

    /// <summary>
    /// Tokens since the last separator, over all open brackets: nothing can be nested deeper without brackets. Also the number of
    /// interpolated strings and of <c>#if</c> directives. Every one of them fits into <see cref="StackBytes"/>.
    /// </summary>
    public const int MaxRun = 10_000;

    /// <summary>The stack of the thread that parses. It is reserved, not used.</summary>
    public const int StackBytes = 64 * 1024 * 1024;

    public static void Check(string kind, string text, CSharpParseOptions options, CancellationToken cancellationToken)
    {
        CheckLexer(kind, text);
        var open = new Stack<(SyntaxKind Close, int Run, int Angles)>();
        var (total, run, angles) = (0, 0, 0);
        var count = 0;
        foreach (var token in SyntaxFactory.ParseTokens(text, options: options))
        {
            if ((++count & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            var type = token.Kind();
            switch (type)
            {
                case SyntaxKind.OpenParenToken or SyntaxKind.OpenBracketToken or SyntaxKind.OpenBraceToken:
                    open.Push((type switch
                    {
                        SyntaxKind.OpenParenToken => SyntaxKind.CloseParenToken,
                        SyntaxKind.OpenBracketToken => SyntaxKind.CloseBracketToken,
                        _ => SyntaxKind.CloseBraceToken,
                    }, run + 1, angles));
                    total++;
                    (run, angles) = (0, 0);
                    Limit(kind, open.Count, MaxDepth, "Nesting");
                    break;
                case SyntaxKind.CloseParenToken or SyntaxKind.CloseBracketToken or SyntaxKind.CloseBraceToken:
                    // A brace also ends brackets that were left open; another bracket that does not fit closes nothing.
                    while (open.TryPeek(out var top) && (top.Close == type || (type == SyntaxKind.CloseBraceToken && open.Any(o => o.Close == type))))
                    {
                        open.Pop();
                        total -= run;
                        (run, angles) = (top.Run, top.Angles);
                        if (top.Close == type)
                        {
                            break;
                        }
                    }
                    if (type == SyntaxKind.CloseBraceToken)
                    {
                        Restart(0);
                    }
                    break;
                case SyntaxKind.SemicolonToken:
                    Restart(0);
                    break;
                case SyntaxKind.CommaToken:
                    // Between type arguments the types before it stay open.
                    Restart(angles);
                    break;
                case SyntaxKind.InterpolatedStringToken:
                    Add(Interpolated(token.Text));
                    break;
                default:
                    angles += type == SyntaxKind.LessThanToken ? 1 : 0;
                    Add(1);
                    break;
            }
        }

        void Add(int tokens)
        {
            run += tokens;
            total += tokens;
            Limit(kind, total, MaxRun, "ExpressionLength");
        }

        void Restart(int rest)
        {
            total -= run - rest;
            (run, angles) = (rest, rest);
        }
    }

    /// <summary>What already the lexer reads recursively: interpolated strings inside each other, and directives.</summary>
    private static void CheckLexer(string kind, string text)
    {
        var strings = text.AsSpan().Count("$\"") + text.AsSpan().Count("$@\"");
        Limit(kind, strings, MaxRun, "InterpolatedStrings");
        var conditions = 0;
        for (var at = text.IndexOf('#'); at >= 0; at = text.IndexOf('#', at + 1))
        {
            var rest = text.AsSpan(at + 1).TrimStart();
            var isIf = rest.StartsWith("if", StringComparison.Ordinal);
            if (!isIf && !rest.StartsWith("elif", StringComparison.Ordinal))
            {
                continue;
            }
            conditions += isIf ? 1 : 0;
            var end = rest.IndexOfAny("\n\r\u0085\u2028\u2029");
            var condition = end < 0 ? rest : rest[..end];
            Limit(kind, Math.Max(conditions, condition.Count('(') + condition.Count('!')), MaxRun, "Directives");
        }
    }

    /// <summary>The expressions in the string are parsed with it. Their brackets are counted as if none was closed.</summary>
    private static int Interpolated(string token)
    {
        var count = token.AsSpan().Count("not");
        foreach (var c in token)
        {
            count += c is '(' or '[' or '{' or '<' ? 1 : 0;
        }
        return Math.Max(1, count);
    }

    private static void Limit(string kind, int value, int maximum, string name)
    {
        if (value > maximum)
        {
            throw Refusals.TooComplex(kind, name, maximum);
        }
    }
}
