// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Buffers.Binary;
using System.Text;

// Answers every file with one page "fake <length>". A file that contains "WRONG-REQUEST" gets the answer of another request; after a file
// that contains "UNASKED" the helper writes bytes nobody asked for.
using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();
output.Write("contextindex-pdf-2\n"u8);
output.Flush();
var header = new byte[sizeof(long) + sizeof(int)];
while (input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length)
{
    var request = BinaryPrimitives.ReadInt64LittleEndian(header);
    var file = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(sizeof(long)))];
    input.ReadExactly(file);
    var text = Encoding.Latin1.GetString(file);
    var answer = Encoding.UTF8.GetBytes($$"""{"Pages":[{"Number":1,"Text":"fake {{file.Length}}"}]}""");
    BinaryPrimitives.WriteInt64LittleEndian(header, text.Contains("WRONG-REQUEST", StringComparison.Ordinal) ? request + 1 : request);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(sizeof(long)), answer.Length);
    output.Write(header);
    output.Write(answer);
    if (text.Contains("UNASKED", StringComparison.Ordinal))
    {
        output.Write("unasked"u8);
    }
    output.Flush();
}
