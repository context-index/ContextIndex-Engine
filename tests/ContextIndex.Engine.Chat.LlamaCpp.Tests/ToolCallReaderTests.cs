// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>The output of a model is foreign text: reading it never throws, and what is no clean call is reported as unreadable.</summary>
public sealed class ToolCallReaderTests
{
    private const string Bad = ToolCallReader.Unreadable;

    /// <summary>Output, then the expected text and calls: <c>name|arguments</c>; of an unreadable call only the name is compared.</summary>
    public static TheoryData<string, string, string[]> Outputs() => new()
    {
        // Clean output.
        { "Just an answer.", "Just an answer.", [] },
        { "<tool_call>\n{\"name\": \"read_note\", \"arguments\": {\"name\": \"a.md\"}}\n</tool_call>", "", ["read_note|{\"name\": \"a.md\"}"] },
        { "Let me look.\n<tool_call>\n{\"name\": \"a\", \"arguments\": {}}\n</tool_call>\n", "Let me look.", ["a|{}"] },
        { Call("a") + "\n" + Call("b"), "", ["a|{}", "b|{}"] },
        { Call("a") + Call("b") + Call("c"), "", ["a|{}", "b|{}", "c|{}"] },
        { "<tool_call>{\"arguments\":{\"x\":1},\"name\":\"a\"}</tool_call>", "", ["a|{\"x\":1}"] },
        { "<tool_call>{\"name\":\"a\",\"parameters\":{\"x\":1}}</tool_call>", "", ["a|{\"x\":1}"] },
        { "<tool_call>{\"name\":\"a\"}</tool_call>", "", ["a|{}"] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":null}</tool_call>", "", ["a|{}"] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":\"{\\\"x\\\":1}\"}</tool_call>", "", ["a|{\"x\":1}"] },
        { "<tool_call>{\"name\":\"a\",\"id\":7,\"arguments\":{}}</tool_call>", "", ["a|{}"] },
        // The end of a call inside a string is text.
        { "<tool_call>{\"name\":\"a\",\"arguments\":{\"x\":\"</tool_call>}\\\"{\"}}</tool_call>", "", ["a|{\"x\":\"</tool_call>}\\\"{\"}"] },
        // The end is missing, but the call is complete.
        { "<tool_call>{\"name\":\"a\",\"arguments\":{}}", "", ["a|{}"] },
        // A model cannot know the result yet: what it writes after a call is dropped.
        { Call("a") + "\nThe result is 5.", "", ["a|{}"] },
        { Call("a") + "<tool_response>\n5\n</tool_response>" + Call("b"), "", ["a|{}"] },
        { Call("a") + "}", "", ["a|{}"] },
        // Names are passed on as written; the engine knows which tools exist.
        { "<tool_call>{\"name\":\"rm -rf /\",\"arguments\":{}}</tool_call>", "", ["rm -rf /|{}"] },
        { "<tool_call>{\"name\":\"<|im_end|>\",\"arguments\":{}}</tool_call>", "", ["<|im_end|>|{}"] },
        // Arguments that are no object are passed on; the engine refuses them.
        { "<tool_call>{\"name\":\"a\",\"arguments\":[1]}</tool_call>", "", ["a|[1]"] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":5}</tool_call>", "", ["a|5"] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":\"not json\"}</tool_call>", "", ["a|not json"] },
        // Malformed.
        { "<tool_call>", "", [Bad] },
        { "<tool_call></tool_call>", "", [Bad] },
        { "<tool_call>\n\n</tool_call>", "", [Bad] },
        { "<tool_call>{}</tool_call>", "", [Bad] },
        { "<tool_call>read_note(a.md)</tool_call>", "", [Bad] },
        { "<tool_call>read_note{\"name\":\"a\"}</tool_call>", "", [Bad] },
        { "<tool_call>[{\"name\":\"a\",\"arguments\":{}}]</tool_call>", "", [Bad] },
        { "<tool_call>\"a\"</tool_call>", "", [Bad] },
        { "<tool_call>null</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":{}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":{\"x\":\"1}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":{\"x\":", "", [Bad] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":{}]</tool_call>", "", [Bad] },
        { "<tool_call>}}}{\"name\":\"a\"}</tool_call>", "", [Bad] },
        { "<tool_call>{'name':'a','arguments':{}}</tool_call>", "", [Bad] },
        { "<tool_call>{name:\"a\",arguments:{}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":{},}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"a\",/* c */\"arguments\":{}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":{\"x\":NaN}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":{\"x\":\"line\nbreak\"}}</tool_call>", "", [Bad] },
        { "<tool_call><tool_call>{\"name\":\"a\",\"arguments\":{}}</tool_call>", "", [Bad] },
        { "<tool_call>```json\n{\"name\":\"a\",\"arguments\":{}}\n```</tool_call>", "", [Bad] },
        // Hostile: two meanings, wrong types, half characters, deep nesting.
        { "<tool_call>{\"name\":\"a\",\"name\":\"b\",\"arguments\":{}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":{\"x\":1,\"x\":2}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":{},\"parameters\":{\"x\":1}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":5,\"arguments\":{}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":null,\"arguments\":{}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":{\"name\":\"a\"},\"arguments\":{}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"\",\"arguments\":{}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"\\ud800\",\"arguments\":{}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"a\",\"arguments\":\"\\udc00\"}</tool_call>", "", [Bad] },
        { "<tool_call>{\"\\ud800\":1,\"name\":\"a\"}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"\ud800\",\"arguments\":{}}</tool_call>", "", [Bad] },
        { "<tool_call>{\"name\":\"a\0\",\"arguments\":{}}</tool_call>", "", [Bad] },
        { "<tool_call>" + string.Concat(Enumerable.Repeat("{\"a\":", 500)) + "1" + new string('}', 500) + "</tool_call>", "", [Bad] },
        { "<tool_call>" + new string('[', 20000), "", [Bad] },
        { "<tool_call>" + new string(']', 2000) + "</tool_call>", "", [Bad] },
        // No call at all.
        { "</tool_call>", "</tool_call>", [] },
        { "< tool_call>{\"name\":\"a\"}", "< tool_call>{\"name\":\"a\"}", [] },
        { "1 < 2 and <tool", "1 < 2 and <tool", [] },
        { "{\"name\":\"a\",\"arguments\":{}}", "{\"name\":\"a\",\"arguments\":{}}", [] },
        { "", "", [] },
    };

    [Theory]
    [MemberData(nameof(Outputs), DisableDiscoveryEnumeration = true)]
    public void Output_is_read_the_same_however_it_is_cut_into_tokens(string output, string text, string[] calls)
    {
        foreach (var size in new[] { 100_000, 1, 2, 3, 7, 13 })
        {
            var reader = new ToolCallReader();
            var updates = new List<ChatModelUpdate>();
            foreach (var piece in output.Chunk(size))
            {
                updates.AddRange(reader.Add(new string(piece)));
            }
            updates.AddRange(reader.Finish());
            Assert.Equal(text, string.Concat(updates.OfType<ChatModelText>().Select(update => update.Text)));
            Assert.Equal(calls, updates.OfType<ChatModelToolCall>().Select(update =>
                update.Call.ToolName == Bad ? Bad : update.Call.ToolName + "|" + update.Call.Arguments));
            Assert.Empty(reader.Finish());
        }
    }

    [Fact]
    public void Random_output_never_throws()
    {
        string[] parts =
        [
            "<tool_call>", "</tool_call>", "<tool", "_call>", "{", "}", "[", "]", "\"", "\\", ":", ",", "\"name\"", "\"arguments\"", "\"a\"", " ", "\n",
            "\0", "\ud83d", "\ude00", "\\u", "d800", "1e999", "null", "<", ">", "é", "{\"name\":\"a\",\"arguments\":{}}",
        ];
        var random = new Random(20261220);
        for (var run = 0; run < 20_000; run++)
        {
            var reader = new ToolCallReader();
            var written = new StringBuilder();
            var updates = new List<ChatModelUpdate>();
            for (var i = random.Next(40); i > 0; i--)
            {
                var piece = parts[random.Next(parts.Length)];
                written.Append(piece);
                updates.AddRange(reader.Add(piece));
            }
            updates.AddRange(reader.Finish());
            // The engine can use name and arguments as they are.
            Assert.True(updates.OfType<ChatModelToolCall>().All(update => update.Call is { ToolName.Length: > 0, Arguments: not null }), written.ToString());
        }
    }

    [Fact]
    public void Text_is_passed_on_at_once_and_a_call_when_its_json_is_complete()
    {
        var reader = new ToolCallReader();
        string Add(string piece) => string.Join(';', reader.Add(piece).Select(update => update switch
        {
            ChatModelText text => "text " + text.Text,
            ChatModelToolCall call => "call " + call.Call.ToolName,
            _ => "?",
        }));
        Assert.Equal("text One", Add("One"));
        Assert.Equal("", Add(" "));
        Assert.Equal("text  two", Add("two"));
        Assert.Equal("", Add("\n<tool_call>"));
        Assert.True(reader.InCall);
        Assert.Equal("", Add("{\"name\":\"a\""));
        Assert.Equal("call a", Add("}"));
        Assert.True(reader.InCall);
        Assert.Equal("", Add("\n</tool_call>"));
        Assert.Equal((false, false), (reader.InCall, reader.Ended));
        Assert.Equal("", Add("\nSo"));
        Assert.True(reader.Ended);
    }

    private static string Call(string name) => "<tool_call>{\"name\":\"" + name + "\",\"arguments\":{}}</tool_call>";
}
