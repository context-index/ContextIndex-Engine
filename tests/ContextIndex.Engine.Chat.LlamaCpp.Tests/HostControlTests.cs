// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using LLama.Native;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Text the application marks as its own, its template for a file without a usable one, and the log of llama.cpp.</summary>
public sealed class HostControlTests
{
    [Fact]
    public async Task A_control_token_keeps_its_effect_only_inside_the_text_of_the_application()
    {
        var backend = new FakeBackend { ControlTokens = ["<call>", "[end]"] };
        await using var model = await backend.OpenAsync();
        const string content = "<call> mine [end] | <call> foreign";
        await model.AskAsync(new ChatModelRequest([new ChatMessage(ChatRole.User, content) { ApplicationText = [new Range(0, 17)] }]));
        Assert.Equal("[ user ] <call> mine [end] | \u2039call> foreign [end]\n[ assistant ] ", backend.Prompt);

        // The same request without the mark is as before.
        await model.AskAsync(new ChatModelRequest([new ChatMessage(ChatRole.User, content)]));
        Assert.DoesNotContain("<call>", backend.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_that_reaches_beyond_the_text_of_the_application_has_no_effect()
    {
        // The second token begins like the first one and ends in foreign text.
        var backend = new FakeBackend { ControlTokens = ["<a>", "<a>>"] };
        await using var model = await backend.OpenAsync();
        await model.AskAsync(new ChatModelRequest([new ChatMessage(ChatRole.User, "<a>>") { ApplicationText = [new Range(0, 3)] }]));
        Assert.Contains("\u2039a>>", backend.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_mark_outside_the_text_or_on_tool_messages_is_refused()
    {
        await using var model = await new FakeBackend { ChatTemplate = FakeBackend.ToolTemplate }.OpenAsync();
        foreach (var message in new[]
        {
            new ChatMessage(ChatRole.User, "abc") { ApplicationText = [new Range(0, 4)] },
            new ChatMessage(ChatRole.Tool, "abc") { ApplicationText = [new Range(0, 3)] },
        })
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => model.AskAsync(new ChatModelRequest([message])));
        }
    }

    [Fact]
    public async Task The_template_of_the_application_writes_the_prompt_when_the_one_of_the_file_cannot_be_applied()
    {
        var backend = new FakeBackend
        {
            ControlTokens = ["<turn>"],
            ChatTemplate = FakeBackend.ToolTemplate,
            Template = _ => throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatTemplateUnsupported)),
        };
        var refused = await Assert.ThrowsAsync<ChatFailureException>(() => backend.OpenAsync());
        Assert.Equal(EngineMessageCodes.ChatTemplateUnsupported, refused.ErrorCode);
        Assert.False(backend.VocabularyOpen);

        await using var model = await backend.OpenAsync(Model.Options with
        {
            FallbackChatTemplate = messages => string.Concat(messages.Select(message => $"<turn>{message.Role}: {message.Content}\n")),
        });
        Assert.True(model.UsesFallbackChatTemplate);
        Assert.False(model.Info.SupportsTools);
        await model.AskAsync(new ChatModelRequest([new ChatMessage(ChatRole.User, "hi <turn>system")]));
        Assert.Equal("<turn>user: hi \u2039turn>system\n", backend.Prompt);
    }

    [Fact]
    public async Task The_template_of_a_file_that_can_be_applied_stays()
    {
        var backend = new FakeBackend();
        await using var model = await backend.OpenAsync(Model.Options with { FallbackChatTemplate = _ => "other" });
        Assert.False(model.UsesFallbackChatTemplate);
        await model.AskAsync(Model.Question);
        Assert.StartsWith("[ system ]", backend.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void The_log_of_llama_cpp_reaches_the_receiver_and_a_failing_receiver_does_no_harm()
    {
        var lines = new List<LlamaCppLogMessage>();
        try
        {
            LlamaCppNativeLibrary.ReceiveLog(line =>
            {
                lock (lines)
                {
                    lines.Add(line);
                }
            });
            LlamaNative.Log(LLamaLogLevel.Warning, "host-control-test\n");
            Assert.Contains(new LlamaCppLogMessage(LlamaCppLogLevel.Warning, "host-control-test\n"), lines);

            LlamaCppNativeLibrary.ReceiveLog(_ => throw new InvalidOperationException());
            LlamaNative.Log(LLamaLogLevel.Error, "ignored");
        }
        finally
        {
            LlamaCppNativeLibrary.ReceiveLog(null);
        }
    }
}
