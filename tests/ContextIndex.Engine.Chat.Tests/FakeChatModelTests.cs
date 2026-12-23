// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.Tests;

/// <summary>The scripted model of the Testing package, alone and in the orchestrator.</summary>
public sealed class FakeChatModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ChatModelRequest Request = new([new ChatMessage(ChatRole.User, "Hi")]);

    private static async Task<List<ChatModelUpdate>> ReadAsync(FakeChatModel model, ChatModelRequest? request = null, CancellationToken? token = null)
    {
        var updates = new List<ChatModelUpdate>();
        await foreach (var update in model.GenerateAsync(request ?? Request, token ?? Ct))
        {
            updates.Add(update);
        }
        return updates;
    }

    [Fact]
    public async Task Replies_come_in_order_in_pieces_and_the_last_one_repeats()
    {
        var model = new FakeChatModel(FakeChatReply.Text("a", "b"), new FakeChatReply(new ChatModelText("c"), new ChatModelUsage(7, 1)));
        Assert.Equal([new ChatModelText("a"), new ChatModelText("b")], await ReadAsync(model));
        Assert.Equal([new ChatModelText("c"), new ChatModelUsage(7, 1)], await ReadAsync(model));
        Assert.Equal([new ChatModelText("c"), new ChatModelUsage(7, 1)], await ReadAsync(model));
        Assert.Equal([Request, Request, Request], model.Requests);
        Assert.Equal(0, model.StoppedGenerations);
        Assert.Equal((0, 1, 2), (model.CountTokens(""), model.CountTokens("four"), model.CountTokens("five5")));
        Assert.Throws<ArgumentException>(() => new FakeChatModel());
    }

    [Fact]
    public async Task A_reply_can_depend_on_the_request_and_a_tool_call_runs_through_the_orchestrator()
    {
        var host = new FakeHost();
        var tool = FakeTool.Returns("sunny");
        var model = new FakeChatModel(request => request.Messages[^1].Role == ChatRole.Tool
            ? FakeChatReply.Text("It is sunny [D1].")
            : FakeChatReply.ToolCall("lookup", """{"city":"Bern"}"""));
        var answer = await new ChatOrchestrator(model, host.WithTool(tool)).AskAsync(new ChatTurnRequest("Weather in Bern?"));
        Assert.Equal("It is sunny [D1].", answer.Text);
        Assert.Single(tool.Runs);
        Assert.Equal("sunny", Assert.Single(answer.CitedToolResults).Text);
    }

    [Fact]
    public async Task An_error_arrives_after_the_pieces_and_the_orchestrator_reports_it()
    {
        var model = new FakeChatModel(new FakeChatReply(new ChatModelText("half")) { Error = new TimeoutException() });
        var seen = new List<ChatEvent>();
        var failure = await Assert.ThrowsAsync<ChatFailureException>(async () =>
        {
            await foreach (var item in new ChatOrchestrator(model).AnswerAsync(new ChatTurnRequest("q"), Ct))
            {
                seen.Add(item);
            }
        });
        Assert.Equal(EngineMessageCodes.ChatModelFailed, failure.ErrorCode);
        Assert.IsType<TimeoutException>(failure.InnerException);
        Assert.Equal([new ChatTextDelta("half")], seen);
        Assert.Equal(0, model.StoppedGenerations);
    }

    [Fact]
    public async Task A_waiting_model_ends_only_when_it_is_cancelled()
    {
        var model = new FakeChatModel(new FakeChatReply(new ChatModelText("half")) { WaitsForCancellation = true });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var store = new InMemoryConversationStore();
        var seen = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in new ChatOrchestrator(model, new ChatOptions { Conversations = store })
                .AnswerAsync(new ChatTurnRequest("q") { ConversationId = "c" }, cancel.Token))
            {
                seen++;
                await cancel.CancelAsync();
            }
        });
        Assert.Equal((1, 1), (seen, model.StoppedGenerations));
        Assert.Empty(await store.LoadAsync("c", 1, Ct));
    }

    [Fact]
    public async Task Cancelling_between_pieces_and_stopping_to_read_count_as_stopped()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var model = new FakeChatModel(FakeChatReply.Text("a", "b", "c")) { BeforeUpdate = (number, _) => number == 1 ? cancel.CancelAsync() : Task.CompletedTask };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadAsync(model, token: cancel.Token));
        Assert.Equal(1, model.StoppedGenerations);

        var stopped = FakeChatModel.Says("a", "b");
        await foreach (var _ in stopped.GenerateAsync(Request, Ct))
        {
            break;
        }
        Assert.Equal(1, stopped.StoppedGenerations);
    }

    [Fact]
    public void What_the_model_does_not_support_is_refused()
    {
        var model = new FakeChatModel(FakeChatReply.Text("a")) { Info = new ChatModelInfo(100) };
        Assert.Throws<ArgumentException>(() => model.GenerateAsync(Request with { Tools = [new ChatToolDefinition("t", "d", "{}")] }, Ct));
        Assert.Throws<ArgumentException>(() => model.GenerateAsync(Request with { Thinking = true }, Ct));
        Assert.Empty(model.Requests);
    }

    [Fact]
    public async Task Several_turns_at_once_are_all_recorded()
    {
        var model = FakeChatModel.Says("a", "b");
        await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => ReadAsync(model), Ct)));
        Assert.Equal(50, model.Requests.Count);
    }
}
