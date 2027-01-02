// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.Tests;

/// <summary>The switch for thinking of a turn, and the reasoning of a finished answer.</summary>
public sealed class ThinkingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeChatModel Reasoner(bool always = false, bool supports = true) =>
        new(new FakeChatReply(new ChatModelReasoning("One "), new ChatModelReasoning("two."), new ChatModelText("Yes.")))
        {
            Info = new ChatModelInfo(100_000) { SupportsReasoning = supports, AlwaysReasons = always },
        };

    private static async Task<ChatAnswer> AnswerAsync(IChatModel model, ChatOptions options, ChatTurnRequest request) =>
        Assert.IsType<ChatTurnCompleted>((await new ChatOrchestrator(model, options).AnswerAsync(request, Ct).ReadAsync())[^1]).Answer;

    [Theory]
    [InlineData(null, null, null, 1024)]
    [InlineData(true, null, true, 1024 + 2048)]
    [InlineData(true, false, false, 1024)]
    [InlineData(false, true, true, 1024 + 2048)]
    [InlineData(null, false, false, 1024)]
    public async Task The_turn_counts_before_the_options_and_thinking_has_tokens_of_its_own(bool? options, bool? turn, bool? sent, int tokens)
    {
        var model = Reasoner();
        await AnswerAsync(model, new ChatOptions { Thinking = options }, new ChatTurnRequest("q") { Thinking = turn });
        var request = Assert.Single(model.Requests);
        Assert.Equal((sent, tokens), (request.Thinking, request.MaxOutputTokens));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task A_choice_has_no_effect_on_a_model_without_one(bool supports, bool always)
    {
        foreach (var thinking in new[] { true, false })
        {
            var model = Reasoner(always, supports);
            await AnswerAsync(model, new ChatOptions(), new ChatTurnRequest("q") { Thinking = thinking });
            var request = Assert.Single(model.Requests);
            Assert.Null(request.Thinking);
            Assert.Equal(always ? 1024 + 2048 : 1024, request.MaxOutputTokens);
        }
    }

    [Fact]
    public async Task The_tokens_for_thinking_take_at_most_a_quarter_of_the_window()
    {
        var model = new FakeChatModel(FakeChatReply.Text("Yes.")) { Info = new ChatModelInfo(4000) { SupportsReasoning = true } };
        await AnswerAsync(model, new ChatOptions(), new ChatTurnRequest("q") { Thinking = true });
        Assert.Equal(1024 + 1000, model.Requests[0].MaxOutputTokens);
        Assert.Throws<ArgumentException>(() => new ChatOrchestrator(model, new ChatOptions { Limits = new ChatLimits { MaxReasoningTokens = -1 } }));
    }

    [Fact]
    public async Task The_finished_answer_has_the_reasoning_beside_the_text_and_its_time()
    {
        var time = new VirtualTimeProvider();
        var model = new FakeChatModel(new FakeChatReply(new ChatModelReasoning("One "), new ChatModelReasoning("two."), new ChatModelText("Yes."), new ChatModelText(" Sure.")))
        {
            Info = new ChatModelInfo(100_000) { SupportsReasoning = true },
            BeforeUpdate = (_, _) => { time.Advance(TimeSpan.FromSeconds(1)); return Task.CompletedTask; },
        };
        var store = new InMemoryConversationStore();
        var options = new ChatOptions { IncludeReasoning = true, TimeProvider = time, Conversations = store };
        var answer = await AnswerAsync(model, options, new ChatTurnRequest("q") { Thinking = true, ConversationId = "c" });
        Assert.Equal(("Yes. Sure.", "One two.", TimeSpan.FromSeconds(2)), (answer.Text, answer.Reasoning, answer.ReasoningTime));
        var stored = Assert.Single(await store.LoadAsync("c", 10, Ct));
        Assert.Equal(("Yes. Sure.", "One two.", TimeSpan.FromSeconds(2)), (stored.Answer, stored.Reasoning, stored.ReasoningTime));

        var hidden = await AnswerAsync(model, options with { IncludeReasoning = false }, new ChatTurnRequest("q") { Thinking = true });
        Assert.Equal(("Yes. Sure.", null, null), (hidden.Text, hidden.Reasoning, hidden.ReasoningTime));
    }

    [Fact]
    public void A_fake_model_that_always_reasons_refuses_to_stop() =>
        Assert.Throws<ArgumentException>(() => Reasoner(always: true).GenerateAsync(new ChatModelRequest([new(ChatRole.User, "q")]) { Thinking = false }, Ct));
}
