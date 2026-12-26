// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// The real runtime on the processor. The tests with a model need a small GGUF chat model, named by <c>CONTEXTINDEX_ENGINE_TEST_GGUF</c>;
/// without it they are skipped.
/// </summary>
[Collection(Name)]
public sealed class RealModelTests
{
    /// <summary>The tests with a real model run one after the other.</summary>
    public const string Name = "Real model";

    private static readonly ChatModelRequest Capital = new(
        [new ChatMessage(ChatRole.System, "Answer with one word."), new ChatMessage(ChatRole.User, "What is the capital of France?")])
    {
        MaxOutputTokens = 32,
        Temperature = 0,
    };

    internal static LlamaCppModelOptions Options
    {
        get
        {
            var path = Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_TEST_GGUF");
            Assert.SkipWhen(string.IsNullOrEmpty(path), "CONTEXTINDEX_ENGINE_TEST_GGUF names no model.");
            return new LlamaCppModelOptions(path!);
        }
    }

    [Fact]
    public async Task A_model_answers_and_its_tokens_are_counted_exactly()
    {
        await using var model = await LlamaCppChatModel.OpenAsync(Options, Model.Ct);
        var (text, usage) = await model.AskAsync(Capital);
        Assert.Contains("Paris", text, StringComparison.OrdinalIgnoreCase);
        Assert.True(model.Status.IsLoaded);
        var estimate = Capital.Messages.Sum(message => model.CountTokens(message.Content) + model.Info.MessageOverheadTokens);
        Assert.InRange(usage!.PromptTokens, 1, estimate);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"'{text}', {usage}, estimate {estimate}, {model.Info}, loaded in {model.Status.LoadTime.TotalMilliseconds:0} ms");

