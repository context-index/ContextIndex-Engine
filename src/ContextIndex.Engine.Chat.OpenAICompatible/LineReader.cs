// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>Splits a stream into lines and refuses an answer above a size. A line is valid until the next one is read.</summary>
internal sealed class LineReader(Func<Memory<byte>, ValueTask<int>> read, int maxBytes)
{
    private byte[] _buffer = new byte[16 * 1024];
    private int _start;
    private int _end;
    private long _total;
    private bool _complete;

    /// <summary>The next line without its end, or null after the last one.</summary>
    public async ValueTask<ReadOnlyMemory<byte>?> NextAsync()
    {
        var searched = _start;
        while (true)
        {
            var at = _buffer.AsSpan(searched, _end - searched).IndexOf((byte)'\n');
            if (at >= 0)
            {
                var line = _buffer.AsMemory(_start, searched + at - _start);
                _start = searched + at + 1;
                return WithoutReturn(line);
            }
            searched = _end;
            if (_complete)
            {
                var rest = _buffer.AsMemory(_start, _end - _start);
                _start = _end;
                if (rest.IsEmpty)
                {
                    // Not "cond ? null : line": null would become an empty line there.
                    return null;
                }
                return WithoutReturn(rest);
            }
            if (_end == _buffer.Length)
            {
                // Move the unfinished line to the beginning; it gets more room when it fills more than half.
                var length = _end - _start;
                var target = length > _buffer.Length / 2 ? new byte[_buffer.Length * 2] : _buffer;
                _buffer.AsSpan(_start, length).CopyTo(target);
                (_buffer, _start, _end, searched) = (target, 0, length, length);
            }
            var count = await read(_buffer.AsMemory(_end));
            _complete = count == 0;
            _end += count;
            _total += count;
            if (_total > maxBytes)
            {
                throw new ChatFailureException(EngineMessage.Create(EngineMessageCodes.WebResponseTooLarge, ("MaxBytes", maxBytes)));
            }
        }
    }

    private static ReadOnlyMemory<byte> WithoutReturn(ReadOnlyMemory<byte> line) => line.Span is [.., (byte)'\r'] ? line[..^1] : line;
}
