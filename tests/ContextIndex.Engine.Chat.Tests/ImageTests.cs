// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Chat.Tests;

/// <summary>Images with a question: what the model receives, the limits, and that a turn without images is as before.</summary>
public sealed partial class ImageTests
{
    private static readonly ChatModelInfo Vision = new(8000) { SupportsTools = true, SupportsImages = true, ImageTokens = 300 };

    [Fact]
    public async Task A_turn_without_images_gives_the_model_the_same_requests_as_before()
    {
        // The same turn, with search, history and a tool round, for a model without images and one with them.
        async Task<string> TranscriptAsync(ChatModelInfo info)
        {
            var host = new FakeHost();
            var model = new ScriptedChatModel(_ => [ScriptedChatModel.Call("lookup", """{"city":"Bern"}""")], _ => [new ChatModelText("Sunny [D1].")])
            {
                Info = info,
            };
            var conversations = new InMemoryConversationStore();
            await conversations.AppendAsync("c1", new ChatTurn("Earlier?", "Earlier answer."));
            var chat = new ChatOrchestrator(model, host.WithTool(FakeTool.Returns("sunny")) with
            {
                Retriever = new FixedRetriever("Bern is a city."),
                Conversations = conversations,
            });
            await chat.AskAsync(new ChatTurnRequest("Weather in Bern?") { Search = Chat.Scope, ConversationId = "c1" });
            Assert.All(model.Requests.SelectMany(request => request.Messages), message => Assert.Empty(message.Attachments));
            return Boundary().Replace(
                string.Join("\n---\n", model.Requests.Select(request => string.Join("\n", request.Messages.Select(message =>
                    $"{message.Role}|{message.Content}|{string.Join(",", message.ToolCalls.Select(call => call.ToolName + call.Arguments))}|{message.ToolCallId}"))
                    + "|" + request.MaxOutputTokens + "|" + string.Join(",", request.Tools.Select(tool => tool.Name)))),
                "</source-X>");
        }

        var before = await TranscriptAsync(new ChatModelInfo(8000) { SupportsTools = true });
        Assert.Equal(before, await TranscriptAsync(Vision));
        Assert.Contains("Bern is a city.", before, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_images_reach_the_model_with_the_question_in_every_round()
    {
        var host = new FakeHost();
        var model = new ScriptedChatModel(_ => [ScriptedChatModel.Call("lookup", """{"city":"Bern"}""")], _ => [new ChatModelText("A cat.")]) { Info = Vision };
        var conversations = new InMemoryConversationStore();
        await conversations.AppendAsync("c1", new ChatTurn("Earlier?", "Earlier answer."));
        var chat = new ChatOrchestrator(model, host.WithTool(FakeTool.Returns("sunny")) with { Conversations = conversations });
        ChatImage[] images = [ImageFiles.Image("a.png"), ChatImage.FromBytes(ImageFiles.Jpeg(), ChatImage.Jpeg, "b.jpg")];

        var answer = await chat.AskAsync(new ChatTurnRequest("What is in these pictures?") { Attachments = images, ConversationId = "c1" });

        Assert.Equal("A cat.", answer.Text);
        Assert.Equal(2, model.Requests.Count);
        foreach (var request in model.Requests)
        {
            var question = Assert.Single(request.Messages, message => message.Attachments.Count > 0);
            Assert.Equal(ChatRole.User, question.Role);
            Assert.Equal("What is in these pictures?", question.Content);
            Assert.Equal<ChatAttachment>(images, question.Attachments);
        }
        // An earlier turn is text, and so is what the conversation keeps.
        Assert.Equal("Earlier?", model.Requests[0].Messages[1].Content);
        Assert.Empty(model.Requests[0].Messages[1].Attachments);
        Assert.Equal("What is in these pictures?", (await conversations.LoadAsync("c1", 5))[^1].Question);
    }

    [Fact]
    public async Task A_model_that_cannot_read_images_fails_the_turn_before_the_search()
    {
        var retriever = new FixedRetriever("x");
        var model = ScriptedChatModel.Says("never");
        var chat = new ChatOrchestrator(model, new ChatOptions { Retriever = retriever });

        var failure = await Assert.ThrowsAsync<ChatFailureException>(() =>
            chat.AskAsync(new ChatTurnRequest("What is this?") { Attachments = [ImageFiles.Image()], Search = Chat.Scope }));

        Assert.Equal(EngineMessageCodes.ChatImageUnsupported, failure.ErrorCode);
        Assert.Empty(model.Requests);
        Assert.Empty(retriever.Searched);
    }

    [Fact]
    public async Task More_images_than_allowed_fail_the_turn()
    {
        var model = new ScriptedChatModel(_ => [new ChatModelText("x")]) { Info = Vision };
        var chat = new ChatOrchestrator(model, new ChatOptions { Limits = new ChatLimits { MaxImages = 2 } });
        var request = new ChatTurnRequest("Three?") { Attachments = [ImageFiles.Image(), ImageFiles.Image(), ImageFiles.Image()] };

        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => chat.AskAsync(request));

        Assert.Equal(EngineMessageCodes.ChatTooManyImages, failure.ErrorCode);
        Assert.Equal("2", failure.EngineMessage.Args["MaxImages"]);
        Assert.Empty(model.Requests);
        Assert.Equal("x", (await chat.AskAsync(request with { Attachments = request.Attachments.Take(2).ToArray() })).Text);
    }

    [Fact]
    public async Task Every_image_takes_its_tokens_from_the_prompt()
    {
        // Room for the rules, the question and a passage of about 400 tokens, but not for the passage and an image of 1500 tokens as well.
        var passage = new string('x', 1600);
        var info = Vision with { ContextTokens = 3000, ImageTokens = 1500, SupportsTools = false };
        async Task<ChatAnswer> AskAsync(params ChatAttachment[] images) =>
            await new ChatOrchestrator(new ScriptedChatModel(_ => [new ChatModelText("ok")]) { Info = info }, new ChatOptions { Retriever = new FixedRetriever(passage) })
                .AskAsync(new ChatTurnRequest("Q?") { Search = Chat.Scope, Attachments = images });

        Assert.Equal(0, (await AskAsync()).OmittedSources);
        Assert.Equal(1, (await AskAsync(ImageFiles.Image())).OmittedSources);

        var tooMany = await Assert.ThrowsAsync<ChatFailureException>(() => AskAsync(ImageFiles.Image(), ImageFiles.Image()));
        Assert.Equal(EngineMessageCodes.ChatPromptTooLong, tooMany.ErrorCode);
    }

    [Fact]
    public void Missing_attachments_and_wrong_limits_are_refused()
    {
        var chat = new ChatOrchestrator(new ScriptedChatModel { Info = Vision });
        Assert.Throws<ArgumentException>(() => chat.AnswerAsync(new ChatTurnRequest("Q?") { Attachments = null! }));
        Assert.Throws<ArgumentException>(() => chat.AnswerAsync(new ChatTurnRequest("Q?") { Attachments = [null!] }));
        Assert.Throws<ArgumentException>(() => new ChatOrchestrator(ScriptedChatModel.Says(), new ChatOptions { Limits = new ChatLimits { MaxImages = -1 } }));
        // 0: no images, and the turns without work.
        var none = new ChatOrchestrator(ScriptedChatModel.Says(), new ChatOptions { Limits = new ChatLimits { MaxImages = 0 } });
        Assert.NotNull(none);
    }

    [Fact]
    public void The_header_gives_the_format_and_the_size()
    {
        AssertImage(ChatImage.FromBytes(ImageFiles.Png(4, 3), "IMAGE/PNG"), ChatImage.Png, 4, 3);
        AssertImage(ChatImage.FromBytes(ImageFiles.Jpeg(640, 480), ChatImage.Jpeg), ChatImage.Jpeg, 640, 480);
        AssertImage(ChatImage.FromBytes(ImageFiles.Jpeg(30, 20, frame: 0xC2), ChatImage.Jpeg), ChatImage.Jpeg, 30, 20);
        AssertImage(ChatImage.FromBytes(ImageFiles.Gif(10, 20), ChatImage.Gif), ChatImage.Gif, 10, 20);
        AssertImage(ChatImage.FromBytes(ImageFiles.Bmp(7, -5), ChatImage.Bmp), ChatImage.Bmp, 7, 5);
        AssertImage(ChatImage.FromBytes(ImageFiles.Bmp(7, 5), ChatImage.Bmp), ChatImage.Bmp, 7, 5);

        static void AssertImage(ChatImage image, string type, int width, int height)
        {
            // The stored type is the engine's own text.
            Assert.Same(type, image.MediaType);
            Assert.Equal((width, height), (image.Width, image.Height));
        }
    }

    [Fact]
    public void A_file_of_another_type_or_with_a_damaged_header_is_invalid()
    {
        AssertInvalid(ImageFiles.Png(), ChatImage.Jpeg);
        AssertInvalid(ImageFiles.Jpeg(), ChatImage.Png);
        AssertInvalid(ImageFiles.Png(), "image/webp");
        AssertInvalid(ImageFiles.Png(), "image/png; charset=x");
        AssertInvalid([], ChatImage.Png);
        AssertInvalid(ImageFiles.Png(0, 3), ChatImage.Png);
        AssertInvalid(ImageFiles.Png(0x8000_0000, 3), ChatImage.Png);
        AssertInvalid(ImageFiles.Jpeg(0, 480), ChatImage.Jpeg);
        AssertInvalid(ImageFiles.Bmp(7, int.MinValue), ChatImage.Bmp);
        AssertInvalid("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray(), ChatImage.Png);
        // A JPEG whose image data comes before any frame header.
        AssertInvalid([0xFF, 0xD8, 0xFF, 0xDA, 0, 2, 0xFF, 0xD9], ChatImage.Jpeg);

        static void AssertInvalid(byte[] data, string type) =>
            Assert.Equal(EngineMessageCodes.ChatImageInvalid, Assert.Throws<ChatFailureException>(() => ChatImage.FromBytes(data, type)).ErrorCode);
    }

    [Fact]
    public void Every_cut_of_a_file_is_refused_with_a_code()
    {
        foreach (var (file, type) in new[] { (ImageFiles.Png(), ChatImage.Png), (ImageFiles.Jpeg(), ChatImage.Jpeg), (ImageFiles.Gif(), ChatImage.Gif), (ImageFiles.Bmp(), ChatImage.Bmp) })
        {
            for (var length = 0; length < file.Length; length++)
            {
                try
                {
                    ChatImage.FromBytes(file.AsSpan(0, length), type);
                }
                catch (ChatFailureException failure)
                {
                    Assert.Equal(EngineMessageCodes.ChatImageInvalid, failure.ErrorCode);
                }
            }
        }
        // Random bytes after a valid start never throw anything else.
        var random = new Random(7);
        for (var i = 0; i < 2000; i++)
        {
            var bytes = new byte[random.Next(3, 64)];
            random.NextBytes(bytes);
            (bytes[0], bytes[1], bytes[2]) = (0xFF, 0xD8, 0xFF);
            try
            {
                ChatImage.FromBytes(bytes, ChatImage.Jpeg);
            }
            catch (ChatFailureException failure)
            {
                Assert.Contains(failure.ErrorCode, new[] { EngineMessageCodes.ChatImageInvalid, EngineMessageCodes.ChatImageTooLarge });
            }
        }
    }

    [Fact]
    public void Too_many_bytes_or_pixels_are_too_large()
    {
        var limits = new ChatImageLimits { MaxBytes = 40, MaxPixels = 100 };
        Assert.Equal(4, ChatImage.FromBytes(ImageFiles.Png(4, 3), ChatImage.Png, limits: limits).Width);
        var bytes = Assert.Throws<ChatFailureException>(() => ChatImage.FromBytes(ImageFiles.Bmp(), ChatImage.Bmp, limits: limits));
        Assert.Equal(EngineMessageCodes.ChatImageTooLarge, bytes.ErrorCode);
        Assert.Equal(("40", "100"), (bytes.EngineMessage.Args["MaxBytes"], bytes.EngineMessage.Args["MaxPixels"]));
        var pixels = Assert.Throws<ChatFailureException>(() => ChatImage.FromBytes(ImageFiles.Png(11, 10), ChatImage.Png, limits: limits));
        Assert.Equal(EngineMessageCodes.ChatImageTooLarge, pixels.ErrorCode);
        // The default allows an ordinary photo, but not a header that claims billions of pixels.
        Assert.NotNull(ChatImage.FromBytes(ImageFiles.Jpeg(6000, 4000), ChatImage.Jpeg));
        Assert.Throws<ChatFailureException>(() => ChatImage.FromBytes(ImageFiles.Png(65535, 65535), ChatImage.Png));
        Assert.Throws<ArgumentException>(() => ChatImage.FromBytes(ImageFiles.Png(), ChatImage.Png, limits: new ChatImageLimits { MaxBytes = 0 }));
        Assert.Throws<ArgumentException>(() => ChatImage.FromBytes(ImageFiles.Png(), ChatImage.Png, limits: new ChatImageLimits { MaxPixels = 0 }));
    }

    [Fact]
    public async Task A_stream_is_read_up_to_the_limit_and_stays_open()
    {
        var file = ImageFiles.Png();
        var limits = new ChatImageLimits { MaxBytes = file.Length };
        await using var exact = new MemoryStream(file);
        var image = await ChatImage.FromStreamAsync(exact, ChatImage.Png, "x.png", limits, TestContext.Current.CancellationToken);
        Assert.Equal(file, image.Data.ToArray());
        Assert.Equal("x.png", image.Name);
        Assert.True(exact.CanRead);

        // An endless stream is not read to its end.
        await using var endless = new EndlessStream(file);
        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => ChatImage.FromStreamAsync(endless, ChatImage.Png, limits: limits));
        Assert.Equal(EngineMessageCodes.ChatImageTooLarge, failure.ErrorCode);
        Assert.InRange(endless.BytesRead, file.Length + 1, file.Length + 81920);

        // A large one in several reads.
        var large = new byte[300_000];
        file.CopyTo(large, 0);
        await using var stream = new MemoryStream(large);
        Assert.Equal(large.Length, (await ChatImage.FromStreamAsync(stream, ChatImage.Png)).Data.Length);
    }

    [Fact]
    public void The_bytes_are_a_copy_and_the_name_has_rules()
    {
        var file = ImageFiles.Png();
        var image = ChatImage.FromBytes(file, ChatImage.Png, "photo.png");
        file[16] = 0xFF;
        Assert.Equal(4, image.Width);
        Assert.Equal(ImageFiles.Png(), image.Data.ToArray());
        Assert.Null(ChatImage.FromBytes(ImageFiles.Png(), ChatImage.Png).Name);
        Assert.Throws<ArgumentException>(() => ChatImage.FromBytes(ImageFiles.Png(), ChatImage.Png, string.Empty));
        Assert.Throws<ArgumentException>(() => ChatImage.FromBytes(ImageFiles.Png(), ChatImage.Png, "a\nb.png"));
        Assert.Throws<ArgumentException>(() => ChatImage.FromBytes(ImageFiles.Png(), ChatImage.Png, new string('n', ChatAttachment.MaxNameLength + 1)));
        Assert.Equal(new string('n', 255), ChatImage.FromBytes(ImageFiles.Png(), ChatImage.Png, new string('n', 255)).Name);
        Assert.Equal([ChatImage.Png, ChatImage.Jpeg, ChatImage.Gif, ChatImage.Bmp], ChatImage.MediaTypes);
    }

    [GeneratedRegex("</source-[^>]+>")]
    private static partial Regex Boundary();

    /// <summary>Repeats a file without end and counts what was read.</summary>
    private sealed class EndlessStream(byte[] start) : Stream
    {
        public int BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            for (var i = 0; i < count; i++)
            {
                buffer[offset + i] = start[(BytesRead + i) % start.Length];
            }
            BytesRead += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
