// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Analyzers.Documents.Tests;

/// <summary>The image analyzer reads the headers of pictures, never their pixels.</summary>
public sealed class ImageAttachmentAnalyzerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Tiny pictures with valid headers, built here; their pixel data is left out or is filler.</summary>
    internal static class Images
    {
        public static byte[] Png(uint width, uint height)
        {
            var bytes = new byte[33];
            new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 13);
            "IHDR"u8.CopyTo(bytes.AsSpan(12));
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), width);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), height);
            bytes[24] = 8; // bit depth, then colour type 0 and three zero bytes, then the CRC (not checked).
            return bytes;
        }

        public static byte[] Gif(ushort width, ushort height, string version = "89a")
        {
            var bytes = new byte[13];
            System.Text.Encoding.ASCII.GetBytes("GIF" + version).CopyTo(bytes, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), width);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), height);
            return bytes;
        }

        public static byte[] Bmp(int width, int height, int headerSize = 40)
        {
            var bytes = new byte[14 + headerSize];
            "BM"u8.CopyTo(bytes);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(2), bytes.Length);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(10), bytes.Length);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(14), headerSize);
            if (headerSize == 12)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18), (ushort)width);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), (ushort)height);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), width);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), height);
            }
            return bytes;
        }

        /// <summary>A JPEG: metadata segments of the given sizes, a frame header, then the start of the scan.</summary>
        public static byte[] Jpeg(ushort width, ushort height, byte frame = 0xC0, params int[] segmentBytes)
        {
            var stream = new MemoryStream();
            stream.Write([0xFF, 0xD8]);
            foreach (var size in segmentBytes)
            {
                WriteSegment(stream, 0xE1, new byte[size]);
            }
            var header = new byte[6];
            header[0] = 8;
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(1), height);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(3), width);
            header[5] = 0;
            stream.Write([0xFF, 0xFF]); // a fill byte before the marker is allowed
            WriteSegment(stream, frame, header);
            WriteSegment(stream, 0xDA, new byte[4]);
            stream.Write([0x12, 0x34, 0xFF, 0xD9]);
            return stream.ToArray();
        }

        public static void WriteSegment(Stream stream, byte marker, byte[] payload)
        {
            Span<byte> head = [0xFF, marker, 0, 0];
            BinaryPrimitives.WriteUInt16BigEndian(head[2..], checked((ushort)(payload.Length + 2)));
            stream.Write(head);
            stream.Write(payload);
        }

        public static byte[] WebPLossy(int width, int height)
        {
            var bytes = Riff("VP8 ", 30);
            bytes[23] = 0x9D;
            bytes[24] = 0x01;
            bytes[25] = 0x2A;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), (ushort)width);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), (ushort)height);
            return bytes;
        }

        public static byte[] WebPLossless(int width, int height)
        {
            var bytes = Riff("VP8L", 25);
            bytes[20] = 0x2F;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(21), (uint)((width - 1) | ((height - 1) << 14)));
            return bytes;
        }

        public static byte[] WebPExtended(int width, int height)
        {
            var bytes = Riff("VP8X", 30);
            WriteUInt24(bytes.AsSpan(24), width - 1);
            WriteUInt24(bytes.AsSpan(27), height - 1);
            return bytes;
        }

        private static byte[] Riff(string chunk, int length)
        {
            var bytes = new byte[length];
            "RIFF"u8.CopyTo(bytes);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(length - 8));
            "WEBP"u8.CopyTo(bytes.AsSpan(8));
            System.Text.Encoding.ASCII.GetBytes(chunk).CopyTo(bytes, 12);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), (uint)(length - 20));
            return bytes;
        }

        private static void WriteUInt24(Span<byte> target, int value)
        {
            target[0] = (byte)value;
            target[1] = (byte)(value >> 8);
            target[2] = (byte)(value >> 16);
        }
    }

    /// <summary>Counts the bytes a reader asks for and the farthest position it reached.</summary>
    private sealed class CountingStream(Stream inner) : Stream
    {
        public long BytesRead { get; private set; }

        public long Reads { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => inner.Length;

        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            BytesRead += read;
            Reads++;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private static ImageHeaderResult Read(byte[] bytes, DocumentAnalyzerOptions? options = null) =>
        new ImageAttachmentAnalyzer(options).Read(new MemoryStream(bytes), Ct);

    private static ImageInfo Valid(byte[] bytes, DocumentAnalyzerOptions? options = null)
    {
        var result = Read(bytes, options);
        Assert.Null(result.Problem);
        Assert.True(result.IsReadable);
        return result.Image!;
    }

    private static EngineMessage Refused(byte[] bytes, DocumentAnalyzerOptions? options = null)
    {
        var result = Read(bytes, options);
        Assert.False(result.IsReadable);
        Assert.Null(result.Image);
        return result.Problem!;
    }

    public static TheoryData<string, byte[], ImageFormat, int, int> ValidImages => new()
    {
        { "png", Images.Png(640, 480), ImageFormat.Png, 640, 480 },
        { "png at the limit of the format", Images.Png(int.MaxValue, 1), ImageFormat.Png, int.MaxValue, 1 },
        { "gif 89a", Images.Gif(320, 200), ImageFormat.Gif, 320, 200 },
        { "gif 87a", Images.Gif(1, 65535, "87a"), ImageFormat.Gif, 1, 65535 },
        { "bmp", Images.Bmp(1024, 768), ImageFormat.Bmp, 1024, 768 },
        { "bmp top-down", Images.Bmp(16, -9), ImageFormat.Bmp, 16, 9 },
        { "bmp OS/2", Images.Bmp(300, 100, headerSize: 12), ImageFormat.Bmp, 300, 100 },
        { "bmp v5", Images.Bmp(7, 5, headerSize: 124), ImageFormat.Bmp, 7, 5 },
        { "jpeg baseline", Images.Jpeg(1920, 1080), ImageFormat.Jpeg, 1920, 1080 },
        { "jpeg progressive after metadata", Images.Jpeg(4000, 3000, 0xC2, 65533, 100, 0), ImageFormat.Jpeg, 4000, 3000 },
        { "webp lossy", Images.WebPLossy(550, 368), ImageFormat.WebP, 550, 368 },
        { "webp lossless", Images.WebPLossless(16383, 2), ImageFormat.WebP, 16383, 2 },
        { "webp extended", Images.WebPExtended(16777216, 1), ImageFormat.WebP, 16777216, 1 },
    };

    [Theory]
    [MemberData(nameof(ValidImages))]
    public void Headers_give_format_dimensions_and_size(string name, byte[] bytes, ImageFormat format, int width, int height)
    {
        var options = new DocumentAnalyzerOptions { MaxImageDimension = int.MaxValue, MaxImagePixels = long.MaxValue };
        var image = Valid(bytes, options);
        Assert.Equal((format, width, height, (long)bytes.Length), (image.Format, image.Width, image.Height, image.ByteSize));
        Assert.False(string.IsNullOrEmpty(name));
    }

    [Fact]
    public void Media_types_are_the_registered_ones()
    {
        Assert.Equal("image/png", Valid(Images.Png(1, 1)).MediaType);
        Assert.Equal("image/jpeg", Valid(Images.Jpeg(1, 1)).MediaType);
        Assert.Equal("image/gif", Valid(Images.Gif(1, 1)).MediaType);
        Assert.Equal("image/webp", Valid(Images.WebPLossy(1, 1)).MediaType);
        Assert.Equal("image/bmp", Valid(Images.Bmp(1, 1)).MediaType);
    }

    [Fact]
    public void The_image_starts_at_the_position_of_the_stream()
    {
        var png = Images.Png(3, 4);
        var stream = new MemoryStream([.. new byte[100], .. png]) { Position = 100 };
        var image = new ImageAttachmentAnalyzer().Read(stream, Ct).Image!;
        Assert.Equal((3, 4, (long)png.Length), (image.Width, image.Height, image.ByteSize));
    }

    [Fact]
    public void A_zero_byte_file_is_damaged()
    {
        var problem = Refused([]);
        Assert.Equal(EngineMessageCodes.DocumentDamaged, problem.Code);
        Assert.Equal("image", problem.Args["Format"]);
    }

    public static TheoryData<string, byte[], string> TruncatedImages => new()
    {
        { "png signature only", Images.Png(10, 10)[..8], "png" },
        { "png without height", Images.Png(10, 10)[..22], "png" },
        { "png signature cut", Images.Png(10, 10)[..4], "png" },
        { "gif without height", Images.Gif(10, 10)[..9], "gif" },
        { "bmp without height", Images.Bmp(10, 10)[..24], "bmp" },
        { "bmp without header size", Images.Bmp(10, 10)[..16], "bmp" },
        { "jpeg start only", Images.Jpeg(10, 10)[..3], "jpeg" },
        { "jpeg cut in the frame header", Images.Jpeg(10, 10)[..10], "jpeg" },
        { "jpeg cut in a metadata segment", Images.Jpeg(10, 10, 0xC0, 1000)[..500], "jpeg" },
        { "webp riff only", Images.WebPLossy(10, 10)[..12], "webp" },
        { "webp lossy cut", Images.WebPLossy(10, 10)[..27], "webp" },
        { "webp lossless cut", Images.WebPLossless(10, 10)[..22], "webp" },
        { "webp extended cut", Images.WebPExtended(10, 10)[..28], "webp" },
    };

    [Theory]
    [MemberData(nameof(TruncatedImages))]
    public void A_truncated_header_is_damaged(string name, byte[] bytes, string format)
    {
        var problem = Refused(bytes);
        Assert.Equal((EngineMessageCodes.DocumentDamaged, format), (problem.Code, problem.Args["Format"]));
        Assert.False(string.IsNullOrEmpty(name));
    }

    public static TheoryData<string, byte[], string> DamagedImages => new()
    {
        { "png zero width", Images.Png(0, 10), "png" },
        { "png width above the format", Images.Png(0x8000_0000, 10), "png" },
        { "png without IHDR first", [.. Images.Png(1, 1)[..12], .. "CgBI"u8.ToArray(), .. Images.Png(1, 1)[16..]], "png" },
        { "gif zero height", Images.Gif(10, 0), "gif" },
        { "gif unknown version", Images.Gif(10, 10, "90a"), "gif" },
        { "bmp unknown header", Images.Bmp(10, 10, headerSize: 41), "bmp" },
        { "bmp negative width", Images.Bmp(-10, 10), "bmp" },
        { "bmp smallest height", Images.Bmp(10, int.MinValue), "bmp" },
        { "jpeg zero height", Images.Jpeg(10, 0), "jpeg" },
        { "jpeg scan before the frame", [0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x04, 0, 0, 0xFF, 0xD9], "jpeg" },
        { "jpeg end before the frame", [0xFF, 0xD8, 0xFF, 0xD9], "jpeg" },
        { "jpeg segment length below two", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x01, 0, 0, 0, 0], "jpeg" },
        { "jpeg garbage instead of a marker", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x02, 0x41, 0x42, 0x43, 0x44], "jpeg" },
        { "webp lossy without start code", [.. Images.WebPLossy(10, 10)[..23], 0, 0, 0, .. Images.WebPLossy(10, 10)[26..]], "webp" },
        { "webp lossless without signature", [.. Images.WebPLossless(10, 10)[..20], 0, .. Images.WebPLossless(10, 10)[21..]], "webp" },
        { "webp unknown chunk", [.. Images.WebPLossy(10, 10)[..12], .. "ALPH"u8.ToArray(), .. Images.WebPLossy(10, 10)[16..]], "webp" },
    };

    [Theory]
    [MemberData(nameof(DamagedImages))]
    public void A_damaged_header_is_reported_with_its_format(string name, byte[] bytes, string format)
    {
        var problem = Refused(bytes);
        Assert.Equal((EngineMessageCodes.DocumentDamaged, format), (problem.Code, problem.Args["Format"]));
        Assert.False(string.IsNullOrEmpty(name));
    }

    public static TheoryData<string, byte[]> UnsupportedFiles => new()
    {
        { "text", "Hello, this is not a picture."u8.ToArray() },
        { "pdf", "%PDF-1.7\n%\u00e2\u00e3\n1 0 obj"u8.ToArray() },
        { "tiff", [0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00, 0, 0, 0, 0] },
        { "riff audio", [.. "RIFF"u8.ToArray(), 0x24, 0, 0, 0, .. "WAVEfmt "u8.ToArray()] },
        { "single byte", [0x00] },
    };

    [Theory]
    [MemberData(nameof(UnsupportedFiles))]
    public void Other_content_is_an_unsupported_format(string name, byte[] bytes)
    {
        Assert.Equal(EngineMessageCodes.DocumentFormatUnsupported, Refused(bytes).Code);
        Assert.False(string.IsNullOrEmpty(name));
    }

    [Fact]
    public void The_content_decides_the_format_not_the_name()
    {
        // The engine gives every .png, .jpg, .gif, .webp and .bmp the kind "image"; the analyzer looks at the bytes.
        Assert.Equal("image", FileKinds.ForPath("photo.png"));
        Assert.Equal(ImageFormat.Jpeg, Valid(Images.Jpeg(8, 8)).Format);
        Assert.Equal(ImageFormat.Gif, Valid(Images.Gif(8, 8)).Format);
    }

    [Fact]
    public void Dimensions_above_the_limits_are_refused_with_the_name_of_the_limit()
    {
        var options = new DocumentAnalyzerOptions { MaxImageDimension = 1000, MaxImagePixels = 100_000 };
        Assert.Equal(1000, Valid(Images.Png(1000, 100), options).Width);

        var wide = Refused(Images.Png(1001, 1), options);
        Assert.Equal(EngineMessageCodes.DocumentTooComplex, wide.Code);
        Assert.Equal(("png", "MaxImageDimension", "1000"), (wide.Args["Format"], wide.Args["Limit"], wide.Args["Maximum"]));

        var tall = Refused(Images.Jpeg(1, 1001), options);
        Assert.Equal(("jpeg", "MaxImageDimension"), (tall.Args["Format"], tall.Args["Limit"]));

        var many = Refused(Images.WebPLossless(1000, 101), options);
        Assert.Equal(EngineMessageCodes.DocumentTooComplex, many.Code);
        Assert.Equal(("webp", "MaxImagePixels", "100000"), (many.Args["Format"], many.Args["Limit"], many.Args["Maximum"]));

        var defaults = Refused(Images.Png(40_000, 10));
        Assert.Equal(("MaxImageDimension", "32768"), (defaults.Args["Limit"], defaults.Args["Maximum"]));
        Assert.Equal("MaxImagePixels", Refused(Images.Png(20_000, 20_000)).Args["Limit"]);
    }

    [Fact]
    public void A_file_above_the_byte_limit_is_refused_before_it_is_read()
    {
        var options = new DocumentAnalyzerOptions { MaxImageBytes = 32 };
        var stream = new CountingStream(new MemoryStream(Images.Png(5, 5)));
        var problem = new ImageAttachmentAnalyzer(options).Read(stream, Ct).Problem!;
        Assert.Equal(EngineMessageCodes.DocumentTooLarge, problem.Code);
        Assert.Equal(("image", "32"), (problem.Args["Format"], problem.Args["LimitBytes"]));
        Assert.Equal(0, stream.BytesRead);
        Assert.Equal(32, new ImageAttachmentAnalyzer(options).Formats.Single().MaxBytes);
    }

    [Fact]
    public void A_frame_header_beyond_the_read_limit_is_refused()
    {
        var jpeg = Images.Jpeg(10, 10, 0xC0, 60_000, 60_000);
        var problem = Refused(jpeg, new DocumentAnalyzerOptions { MaxImageHeaderBytes = 100_000 });
        Assert.Equal(EngineMessageCodes.DocumentTooComplex, problem.Code);
        Assert.Equal(("jpeg", "MaxImageHeaderBytes", "100000"), (problem.Args["Format"], problem.Args["Limit"], problem.Args["Maximum"]));
        Assert.Equal(10, Valid(jpeg, new DocumentAnalyzerOptions { MaxImageHeaderBytes = 130_000 }).Width);
    }

    [Fact]
    public void Runs_of_fill_bytes_are_skipped_in_steps()
    {
        static byte[] WithFill(int count, byte[] jpeg) => [0xFF, 0xD8, .. Enumerable.Repeat((byte)0xFF, count), .. jpeg[2..]];
        var jpeg = Images.Jpeg(30, 20);
        foreach (var count in new[] { 1, 63, 64, 65, 1000 })
        {
            Assert.Equal((30, 20), (Valid(WithFill(count, jpeg)).Width, Valid(WithFill(count, jpeg)).Height));
        }

        // A file of fill bytes: a few reads, then the end of the file or the limit.
        var options = new DocumentAnalyzerOptions { MaxImageHeaderBytes = 100_000 };
        var stream = new CountingStream(new MemoryStream([0xFF, 0xD8, .. Enumerable.Repeat((byte)0xFF, 1_000_000)]));
        var problem = new ImageAttachmentAnalyzer(options).Read(stream, Ct).Problem!;
        Assert.Equal(("MaxImageHeaderBytes", "jpeg"), (problem.Args["Limit"], problem.Args["Format"]));
        Assert.InRange(stream.Reads, 1, 4_000); // one byte at a time would be 100,000 reads
        Assert.Equal(EngineMessageCodes.DocumentDamaged, Refused([0xFF, 0xD8, .. Enumerable.Repeat((byte)0xFF, 5000)]).Code);

        // A marker right before the limit is still found: the steps stop at the limit.
        var near = WithFill(99_980, jpeg);
        Assert.Equal(30, Valid(near, new DocumentAnalyzerOptions { MaxImageHeaderBytes = 100_000 }).Width);
    }

    [Fact]
    public void Wrong_limits_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageAttachmentAnalyzer(new DocumentAnalyzerOptions { MaxImageBytes = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageAttachmentAnalyzer(new DocumentAnalyzerOptions { MaxImageHeaderBytes = 63 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageAttachmentAnalyzer(new DocumentAnalyzerOptions { MaxImageDimension = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageAttachmentAnalyzer(new DocumentAnalyzerOptions { MaxImagePixels = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DocumentAnalyzers.Create(new DocumentAnalyzerOptions { ReadImages = true, MaxImageDimension = 0 }));
        Assert.Throws<ArgumentException>(() => new ImageAttachmentAnalyzer().Read(new NonSeekableStream(), Ct));
    }

    private sealed class NonSeekableStream() : MemoryStream([1, 2, 3])
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public async Task Fifty_megabytes_are_measured_by_reading_a_few_bytes()
    {
        var folder = Directory.CreateTempSubdirectory("contextindex-engine-images-").FullName;
        try
        {
            const long Size = 50L * 1024 * 1024;
            var png = Path.Combine(folder, "large.png");
            await using (var file = File.Create(png))
            {
                file.Write(Images.Png(8000, 6000));
                file.SetLength(Size);
            }
            // A JPEG whose frame header lies behind 50 MB of metadata segments (65,533 bytes each, the largest a segment can be).
            var jpeg = Path.Combine(folder, "large.jpg");
            var segments = (int)(Size / 65_537) + 1;
            await using (var file = File.Create(jpeg))
            {
                file.Write(Images.Jpeg(6000, 4000, 0xC0, [.. Enumerable.Repeat(65_533, segments)]));
            }
            var options = new DocumentAnalyzerOptions { MaxImageBytes = 64L * 1024 * 1024, MaxImageHeaderBytes = 64 * 1024 * 1024 };
            var analyzer = new ImageAttachmentAnalyzer(options);

            await using var pngStream = new CountingStream(File.OpenRead(png));
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var pngImage = analyzer.Read(pngStream, Ct).Image!;
            var pngAllocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Assert.Equal((8000, 6000, Size), (pngImage.Width, pngImage.Height, pngImage.ByteSize));
            Assert.InRange(pngStream.BytesRead, 24, 64);
            Assert.InRange(pngAllocated, 0, 16 * 1024);

            await using var jpegStream = new CountingStream(File.OpenRead(jpeg));
            allocated = GC.GetAllocatedBytesForCurrentThread();
            var jpegImage = analyzer.Read(jpegStream, Ct).Image!;
            var jpegAllocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Assert.Equal((6000, 4000), (jpegImage.Width, jpegImage.Height));
            Assert.True(jpegImage.ByteSize > Size);
            // Four bytes for each segment header and a few for the frame header: the 50 MB of the segments are skipped.
            Assert.InRange(jpegStream.BytesRead, 4L * segments, 4L * segments + 64);
            Assert.InRange(jpegAllocated, 0, 16 * 1024);
            TestContext.Current.SendDiagnosticMessage(
                $"png: {pngImage.ByteSize} bytes, {pngStream.BytesRead} read, {pngAllocated} allocated; "
                + $"jpeg: {jpegImage.ByteSize} bytes, {segments} segments, {jpegStream.BytesRead} read in {jpegStream.Reads} reads, {jpegAllocated} allocated");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task The_analyzer_describes_the_image_and_refuses_with_the_problem()
    {
        var analyzer = new ImageAttachmentAnalyzer();
        Assert.Equal(("image", "image"), (analyzer.Id, analyzer.Formats.Single().Kind));
        await using (var content = SourceContent.FromStream(new MemoryStream(Images.Png(640, 480))))
        {
            var document = await analyzer.AnalyzeAsync("image", content, Ct);
            Assert.Equal("PNG image, 640 x 480 pixels", document.Text);
            Assert.Null(document.Title);
        }
        await using (var content = SourceContent.FromStream(new MemoryStream(Images.Png(640, 480)[..20])))
        {
            var refusal = await Assert.ThrowsAsync<SourceReadException>(() => analyzer.AnalyzeAsync("image", content, Ct).AsTask());
            Assert.Equal(EngineMessageCodes.DocumentDamaged, refusal.EngineMessage.Code);
        }
        await using (var content = SourceContent.FromText("not bytes"))
        {
            var refusal = await Assert.ThrowsAsync<SourceReadException>(() => analyzer.AnalyzeAsync("image", content, Ct).AsTask());
            Assert.Equal(EngineMessageCodes.DocumentFormatUnsupported, refusal.EngineMessage.Code);
        }
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await using (var content = SourceContent.FromStream(new MemoryStream(Images.Png(1, 1))))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => analyzer.AnalyzeAsync("image", content, cancelled.Token).AsTask());
        }
    }

    [Fact]
    public void The_image_analyzer_is_added_only_when_asked()
    {
        Assert.DoesNotContain(DocumentAnalyzers.Default, analyzer => analyzer.Id == "image");
        var analyzers = DocumentAnalyzers.Create(new DocumentAnalyzerOptions { ReadImages = true });
        var kinds = analyzers.SelectMany(analyzer => analyzer.Formats).Select(format => format.Kind).ToArray();
        Assert.Equal(kinds.Distinct(), kinds);
        Assert.Single(analyzers, analyzer => analyzer.Id == "image");
    }

    [Fact]
    public async Task A_folder_of_pictures_is_indexed_with_their_dimensions()
    {
        var root = Directory.CreateTempSubdirectory("contextindex-engine-pictures-").FullName;
        try
        {
            void Write(string name, byte[] bytes) => File.WriteAllBytes(Path.Combine(root, name), bytes);
            Write("photo.png", Images.Jpeg(1920, 1080)); // wrong extension: the content is a JPEG
            Write("logo.gif", Images.Gif(64, 32));
            Write("notes.png", "not a picture"u8.ToArray()); // wrong extension: text
            Write("empty.webp", []);
            Write("cut.bmp", Images.Bmp(10, 10)[..20]);
            Write("huge.png", Images.Png(100_000, 10));
            await using var engine = await EngineBuilder.Create()
                .UseStore(new InMemoryStoreFactory().Create("main"))
                .AddAnalyzers(DocumentAnalyzers.Create(new DocumentAnalyzerOptions { ReadImages = true }))
                .OpenAsync(Ct);
            engine.SetCollection(new CollectionSpec("c", [FileSource.Create(Guid.NewGuid(), root, ScanPolicy.Documents)]));
            var run = await engine.SyncAsync("c", cancellationToken: Ct);
            Assert.Null(run.Exception);
            var documents = Assert.Single(run.Sources).Documents;
            Assert.Equal(2, documents.Reindexed);
            Assert.Equal(
                [
                    ("cut.bmp", EngineMessageCodes.DocumentDamaged), ("empty.webp", EngineMessageCodes.DocumentDamaged),
                    ("huge.png", EngineMessageCodes.DocumentTooComplex), ("notes.png", EngineMessageCodes.DocumentFormatUnsupported),
                ],
                documents.Rejected.Select(rejected => (rejected.Key, rejected.Reason.Code)).Order());
            var hit = Assert.Single((await engine.SearchAsync(new SearchQuery("JPEG", ["c"], SearchMode.Keyword), Ct)).Hits);
            Assert.Equal("photo.png", hit.Citation.Passage.DocumentKey);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
