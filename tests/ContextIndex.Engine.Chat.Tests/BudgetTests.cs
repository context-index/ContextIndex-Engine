// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.Tests;

/// <summary>The token budget: what stays, what goes first.</summary>
public sealed class BudgetTests
{
    private static int Tokens(ScriptedChatModel model, ChatModelRequest request)
    {
        var item = model.Info.MessageOverheadTokens + model.Info.ToolOverheadTokens;
        return request.Messages.Sum(message => model.CountTokens(message.Content) + (message.Role == ChatRole.Tool ? item : model.Info.MessageOverheadTokens)
                + message.ToolCalls.Sum(call => model.CountTokens(call.Arguments) + model.CountTokens(call.ToolName) + item))
            + request.Tools.Sum(tool => model.CountTokens(tool.Name) + model.CountTokens(tool.Description) + model.CountTokens(tool.ParametersSchema) + item)
            + (request.Tools.Count > 0 ? model.Info.ToolPromptTokens : 0);
    }

    private static async Task<InMemoryConversationStore> ConversationAsync(int turns, int length = 400)
    {
        var store = new InMemoryConversationStore();
        for (var i = 0; i < turns; i++)
        {
            await store.AppendAsync("a", new ChatTurn($"question {i}", $"answer {i} " + new string('x', length)));
        }
        return store;
    }

