// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Documents;

/// <summary>A picture format the <see cref="ImageAttachmentAnalyzer"/> reads.</summary>
public enum ImageFormat
{
    /// <summary>PNG.</summary>
    Png,

    /// <summary>JPEG (JFIF or Exif).</summary>
    Jpeg,

    /// <summary>GIF (87a or 89a).</summary>
    Gif,

    /// <summary>WebP (lossy, lossless or extended).</summary>
    WebP,

    /// <summary>Windows or OS/2 bitmap.</summary>
    Bmp,
}

/// <summary>What the header of a picture says about it.</summary>
/// <param name="Format">The format, found from the content, not from the name.</param>
/// <param name="Width">Width in pixels, at least 1.</param>
/// <param name="Height">Height in pixels, at least 1.</param>
/// <param name="ByteSize">Size of the file in bytes.</param>
public sealed record ImageInfo(ImageFormat Format, int Width, int Height, long ByteSize)
{
    /// <summary>The registered media type, for example <c>image/png</c>.</summary>
    public string MediaType => Format switch
    {
        ImageFormat.Png => "image/png",
        ImageFormat.Jpeg => "image/jpeg",
        ImageFormat.Gif => "image/gif",
        ImageFormat.WebP => "image/webp",
        _ => "image/bmp",
    };
}

/// <summary>The result of <see cref="ImageAttachmentAnalyzer.Read"/>: the picture, or why it cannot be used.</summary>
public sealed class ImageHeaderResult
{
    private ImageHeaderResult(ImageInfo? image, EngineMessage? problem)
    {
        Image = image;
        Problem = problem;
    }

    /// <summary>The picture; null when <see cref="Problem"/> is set.</summary>
    public ImageInfo? Image { get; }

    /// <summary>
    /// Why the picture cannot be used, null when it can: <see cref="EngineMessageCodes.DocumentDamaged"/> (empty, cut or damaged header),
    /// <see cref="EngineMessageCodes.DocumentFormatUnsupported"/> (no PNG, JPEG, GIF, WebP or BMP),
    /// <see cref="EngineMessageCodes.DocumentTooLarge"/> (above <see cref="DocumentAnalyzerOptions.MaxImageBytes"/>) or
    /// <see cref="EngineMessageCodes.DocumentTooComplex"/> with the name of the limit in <c>Limit</c>.
    /// </summary>
    public EngineMessage? Problem { get; }

    /// <summary>True when <see cref="Image"/> is set.</summary>
    [MemberNotNullWhen(true, nameof(Image))]
    [MemberNotNullWhen(false, nameof(Problem))]
    public bool IsReadable => Image is not null;

    internal static ImageHeaderResult Of(ImageInfo image) => new(image, null);

    internal static ImageHeaderResult Refused(EngineMessage problem) => new(null, problem);
}

/// <summary>
/// Pictures (PNG, JPEG, GIF, WebP, BMP): reads only their headers, for the format and the dimensions. Pixel data is never decoded and
/// there is no text recognition. A JPEG's metadata segments are skipped without reading them, so a file of any size costs a few bytes
/// of reading and no buffer of its size. The document text is one line such as <c>PNG image, 640 x 480 pixels</c>.
/// <para>Hosts that attach pictures to a question call <see cref="Read"/>; to index pictures, set
/// <see cref="DocumentAnalyzerOptions.ReadImages"/> and <see cref="DocumentAnalyzers.Create"/> adds this analyzer for the kind
/// <c>image</c>.</para>
/// </summary>
public sealed class ImageAttachmentAnalyzer : IDocumentAnalyzer
{
    /// <summary>The document kind the engine gives <c>.png</c>, <c>.jpg</c>, <c>.jpeg</c>, <c>.gif</c>, <c>.webp</c> and <c>.bmp</c> files.</summary>
    public const string Kind = "image";

    /// <summary>What is read at the start: enough for every header except a JPEG's frame header.</summary>
    private const int HeadBytes = 32;

    private static readonly int[] BitmapHeaderSizes = [12, 16, 40, 52, 56, 64, 108, 124];

    private readonly long _maxBytes;
    private readonly int _maxHeaderBytes;
    private readonly int _maxDimension;
    private readonly long _maxPixels;

