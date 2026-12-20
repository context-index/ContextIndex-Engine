// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Analyzers.Code.TreeSitter;

/// <summary>
/// One language with a TreeSitter grammar: its types, functions and members. The native parser keeps its stack on the heap and the tree is
/// read with a cursor, so nesting costs no stack.
/// </summary>
internal sealed unsafe class TreeSitterAnalyzer(SyntaxRules rules, CodeAnalyzerOptions options)
    : CodeAnalyzer("tree-sitter-" + rules.Kind, "1", options, rules.Kind)
{
    private const int MaxDeclaratorDepth = 64;

    /// <summary>Nodes around one declaration: it begins where they begin.</summary>
    private static readonly HashSet<string> Wrappers = new(StringComparer.Ordinal)
    {
        "export_statement", "lexical_declaration", "variable_declaration", "ambient_declaration", "expression_statement", "decorated_definition",
        "type_declaration", "declaration", "type_definition", "field_declaration", "template_declaration", "pointer_declarator",
        "reference_declarator", "init_declarator",
    };

    protected override void Read(string kind, string text, Outline outline, CancellationToken cancellationToken)
    {
        if (rules.Kind == "ruby")
        {
            RubyHeredocs.Check(kind, text, cancellationToken);
        }
        for (var i = 0; i < rules.Grammars.Count; i++)
        {
            var isLast = i == rules.Grammars.Count - 1;
            if (Grammar.Find(rules.Grammars[i]) is not { } grammar)
            {
                continue;
            }
            // JSX is an error for the grammar of TypeScript, and a class in a header for the one of C: then the second one reads the file.
            if (grammar.Parse(kind, text, Options, Walk, cancellationToken))
            {
                return;
            }

            bool Walk(NativeMethods.Node root)
            {
                if (!isLast && NativeMethods.NodeHasError(root) != 0)
                {
                    return false;
                }
                new TreeWalk(grammar, rules, text, outline, cancellationToken).Read(root);
                return true;
            }
        }
    }

    private sealed class TreeWalk(Grammar grammar, SyntaxRules rules, string text, Outline outline, CancellationToken cancellationToken)
    {
        public void Read(NativeMethods.Node root)
        {
            // The level of the nodes around the cursor, and where the declaration they are a part of begins (-1: at the node itself).
            var open = new Stack<(int Level, int Start)>();
            var (level, start) = (1, -1);
            var cursor = NativeMethods.CursorNew(root);
            try
            {
                if (NativeMethods.CursorFirstChild(&cursor) == 0)
                {
                    return;
                }
                for (var count = 1; ; count++)
                {
                    if ((count & 1023) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    var node = NativeMethods.CursorNode(&cursor);
                    var type = grammar.TypeOf(node);
                    (int Level, int Start)? inside = null;
                    if (rules.Find(type) is { } rule)
                    {
                        var hasBody = !IsNull(Field(node, "body"));
                        var name = rule.NeedsBody && !hasBody ? null : NameOf(node, type);
                        if (name is not null)
                        {
                            var line = outline.LineOf(start >= 0 ? start : StartOf(node));
                            outline.Add(outline.WithLeading(line, rules.Leading), level, $"{rule.Word} {name}");
                            // Of several declarations in one statement only the first begins with it.
                            start = -1;
                            outline.Title ??= rule.IsType ? Outline.Clean(name) : null;
                        }
                        if (rule.IsScope || (type == "namespace_definition" && !hasBody && name is not null))
                        {
                            // It holds for the rest of the file, also when another one follows.
                            level = 2;
                        }
                        else if (rule.IsContainer)
                        {
                            inside = (name is null ? level : level + 1, -1);
                        }
                    }
                    else if (rules.GoesThrough(type))
                    {
                        inside = (level, !Wrappers.Contains(type) ? -1 : start >= 0 ? start : StartOf(node));
                    }
                    if (inside is { } next && NativeMethods.CursorFirstChild(&cursor) != 0)
                    {
                        open.Push((level, start));
                        (level, start) = next;
                        continue;
                    }
                    while (NativeMethods.CursorNextSibling(&cursor) == 0)
                    {
                        if (open.Count == 0 || NativeMethods.CursorParent(&cursor) == 0)
                        {
                            return;
                        }
                        (level, start) = open.Pop();
                    }
                }
            }
            finally
            {
                NativeMethods.CursorDelete(&cursor);
            }
        }

        /// <summary>The name with its parameters; null when the node declares nothing.</summary>
        private string? NameOf(NativeMethods.Node node, string type)
        {
            switch (type)
            {
                case "variable_declarator" or "public_field_definition" or "field_definition":
                    // A constant is a function when its value is one.
                    var value = Field(node, "value");
                    if (type == "variable_declarator" && (IsNull(value) || grammar.TypeOf(value) is not ("arrow_function" or "function_expression" or "class")))
                    {
                        return null;
                    }
                    var variable = Text(Field(node, "name")) ?? Text(Field(node, "property"));
                    return variable is null || IsNull(value) ? variable : variable + Text(Field(value, "parameters"));
                case "package_declaration" or "package_clause":
                    var first = NativeMethods.NodeNamedChild(node, 0);
                    return Text(!IsNull(first) && grammar.TypeOf(first).EndsWith("annotation", StringComparison.Ordinal)
                        ? NativeMethods.NodeNamedChild(node, 1)
                        : first);
                case "impl_item":
                    var target = Text(Field(node, "type"));
                    return Text(Field(node, "trait")) is { } trait ? $"{trait} for {target}" : target;
                case "function_definition" when IsNull(Field(node, "name")):
                    var declarator = Field(node, "declarator");
                    for (var i = 0; i < MaxDeclaratorDepth && !IsNull(declarator) && grammar.TypeOf(declarator) != "function_declarator"; i++)
                    {
                        declarator = Field(declarator, "declarator");
                    }
                    return IsNull(declarator) ? null : NameOf(declarator, "function_declarator");
                case "function_declarator":
                    return Text(Field(node, "declarator")) is { } function ? function + Text(Field(node, "parameters")) : null;
                case "method_declaration" when Text(Field(node, "receiver")) is { } receiver:
                    // func (o *Order) Add(x int): Order.Add
                    var owner = receiver.Trim('(', ')').Split(' ', '*')[^1];
                    var generic = owner.IndexOf('[');
                    return $"{(generic > 0 ? owner[..generic] : owner)}.{Text(Field(node, "name"))}{Text(Field(node, "parameters"))}";
                case "singleton_method":
                    return $"{Text(Field(node, "object"))}.{Text(Field(node, "name"))}{Text(Field(node, "parameters"))}";
                default:
                    return Text(Field(node, "name")) is { } name ? name + Text(Field(node, "parameters")) : null;
            }
        }

        private static NativeMethods.Node Field(NativeMethods.Node node, string name) => NativeMethods.NodeField(node, name, (uint)name.Length);

        private static bool IsNull(NativeMethods.Node node) => node.Id == 0;

        private static int StartOf(NativeMethods.Node node) => (int)(NativeMethods.NodeStart(node) / sizeof(char));

        /// <summary>The beginning of the node's text, as much as a title can show.</summary>
        private string? Text(NativeMethods.Node node)
        {
            if (IsNull(node))
            {
                return null;
            }
            var start = StartOf(node);
            var length = (int)(NativeMethods.NodeEnd(node) / sizeof(char)) - start;
            return length <= 0 ? null : text.Substring(start, Math.Min(length, 600));
        }
    }
}
