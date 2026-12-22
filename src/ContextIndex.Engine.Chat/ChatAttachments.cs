// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;

namespace ContextIndex.Engine.Chat;

/// <summary>A file attached to a message for the model. The engine's only kind is <see cref="ChatImage"/>.</summary>
public abstract class ChatAttachment
{
    /// <summary>The longest <see cref="Name"/> in UTF-16 code units.</summary>
    public const int MaxNameLength = 255;

    private protected ChatAttachment(string? name)
    {
        if (name is not null && (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl)))
        {
            throw new ArgumentException("The name has 1 to 255 characters and no control characters.", nameof(name));
        }
        Name = name;
    }

    /// <summary>The name the host gave, for example the file name; null: none. It is for the host's records only and never reaches the prompt.</summary>
    public string? Name { get; }
}

/// <summary>The limits of one <see cref="ChatImage"/>.</summary>
public sealed record ChatImageLimits
{
    /// <summary>The default of <see cref="MaxBytes"/>: 20 MiB.</summary>
    public const int DefaultMaxBytes = 20 * 1024 * 1024;

    /// <summary>The default of <see cref="MaxPixels"/>: 50 million.</summary>
    public const long DefaultMaxPixels = 50_000_000;

    /// <summary>The most bytes of the file.</summary>
    public int MaxBytes { get; init; } = DefaultMaxBytes;

    /// <summary>The most pixels, width times height, as the file's header states them; the decoder of the model needs memory for each.</summary>
    public long MaxPixels { get; init; } = DefaultMaxPixels;

    internal void Validate()
    {
        if (MaxBytes <= 0 || MaxPixels <= 0)
        {
            throw new ArgumentException("A limit of images is out of range.");
        }
    }
}

/// <summary>
/// An image for a model with <see cref="ChatModelInfo.SupportsImages"/>: a PNG, JPEG, GIF or BMP file in memory. Creating it checks the media
/// type against the start of the file and the size the header states, before any model sees the bytes. Its bytes are a copy, so the caller's
/// buffer can change afterwards.
/// </summary>
public sealed class ChatImage : ChatAttachment
{
    /// <summary>The media type of PNG.</summary>
    public const string Png = "image/png";

    /// <summary>The media type of JPEG.</summary>
    public const string Jpeg = "image/jpeg";

    /// <summary>The media type of GIF; a model sees its first frame.</summary>
    public const string Gif = "image/gif";

    /// <summary>The media type of BMP.</summary>
    public const string Bmp = "image/bmp";

    private readonly byte[] _data;

    private ChatImage(byte[] data, string mediaType, int width, int height, string? name)
        : base(name)
    {
        _data = data;
        MediaType = mediaType;
        Width = width;
        Height = height;
    }

    /// <summary>The media types an image can have.</summary>
    public static IReadOnlyList<string> MediaTypes { get; } = [Png, Jpeg, Gif, Bmp];

    /// <summary>The bytes of the file.</summary>
    public ReadOnlyMemory<byte> Data => _data;

    /// <summary>One of <see cref="MediaTypes"/>.</summary>
    public string MediaType { get; }

    /// <summary>The width in pixels, as the header states it.</summary>
    public int Width { get; }

    /// <summary>The height in pixels, as the header states it.</summary>
    public int Height { get; }

    /// <summary>An image from bytes in memory.</summary>
    /// <param name="data">The file.</param>
    /// <param name="mediaType">One of <see cref="MediaTypes"/>, in any case.</param>
    /// <param name="name">See <see cref="ChatAttachment.Name"/>.</param>
    /// <param name="limits">Null: the defaults.</param>
    /// <exception cref="ChatFailureException">
    /// With <see cref="EngineMessageCodes.ChatImageInvalid"/> when the media type is none of <see cref="MediaTypes"/>, the file does not start
    /// like one of its type or its header is damaged, or <see cref="EngineMessageCodes.ChatImageTooLarge"/>.
    /// </exception>
    public static ChatImage FromBytes(ReadOnlySpan<byte> data, string mediaType, string? name = null, ChatImageLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(mediaType);
        limits ??= new ChatImageLimits();
        limits.Validate();
        if (data.Length > limits.MaxBytes)
        {
            throw TooLarge(limits);
        }
        return Create(data.ToArray(), mediaType, name, limits);
    }

    /// <summary>An image read from a stream, at most <see cref="ChatImageLimits.MaxBytes"/> of it. The stream stays open.</summary>
    /// <param name="stream">The file, read from its current position to its end.</param>
    /// <param name="mediaType">One of <see cref="MediaTypes"/>, in any case.</param>
    /// <param name="name">See <see cref="ChatAttachment.Name"/>.</param>
    /// <param name="limits">Null: the defaults.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <exception cref="ChatFailureException">The same as <see cref="FromBytes"/>; a longer stream is not read to its end.</exception>
    public static async Task<ChatImage> FromStreamAsync(
        Stream stream, string mediaType, string? name = null, ChatImageLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(mediaType);
        limits ??= new ChatImageLimits();
        limits.Validate();
        var buffer = new byte[Math.Min(limits.MaxBytes + 1L, 81920)];
        var length = 0;
        while (true)
        {
            if (length == buffer.Length)
            {
                if (length > limits.MaxBytes)
                {
                    throw TooLarge(limits);
                }
                Array.Resize(ref buffer, (int)Math.Min(limits.MaxBytes + 1L, buffer.Length * 2L));
            }
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (read == 0)
            {
                break;
            }
            length += read;
        }
        if (length > limits.MaxBytes)
        {
            throw TooLarge(limits);
        }
        Array.Resize(ref buffer, length);
        return Create(buffer, mediaType, name, limits);
    }

