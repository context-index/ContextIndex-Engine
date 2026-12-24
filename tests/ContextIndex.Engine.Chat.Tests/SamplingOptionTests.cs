// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.Tests;

public sealed class SamplingOptionTests
{
    [Fact]
    public async Task Sampling_values_and_the_seed_reach_every_generation_of_a_turn()
    {
        var host = new FakeHost();
        var model = new FakeChatModel(FakeChatReply.ToolCall("lookup", """{"city":"Bern"}"""), FakeChatReply.Text("Sunny."));
        var options = host.WithTool(FakeTool.Returns("sunny")) with
        {
            Sampling = new ChatSamplingOptions { Temperature = 0.7, TopP = 0.9, TopK = 40, MinP = 0.05, RepeatPenalty = 1.1, Seed = 42 },
        };
        await new ChatOrchestrator(model, options).AskAsync(new ChatTurnRequest("Weather?"));
        Assert.Equal(2, model.Requests.Count);
        Assert.All(model.Requests, request => Assert.Equal(
            (0.7, 0.9, 40, 0.05, 1.1, 42), (request.Temperature, request.TopP, request.TopK, request.MinP, request.RepeatPenalty, request.Seed)));
    }

    [Fact]
    public async Task Without_options_a_request_has_the_defaults_and_a_single_value_changes_only_itself()
    {
        var defaults = new ChatModelRequest([]);
        foreach (var (sampling, temperature, seed) in new (ChatSamplingOptions?, double, int?)[]
        {
            (null, defaults.Temperature, null), (new(), defaults.Temperature, null), (new() { Seed = 0 }, defaults.Temperature, 0), (new() { Temperature = 0 }, 0, null),
        })
        {
            var model = FakeChatModel.Says("ok");
            await new ChatOrchestrator(model, new ChatOptions { Sampling = sampling }).AskAsync(new ChatTurnRequest("q"));
            var request = Assert.Single(model.Requests);
            Assert.Equal(defaults with { Messages = request.Messages, Tools = request.Tools, Temperature = temperature, Seed = seed }, request);
        }
    }

    public static TheoryData<ChatSamplingOptions> Invalid() => new(
        new ChatSamplingOptions { Temperature = double.NaN },
        new ChatSamplingOptions { TopP = 0 },
        new ChatSamplingOptions { TopP = 1.01 },
        new ChatSamplingOptions { TopP = double.NaN },
        new ChatSamplingOptions { TopK = 0 },
        new ChatSamplingOptions { MinP = -0.1 },
        new ChatSamplingOptions { MinP = double.NaN },
        new ChatSamplingOptions { RepeatPenalty = 0 },
        new ChatSamplingOptions { RepeatPenalty = double.PositiveInfinity },
        new ChatSamplingOptions { Seed = -1 },
        new ChatSamplingOptions { Temperature = 0, TopP = 0.9 },
        new ChatSamplingOptions { Temperature = 0, TopK = 5 },
        new ChatSamplingOptions { Temperature = -1, MinP = 0.1 });

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Values_that_cannot_work_are_refused_when_the_orchestrator_is_created(ChatSamplingOptions sampling) =>
        Assert.Throws<ArgumentException>(() => new ChatOrchestrator(FakeChatModel.Says("ok"), new ChatOptions { Sampling = sampling }));

    [Fact]
    public void A_seed_and_a_repeat_penalty_work_with_a_temperature_of_0() =>
        _ = new ChatOrchestrator(FakeChatModel.Says("ok"), new ChatOptions { Sampling = new() { Temperature = 0, RepeatPenalty = 1.2, Seed = int.MaxValue } });
}
