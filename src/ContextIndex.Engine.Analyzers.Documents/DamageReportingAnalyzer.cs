// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Documents;

/// <summary>
/// The ZIP, XML and HTML readers report a damaged document with many exceptions. This turns them into one with a code, also for a host that
/// calls an analyzer without the engine. A failure to read the source itself stays an <see cref="IOException"/>.
/// </summary>
internal sealed class DamageReportingAnalyzer(IDocumentAnalyzer inner) : IDocumentAnalyzer
{
    public string Id => inner.Id;

    public string Version => inner.Version;

    public IReadOnlyList<AnalyzerFormat> Formats => inner.Formats;

    public async ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default)
    {
        try
        {
            return await inner.AnalyzeAsync(kind, content, cancellationToken);
        }
        catch (Exception exception) when (exception is EndOfStreamException
            or not (IOException or OperationCanceledException or OutOfMemoryException or UnauthorizedAccessException or ObjectDisposedException))
        {
            throw Refusals.Damaged(kind, exception);
        }
    }
}
