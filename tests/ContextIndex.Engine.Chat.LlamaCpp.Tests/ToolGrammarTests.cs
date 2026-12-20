// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>The grammar that forces a call into the schema of a tool. That llama.cpp accepts it is tested with a real model.</summary>
public sealed class ToolGrammarTests
{
    [Fact]
    public void The_grammar_names_the_offered_tools_and_their_arguments()
    {
        var grammar = ToolGrammar.Create(
        [
            new ChatToolDefinition("read_note", "", """{"type":"object","properties":{"name":{"type":"string"},"lines":{"type":"integer"}},"required":["name"]}"""),
            new ChatToolDefinition("now", "", """{"type":"object","properties":{},"additionalProperties":false}"""),
        ]);
        Assert.Contains("root ::= ", grammar, StringComparison.Ordinal);
        Assert.Contains("\"\\\"read_note\\\"\"", grammar, StringComparison.Ordinal);
        Assert.Contains("\"\\\"now\\\"\"", grammar, StringComparison.Ordinal);
        Assert.Contains("\"\\\"lines\\\":\"", grammar, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Schemas.All), MemberType = typeof(Schemas))]
    public void Every_rule_is_defined_once_and_the_grammar_is_ascii(string schema)
    {
        var grammar = ToolGrammar.Create([new ChatToolDefinition("a", "", schema)]);
        Assert.True(Ascii.IsValid(grammar), grammar);
        var rules = grammar.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(" ::= ", 2)).ToArray();
        Assert.All(rules, rule => Assert.Equal(2, rule.Length));
        var names = rules.Select(rule => rule[0]).ToArray();
        Assert.Equal(names.Distinct(), names);
        foreach (var rule in rules)
        {
            Assert.All(Schemas.References(rule[1]), name => Assert.Contains(name, names));
        }
    }

    [Fact]
    public void A_huge_or_deep_schema_gives_a_bounded_grammar()
    {
        var wide = JsonSerializer.Serialize(new
        {
            type = "object",
            properties = Enumerable.Range(0, 5000).ToDictionary(i => "p" + i, _ => new { type = "object", properties = new { x = new { type = "string" } } }),
        });
        Assert.InRange(ToolGrammar.Create([new ChatToolDefinition("a", "", wide)]).Length, 1, 100_000);
        var deep = string.Concat(Enumerable.Repeat("""{"type":"object","properties":{"x":""", 25)) + """{"type":"string"}""" + string.Concat(Enumerable.Repeat("}}", 25));
        Assert.InRange(ToolGrammar.Create([new ChatToolDefinition("a", "", deep)]).Length, 1, 20_000);
    }
}

/// <summary>Schemas of every kind the engine accepts.</summary>
internal static class Schemas
{
    public static TheoryData<string> All() =>
    [
        "{}",
        """{"type":"object"}""",
        """{"type":"object","additionalProperties":false}""",
        """{"type":"object","properties":{"a":{"type":"string"}},"required":["a"]}""",
        """{"type":"object","properties":{"a":{"type":"string"},"b":{"type":"integer","minimum":1},"c":{"type":"boolean"}}}""",
        """{"type":"object","properties":{"a":{"type":"number"},"b":{"type":"null"},"c":{}},"required":["b"],"additionalProperties":false}""",
        """{"type":"object","properties":{"a":{"enum":["x","\"y\" \\ z","قيمة",5,null,{"k":[1]}]},"b":{"const":"только"}},"required":["a","b"]}""",
        """{"type":"object","properties":{"اسم":{"type":"string"},"a\"b\\c\n]":{"type":["string","null"]}},"required":["اسم"]}""",
        """{"type":"object","properties":{"a":{"type":"array","items":{"type":"integer"},"minItems":1},"b":{"type":"array"}},"required":["a","b"]}""",
        """{"type":"object","properties":{"a":{"type":"object","properties":{"b":{"type":"object","properties":{"c":{"type":"string"}},"required":["c"]}},"required":["b"]}},"required":["a"]}""",
        """{"type":"object","required":["undeclared"]}""",
        """{"type":"object","properties":{"a":{"enum":[]}}}""",
    ];

    /// <summary>The rule names in the right side of a rule, outside of literals, character sets and repetitions.</summary>
    public static IEnumerable<string> References(string expression)
    {
        var name = string.Empty;
        var end = '\0';
        for (var i = 0; i < expression.Length; i++)
        {
            var c = expression[i];
            if (end != '\0')
            {
                i += c == '\\' ? 1 : 0;
                end = c == end ? '\0' : end;
                continue;
            }
            if (char.IsAsciiLetterOrDigit(c) || c == '-')
            {
                name += c;
                continue;
            }
            if (name.Length > 0)
            {
                yield return name;
            }
            name = string.Empty;
            end = c switch { '"' => '"', '[' => ']', '{' => '}', _ => '\0' };
        }
        if (name.Length > 0)
        {
            yield return name;
        }
    }
}
