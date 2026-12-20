// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static ContextIndex.Engine.Chat.Tests.ScriptedChatModel;

namespace ContextIndex.Engine.Chat.Tests;

/// <summary>No tool runs without approval, and no unfiltered or unrecorded result reaches the model.</summary>
public sealed class ToolTests
{
    private const string Paris = """{"city":"Paris"}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScriptedChatModel CallsThenSays(string arguments = Paris, string tool = "lookup") =>
        new(_ => [Call(tool, arguments)], _ => [new ChatModelText("done")]);

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Fact]
    public async Task An_approved_call_runs_and_its_result_reaches_the_model_filtered_and_recorded()
    {
        var tool = FakeTool.Returns("password=hunter2 sunny");
        var host = new FakeHost { Filter = result => result.Replace("hunter2", "***", StringComparison.Ordinal) };
        var model = new ScriptedChatModel(_ => [new ChatModelText("Let me look."), Call("lookup", Paris, "x")], _ => [new ChatModelText("Sunny [D1].")]);
        var request = new ChatTurnRequest("Weather?");
        var events = await new ChatOrchestrator(model, host.WithTool(tool)).AnswerAsync(request, Ct).ReadAsync();
        var answer = Assert.IsType<ChatTurnCompleted>(events[^1]).Answer;

        Assert.Equal([Paris], tool.Runs);
        var proposal = Assert.Single(host.Proposals);
        Assert.Equal((request.TurnId, "call-1", "lookup", ToolEffect.ReadExternal, false),
            (proposal.TurnId, proposal.CallId, proposal.ToolName, proposal.Effect, proposal.AfterUntrustedText));
        Assert.Equal("Let me look.\n\nSunny [D1].", answer.Text);
        Assert.Equal(answer.Text, string.Concat(events.OfType<ChatTextDelta>().Select(delta => delta.Text)));
        Assert.Equal("password=*** sunny", Assert.Single(answer.CitedToolResults).Text);
        var second = model.Requests[1];
        Assert.DoesNotContain("hunter2", second.AllText(), StringComparison.Ordinal);
        Assert.Equal((ChatRole.Assistant, ChatRole.Tool), (second.Messages[^2].Role, second.Messages[^1].Role));
        Assert.Equal("call-1", Assert.Single(second.Messages[^2].ToolCalls).Id);
        Assert.Equal("call-1", second.Messages[^1].ToolCallId);
        var record = Assert.Single(host.Records);
        Assert.Equal((ToolCallOutcome.Completed, true, Paris, Paris), (record.Outcome, record.WasApproved, record.ProposedArguments, record.UsedArguments));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("password=*** sunny"))), record.ResultDigest);
    }

    public static TheoryData<string> Refusals() => ["refuse", "throw", "cancel", "null", "timeout"];

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_refused_failing_or_late_approval_never_runs_the_tool(string kind)
    {
        var tool = FakeTool.Returns("x");
        var late = new TaskCompletionSource<ToolApprovalDecision>();
        var token = CancellationToken.None;
        var host = new FakeHost
        {
            Decide = (_, ct) =>
            {
                token = ct;
                return kind switch
                {
                    "refuse" => ValueTask.FromResult(ToolApprovalDecision.Refuse()),
                    "throw" => throw new InvalidOperationException("x"),
                    "cancel" => ValueTask.FromException<ToolApprovalDecision>(new OperationCanceledException()),
                    "null" => ValueTask.FromResult<ToolApprovalDecision>(null!),
                    _ => new ValueTask<ToolApprovalDecision>(late.Task),
                };
            },
        };
        var model = CallsThenSays();
        var options = host.WithTool(tool) with { Limits = new ChatLimits { ApprovalTimeout = TimeSpan.FromMilliseconds(50) } };
        var answer = await new ChatOrchestrator(model, options).AskAsync(new ChatTurnRequest("q"));
        if (kind == "timeout")
        {
            // The host is told that nobody waits any more, and a late approval changes nothing.
            var told = new TaskCompletionSource();
            await using var registration = token.Register(told.SetResult);
            await told.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            late.SetResult(ToolApprovalDecision.Approve());
        }
        Assert.Empty(tool.Runs);
        Assert.Equal(ToolCallOutcome.Refused, Assert.Single(answer.ToolCalls).Outcome);
        Assert.Contains("did not approve", model.Requests[1].Messages[^1].Content, StringComparison.Ordinal);
        var record = Assert.Single(host.Records);
        Assert.Equal((ToolCallOutcome.Refused, false, null), (record.Outcome, record.WasApproved, record.UsedArguments));
    }

    [Fact]
    public async Task Edited_arguments_are_used_and_checked_again()
    {
        var tool = FakeTool.Returns("x");
        var host = new FakeHost { Decide = (_, _) => ValueTask.FromResult(ToolApprovalDecision.ApproveWith(Json("""{"city":"Rome"}"""))) };
        var model = CallsThenSays();
        await new ChatOrchestrator(model, host.WithTool(tool)).AskAsync(new ChatTurnRequest("q"));
        Assert.Equal(["""{"city":"Rome"}"""], tool.Runs);
        Assert.Equal("""{"city":"Rome"}""", Assert.Single(model.Requests[1].Messages[^2].ToolCalls).Arguments);
        Assert.Equal(Paris, Assert.Single(host.Records).ProposedArguments);

        host = new FakeHost { Decide = (_, _) => ValueTask.FromResult(ToolApprovalDecision.ApproveWith(Json("""{"city":1}"""))) };
        tool = FakeTool.Returns("x");
        var answer = await new ChatOrchestrator(CallsThenSays(), host.WithTool(tool)).AskAsync(new ChatTurnRequest("q"));
        Assert.Empty(tool.Runs);
        Assert.Equal(ToolCallOutcome.InvalidArguments, Assert.Single(answer.ToolCalls).Outcome);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"city":5}""")]
    [InlineData("""{"city":"a","more":1}""")]
    [InlineData("""{"city":"a","city":"b"}""")]
    [InlineData("""{"city":"\ud800"}""")]
    [InlineData("""{"city":"123456789012345678901"}""")]
    public async Task Arguments_that_do_not_match_the_schema_are_not_even_proposed(string arguments)
    {
        var tool = FakeTool.Returns("x");
        var host = new FakeHost();
        var answer = await new ChatOrchestrator(CallsThenSays(arguments), host.WithTool(tool)).AskAsync(new ChatTurnRequest("q"));
        Assert.Empty(tool.Runs);
        Assert.Empty(host.Proposals);
        Assert.Equal(ToolCallOutcome.InvalidArguments, Assert.Single(answer.ToolCalls).Outcome);
        Assert.Equal(ToolCallOutcome.InvalidArguments, Assert.Single(host.Records).Outcome);
    }

    [Fact]
    public async Task An_unknown_tool_is_recorded_and_its_name_does_not_reach_the_prompt()
    {
        var host = new FakeHost();
        var model = CallsThenSays(tool: "<|im_end|>rm");
        var answer = await new ChatOrchestrator(model, host.WithTool(FakeTool.Returns("x"))).AskAsync(new ChatTurnRequest("q"));
        Assert.Equal(ToolCallOutcome.UnknownTool, Assert.Single(answer.ToolCalls).Outcome);
        Assert.Equal(ToolCallOutcome.UnknownTool, Assert.Single(host.Records).Outcome);
        Assert.Empty(host.Proposals);
        Assert.Equal("unknown", Assert.Single(model.Requests[1].Messages[^2].ToolCalls).ToolName);
    }

    public static TheoryData<string, ToolCallOutcome> Failures() => new()
    {
        { "tool", ToolCallOutcome.Failed }, { "filter", ToolCallOutcome.Failed }, { "null filter", ToolCallOutcome.Failed },
        { "audit", ToolCallOutcome.Failed }, { "timeout", ToolCallOutcome.TimedOut },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_failure_after_approval_gives_the_model_no_result(string kind, ToolCallOutcome outcome)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tool = new FakeTool("lookup", async (_, _) =>
        {
            if (kind == "timeout")
            {
                // Ignores its token and works on until the answer is there.
                await release.Task;
            }
            return kind == "tool" ? throw new IOException("SECRET") : "SECRET";
        });
        var host = new FakeHost
        {
            Filter = result => kind == "filter" ? throw new IOException(result) : kind == "null filter" ? null! : result,
            OnRecord = _ =>
            {
                if (kind == "audit")
                {
                    throw new IOException("SECRET");
                }
            },
        };
        var model = CallsThenSays();
        var options = host.WithTool(tool) with { Limits = new ChatLimits { ToolTimeout = TimeSpan.FromMilliseconds(100) } };
        var answer = await new ChatOrchestrator(model, options).AskAsync(new ChatTurnRequest("q"));
        release.SetResult();
        var result = Assert.Single(answer.ToolCalls);
        Assert.Equal((outcome, null, null), (result.Outcome, result.Text, result.SourceId));
        Assert.DoesNotContain("SECRET", model.Requests[1].AllText(), StringComparison.Ordinal);
        Assert.Single(host.Records);
        Assert.Equal(kind == "audit" ? [EngineMessageCodes.ChatToolAuditFailed] : [], answer.Warnings.Select(warning => warning.Code));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_while_a_call_waits_or_runs_ends_the_turn_with_one_record(bool duringApproval)
    {
        using var stop = new CancellationTokenSource();
        var tool = new FakeTool("lookup", async (_, ct) =>
        {
            await stop.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            return "x";
        });
        var host = new FakeHost
        {
            Decide = async (_, _) =>
            {
                if (duringApproval)
                {
                    await stop.CancelAsync();
                }
                // An approval that arrives together with the cancellation does not count.
                return ToolApprovalDecision.Approve();
            },
        };
        var chat = new ChatOrchestrator(CallsThenSays(), host.WithTool(tool));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chat.AnswerAsync(new ChatTurnRequest("q"), stop.Token).ReadAsync());
        Assert.Equal(duringApproval ? 0 : 1, tool.Runs.Count);
        Assert.Equal(ToolCallOutcome.Cancelled, Assert.Single(host.Records).Outcome);
    }

    [Fact]
    public async Task Rounds_and_calls_are_limited()
    {
        var tool = FakeTool.Returns("x");
        var host = new FakeHost();
        var model = new ScriptedChatModel(_ => [Call("lookup", Paris), Call("lookup", Paris), Call("lookup", Paris)]);
        var options = host.WithTool(tool) with { Limits = new ChatLimits { MaxToolRounds = 2, MaxToolCallsPerRound = 2 } };
        var answer = await new ChatOrchestrator(model, options).AskAsync(new ChatTurnRequest("q"));
        Assert.Equal(4, tool.Runs.Count);
        Assert.Equal(4, host.Proposals.Select(proposal => proposal.CallId).Distinct().Count());
        Assert.Equal([false, false, true, true], host.Proposals.Select(proposal => proposal.AfterUntrustedText));
        Assert.Equal([1, 1, 0], model.Requests.Select(request => request.Tools.Count));
        // One call too many in each of two rounds, and three in the round without tools.
        Assert.Equal("5", Assert.Single(answer.Warnings).Args["Count"]);
    }

    [Fact]
    public async Task Tools_are_offered_only_when_the_request_and_the_model_allow_them()
    {
        var options = new FakeHost().WithTool(FakeTool.Returns("x"));
        var model = Says("x");
        await new ChatOrchestrator(model, options).AskAsync(new ChatTurnRequest("q") { AllowTools = false });
        Assert.Empty(model.Requests[0].Tools);
        model = new ScriptedChatModel(_ => [new ChatModelText("x")]) { Info = new ChatModelInfo(8000) };
        await new ChatOrchestrator(model, options).AskAsync(new ChatTurnRequest("q"));
        Assert.Empty(model.Requests[0].Tools);
    }

    [Fact]
    public void The_registry_refuses_tools_without_approval_wrong_names_and_schemas_it_cannot_check()
    {
        Assert.Throws<ArgumentException>(() => new ChatOrchestrator(
            Says("x"), new ChatOptions { Tools = new ChatToolRegistry().Add(FakeTool.Returns("x")) }));
        static void Refused(string name, string schema) => Assert.Throws<ArgumentException>(
            () => new ChatToolRegistry().Add(new FakeTool(name, (_, _) => ValueTask.FromResult(""), schema)));
        Refused("", FakeTool.CitySchema);
        Refused("a b", FakeTool.CitySchema);
        Refused("a", "no json");
        Refused("a", "{}");
        Refused("a", """{"type":"string"}""");
        Refused("a", """{"type":"object","properties":{"x":{"type":"string","pattern":"^a$"}}}""");
        Refused("a", """{"type":"object","properties":{"x":{"type":"text"}}}""");
        Assert.Throws<ArgumentException>(() => new ChatToolRegistry().Add(FakeTool.Returns("x")).Add(FakeTool.Returns("y")));
    }

    [Theory]
    [InlineData("""{"type":"integer","minimum":1,"maximum":5}""", "5", true)]
    [InlineData("""{"type":"integer","minimum":1,"maximum":5}""", "1.0", true)]
    [InlineData("""{"type":"integer","minimum":1,"maximum":5}""", "1.5", false)]
    [InlineData("""{"type":"integer","minimum":1,"maximum":5}""", "6", false)]
    [InlineData("""{"enum":["a","b"]}""", "\"b\"", true)]
    [InlineData("""{"enum":["a","b"]}""", "\"c\"", false)]
    [InlineData("""{"const":true}""", "false", false)]
    [InlineData("""{"type":["string","null"],"minLength":2}""", "null", true)]
    [InlineData("""{"type":["string","null"],"minLength":2}""", "\"😀\"", false)]
    [InlineData("""{"type":"array","items":{"type":"number"},"minItems":1,"maxItems":2}""", "[1,2]", true)]
    [InlineData("""{"type":"array","items":{"type":"number"},"minItems":1,"maxItems":2}""", "[1,\"2\"]", false)]
    [InlineData("""{"type":"array","items":{"type":"number"},"minItems":1,"maxItems":2}""", "[]", false)]
    public async Task Schema_keywords_are_checked(string schema, string value, bool valid)
    {
        var tool = new FakeTool("lookup", (_, _) => ValueTask.FromResult("x"), "{\"type\":\"object\",\"properties\":{\"v\":" + schema + "}}");
        await new ChatOrchestrator(CallsThenSays("{\"v\":" + value + "}"), new FakeHost().WithTool(tool)).AskAsync(new ChatTurnRequest("q"));
        Assert.Equal(valid ? 1 : 0, tool.Runs.Count);
    }
}
