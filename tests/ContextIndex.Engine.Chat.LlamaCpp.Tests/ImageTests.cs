// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Images for a vision model: the projector, the prompt, the counts and the failures, without native code.</summary>
public sealed class ImageTests
{
    private static readonly LlamaCppModelOptions Vision = Model.Options with { ProjectorPath = "mmproj.gguf" };

    private static ChatImage Image() => ChatImage.FromBytes(Png.Solid(2, 255, 0, 0), ChatImage.Png);

    private static ChatModelRequest Ask(string text, params ChatImage[] images) =>
        new([new ChatMessage(ChatRole.System, "Be brief."), new ChatMessage(ChatRole.User, text) { Attachments = images }]);

    [Fact]
    public async Task Only_a_model_with_a_projector_reads_images()
    {
        await using var text = await new FakeBackend().OpenAsync();
        Assert.Equal((false, 0), (text.Info.SupportsImages, text.Info.ImageTokens));
        await using var vision = await new FakeBackend().OpenAsync(Vision);
        Assert.Equal((true, 1024), (vision.Info.SupportsImages, vision.Info.ImageTokens));
        await using var small = await new FakeBackend().OpenAsync(Vision with { ImageTokens = 300 });
        Assert.Equal(300, small.Info.ImageTokens);
    }

    [Fact]
    public async Task The_reply_languages_come_from_the_options()
    {
        await using var any = await new FakeBackend().OpenAsync();
        Assert.Null(any.Info.SupportedReplyLanguages);
        await using var some = await new FakeBackend().OpenAsync(Model.Options with { SupportedReplyLanguages = ["de", "ar"] });
        Assert.Equal(["de", "ar"], some.Info.SupportedReplyLanguages!);
        await Assert.ThrowsAsync<ArgumentException>(() => new FakeBackend().OpenAsync(Model.Options with { SupportedReplyLanguages = ["German"] }));
        await Assert.ThrowsAsync<ArgumentException>(() => new FakeBackend().OpenAsync(Model.Options with { SupportedReplyLanguages = ["de", "de"] }));
    }

    [Fact]
    public async Task The_projector_path_has_rules_and_is_not_opened_with_the_model()
    {
        var backend = new FakeBackend();
        await Assert.ThrowsAsync<ArgumentException>(() => backend.OpenAsync(Vision with { ProjectorPath = string.Empty }));
        await Assert.ThrowsAsync<ArgumentException>(() => backend.OpenAsync(Vision with { ProjectorPath = "  " }));
        await Assert.ThrowsAsync<ArgumentException>(() => backend.OpenAsync(Vision with { ProjectorPath = "model.gguf" }));
        await Assert.ThrowsAsync<ArgumentException>(() => backend.OpenAsync(Vision with { ProjectorPath = Path.GetFullPath("model.gguf") }));
        if (!OperatingSystem.IsLinux())
        {
            await Assert.ThrowsAsync<ArgumentException>(() => backend.OpenAsync(Vision with { ProjectorPath = "MODEL.gguf" }));
        }
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => backend.OpenAsync(Vision with { ImageTokens = 0 }));

