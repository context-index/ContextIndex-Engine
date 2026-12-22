// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.IO.Compression;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// A real vision model on the processor. The tests need a small GGUF vision model and its projector, named by
/// <c>CONTEXTINDEX_ENGINE_TEST_VISION_GGUF</c> and <c>CONTEXTINDEX_ENGINE_TEST_VISION_MMPROJ</c> (for example SmolVLM-256M-Instruct with its
/// <c>mmproj</c> file, Q8_0); without them they are skipped.
/// </summary>
[Collection(RealModelTests.Name)]
public sealed class RealVisionTests
{
    private static LlamaCppModelOptions Options
    {
        get
        {
            var model = Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_TEST_VISION_GGUF");
            var projector = Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_TEST_VISION_MMPROJ");
            Assert.SkipWhen(string.IsNullOrEmpty(model) || string.IsNullOrEmpty(projector), "No vision model and projector are named.");
            return new LlamaCppModelOptions(model!) { ProjectorPath = projector };
        }
    }

    private static ChatModelRequest Ask(string question, params ChatImage[] images) =>
        new([new ChatMessage(ChatRole.User, question) { Attachments = images }]) { MaxOutputTokens = 24, Temperature = 0 };

    [Fact]
    public async Task A_vision_model_reads_an_image_and_still_answers_text()
    {
        await using var model = await LlamaCppChatModel.OpenAsync(Options, Model.Ct);
        Assert.True(model.Info.SupportsImages);
        const string Question = "What is the dominant color of this picture?";
        var red = ChatImage.FromBytes(Png.Solid(256, 255, 0, 0), ChatImage.Png, "red.png");
        var blue = ChatImage.FromBytes(Png.Solid(256, 0, 0, 255), ChatImage.Png, "blue.png");

        var (text, usage) = await model.AskAsync(Ask(Question, red));
        var (other, _) = await model.AskAsync(Ask(Question, blue));
        var (plain, plainUsage) = await model.AskAsync(Ask(Question));
        var (capital, _) = await model.AskAsync(Ask("What is the capital of France?"));

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"'{text}', {usage}; blue '{other}'; without the image '{plain}', {plainUsage}; '{capital}'; {model.Status}");
        Assert.Contains("red", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("blue", other, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Paris", capital, StringComparison.Ordinal);
        Assert.True(usage!.PromptTokens > plainUsage!.PromptTokens + 10, "The image adds tokens to the prompt.");
        Assert.InRange(usage.PromptTokens - plainUsage.PromptTokens, 1, model.Info.ImageTokens);
        Assert.True(model.Status.IsLoaded);
    }

    [Fact]
    public async Task An_image_the_decoder_cannot_read_is_an_image_failure()
    {
        await using var model = await LlamaCppChatModel.OpenAsync(Options, Model.Ct);
        // A valid header with damaged pixel data.
        var damaged = Png.Solid(16, 0, 0, 255);
        damaged.AsSpan(41, 20).Fill(0xAB);
        var image = ChatImage.FromBytes(damaged, ChatImage.Png);

        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync(Ask("What is this?", image)));

        Assert.Equal(EngineMessageCodes.ChatImageInvalid, failure.ErrorCode);
        Assert.True(model.Status.IsLoaded);
        Assert.NotEmpty((await model.AskAsync(Ask("Say hello."))).Text);
    }
}

/// <summary>Writes PNG files of one color.</summary>
internal static class Png
{
    private static readonly uint[] Crc = [.. Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++)
        {
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return c;
    })];

    public static byte[] Solid(int size, byte red, byte green, byte blue)
    {
        var rows = new byte[size * ((size * 3) + 1)];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var at = (y * ((size * 3) + 1)) + 1 + (x * 3);
                (rows[at], rows[at + 1], rows[at + 2]) = (red, green, blue);
            }
        }
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(rows);
        }
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, size);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), size);
        (header[8], header[9]) = (8, 2);
        using var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(file, "IHDR"u8, header);
        Chunk(file, "IDAT"u8, compressed.ToArray());
        Chunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    private static void Chunk(Stream file, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        file.Write(type);
        file.Write(data);
        var crc = 0xFFFFFFFFu;
        foreach (var b in (byte[])[.. type, .. data])
        {
            crc = Crc[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }
        BinaryPrimitives.WriteUInt32BigEndian(number, crc ^ 0xFFFFFFFF);
        file.Write(number);
    }
}