    private static ChatImage Create(byte[] data, string mediaType, string? name, ChatImageLimits limits)
    {
        // The stored type is the engine's constant, never the caller's text.
        var type = MediaTypes.FirstOrDefault(known => string.Equals(known, mediaType, StringComparison.OrdinalIgnoreCase));
        if (type is null || !ImageHeader.TryRead(data, out var format, out var width, out var height) || format != type)
        {
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatImageInvalid));
        }
        if ((long)width * height > limits.MaxPixels)
        {
            throw TooLarge(limits);
        }
        return new ChatImage(data, type, width, height, name);
    }

    private static ChatFailureException TooLarge(ChatImageLimits limits) =>
        new(EngineMessage.Create(EngineMessageCodes.ChatImageTooLarge, ("MaxBytes", limits.MaxBytes), ("MaxPixels", limits.MaxPixels)));
}

/// <summary>The format and the size of an image from the first bytes of its file. Nothing is decoded.</summary>
internal static class ImageHeader
{
    public static bool TryRead(ReadOnlySpan<byte> data, out string format, out int width, out int height)
    {
        (format, width, height) = (string.Empty, 0, 0);
        var found = data switch
        {
            [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, ..] => ReadPng(data, out width, out height) ? ChatImage.Png : null,
            [0xFF, 0xD8, 0xFF, ..] => ReadJpeg(data, out width, out height) ? ChatImage.Jpeg : null,
            [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'7' or (byte)'9', (byte)'a', ..] when data.Length >= 10 =>
                Set(BinaryPrimitives.ReadUInt16LittleEndian(data[6..]), BinaryPrimitives.ReadUInt16LittleEndian(data[8..]), out width, out height)
                    ? ChatImage.Gif : null,
            [(byte)'B', (byte)'M', ..] => ReadBmp(data, out width, out height) ? ChatImage.Bmp : null,
            _ => null,
        };
        if (found is null)
        {
            return false;
        }
        format = found;
        return true;
    }

    private static bool ReadPng(ReadOnlySpan<byte> data, out int width, out int height)
    {
        (width, height) = (0, 0);
        // The first chunk is the header: length, "IHDR", width, height.
        return data.Length >= 24 && data[12..16].SequenceEqual("IHDR"u8)
            && Set(BinaryPrimitives.ReadUInt32BigEndian(data[16..]), BinaryPrimitives.ReadUInt32BigEndian(data[20..]), out width, out height);
    }

    private static bool ReadBmp(ReadOnlySpan<byte> data, out int width, out int height)
    {
        (width, height) = (0, 0);
        if (data.Length < 26)
        {
            return false;
        }
        var header = BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
        if (header == 12)
        {
            return Set(BinaryPrimitives.ReadUInt16LittleEndian(data[18..]), BinaryPrimitives.ReadUInt16LittleEndian(data[20..]), out width, out height);
        }
        // A negative height is an image stored from the top down.
        var tall = BinaryPrimitives.ReadInt32LittleEndian(data[22..]);
        return header >= 40 && tall != int.MinValue
            && Set(BinaryPrimitives.ReadInt32LittleEndian(data[18..]), Math.Abs(tall), out width, out height);
    }

    private static bool ReadJpeg(ReadOnlySpan<byte> data, out int width, out int height)
    {
        (width, height) = (0, 0);
        var at = 2;
        while (at + 4 <= data.Length)
        {
            if (data[at] != 0xFF)
            {
                return false;
            }
            var marker = data[at + 1];
            if (marker == 0xFF)
            {
                // A fill byte.
                at++;
                continue;
            }
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                at += 2;
                continue;
            }
            if (marker is 0xD8 or 0xD9 or 0xDA)
            {
                // A start, the end or the image data before any frame header.
                return false;
            }
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
            if (length < 2)
            {
                return false;
            }
            // Every start of a frame except the tables of Huffman and arithmetic coding, which share the range.
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return length >= 7 && at + 9 <= data.Length
                    && Set(BinaryPrimitives.ReadUInt16BigEndian(data[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]), out width, out height);
            }
            at += 2 + length;
        }
        return false;
    }

    private static bool Set(long width, long height, out int x, out int y)
    {
        var valid = width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue;
        (x, y) = valid ? ((int)width, (int)height) : (0, 0);
        return valid;
    }
}
