// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Analyzers.Code.TreeSitter;

/// <summary>How a node of the syntax tree becomes a heading.</summary>
/// <param name="Word">Stands before the name: <c>class</c>.</param>
/// <param name="IsContainer">Its children are declarations one level below.</param>
internal sealed record SyntaxRule(string Word = "", bool IsContainer = false)
{
    /// <summary>The declarations behind it on the same level belong to it: <c>package a;</c>.</summary>
    public bool IsScope { get; init; }

    /// <summary>The first type of a file is its title.</summary>
    public bool IsType => Word is not ("" or "namespace" or "module" or "mod" or "impl" or "package" or "macro" or "#define");

    /// <summary>It counts only with a body: <c>struct a { … }</c>, not <c>struct a b;</c>.</summary>
    public bool NeedsBody { get; init; }
}

/// <summary>What of a syntax tree is a declaration, for one language.</summary>
internal sealed class SyntaxRules(string kind, string[] grammars, string[] leading, string[] through, Dictionary<string, SyntaxRule> declarations)
{
    private static readonly SyntaxRule Container = new("", IsContainer: true);

    private static readonly SyntaxRule Member = new();

    private readonly HashSet<string> _through = new(through, StringComparer.Ordinal);

    public string Kind => kind;

    /// <summary>The second grammar is tried when the first one finds errors.</summary>
    public IReadOnlyList<string> Grammars => grammars;

    /// <summary>The beginnings of comment and annotation lines above a declaration.</summary>
    public string[] Leading => leading;

    public SyntaxRule? Find(string type) => declarations.GetValueOrDefault(type);

    /// <summary>The node is no declaration but may contain some on the same level. Nodes with errors always may.</summary>
    public bool GoesThrough(string type) => type == "ERROR" || _through.Contains(type);

    private static SyntaxRule Type(string word) => Container with { Word = word };

    private static SyntaxRule Leaf(string word) => Member with { Word = word };

    private static readonly string[] SlashComments = ["//", "/*", "*", "@"];

    private static readonly string[] ScriptThrough =
    [
        "export_statement", "lexical_declaration", "variable_declaration", "class_body", "interface_body", "statement_block", "ambient_declaration",
        "expression_statement", "object_type",
    ];

    private static readonly Dictionary<string, SyntaxRule> Script = new(StringComparer.Ordinal)
    {
        ["class_declaration"] = Type("class"),
        ["abstract_class_declaration"] = Type("class"),
        ["interface_declaration"] = Type("interface"),
        ["enum_declaration"] = Leaf("enum"),
        ["type_alias_declaration"] = Leaf("type"),
        ["internal_module"] = Type("namespace"),
        ["module"] = Type("module"),
        ["function_declaration"] = Member,
        ["generator_function_declaration"] = Member,
        ["function_signature"] = Member,
        ["method_definition"] = Member,
        ["method_signature"] = Member,
        ["abstract_method_signature"] = Member,
        ["public_field_definition"] = Member,
        ["field_definition"] = Member,
        ["variable_declarator"] = Member,
    };

    private static readonly string[] CThrough =
    [
        "declaration", "type_definition", "field_declaration", "field_declaration_list", "declaration_list", "template_declaration", "linkage_specification",
        "pointer_declarator", "reference_declarator", "init_declarator", "preproc_if", "preproc_ifdef", "preproc_else", "preproc_elif", "preproc_elifdef",
    ];

    private static readonly Dictionary<string, SyntaxRule> C = new(StringComparer.Ordinal)
    {
        ["function_definition"] = Member,
        ["function_declarator"] = Member,
        ["struct_specifier"] = Type("struct") with { NeedsBody = true },
        ["union_specifier"] = Type("union") with { NeedsBody = true },
        ["class_specifier"] = Type("class") with { NeedsBody = true },
        ["enum_specifier"] = Leaf("enum") with { NeedsBody = true },
        ["namespace_definition"] = Type("namespace"),
        ["preproc_function_def"] = Leaf("#define"),
    };

    /// <summary>The first set of languages. All their grammars have native files for Windows, Linux and macOS on x64 and ARM64.</summary>
    public static IReadOnlyList<SyntaxRules> All { get; } =
    [
        new("typescript", ["typescript", "tsx"], SlashComments, ScriptThrough, Script),
        new("javascript", ["javascript"], SlashComments, ScriptThrough, Script),
        new("python", ["python"], ["#", "@"], ["decorated_definition", "block", "if_statement", "else_clause", "try_statement", "except_clause"], new(StringComparer.Ordinal)
        {
            ["class_definition"] = Type("class"),
            ["function_definition"] = Member,
        }),
        new("java", ["java"], SlashComments, ["class_body", "interface_body", "enum_body", "enum_body_declarations", "annotation_type_body"], new(StringComparer.Ordinal)
        {
            ["package_declaration"] = Leaf("package") with { IsScope = true },
            ["class_declaration"] = Type("class"),
            ["interface_declaration"] = Type("interface"),
            ["enum_declaration"] = Type("enum"),
            ["record_declaration"] = Type("record"),
            ["annotation_type_declaration"] = Type("@interface"),
            ["method_declaration"] = Member,
            ["constructor_declaration"] = Member,
            ["compact_constructor_declaration"] = Member,
        }),
        new("go", ["go"], SlashComments, ["type_declaration"], new(StringComparer.Ordinal)
        {
            ["package_clause"] = Leaf("package") with { IsScope = true },
            ["type_spec"] = Leaf("type"),
            ["type_alias"] = Leaf("type"),
            ["function_declaration"] = Member,
            ["method_declaration"] = Member,
        }),
        new("rust", ["rust"], ["//", "/*", "*", "#["], ["declaration_list"], new(StringComparer.Ordinal)
        {
            ["mod_item"] = Type("mod"),
            ["trait_item"] = Type("trait"),
            ["impl_item"] = Type("impl"),
            ["struct_item"] = Leaf("struct"),
            ["enum_item"] = Leaf("enum"),
            ["union_item"] = Leaf("union"),
            ["type_item"] = Leaf("type"),
            ["macro_definition"] = Leaf("macro"),
            ["function_item"] = Member,
            ["function_signature_item"] = Member,
        }),
        new("php", ["php"], ["//", "/*", "*", "#"], ["declaration_list", "enum_declaration_list", "compound_statement"], new(StringComparer.Ordinal)
        {
            ["namespace_definition"] = Type("namespace"),
            ["class_declaration"] = Type("class"),
            ["interface_declaration"] = Type("interface"),
            ["trait_declaration"] = Type("trait"),
            ["enum_declaration"] = Type("enum"),
            ["function_definition"] = Member,
            ["method_declaration"] = Member,
        }),
        new("ruby", ["ruby"], ["#"], ["body_statement"], new(StringComparer.Ordinal)
        {
            ["module"] = Type("module"),
            ["class"] = Type("class"),
            ["method"] = Member,
            ["singleton_method"] = Member,
        }),
        new("c", ["c", "cpp"], SlashComments, CThrough, C),
        new("cpp", ["cpp"], SlashComments, CThrough, C),
    ];
}
