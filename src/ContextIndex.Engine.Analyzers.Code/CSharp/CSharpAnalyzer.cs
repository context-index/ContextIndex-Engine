// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.ExceptionServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ContextIndex.Engine.Analyzers.Code.CSharp;

/// <summary>C#: namespaces, types and members from the syntax tree. Nothing is compiled.</summary>
internal sealed class CSharpAnalyzer(CodeAnalyzerOptions options) : CodeAnalyzer("csharp", "1", options, "csharp", "csharp-script")
{
    // Documentation comments stay plain comments: their parser does not watch its stack, and only their place is needed.
    private static readonly CSharpParseOptions Regular = new(LanguageVersion.Preview, DocumentationMode.None);

    private static readonly CSharpParseOptions Script = Regular.WithKind(SourceCodeKind.Script);

    protected override void Read(string kind, string text, Outline outline, CancellationToken cancellationToken) => OnLargeStack(() =>
    {
        var parsing = kind == "csharp-script" ? Script : Regular;
        CSharpNesting.Check(kind, text, parsing, cancellationToken);
        var root = CSharpSyntaxTree.ParseText(text, parsing, cancellationToken: cancellationToken).GetCompilationUnitRoot(cancellationToken);
        AddMembers(root.Members, 1, outline);
    });

    /// <summary>Goes only as deep as there are headings.</summary>
    private static void AddMembers(SyntaxList<MemberDeclarationSyntax> members, int level, Outline outline)
    {
        if (level > Outline.MaxLevel)
        {
            return;
        }
        foreach (var member in members)
        {
            if (TitleOf(member) is { } title)
            {
                outline.Add(outline.LineOf(StartOf(member)), level, title);
            }
            switch (member)
            {
                case BaseNamespaceDeclarationSyntax space:
                    AddMembers(space.Members, level + 1, outline);
                    break;
                case BaseTypeDeclarationSyntax type:
                    outline.Title ??= type.Identifier.ValueText is { Length: > 0 } name ? Outline.Clean(name) : null;
                    if (type is TypeDeclarationSyntax { Members: var inner })
                    {
                        AddMembers(inner, level + 1, outline);
                    }
                    break;
            }
        }
    }

    /// <summary>Where the comments of a declaration begin, or the declaration itself.</summary>
    private static int StartOf(SyntaxNode member)
    {
        foreach (var trivia in member.GetLeadingTrivia())
        {
            if (trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia or SyntaxKind.RegionDirectiveTrivia)
            {
                return trivia.SpanStart;
            }
        }
        return member.SpanStart;
    }

    private static string? TitleOf(MemberDeclarationSyntax member) => member switch
    {
        BaseNamespaceDeclarationSyntax space => $"namespace {space.Name}",
        RecordDeclarationSyntax record => $"record {record.ClassOrStructKeyword.Text} {record.Identifier.Text}{record.TypeParameterList}",
        // Only an extension block has no name; another type without one is being typed.
        TypeDeclarationSyntax { Identifier.Text.Length: 0, Keyword.Text: not "extension" } => null,
        TypeDeclarationSyntax type => $"{type.Keyword.Text} {type.Identifier.Text}{type.TypeParameterList}{(type.Identifier.Text.Length == 0 ? Parameters(type.ParameterList) : "")}",
        EnumDeclarationSyntax type => $"enum {type.Identifier.Text}",
        DelegateDeclarationSyntax type => $"delegate {type.Identifier.Text}{type.TypeParameterList}{Parameters(type.ParameterList)}",
        MethodDeclarationSyntax method => $"{method.ExplicitInterfaceSpecifier}{method.Identifier.Text}{method.TypeParameterList}{Parameters(method.ParameterList)}",
        ConstructorDeclarationSyntax constructor => constructor.Identifier.Text + Parameters(constructor.ParameterList),
        DestructorDeclarationSyntax destructor => $"~{destructor.Identifier.Text}()",
        PropertyDeclarationSyntax property => $"{property.ExplicitInterfaceSpecifier}{property.Identifier.Text}",
        IndexerDeclarationSyntax indexer => $"{indexer.ExplicitInterfaceSpecifier}this{Parameters(indexer.ParameterList)}",
        EventDeclarationSyntax @event => $"{@event.ExplicitInterfaceSpecifier}{@event.Identifier.Text}",
        OperatorDeclarationSyntax @operator => $"operator {@operator.OperatorToken.Text}{Parameters(@operator.ParameterList)}",
        ConversionOperatorDeclarationSyntax conversion => $"{conversion.ImplicitOrExplicitKeyword.Text} operator {conversion.Type}{Parameters(conversion.ParameterList)}",
        BaseFieldDeclarationSyntax field => string.Join(", ", field.Declaration.Variables.Take(20).Select(variable => variable.Identifier.Text)),
        _ => null,
    };

    /// <summary>The types of the parameters: <c>(int, string)</c>.</summary>
    private static string Parameters(BaseParameterListSyntax? list)
    {
        if (list is null)
        {
            return "";
        }
        var types = string.Join(", ", list.Parameters.Take(50).Select(parameter => parameter.Type?.ToString() ?? parameter.Identifier.Text));
        return list is BracketedParameterListSyntax ? $"[{types}]" : $"({types})";
    }

    private static void OnLargeStack(Action work)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    work();
                }
                catch (Exception exception)
                {
                    failure = ExceptionDispatchInfo.Capture(exception);
                }
            },
            CSharpNesting.StackBytes) { IsBackground = true, Name = "ContextIndex Engine C# analyzer" };
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
