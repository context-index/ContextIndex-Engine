// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Models;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// From the sampling values of a catalog entry to the request a chat model gets: what an application needs no table of its own for. The expected
/// numbers are written out, as an application that kept them itself would have them.
/// </summary>
public sealed class CatalogSamplingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("qwen3-4b-q4km", false, 0.7, 0.8, 20, 0.0, 1.05)]
    [InlineData("qwen3-4b-q4km", true, 0.6, 0.95, 20, 0.0, 1.05)]
    [InlineData("qwen3-8b-q4km", false, 0.7, 0.8, 20, 0.0, 1.05)]
    [InlineData("qwen3-8b-q4km", true, 0.6, 0.95, 20, 0.0, 1.05)]
    [InlineData("granite-4.0-micro-q4km", false, 0.6, 0.9, 40, 0.05, 1.1)]
    [InlineData("qwen2.5-0.5b-instruct-q4km", false, 0.5, 0.8, 20, 0.05, 1.1)]
    public async Task The_request_has_the_values_of_the_catalog(
        string id, bool thinking, double temperature, double topP, int topK, double minP, double repeatPenalty)
    {
        var request = await RequestAsync(ModelCatalog.BuiltInChat.Find(id)!.Chat!.SamplingFor(thinking)!);

        Assert.Equal(
            (temperature, (double?)topP, (int?)topK, (double?)minP, (double?)repeatPenalty),
            (request.Temperature, request.TopP, request.TopK, request.MinP, request.RepeatPenalty));
        // What the built-in loader refuses is in none of them.
        SamplingRules.Check(request);
    }

    [Fact]
    public async Task The_values_of_the_host_go_on_top_and_a_temperature_of_zero_stays_a_valid_request()
    {
        var catalog = ModelCatalog.BuiltInChat.Find("qwen3-4b-q4km")!.Chat!.SamplingFor(thinking: false)!;

        var request = await RequestAsync(catalog.OverriddenBy(new ChatModelSampling { Temperature = 0 }));

        Assert.Equal(
            (0d, (double?)null, (int?)null, (double?)null, (double?)1.05),
            (request.Temperature, request.TopP, request.TopK, request.MinP, request.RepeatPenalty));
        SamplingRules.Check(request);
    }

    private static async Task<ChatModelRequest> RequestAsync(ChatModelSampling sampling)
    {
        var model = FakeChatModel.Says("yes");
        var orchestrator = new ChatOrchestrator(model, new ChatOptions
        {
            Sampling = new ChatSamplingOptions
            {
                Temperature = sampling.Temperature,
                TopP = sampling.TopP,
                TopK = sampling.TopK,
                MinP = sampling.MinP,
                RepeatPenalty = sampling.RepeatPenalty,
            },
        });
        await foreach (var _ in orchestrator.AnswerAsync(new ChatTurnRequest("Is it so?"), Ct))
        {
        }
        return Assert.Single(model.Requests);
    }
}
