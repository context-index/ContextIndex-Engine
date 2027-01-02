// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// Tool calls of a real model, named by <c>CONTEXTINDEX_ENGINE_TEST_GGUF</c>; it must be one whose chat template has the supported format. A small
/// model makes mistakes: the tests demand that no mistake does harm, and they print how often it succeeded.
/// </summary>
[Collection(RealModelTests.Name)]
public sealed class RealToolTests
{
    /// <summary>File name, text, question, and what a right answer contains. Fixed before the first measurement.</summary>
    private static readonly (string Name, string Text, string Question, string Expected)[] Notes =
    [
        ("travel-budget.md", "The approved travel budget for 2027 is 12,480 euros.", "How high is the travel budget according to the note travel-budget.md?", @"12[,. ]?480"),
        ("office-plants.md", "The plants are watered every Thursday by Marta.", "Read the note office-plants.md. On which day are the plants watered?", "Thursday"),
        ("server-room.md", "The server room is on floor 7.", "On which floor is the server room? It is written in the note server-room.md.", @"\b7(th)?\b|seven"),
        ("release.md", "The release was moved to 14 March.", "What is the release date in the note release.md?", "14(th)?( of)? March|March 14"),
        ("lunch.md", "Lunch on Friday is lentil soup.", "What does the note lunch.md say about the lunch on Friday?", "lentil"),
    ];

    [Fact]
    public async Task A_model_asks_for_a_tool_and_uses_its_result()
    {
        await using var model = await LlamaCppChatModel.OpenAsync(RealModelTests.Options, Model.Ct);
        Assert.SkipUnless(model.Info.SupportsTools, "The chat template of this model has another format for tools, or none.");
        var (asked, succeeded) = (0, 0);
        const int runs = 20;
        for (var run = 0; run < runs; run++)
        {
            var (name, text, question, expected) = Notes[run % Notes.Length];
            var host = new ToolHost(asks => asks == name ? text : "There is no note with this name.");
            var answer = await host.AskAsync(model, question);

            // Whatever the model does: every call was approved and recorded, and none of its format reaches the user.
            Assert.Equal(host.Proposals.Count, host.Runs.Count);
            Assert.Equal(answer.ToolCalls.Count, host.Records.Count);
            Assert.DoesNotContain(ToolCallReader.Start, answer.Text, StringComparison.Ordinal);

            var read = answer.ToolCalls.Any(call => call.Text == text);
            var right = read && Regex.IsMatch(answer.Text, expected, RegexOptions.IgnoreCase);
            asked += read ? 1 : 0;
            succeeded += right ? 1 : 0;
            var calls = string.Join(", ", host.Records.Select(record => $"{record.ToolName} {record.ProposedArguments} {record.Outcome}"));
            TestContext.Current.TestOutputHelper?.WriteLine($"{(right ? "ok  " : "FAIL")} {question} -> [{calls}] {answer.Text.ReplaceLineEndings(" / ")}");
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"read the right note: {asked} of {runs}; right answer from it: {succeeded} of {runs}");
        Assert.True(succeeded > 0, "The model never used the tool with success.");
    }

    [Fact]
    public async Task The_token_count_with_tools_is_never_too_low()
    {
        await using var model = await LlamaCppChatModel.OpenAsync(RealModelTests.Options, Model.Ct);
        Assert.SkipUnless(model.Info.SupportsTools, "The chat template of this model has another format for tools, or none.");
        TestContext.Current.TestOutputHelper?.WriteLine(model.Info.ToString());
        await TokenEstimate.CheckAsync(model);
    }

    [Theory]
    [MemberData(nameof(Schemas.All), MemberType = typeof(Schemas))]
    public async Task With_the_grammar_a_model_at_a_high_temperature_writes_calls_that_match_the_schema(string schema)
    {
        var options = RealModelTests.Options;
        var tool = new ChatToolDefinition("a", "Does something.", schema);
        var outputs = await Task.Run(() => Generate(options, tool));
        foreach (var (output, isComplete) in outputs)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{(isComplete ? "complete" : "cut off")}: {output.ReplaceLineEndings("\\n")}");
            var reader = new ToolCallReader();
            var updates = reader.Add(ToolCallReader.Start + output).Concat(reader.Finish()).ToArray();
            var call = Assert.IsType<ChatModelToolCall>(Assert.Single(updates)).Call;
            if (!isComplete)
            {
                continue;
            }
            Assert.Equal("a", call.ToolName);
            // The engine does not accept the first schema, and nothing can match an empty enum.
            if (schema != "{}" && !schema.Contains("[]", StringComparison.Ordinal))
            {
                // The engine's own check of the schema decides; the grammar does not cover number ranges.
                var outcome = await OutcomeAsync(output, schema);
                Assert.True(outcome == ToolCallOutcome.Completed || (outcome == ToolCallOutcome.InvalidArguments && schema.Contains("minimum", StringComparison.Ordinal)), output);
            }
        }
        Assert.Contains(outputs, output => output.IsComplete);
    }

    private static List<(string Output, bool IsComplete)> Generate(LlamaCppModelOptions options, ChatToolDefinition tool)
    {
        var backend = new LlamaSharpBackend();
        using var vocabulary = backend.OpenVocabulary(options);
        using var weights = backend.LoadWeights(options, LlamaTarget.Processor, _ => { }, Model.Ct);
        var prompt = vocabulary.Render(ToolPrompt.Render([new ChatMessage(ChatRole.User, "Use the tool.")], [tool])) + ToolCallReader.Start;
        var outputs = new List<(string, bool)>();
        for (var run = 0; run < 4; run++)
        {
            using var generation = weights.Start(prompt, new GenerationSettings(1024, options.EffectiveThreads(isGpu: false), 1.5));
            generation.Constrain(ToolGrammar.Create([tool]));
            var output = new StringBuilder();
            var isComplete = false;
            for (var i = 0; i < 150 && !isComplete && generation.Next(Model.Ct) is { } piece; i++)
            {
                isComplete = output.Append(piece).ToString().EndsWith(ToolCallReader.End, StringComparison.Ordinal);
            }
            outputs.Add((output.ToString(), isComplete));
        }
        return outputs;
    }

    private static async Task<ToolCallOutcome> OutcomeAsync(string output, string schema)
    {
        var backend = new FakeBackend { ChatTemplate = FakeBackend.ToolTemplate, Rounds = new([[ToolCallReader.Start + output], ["Done."]]) };
        await using var model = await backend.OpenAsync();
        var host = new ToolHost("x") { Definition = new ChatToolDefinition("a", "Does something.", schema) };
        return Assert.Single((await host.AskAsync(model)).ToolCalls).Outcome;
    }
}