        await using var model = await backend.OpenAsync(Vision);
        Assert.Equal((0, 0), (backend.Loads, backend.ProjectorLoads));
    }

    [Fact]
    public async Task The_projector_is_loaded_by_the_first_image_and_released_with_the_weights()
    {
        var backend = new FakeBackend();
        await using var model = await backend.OpenAsync(Vision);

        await model.AskAsync();
        Assert.Equal((1, 0), (backend.Loads, backend.ProjectorLoads));
        await model.AskAsync(Ask("What is this?", Image()));
        await model.AskAsync(Ask("And this?", Image()));
        Assert.Equal((1, 1, 1), (backend.Loads, backend.ProjectorLoads, backend.LiveProjectors));

        Assert.True(await model.UnloadAsync(Model.Ct));
        Assert.Equal((0, 0), (backend.LiveWeights, backend.LiveProjectors));
        await model.AskAsync();
        Assert.Equal((2, 1), (backend.Loads, backend.ProjectorLoads));
        await model.AskAsync(Ask("Again?", Image()));
        Assert.Equal((2, 2), (backend.Loads, backend.ProjectorLoads));
    }

    [Fact]
    public async Task The_application_is_asked_before_the_projector_is_loaded_as_before_the_weights()
    {
        var backend = new FakeBackend();
        var loadsBefore = new List<(int Weights, int Projectors)>();
        await using var model = await backend.OpenAsync(Vision with
        {
            BeforeLoad = async _ =>
            {
                // The load waits for the end of the check, not only for its beginning.
                await Task.Yield();
                loadsBefore.Add((backend.Loads, backend.ProjectorLoads));
            },
        });

        await model.AskAsync();
        Assert.Equal([(0, 0)], loadsBefore);
        await model.AskAsync(Ask("What is this?", Image()));
        await model.AskAsync(Ask("And this?", Image()));
        Assert.Equal([(0, 0), (1, 0)], loadsBefore);

        Assert.True(await model.UnloadAsync(Model.Ct));
        await model.AskAsync(Ask("Again?", Image()));
        Assert.Equal([(0, 0), (1, 0), (1, 1), (2, 1)], loadsBefore);
        Assert.Equal((2, 2), (backend.Loads, backend.ProjectorLoads));
    }

    [Fact]
    public async Task A_refused_projector_is_not_loaded_and_the_weights_stay_usable_for_text()
    {
        var backend = new FakeBackend { HasGpu = true };
        var refuse = false;
        await using var model = await backend.OpenAsync(Vision with
        {
            GpuLayers = LlamaCppModelOptions.AllGpuLayers,
            // A failure that would be one of the device if it came from the runtime.
            BeforeLoad = _ => refuse ? throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelLoadFailed)) : ValueTask.CompletedTask,
        });
        await model.LoadAsync(Model.Ct);
        refuse = true;

        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync(Ask("What is this?", Image())));

        Assert.Equal(EngineMessageCodes.ChatModelLoadFailed, failure.ErrorCode);
        Assert.Equal((1, 0), (backend.Loads, backend.ProjectorLoads));
        Assert.Equal((true, true, null), (model.Status.IsLoaded, model.Status.UsesGpu, model.Status.Warning));
        Assert.Equal("Hello world", (await model.AskAsync()).Text);
        refuse = false;
        Assert.Equal("Hello world", (await model.AskAsync(Ask("What is this?", Image()))).Text);
        Assert.Equal((1, 1), (backend.Loads, backend.ProjectorLoads));
    }

    [Fact]
    public async Task Answers_with_images_at_the_same_time_share_one_check_and_one_load_and_text_goes_on_meanwhile()
    {
        var backend = new FakeBackend();
        var asked = 0;
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var begun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var model = await backend.OpenAsync(Vision with
        {
            MaxParallelGenerations = 4,
            BeforeLoad = _ =>
            {
                if (Interlocked.Increment(ref asked) == 1)
                {
                    return ValueTask.CompletedTask;
                }
                begun.TrySetResult();
                return new ValueTask(checking.Task);
            },
        });
        await model.LoadAsync(Model.Ct);

        var answers = Enumerable.Range(0, 3).Select(_ => model.AskAsync(Ask("What is this?", Image()))).ToArray();
        await begun.Task.WaitAsync(TimeSpan.FromSeconds(30), Model.Ct);
        Assert.Equal("Hello world", (await model.AskAsync().WaitAsync(TimeSpan.FromSeconds(30), Model.Ct)).Text);
        Assert.Equal(0, backend.ProjectorLoads);
        Assert.All(answers, answer => Assert.False(answer.IsCompleted));

        checking.SetResult();
        await Task.WhenAll(answers).WaitAsync(TimeSpan.FromSeconds(30), Model.Ct);
        Assert.Equal((2, 1), (asked, backend.ProjectorLoads));
    }

    [Fact]
    public async Task Disposing_the_model_ends_the_check_before_the_projector()
    {
        var backend = new FakeBackend();
        var begun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = await backend.OpenAsync(Vision with
        {
            BeforeLoad = token =>
            {
                if (backend.Loads == 0)
                {
                    return ValueTask.CompletedTask;
                }
                begun.TrySetResult();
                return new ValueTask(Task.Delay(Timeout.Infinite, token));
            },
        });
        var answer = model.AskAsync(Ask("What is this?", Image()));
        await begun.Task.WaitAsync(TimeSpan.FromSeconds(30), Model.Ct);

        await model.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), Model.Ct);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => answer);
        Assert.Equal((0, 0), (backend.ProjectorLoads, backend.LiveWeights));
    }

    [Fact]
    public async Task A_prompt_without_images_is_the_same_with_a_projector()
    {
        var plain = new FakeBackend();
        var vision = new FakeBackend();
        await using var withoutProjector = await plain.OpenAsync();
        await using var withProjector = await vision.OpenAsync(Vision);
        var request = Ask("Is <__media__> a mark?");

        var expected = await withoutProjector.AskAsync(request);
        Assert.Equal(expected, await withProjector.AskAsync(request));
        Assert.Equal(plain.Prompt, vision.Prompt);
        Assert.Contains("Is <__media__> a mark?", vision.Prompt, StringComparison.Ordinal);
        Assert.Equal(0, vision.ProjectorLoads);
    }

    [Fact]
    public async Task Every_image_is_marked_in_its_message_and_marks_in_texts_have_no_effect()
    {
        var backend = new FakeBackend();
        await using var model = await backend.OpenAsync(Vision);
        ChatImage[] images = [Image(), Image(), Image()];
        var request = new ChatModelRequest(
        [
            new ChatMessage(ChatRole.System, "Be brief <__media__>."),
            new ChatMessage(ChatRole.User, "first <__media__>") { Attachments = [images[0]] },
            new ChatMessage(ChatRole.Assistant, "ok"),
            new ChatMessage(ChatRole.User, "second") { Attachments = [images[1], images[2]] },
        ]);

        var (_, usage) = await model.AskAsync(request);

        Assert.Equal(
            "[ system ] Be brief ‹__media__>. [end]\n[ user ] <__media__>\nfirst ‹__media__> [end]\n[ assistant ] ok [end]\n"
            + "[ user ] <__media__>\n<__media__>\nsecond [end]\n[ assistant ] ",
            backend.Prompt);
        Assert.Equal<ChatImage>(images, Assert.Single(backend.PreparedImages));
        // The fake counts a token per word, the marks included, and 50 per image.
        var words = backend.Prompt!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.Equal(words + 1 + (3 * 50), usage!.PromptTokens);
        Assert.Equal(usage.PromptTokens + 1024, backend.Settings!.ContextTokens);
    }

    [Fact]
    public async Task Images_that_do_not_fit_fail_before_the_generation()
    {
        var backend = new FakeBackend { TokensPerImage = 100 };
        await using var model = await backend.OpenAsync(Vision with { ContextTokens = 64 });

        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync(Ask("What is this?", Image())));

        Assert.Equal(EngineMessageCodes.ChatPromptTooLong, failure.ErrorCode);
        Assert.Empty(backend.Prompts);
        Assert.Equal("Hello world", (await model.AskAsync()).Text);
    }

    [Theory]
    [InlineData(EngineMessageCodes.ChatImageUnsupported, false)]
    [InlineData(EngineMessageCodes.ChatImageInvalid, false)]
    [InlineData(EngineMessageCodes.ChatProjectorLoadFailed, true)]
    [InlineData(EngineMessageCodes.ChatProjectorNotFound, true)]
    public async Task An_image_the_model_cannot_take_is_no_failure_of_the_model_or_its_device(string code, bool whileLoading)
    {
        var failing = true;
        void Fail()
        {
            if (failing)
            {
                throw new ChatFailureException(new EngineMessage(code));
            }
        }
        var backend = new FakeBackend { HasGpu = true };
        if (whileLoading)
        {
            backend.OnProjectorLoad = Fail;
        }
        else
        {
            backend.OnPrepare = _ => Fail();
        }
        await using var model = await backend.OpenAsync(Vision with { GpuLayers = LlamaCppModelOptions.AllGpuLayers });

        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync(Ask("What is this?", Image())));

        Assert.Equal(code, failure.ErrorCode);
        Assert.Equal((true, true, null), (model.Status.IsLoaded, model.Status.UsesGpu, model.Status.Warning));
        Assert.Equal("Hello world", (await model.AskAsync()).Text);
        failing = false;
        Assert.Equal("Hello world", (await model.AskAsync(Ask("What is this?", Image()))).Text);
        Assert.Equal(1, backend.Loads);
        Assert.Equal(0, backend.LiveGenerations);
    }

    [Fact]
    public async Task Images_are_refused_where_they_cannot_go()
    {
        await using var text = await new FakeBackend().OpenAsync();
        Assert.Throws<ArgumentException>(() => text.GenerateAsync(Ask("What is this?", Image())));

        await using var vision = await new FakeBackend().OpenAsync(Vision);
        Assert.Throws<ArgumentException>(() => vision.GenerateAsync(
            new ChatModelRequest([new ChatMessage(ChatRole.System, "Rules") { Attachments = [Image()] }, new ChatMessage(ChatRole.User, "Q")])));
        Assert.Throws<ArgumentException>(() => vision.GenerateAsync(new ChatModelRequest([new ChatMessage(ChatRole.User, "Q") { Attachments = null! }])));
        Assert.Throws<ArgumentException>(() => vision.GenerateAsync(new ChatModelRequest([new ChatMessage(ChatRole.User, "Q") { Attachments = [null!] }])));
    }

    [Fact]
    public void A_projector_file_is_checked_before_llama_cpp_sees_it()
    {
        var folder = Directory.CreateTempSubdirectory("projector-").FullName;
        try
        {
            AssertFails(EngineMessageCodes.ChatProjectorNotFound, null, Path.Combine(folder, "missing.gguf"));
            AssertFails(EngineMessageCodes.ChatProjectorLoadFailed, "it is no GGUF file", Write("garbage.gguf", "not a model"u8.ToArray()));
            AssertFails(EngineMessageCodes.ChatProjectorLoadFailed, "it is no image projector", Write("llama.gguf", Gguf("llama")));
            AssertFails(EngineMessageCodes.ChatProjectorLoadFailed, "it is no image projector", Write("none.gguf", Gguf(null)));
            AssertFails(EngineMessageCodes.ChatProjectorLoadFailed, null, Write("cut.gguf", Gguf("clip")[..^3]));
            ProjectorFile.Check(Write("clip.gguf", Gguf("clip")), Model.Ct);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        string Write(string name, byte[] bytes)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        static void AssertFails(string code, string? error, string path)
        {
            var failure = Assert.Throws<ChatFailureException>(() => ProjectorFile.Check(path, Model.Ct));
            Assert.Equal(code, failure.ErrorCode);
            if (error is not null)
            {
                Assert.Equal(error, failure.EngineMessage.Args["Error"]);
            }
        }
    }

    [Fact]
    public void LLamaSharp_still_has_what_the_projector_needs() => Assert.NotNull(LlamaSharpProjector.WeightsConstructor);

    /// <summary>A GGUF header with an architecture and the values of a projector, without tensors.</summary>
    private static byte[] Gguf(string? architecture)
    {
        static byte[] Text(string text) => [.. BitConverter.GetBytes((ulong)Encoding.UTF8.GetByteCount(text)), .. Encoding.UTF8.GetBytes(text)];
        static byte[] Value(string name, string value) => [.. Text(name), .. BitConverter.GetBytes(8), .. Text(value)];
        byte[][] values = architecture is null
            ? [Value("clip.projector_type", "idefics3")]
            : [Value("general.architecture", architecture), Value("clip.projector_type", "idefics3")];
        return [.. "GGUF"u8, .. BitConverter.GetBytes(3), .. BitConverter.GetBytes(0UL), .. BitConverter.GetBytes((ulong)values.Length), .. values.SelectMany(bytes => bytes)];
    }
}
