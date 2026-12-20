// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// The grammar (GBNF) of a call after its start mark: one of the offered names, arguments in the shape of its schema, the end mark. It covers types,
/// property names, required properties, <c>enum</c> and <c>const</c>. Lengths and number ranges are left to the check of the engine: repetitions
/// with high counts make a grammar of llama.cpp very slow.
/// </summary>
internal sealed class ToolGrammar
{
    /// <summary>Beyond these limits a value may be any JSON; the engine still checks it.</summary>
    private const int MaxRules = 300;
    private const int MaxDepth = 8;

    private const string AnyValue = "value";
    private const string AnyObject = "object";

    private const string CommonRules =
        """
        sp ::= " "?
        char ::= [^"\\\x7F\x00-\x1F] | "\\" (["\\/bfnrt] | "u" hex hex hex hex)
        hex ::= [0-9a-fA-F]
        string ::= "\"" char* "\""
        integer ::= "-"? ("0" | [1-9] [0-9]{0,15})
        number ::= integer ("." [0-9]{1,15})? ([eE] [-+]? [0-9]{1,2})?
        boolean ::= "true" | "false"
        array ::= "[" sp (value sp ("," sp value sp)*)? "]"
        object ::= "{" sp (string ":" sp value sp ("," sp string ":" sp value sp)*)? "}"
        value ::= object | array | string | number | boolean | "null"

        """;

    private readonly List<string> _rules = [];

    private ToolGrammar()
    {
    }

    /// <summary>Creates the grammar with the start rule <c>root</c>.</summary>
    /// <exception cref="JsonException">A schema is not valid JSON.</exception>
    public static string Create(IReadOnlyList<ChatToolDefinition> tools)
    {
        var grammar = new ToolGrammar();
        var calls = new List<string>();
        foreach (var tool in tools)
        {
            using var schema = JsonDocument.Parse(tool.ParametersSchema);
            var arguments = Property(schema.RootElement, "properties") is { } || Property(schema.RootElement, "required") is { }
                ? grammar.Object(schema.RootElement, 0)
                : Property(schema.RootElement, "additionalProperties") is { ValueKind: JsonValueKind.False } ? "\"{\" sp \"}\"" : AnyObject;
            calls.Add(grammar.Rule(
                $"\"{{\" sp \"\\\"name\\\":\" sp {JsonLiteral(tool.Name)} sp \",\" sp \"\\\"arguments\\\":\" sp {arguments} sp \"}}\""));
        }
        return $"root ::= \"\\n\"? ({string.Join(" | ", calls)}) \"\\n\"? {Literal(ToolCallReader.End)}\n"
            + string.Concat(grammar._rules) + CommonRules.ReplaceLineEndings("\n");
    }

    private static JsonElement? Property(JsonElement schema, string name) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty(name, out var value) ? value : null;

    private static string JsonLiteral(string text) => Literal(JsonSerializer.Serialize(text, ToolPrompt.Json));

    /// <summary>A literal in ASCII: the grammar must not depend on the encoding it is handed over in.</summary>
    private static string Literal(string text)
    {
        var literal = new StringBuilder("\"");
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is '"' or '\\')
            {
                literal.Append('\\').Append((char)rune.Value);
            }
            else if (rune.Value is >= 0x20 and < 0x7F)
            {
                literal.Append((char)rune.Value);
            }
            else
            {
                literal.Append(CultureInfo.InvariantCulture, $"\\U{rune.Value:X8}");
            }
        }
        return literal.Append('"').ToString();
    }

    private string Rule(string expression)
    {
        var name = "r" + _rules.Count.ToString(CultureInfo.InvariantCulture);
        _rules.Add($"{name} ::= {expression}\n");
        return name;
    }

    private string Value(JsonElement schema, int depth)
    {
        if (_rules.Count >= MaxRules || depth > MaxDepth || schema.ValueKind != JsonValueKind.Object)
        {
            return AnyValue;
        }
        if (Property(schema, "const") is { } constant)
        {
            return Literal(JsonSerializer.Serialize(constant, ToolPrompt.Json));
        }
        if (Property(schema, "enum") is { ValueKind: JsonValueKind.Array } allowed && allowed.GetArrayLength() is > 0 and <= MaxRules)
        {
            return Rule(string.Join(" | ", allowed.EnumerateArray().Select(value => Literal(JsonSerializer.Serialize(value, ToolPrompt.Json)))));
        }
        return Property(schema, "type") switch
        {
            { ValueKind: JsonValueKind.String } type => Typed(type.GetString(), schema, depth),
            { ValueKind: JsonValueKind.Array } types when types.GetArrayLength() > 0 =>
                Rule(string.Join(" | ", types.EnumerateArray().Select(type => Typed(type.ValueKind == JsonValueKind.String ? type.GetString() : null, schema, depth)))),
            _ => AnyValue,
        };
    }

    private string Typed(string? type, JsonElement schema, int depth) => type switch
    {
        "string" or "integer" or "number" or "boolean" => type,
        "null" => "\"null\"",
        "object" => Property(schema, "properties") is { } ? Object(schema, depth) : AnyObject,
        "array" when Property(schema, "items") is { } items => Array(Value(items, depth + 1), Property(schema, "minItems")),
        "array" => "array",
        _ => AnyValue,
    };

    private string Array(string item, JsonElement? minItems)
    {
        var items = $"{item} sp (\",\" sp {item} sp)*";
        var needsItem = minItems is { ValueKind: JsonValueKind.Number } count && count.GetDouble() > 0;
        return Rule($"\"[\" sp {(needsItem ? items : $"({items})?")} \"]\"");
    }

    /// <summary>
    /// The declared properties in their order; others are not offered to the model. Two rules per property, one for "first so far" and one for
    /// "after another", so that the grammar grows with the number of properties and not with their combinations.
    /// </summary>
    private string Object(JsonElement schema, int depth)
    {
        var required = Property(schema, "required") is { ValueKind: JsonValueKind.Array } names
            ? names.EnumerateArray().Where(name => name.ValueKind == JsonValueKind.String).Select(name => name.GetString()!).ToHashSet(StringComparer.Ordinal)
            : [];
        var properties = new List<(string Name, JsonElement Schema)>();
        if (Property(schema, "properties") is { ValueKind: JsonValueKind.Object } declared)
        {
            properties.AddRange(declared.EnumerateObject().Select(property => (property.Name, property.Value)));
        }
        properties.AddRange(required.Except(properties.Select(property => property.Name), StringComparer.Ordinal).Select(name => (name, default(JsonElement))));
        if (_rules.Count + (3 * properties.Count) > MaxRules)
        {
            return AnyObject;
        }
        var (first, after) = ("sp", "sp");
        foreach (var (name, property) in Enumerable.Reverse(properties))
        {
            var member = Rule($"{JsonLiteral(name)[..^1]}:\" sp {Value(property, depth + 1)}");
            var isRequired = required.Contains(name);
            (first, after) = (
                Rule($"{member} {after}" + (isRequired ? string.Empty : $" | {first}")),
                Rule($"\",\" sp {member} {after}" + (isRequired ? string.Empty : $" | {after}")));
        }
        return Rule($"\"{{\" sp {first} \"}}\"");
    }
}
