// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Analyzers.Code;

/// <summary>
/// JSON, also <c>package.json</c>: the keys of the first level and the objects and lists of the second one. What stands behind an error
/// has no headings. The reader of .NET keeps its nesting on the heap.
/// </summary>
internal sealed class JsonAnalyzer(CodeAnalyzerOptions options) : CodeAnalyzer("json", "1", options, "json")
{
    private const int MaxNameBytes = 1000;

    protected override void Read(string kind, string text, Outline outline, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(text.StartsWith('\uFEFF') ? text[1..] : text);
        var reader = new Utf8JsonReader(
            bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 100_000 });
        var line = 1;
        var counted = 0;
        var count = 0;
        string? key = null;
        var isObject = text.AsSpan().TrimStart("\uFEFF \t\n") is not ['[', ..];
        try
        {
            while (reader.Read())
            {
                if ((++count & 4095) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                if (isObject && reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth <= 2)
                {
                    var start = (int)reader.TokenStartIndex;
                    line += bytes.AsSpan(counted, start - counted).Count((byte)'\n');
                    counted = start;
                    key = reader.ValueSpan.Length <= MaxNameBytes ? reader.GetString() : null;
                    if (key is not null && reader.CurrentDepth == 1)
                    {
                        outline.Add(line, 1, key);
                    }
                    continue;
                }
                // The depth of an opening token is the one around it.
                if (key is not null && reader.CurrentDepth == 2 && reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    outline.Add(line, 2, key ?? "");
                }
                else if (key is "name" && reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.String && reader.ValueSpan.Length <= MaxNameBytes)
                {
                    outline.Title ??= Outline.Clean(reader.GetString() ?? "") is { Length: > 0 } name ? name : null;
                }
                key = null;
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // Not valid from here on (also several values in one file, or a name that is no valid text): the rest stays without headings.
        }
    }
}
