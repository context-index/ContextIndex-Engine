// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.Tests;

/// <summary>The size of a prompt before the turn runs is the size the turn has.</summary>
public sealed class MeasurePromptTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<InMemoryConversationStore> HistoryAsync(int turns)
    {
        var store = new InMemoryConversationStore();
        for (var i = 0; i < turns; i++)
        {
            await store.AppendAsync("c", new ChatTurn("Question " + i, new string('a', 400)), Ct);
        }
        return store;
    }

    [Theory]
    [InlineData(8000)]
    [InlineData(1000)]
    public async Task The_measured_size_is_the_size_of_the_prompt_the_turn_sends(int context)
    {
        var events = new RecordingEventSink();
        var host = new FakeHost();
        var model = new FakeChatModel(FakeChatReply.Text("ok")) { Info = new ChatModelInfo(context) { SupportsTools = true, ToolPromptTokens = 11, ToolOverheadTokens = 3 } };
        var retriever = new FixedRetriever([.. Enumerable.Range(0, 6).Select(i => new string('p', 500) + i)]);
        var chat = new ChatOrchestrator(model, host.WithTool(FakeTool.Returns("x")) with
        {
            Retriever = retriever, Conversations = await HistoryAsync(8), Events = events, Limits = new ChatLimits { MaxOutputTokens = 100 },
            PromptSections = new FixedPromptSections(new ChatPromptSection("Catalog", "Towers and bridges.")),
        });
        var request = new ChatTurnRequest("How high is the tower?") { ConversationId = "c", Search = Chat.Scope };

        var size = await chat.MeasurePromptAsync(request, Ct);
        Assert.Empty(model.Requests);
        Assert.Empty(events.Events);
        Assert.Equal(context - 100, size.MaxTokens);
        Assert.InRange(size.Tokens, 1, size.MaxTokens);

        var answer = await chat.AskAsync(request);
        Assert.Equal(Assert.IsType<ChatTurnMeasured>(Assert.Single(events.Events)).PromptTokens, size.Tokens);
        Assert.Equal((answer.OmittedSources, answer.OmittedTurns), (size.OmittedSources, size.OmittedTurns));
        Assert.Equal(answer.Sources, size.Sources);
        Assert.Equal(context == 1000, size.OmittedSources + size.OmittedTurns > 0);
    }

    [Fact]
    public async Task The_tokenizer_of_the_model_counts()
    {
        var model = new FakeChatModel(FakeChatReply.Text("ok")) { Info = new ChatModelInfo(4000) { MessageOverheadTokens = 5 }, TokenCounter = text => text.Length };
        var chat = new ChatOrchestrator(model, new ChatOptions { Prompts = ChatPromptProfile.Blank with { Role = "Be brief." } });
        // Two messages: "Be brief." and "Hi", with five tokens each around them.
        Assert.Equal(9 + 2 + (2 * 5), (await chat.MeasurePromptAsync(new ChatTurnRequest("Hi"), Ct)).Tokens);
    }

    [Fact]
    public async Task Measuring_stores_nothing_and_fails_like_the_turn()
    {
        var store = await HistoryAsync(1);
        var chat = new ChatOrchestrator(FakeChatModel.Says("ok"), new ChatOptions { Conversations = store });
        await chat.MeasurePromptAsync(new ChatTurnRequest("Hi") { ConversationId = "c" }, Ct);
        Assert.Single(await store.LoadAsync("c", 10, Ct));

        var tooLong = await Assert.ThrowsAsync<ChatFailureException>(() => chat.MeasurePromptAsync(new ChatTurnRequest(new string('x', 40_000)), Ct));
        Assert.Equal(EngineMessageCodes.ChatPromptTooLong, tooLong.ErrorCode);
        await Assert.ThrowsAsync<ArgumentException>(() => chat.MeasurePromptAsync(new ChatTurnRequest(" "), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => chat.MeasurePromptAsync(new ChatTurnRequest("Hi") { Search = Chat.Scope }, Ct));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chat.MeasurePromptAsync(new ChatTurnRequest("Hi"), cancelled.Token));
    }
}
