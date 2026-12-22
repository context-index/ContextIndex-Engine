// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Every load and unload of the weights is reported, with why, and never with a path, a prompt or an answer.</summary>
public sealed class LlamaEventTests
{
    /// <summary>In the path of the model, the question, the answer and an error message. Not a hexadecimal digit.</summary>
    private const string Marker = "QX7Z";

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static readonly ChatModelRequest Question =
        new([new ChatMessage(ChatRole.System, $"Be brief, {Marker}."), new ChatMessage(ChatRole.User, $"Who is {Marker}?")]);

    private readonly ManualTime _time = new();
    private readonly FakeBackend _backend = new() { Answer = [Marker, " ", "answer"] };
    private readonly ContentScanningEventSink _sink = new(Marker);

    private LlamaCppModelOptions Options => new($"models/{Marker}/{Marker}.gguf") { TimeProvider = _time, IdleUnloadDelay = 10 * Minute, Events = _sink };

    [Fact]
    public void The_events_of_the_chat_packages_carry_no_free_text()
    {
        Assert.Equal([typeof(ChatTurnMeasured)], EngineEventContract.EventTypes(typeof(ChatTurnMeasured).Assembly, typeof(LlamaCppChatModel).Assembly));
        Assert.Empty(EngineEventContract.FindViolations(typeof(ChatTurnMeasured).Assembly, typeof(LlamaCppChatModel).Assembly));
    }

    [Fact]
    public async Task Loads_and_unloads_are_reported_with_their_reason_and_without_content()
    {
        _backend.OnLoad = _ => _time.Advance(TimeSpan.FromSeconds(2));
        var model = await _backend.OpenAsync(Options);
        Assert.Empty(_sink.Events);
        Assert.Contains(Marker, (await model.AskAsync(Question)).Text, StringComparison.Ordinal);
        await model.AskAsync(Question);
        _time.Advance(10 * Minute);
        await model.AskAsync(Question);
        Assert.True(await model.UnloadAsync(Model.Ct));
        Assert.True(await model.UnloadAsync(Model.Ct));
        await model.AskAsync(Question);
        await model.DisposeAsync();

        Assert.Equal(
            ["Loaded", "Idle", "Loaded", "Requested", "Loaded", "Disposed"],
            _sink.Events.Select(e => e switch
            {
                ModelLoadMeasured load => load.Outcome.ToString(),
                ModelUnloaded unload => unload.Reason.ToString(),
                _ => e.GetType().Name,
            }));
        Assert.Equal(
            new ModelLoadMeasured(ModelKind.Chat, ModelLoadOutcome.Loaded, TimeSpan.FromSeconds(2)) { Devices = 1 },
            _sink.Events[0]);
        Assert.All(_sink.Events.OfType<ModelUnloaded>(), unloaded => Assert.Equal(ModelKind.Chat, unloaded.Kind));
        Assert.Empty(_sink.Findings);
    }

    [Fact]
    public async Task A_failed_load_is_reported_with_its_code_only()
    {
        await using var model = await _backend.OpenAsync(Options);
        _backend.OnLoad = _ => throw new ChatFailureException(EngineMessage.Create(EngineMessageCodes.ChatModelLoadFailed, ("Error", Marker)));
        await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync(Question));
        _backend.OnLoad = _ => throw new IOException($"{Marker}: cannot read models/{Marker}/{Marker}.gguf");
        await Assert.ThrowsAsync<IOException>(() => model.AskAsync(Question));
        _backend.OnLoad = _ => { };
        _backend.HasGpu = true;
        await using var onGpu = await _backend.OpenAsync(Options with { GpuLayers = LlamaCppModelOptions.AllGpuLayers });
        await onGpu.AskAsync(Question);

        Assert.Equal(
            [
                (ModelLoadOutcome.Failed, EngineMessageCodes.ChatModelLoadFailed, false),
                (ModelLoadOutcome.Failed, nameof(IOException), false),
                (ModelLoadOutcome.Loaded, null, true),
            ],
            _sink.Events.OfType<ModelLoadMeasured>().Select(load => (load.Outcome, load.ErrorCode, load.UsesGpu)));
        Assert.Empty(_sink.Findings);
    }
}