    /// <summary>An analyzer with the image limits of <paramref name="options"/>.</summary>
    /// <param name="options">Null: the defaults.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit is zero or negative, or <see cref="DocumentAnalyzerOptions.MaxImageHeaderBytes"/> is below 64.</exception>
    public ImageAttachmentAnalyzer(DocumentAnalyzerOptions? options = null)
    {
        options ??= new DocumentAnalyzerOptions();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxImageBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxImageHeaderBytes, 64, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxImageDimension, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxImagePixels, nameof(options));
        _maxBytes = options.MaxImageBytes;
        _maxHeaderBytes = options.MaxImageHeaderBytes;
        _maxDimension = options.MaxImageDimension;
        _maxPixels = options.MaxImagePixels;
        Formats = [new AnalyzerFormat(Kind, _maxBytes)];
    }

    /// <inheritdoc/>
    public string Id => "image";

    /// <inheritdoc/>
    public string Version => "1";

    /// <inheritdoc/>
    public IReadOnlyList<AnalyzerFormat> Formats { get; }

    /// <inheritdoc/>
    public ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Stream is null)
        {
            throw new SourceReadException(new EngineMessage(EngineMessageCodes.DocumentFormatUnsupported));
        }
        var result = Read(content.Stream, cancellationToken);
        if (!result.IsReadable)
        {
            throw new SourceReadException(result.Problem);
        }
        var image = result.Image;
        var name = image.Format switch
        {
            ImageFormat.Png => "PNG",
            ImageFormat.Jpeg => "JPEG",
            ImageFormat.Gif => "GIF",
            ImageFormat.WebP => "WebP",
            _ => "BMP",
        };
        return ValueTask.FromResult(new AnalyzedDocument(
            string.Create(CultureInfo.InvariantCulture, $"{name} image, {image.Width} x {image.Height} pixels")));
    }

    /// <summary>
    /// Reads the header of a picture that starts at the current position of <paramref name="stream"/>. Reads at most
    /// <see cref="DocumentAnalyzerOptions.MaxImageHeaderBytes"/> bytes past that position, usually fewer than 64, and leaves the stream
    /// somewhere inside the picture.
    /// </summary>
    /// <param name="stream">A readable, seekable stream.</param>
    /// <param name="cancellationToken">Checked between the segments of a JPEG.</param>
    /// <returns>The picture, or the problem; a failure of the stream itself stays an exception.</returns>
    /// <exception cref="ArgumentException">The stream cannot read or seek.</exception>
    public ImageHeaderResult Read(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("The stream must be readable and seekable.", nameof(stream));
        }
        cancellationToken.ThrowIfCancellationRequested();
        var start = stream.Position;
        var size = Math.Max(0, stream.Length - start);
        if (size > _maxBytes)
        {
            return ImageHeaderResult.Refused(EngineMessage.Create(
                EngineMessageCodes.DocumentTooLarge, ("Format", Kind), ("LimitBytes", _maxBytes)));
        }
        Span<byte> head = stackalloc byte[HeadBytes];
        head = head[..stream.ReadAtLeast(head, HeadBytes, throwOnEndOfStream: false)];
        if (head.IsEmpty)
        {
            return Damaged(Kind);
        }
        if (FormatOf(head) is not { } format)
        {
            return ImageHeaderResult.Refused(new EngineMessage(EngineMessageCodes.DocumentFormatUnsupported));
        }
        var header = new Header(stream, start, size, head, _maxHeaderBytes);
        var (width, height) = format switch
        {
            ImageFormat.Png => Png(head),
            ImageFormat.Gif => Gif(head),
            ImageFormat.Bmp => Bmp(head),
            ImageFormat.WebP => WebP(head),
            _ => Jpeg(ref header, cancellationToken),
        };
        var name = NameOf(format);
        if (header.BeyondLimit)
        {
            return ImageHeaderResult.Refused(EngineMessage.Create(
                EngineMessageCodes.DocumentTooComplex, ("Format", name), ("Limit", "MaxImageHeaderBytes"), ("Maximum", _maxHeaderBytes)));
        }
        if (width <= 0 || height <= 0)
        {
            return Damaged(name);
        }
        if (width > _maxDimension || height > _maxDimension)
        {
            return TooComplex(name, "MaxImageDimension", _maxDimension);
        }
        return width * height > _maxPixels
            ? TooComplex(name, "MaxImagePixels", _maxPixels)
            : ImageHeaderResult.Of(new ImageInfo(format, (int)width, (int)height, size));
    }

    private static ImageHeaderResult Damaged(string format) =>
        ImageHeaderResult.Refused(EngineMessage.Create(EngineMessageCodes.DocumentDamaged, ("Format", format)));

    private static ImageHeaderResult TooComplex(string format, string limit, long maximum) =>
        ImageHeaderResult.Refused(EngineMessage.Create(
            EngineMessageCodes.DocumentTooComplex, ("Format", format), ("Limit", limit), ("Maximum", maximum)));

    private static string NameOf(ImageFormat format) => format switch
    {
        ImageFormat.Png => "png",
        ImageFormat.Jpeg => "jpeg",
        ImageFormat.Gif => "gif",
        ImageFormat.WebP => "webp",
        _ => "bmp",
    };

    /// <summary>The format whose signature the head starts with, or whose signature a head that short could be the start of.</summary>
    private static ImageFormat? FormatOf(ReadOnlySpan<byte> head)
    {
        static bool Starts(ReadOnlySpan<byte> head, ReadOnlySpan<byte> signature) =>
            head.Length >= signature.Length ? head.StartsWith(signature) : signature.StartsWith(head);

        if (Starts(head, [0x89, (byte)'P', (byte)'N', (byte)'G']))
        {
            return ImageFormat.Png;
        }
        if (Starts(head, [0xFF, 0xD8]))
        {
            return ImageFormat.Jpeg;
        }
        if (Starts(head, "GIF"u8))
        {
            return ImageFormat.Gif;
        }
        if (Starts(head, "BM"u8))
        {
            return ImageFormat.Bmp;
        }
        // RIFF, four bytes of size, WEBP.
        return Starts(head, "RIFF"u8) && (head.Length <= 8 || Starts(head[8..], "WEBP"u8)) ? ImageFormat.WebP : null;
    }

    // Each reader returns (0, 0) for a cut or damaged header. Dimensions are long so that no value of a file can overflow.

    private static (long Width, long Height) Png(ReadOnlySpan<byte> head)
    {
        // Signature, then the IHDR chunk first: length 13, type, width, height (big-endian, at most 2^31 - 1).
        if (head.Length < 24 || !head.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])
            || BinaryPrimitives.ReadUInt32BigEndian(head[8..]) != 13 || !head[12..16].SequenceEqual("IHDR"u8))
        {
            return default;
        }
        var width = BinaryPrimitives.ReadUInt32BigEndian(head[16..]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(head[20..]);
        return width > int.MaxValue || height > int.MaxValue ? default : (width, height);
    }

    private static (long Width, long Height) Gif(ReadOnlySpan<byte> head) =>
        head.Length < 10 || !(head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8))
            ? default
            : (BinaryPrimitives.ReadUInt16LittleEndian(head[6..]), BinaryPrimitives.ReadUInt16LittleEndian(head[8..]));

    private static (long Width, long Height) Bmp(ReadOnlySpan<byte> head)
    {
        // File header of 14 bytes, then the size of the information header, which tells its layout.
        if (head.Length < 18)
        {
            return default;
        }
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(head[14..]);
        if (headerSize == 12)
        {
            return head.Length < 22
                ? default
                : (BinaryPrimitives.ReadUInt16LittleEndian(head[18..]), BinaryPrimitives.ReadUInt16LittleEndian(head[20..]));
        }
        if (Array.IndexOf(BitmapHeaderSizes, headerSize) < 0 || head.Length < 26)
        {
            return default;
        }
        // A negative height is a picture stored top-down.
        long height = BinaryPrimitives.ReadInt32LittleEndian(head[22..]);
        return (BinaryPrimitives.ReadInt32LittleEndian(head[18..]), Math.Abs(height) > int.MaxValue ? 0 : Math.Abs(height));
    }

    private static (long Width, long Height) WebP(ReadOnlySpan<byte> head)
    {
        if (head.Length < 20)
        {
            return default;
        }
        var chunk = head[12..16];
        if (chunk.SequenceEqual("VP8 "u8))
        {
            // Lossy: a frame tag of three bytes, the start code, then 14 bits of width and height (2 bits of scale above them).
            return head.Length < 30 || !head[23..26].SequenceEqual((ReadOnlySpan<byte>)[0x9D, 0x01, 0x2A])
                ? default
                : (BinaryPrimitives.ReadUInt16LittleEndian(head[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(head[28..]) & 0x3FFF);
        }
        if (chunk.SequenceEqual("VP8L"u8))
        {
            // Lossless: a signature byte, then width - 1 and height - 1 in 14 bits each.
            if (head.Length < 25 || head[20] != 0x2F)
            {
                return default;
            }
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(head[21..]);
            return ((bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1);
        }
        if (chunk.SequenceEqual("VP8X"u8))
        {
            // Extended: flags and reserved bytes, then the canvas width - 1 and height - 1 in 24 bits each.
            return head.Length < 30
                ? default
                : (UInt24(head[24..]) + 1, UInt24(head[27..]) + 1);
        }
        return default;

        static long UInt24(ReadOnlySpan<byte> bytes) => bytes[0] | (bytes[1] << 8) | (bytes[2] << 16);
    }

    /// <summary>Walks the segments up to the frame header (SOF), seeking over their content.</summary>
    private static (long Width, long Height) Jpeg(ref Header header, CancellationToken cancellationToken)
    {
        Span<byte> bytes = stackalloc byte[9];
        Span<byte> fill = stackalloc byte[64];
        long offset = 2;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!header.TryRead(offset, bytes[..4]) || bytes[0] != 0xFF)
            {
                return default;
            }
            var marker = bytes[1];
            if (marker == 0xFF)
            {
                // Fill bytes before a marker, any number of them: skipped to the last one, a long run up to 64 at a time.
                var run = bytes[1..4].IndexOfAnyExcept((byte)0xFF);
                if (run > 0)
                {
                    offset += run;
                    continue;
                }
                var step = (int)Math.Min(fill.Length, header.End - offset - 1);
                if (!header.TryRead(offset + 1, fill[..step]))
                {
                    return default;
                }
                var other = fill[..step].IndexOfAnyExcept((byte)0xFF);
                offset += other < 0 ? step : other;
                continue;
            }
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                // Markers without a length.
                offset += 2;
                continue;
            }
            if (marker is 0xD8 or 0xD9 or 0xDA or 0x00)
            {
                // A second start, the end or the scan before any frame header.
                return default;
            }
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]);
            if (length < 2)
            {
                return default;
            }
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                // Frame header: precision, height, width. A height of 0 (given later by a DNL segment) is not supported.
                return length < 8 || !header.TryRead(offset, bytes)
                    ? default
                    : (BinaryPrimitives.ReadUInt16BigEndian(bytes[7..]), BinaryPrimitives.ReadUInt16BigEndian(bytes[5..]));
            }
            offset += 2 + length;
        }
    }

    /// <summary>Reads small parts of the picture, from the head when it has them, else from the stream, never past the limit.</summary>
    private ref struct Header(Stream stream, long start, long size, ReadOnlySpan<byte> head, int maxBytes)
    {
        private readonly ReadOnlySpan<byte> _head = head;

        /// <summary>A read was refused because it went past the limit (and not past the end of the file).</summary>
        public bool BeyondLimit { get; private set; }

        /// <summary>The end of what may be read, from the start of the picture: the end of the stream or the limit.</summary>
        public readonly long End => Math.Min(size, maxBytes);

        /// <summary>False when the bytes are past the end of the file or past the limit.</summary>
        public bool TryRead(long offset, scoped Span<byte> target)
        {
            var end = offset + target.Length;
            if (end > size)
            {
                return false;
            }
            if (end > maxBytes)
            {
                BeyondLimit = true;
                return false;
            }
            if (end <= _head.Length)
            {
                _head.Slice((int)offset, target.Length).CopyTo(target);
                return true;
            }
            stream.Position = start + offset;
            return stream.ReadAtLeast(target, target.Length, throwOnEndOfStream: false) == target.Length;
        }
    }
}
