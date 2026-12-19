// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Analyzers.Code;

/// <summary>
/// Base of the analyzers: the text stays the source text and the analyzer only finds its headings. A syntax error is never a reason to
/// refuse a file, because code under work has them.
/// </summary>
internal abstract class CodeAnalyzer(string id, string version, CodeAnalyzerOptions options, params string[] kinds) : IDocumentAnalyzer
{
    protected CodeAnalyzerOptions Options => options;

    public string Id => id;

    public string Version => version;

    public IReadOnlyList<AnalyzerFormat> Formats { get; } =
        [.. kinds.Select(kind => new AnalyzerFormat(kind, options.MaxFileBytes) { IsText = true, ReadLargerAsText = true })];

    public ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = content.Text ?? TextDecoder.Decode(ReadAll(content.Stream!), detectGenerated: false).Content;
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var outline = new Outline(text, cancellationToken);
        Read(kind, text, outline, cancellationToken);
        return ValueTask.FromResult(new AnalyzedDocument(text) { Title = outline.Title, Headings = outline.Headings, HasSourceLines = true });
    }

    /// <summary>Finds the title and the headings.</summary>
    protected abstract void Read(string kind, string text, Outline outline, CancellationToken cancellationToken);

    /// <summary>The engine has checked the number of bytes.</summary>
    private static byte[] ReadAll(Stream stream)
    {
        var bytes = new byte[checked((int)stream.Length)];
        return bytes[..stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)];
    }
}