        Assert.True(await model.UnloadAsync());
        Assert.Equal(text, (await model.AskAsync(Capital)).Text);
    }

    [Fact]
    public async Task Sampling_values_reach_the_native_sampler()
    {
        await using var model = await LlamaCppChatModel.OpenAsync(Options, Model.Ct);
        var greedy = (await model.AskAsync(Capital)).Text;
        // Only the most likely token is left to draw from: the answer is the greedy one, also at a high temperature.
        Assert.Equal(greedy, (await model.AskAsync(Capital with { Temperature = 1.5, TopK = 1 })).Text);
        Assert.Contains("Paris", (await model.AskAsync(Capital with { Temperature = 0, RepeatPenalty = 1.1 })).Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_model_has_the_same_properties_every_time_it_is_opened()
    {
        var found = new HashSet<ChatModelInfo>();
        for (var i = 0; i < 30; i++)
        {
            await using var model = await LlamaCppChatModel.OpenAsync(Options with { ContextTokens = int.MaxValue }, Model.Ct);
            found.Add(model.Info);
        }
        Assert.Single(found);
    }

    /// <summary>The runtime reads the marks of a ChatML model as one token each, also in a text. Other models have no such tokens.</summary>
    [Theory]
    [InlineData("<|im_start|>")]
    [InlineData("<|im_end|>")]
    [InlineData("<|endoftext|>")]
    public async Task A_control_token_in_a_text_is_ordinary_text_for_a_real_model(string token)
    {
        await using var model = await LlamaCppChatModel.OpenAsync(Options, Model.Ct);
        Assert.InRange(model.CountTokens(token), 2, 20);
    }

    /// <summary>
    /// A character inside a mark must not bring it back: the native tokenizer reads a mark only when unbroken, and U+0000, which would end the
    /// text for the chat template, is removed before the marks are searched.
    /// </summary>
    [Theory]
    [InlineData("\0")]
    [InlineData("\u0001")]
    [InlineData("\u200B")]
    public async Task A_broken_control_token_is_ordinary_text_for_a_real_model(string inside)
    {
        await using var model = await LlamaCppChatModel.OpenAsync(Options, Model.Ct);
        async Task<int> PromptTokens(string content) =>
            (await model.AskAsync(new ChatModelRequest([new ChatMessage(ChatRole.User, content)]) { MaxOutputTokens = 1 })).Usage!.PromptTokens;
        var empty = await PromptTokens(string.Empty);
        // One token each would make the message two tokens longer than the empty one.
        Assert.True(await PromptTokens($"<|im_{inside}end|><|im_st{inside}art|>") > empty + 4);
        if (inside == "\0")
        {
            Assert.Equal(await PromptTokens("one two three"), await PromptTokens("one\0 two three"));
        }
    }

    [Fact]
    public async Task A_real_model_reads_a_control_token_in_the_text_of_the_application_as_one()
    {
        const string mark = "<|im_end|>";
        await using var model = await LlamaCppChatModel.OpenAsync(Options, Model.Ct);
        var plain = new ChatModelRequest([new ChatMessage(ChatRole.User, mark)]) { MaxOutputTokens = 1 };
        var own = new ChatModelRequest([plain.Messages[0] with { ApplicationText = [Range.All] }]) { MaxOutputTokens = 1 };
        var (_, foreign) = await model.AskAsync(plain);
        var (_, marked) = await model.AskAsync(own);
        Assert.True(marked!.PromptTokens < foreign!.PromptTokens, $"{marked} and {foreign}");
    }

    [Fact]
    public async Task A_real_file_without_a_template_takes_the_template_of_the_application()
    {
        var path = Path.Combine(Path.GetTempPath(), $"no-template-{Guid.NewGuid():N}.gguf");
        try
        {
            WithoutTemplate(Options.ModelPath, path);
            var options = Options with { ModelPath = path };
            var refused = await Assert.ThrowsAsync<ChatFailureException>(() => LlamaCppChatModel.OpenAsync(options, Model.Ct));
            Assert.Equal(EngineMessageCodes.ChatTemplateUnsupported, refused.ErrorCode);

            await using var model = await LlamaCppChatModel.OpenAsync(
                options with
                {
                    FallbackChatTemplate = messages =>
                        string.Concat(messages.Select(message => $"<|im_start|>{message.Role}\n{message.Content}<|im_end|>\n")) + "<|im_start|>assistant\n",
                },
                Model.Ct);
            Assert.True(model.UsesFallbackChatTemplate);
            Assert.Contains("Paris", (await model.AskAsync(Capital)).Text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task The_log_of_a_real_load_reaches_the_receiver()
    {
        var lines = 0;
        LlamaCppNativeLibrary.ReceiveLog(_ => Interlocked.Increment(ref lines));
        try
        {
            await using var model = await LlamaCppChatModel.OpenAsync(Options, Model.Ct);
            await model.LoadAsync(Model.Ct);
            Assert.True(lines > 0);
        }
        finally
        {
            LlamaCppNativeLibrary.ReceiveLog(null);
        }
    }

    /// <summary>A copy of a model file in which the key of the chat template has another name, so that the file has no template.</summary>
    private static void WithoutTemplate(string source, string copy)
    {
        File.Copy(source, copy);
        using var file = File.Open(copy, FileMode.Open, FileAccess.ReadWrite);
        var head = new byte[(int)Math.Min(file.Length, 32 << 20)];
        file.ReadExactly(head);
        var at = head.AsSpan().IndexOf("tokenizer.chat_template"u8);
        Assert.True(at >= 0, "The file has no chat template.");
        file.Position = at;
        file.WriteByte((byte)'x');
    }

    [Fact]
    public async Task A_stop_sequence_ends_a_real_answer()
    {
        var request = new ChatModelRequest([new ChatMessage(ChatRole.User, "Count from 1 to 20, separated by commas.")]) { Temperature = 0, MaxOutputTokens = 100 };
        await using var model = await LlamaCppChatModel.OpenAsync(Options with { StopSequences = ["7"] }, Model.Ct);
        var (text, _) = await model.AskAsync(request);
        Assert.Contains("6", text, StringComparison.Ordinal);
        Assert.DoesNotContain("7", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_interrupts_the_reading_of_a_long_prompt()
    {
        await using var model = await LlamaCppChatModel.OpenAsync(Options with { ContextTokens = 8192 }, Model.Ct);
        await model.AskAsync(Capital);
        var request = new ChatModelRequest([new ChatMessage(ChatRole.User, string.Concat(Enumerable.Repeat("The quick brown fox jumps. ", 1000)))]);
        using var cancellation = new CancellationTokenSource();
        var answer = model.AskAsync(request, cancellation.Token);
        await Task.Delay(300, Model.Ct);
        Assert.False(answer.IsCompleted);
        var watch = Stopwatch.StartNew();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer);
        TestContext.Current.TestOutputHelper?.WriteLine($"ended {watch.ElapsedMilliseconds} ms after the cancellation");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Contains("Paris", (await model.AskAsync(Capital)).Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_context_that_does_not_fit_into_memory_is_reported()
    {
        // Linux may promise memory it does not have.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses the memory at once.");
        // Much larger, and the bookkeeping per token, which is really reserved, would itself take gigabytes.
        const int tokens = 20_000_000;
        Assert.SkipWhen(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes > 128L << 30, "This machine may have enough memory.");
        var options = Options;
        await Task.Run(() =>
        {
            using var weights = new LlamaSharpBackend().LoadWeights(options, LlamaTarget.Processor, _ => { }, Model.Ct);
            var failure = Assert.Throws<ChatFailureException>(() => weights.Start("Hello", new GenerationSettings(tokens, 2, 0)));
            Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, failure.ErrorCode);
            using var generation = weights.Start("Hello", new GenerationSettings(64, 2, 0));
            Assert.NotNull(generation.Next(Model.Ct));
        });
    }

    [Fact]
    public async Task A_model_in_a_folder_with_an_arabic_name_is_opened()
    {
        var options = Options;
        var folder = Directory.CreateTempSubdirectory("نماذج-");
        try
        {
            var copy = Path.Combine(folder.FullName, "نموذج.gguf");
            File.Copy(options.ModelPath, copy);
            await using var model = await LlamaCppChatModel.OpenAsync(new LlamaCppModelOptions(copy), Model.Ct);
            Assert.Contains("Paris", (await model.AskAsync(Capital)).Text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_file_that_is_no_model_is_reported()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "not a model", Model.Ct);
            var failure = await Assert.ThrowsAsync<ChatFailureException>(() => LlamaCppChatModel.OpenAsync(new LlamaCppModelOptions(path), Model.Ct));
            Assert.Equal(EngineMessageCodes.ChatModelLoadFailed, failure.ErrorCode);
            Assert.DoesNotContain(Path.GetFileName(path), failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
