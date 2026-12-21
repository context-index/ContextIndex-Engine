// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers;
using System.Text;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Indexing;

/// <summary>
/// Reads a range of lines of a document from its source. The text is decoded as <see cref="TextDocumentReader"/> decodes it for the index: a
/// document up to the buffer size at once (<see cref="TextDecoder.Decode"/>), a larger one as a stream that is read only up to the last asked
/// line. Memory stays within the buffer and <see cref="SourceLines.MaxCharacters"/>, whatever the length of a line.
/// </summary>
internal static class SourceLineReader
{
    /// <summary>Enough for every check of <see cref="TextDecoder.Sniff"/>.</summary>
    private const int SniffBytes = 1 << 16;

    private const int BlockCharacters = 1 << 14;

    /// <summary>Refuses a range that is not 1-based, ends before it starts or is longer than <see cref="SourceLines.MaxLines"/>.</summary>
    public static void Check(LineRange lines)
    {
        if (lines.Start < 1 || lines.End < lines.Start || (long)lines.End - lines.Start + 1 > SourceLines.MaxLines)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lines), $"A range from line 1 on, its end not before its start, at most {SourceLines.MaxLines} lines.");
        }
    }

    public static async ValueTask<SourceLines> ReadAsync(
        ISourceConnector connector, SourceEntry entry, LineRange lines, int bufferBytes, CancellationToken cancellationToken)
    {
        Check(lines);
        Encoding encoding = TextDecoder.Utf8Strict;
        var bomLength = 0;
        await using (var content = await OpenAsync(connector, entry, cancellationToken))
        {
            if (content.Text is { } text)
            {
                return await CutAsync(new StringReader(text), lines, cancellationToken);
            }
            var stream = content.Stream!;
            var buffer = ArrayPool<byte>.Shared.Rent(bufferBytes + 1);
            try
            {
                var length = await FillAsync(stream, buffer.AsMemory(0, bufferBytes + 1), cancellationToken);
                if (length <= bufferBytes)
                {
                    var decoded = TextDecoder.Decode(buffer.AsSpan(0, length), detectGenerated: false);
                    return decoded.Outcome == DecodeOutcome.Binary
                        ? throw NotText()
                        : await CutAsync(new StringReader(decoded.Content), lines, cancellationToken);
                }
                if (TextDecoder.Sniff(buffer.AsSpan(0, Math.Min(length, SniffBytes)), detectGenerated: false) == DecodeOutcome.Binary)
                {
                    throw NotText();
                }
                // As the index reads a large text: invalid UTF-16 and UTF-32 is replaced, UTF-8 is strict.
                var bom = TextDecoder.EncodingFromBom(buffer.AsSpan(0, length));
                encoding = bom is { Encoding: not UTF8Encoding } other ? TextDecoder.Lenient(other.Encoding) : TextDecoder.Utf8Strict;
                bomLength = bom?.BomLength ?? 0;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        while (true)
        {
            // The stream is opened again, as the index does for a large text: a connector need not give a seekable one.
            await using var content = await OpenAsync(connector, entry, cancellationToken);
            var stream = content.Stream ?? throw new SourceReadException(new EngineMessage(EngineMessageCodes.SourceDocumentChanged));
            await FillAsync(stream, new byte[bomLength], cancellationToken);
            using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: false);
            try
            {
                return await CutAsync(reader, lines, cancellationToken);
            }
            catch (DecoderFallbackException) when (encoding != TextDecoder.Fallback)
            {
                // As the index: bytes that are no UTF-8 mean another encoding.
                encoding = TextDecoder.Fallback;
            }
            catch (Exception exception) when (IsReadFailure(exception))
            {
                throw Unreadable(exception);
            }
        }
    }

    /// <summary>Reads up to the end of the last asked line and keeps only the asked lines.</summary>
    private static async ValueTask<SourceLines> CutAsync(TextReader reader, LineRange lines, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var block = new char[BlockCharacters];
        long line = 1;
        var lineHasText = false;
        var lineWritten = false;
        var last = 0;
        int read;
        while ((read = await reader.ReadAsync(block.AsMemory(), cancellationToken)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                var c = block[i];
                var inRange = line >= lines.Start && line <= lines.End;
                if (inRange && !lineWritten)
                {
                    // The break before a line is written when the line begins, so that the last one gets none.
                    if (last > 0)
                    {
                        if (text.Length >= SourceLines.MaxCharacters)
                        {
                            return new SourceLines(text.ToString(), new LineRange(lines.Start, last), Truncated: true);
                        }
                        text.Append('\n');
                    }
                    lineWritten = true;
                    last = (int)line;
                }
                if (c == '\n')
                {
                    if (inRange && text.Length > 0 && text[^1] == '\r' && lineHasText)
                    {
                        text.Length--;
                    }
                    if (line == lines.End)
                    {
                        return new SourceLines(text.ToString(), new LineRange(lines.Start, last), Truncated: false);
                    }
                    line++;
                    lineHasText = false;
                    lineWritten = false;
                    continue;
                }
                lineHasText = true;
                if (inRange)
                {
                    if (text.Length >= SourceLines.MaxCharacters)
                    {
                        return new SourceLines(text.ToString(), new LineRange(lines.Start, last), Truncated: true);
                    }
                    text.Append(c);
                }
            }
        }
        // The end of the document; a final break starts no new line.
        var documentLines = lineHasText ? line : line - 1;
        return new SourceLines(text.ToString(), last == 0 ? null : new LineRange(lines.Start, last), Truncated: false)
        {
            EndOfDocument = documentLines < lines.End,
        };
    }

    private static async ValueTask<SourceContent> OpenAsync(ISourceConnector connector, SourceEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            return await connector.ReadAsync(entry, cancellationToken);
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            throw Unreadable(exception);
        }
    }

    private static async ValueTask<int> FillAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            return await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            throw Unreadable(exception);
        }
    }

    private static bool IsReadFailure(Exception exception) =>
        exception is (IOException and not SourceReadException) or UnauthorizedAccessException;

    private static SourceReadException Unreadable(Exception exception) =>
        new(new EngineMessage(EngineMessageCodes.SourceDocumentUnreadable), exception);

    private static SourceReadException NotText() => new(new EngineMessage(EngineMessageCodes.DocumentNotText));
}