    [Theory]
    [InlineData(900)]
    [InlineData(1200)]
    [InlineData(2000)]
    [InlineData(4000)]
    public async Task The_prompt_never_exceeds_the_context_window_minus_the_answer(int context)
    {
        var model = new ScriptedChatModel(_ => [new ChatModelText("ok")]) { Info = new ChatModelInfo(context) };
        var chat = new ChatOrchestrator(model, new ChatOptions
        {
            Retriever = new FixedRetriever([.. Enumerable.Range(0, 8).Select(i => $"passage {i} " + new string('y', 800))]),
            Conversations = await ConversationAsync(20),
            Limits = new ChatLimits { MaxOutputTokens = 300 },
        });
        var answer = await chat.AskAsync(new ChatTurnRequest("What?") { ConversationId = "a", Search = Chat.Scope });
        var request = Assert.Single(model.Requests);
        Assert.InRange(Tokens(model, request), 1, context - 300);
        Assert.Equal(300, request.MaxOutputTokens);
        Assert.Equal(8, answer.Sources.Count + answer.OmittedSources);
        Assert.Equal(20, answer.OmittedTurns + ((request.Messages.Count - 2) / 2));
        Assert.True(answer.OmittedTurns > 0);
        // The sources are exactly those the model can see.
        Assert.All(answer.Sources, source => Assert.Contains($"<source id=\"{source.Id}\"", request.AllText(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_oldest_turns_and_the_lowest_ranked_passages_go_first()
    {
        var model = new ScriptedChatModel(_ => [new ChatModelText("ok")]) { Info = new ChatModelInfo(2000) };
        var chat = new ChatOrchestrator(model, new ChatOptions
        {
            Retriever = new FixedRetriever([.. Enumerable.Range(0, 8).Select(i => $"passage {i} " + new string('y', 800))]),
            Conversations = await ConversationAsync(5),
            Limits = new ChatLimits { MaxOutputTokens = 300 },
        });
        var answer = await chat.AskAsync(new ChatTurnRequest("What?") { ConversationId = "a", Search = Chat.Scope });
        var text = model.Requests[0].AllText();
        Assert.InRange(answer.OmittedTurns, 1, 4);
        Assert.DoesNotContain("question 0", text, StringComparison.Ordinal);
        Assert.Contains("question 4", text, StringComparison.Ordinal);
        Assert.InRange(answer.Sources.Count, 1, 7);
        Assert.Equal(Enumerable.Range(0, answer.Sources.Count).Select(i => 1000L + i), answer.Sources.Select(source => source.ChunkId));
    }

    [Fact]
    public async Task A_question_that_does_not_fit_fails_before_the_model_is_asked()
    {
        var model = new ScriptedChatModel(_ => []) { Info = new ChatModelInfo(1000) };
        var chat = new ChatOrchestrator(model, new ChatOptions { Limits = new ChatLimits { MaxOutputTokens = 300 } });
        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => chat.AskAsync(new ChatTurnRequest(new string('q', 4000))));
        Assert.Equal(EngineMessageCodes.ChatPromptTooLong, failure.ErrorCode);
        Assert.Equal("700", failure.EngineMessage.Args["MaxTokens"]);
        Assert.Empty(model.Requests);
    }

    [Fact]
    public async Task Tool_results_are_cut_and_take_the_place_of_old_turns()
    {
        var tool = FakeTool.Returns("begin " + new string('z', 100_000));
        var model = new ScriptedChatModel(
            _ => [ScriptedChatModel.Call("lookup", """{"city":"a"}"""), ScriptedChatModel.Call("lookup", """{"city":"b"}""")],
            _ => [new ChatModelText("ok [D2]")])
        { Info = new ChatModelInfo(3000) { SupportsTools = true } };
        var options = new FakeHost().WithTool(tool) with
        {
            Conversations = await ConversationAsync(20),
            Limits = new ChatLimits { MaxOutputTokens = 300, MaxToolResultTokens = 600 },
        };
        var answer = await new ChatOrchestrator(model, options).AskAsync(new ChatTurnRequest("q") { ConversationId = "a" });
        Assert.All(answer.ToolCalls, call =>
        {
            Assert.StartsWith("begin ", call.Text, StringComparison.Ordinal);
            Assert.EndsWith("[cut]", call.Text, StringComparison.Ordinal);
            Assert.InRange(model.CountTokens(call.Text!), 100, 600);
        });
        Assert.Equal("D2", Assert.Single(answer.CitedToolResults).SourceId);
        Assert.All(model.Requests, request => Assert.InRange(Tokens(model, request), 1, 2700));
        Assert.True(model.Requests[1].Messages.Count(m => m.Content.StartsWith("question", StringComparison.Ordinal))
            < model.Requests[0].Messages.Count(m => m.Content.StartsWith("question", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task What_the_model_adds_for_tools_is_part_of_the_budget()
    {
        var tool = FakeTool.Returns("begin " + new string('z', 100_000));
        var model = new ScriptedChatModel(
            _ => [ScriptedChatModel.Call("lookup", """{"city":"a"}"""), ScriptedChatModel.Call("lookup", """{"city":"b"}""")],
            _ => [new ChatModelText("ok")])
        {
            Info = new ChatModelInfo(3000) { SupportsTools = true, ToolPromptTokens = 500, ToolOverheadTokens = 60 },
        };
        var options = new FakeHost().WithTool(tool) with
        {
            Conversations = await ConversationAsync(20),
            Limits = new ChatLimits { MaxOutputTokens = 300, MaxToolResultTokens = 1500 },
        };
        var answer = await new ChatOrchestrator(model, options).AskAsync(new ChatTurnRequest("q") { ConversationId = "a" });
        Assert.Equal(2, answer.ToolCalls.Count(call => call.Outcome == ToolCallOutcome.Completed));
        Assert.Equal(2, model.Requests.Count);
        Assert.All(model.Requests, request => Assert.InRange(Tokens(model, request), 1, 2700));
    }

    [Fact]
    public async Task A_tool_does_not_run_when_its_result_has_no_room()
    {
        var tool = FakeTool.Returns("x");
        var host = new FakeHost();
        var model = new ScriptedChatModel(_ => [ScriptedChatModel.Call("lookup", """{"city":"a"}""")], _ => [new ChatModelText("ok")])
        {
            Info = new ChatModelInfo(900) { SupportsTools = true },
        };
        var options = host.WithTool(tool) with { Limits = new ChatLimits { MaxOutputTokens = 300 } };
        var question = new string('q', 600);
        var answer = await new ChatOrchestrator(model, options).AskAsync(new ChatTurnRequest(question));
        Assert.Empty(tool.Runs);
        Assert.Empty(host.Proposals);
        Assert.Equal("ok", answer.Text);
        Assert.Empty(model.Requests[1].Tools);
        Assert.Equal(EngineMessageCodes.ChatToolLimitReached, Assert.Single(answer.Warnings).Code);
    }
}
