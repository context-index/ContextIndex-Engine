// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Sources;

/// <summary>
/// Lists and reads the documents of one source: files, database objects, books. A connector is strictly read-only and
/// needs no path, line or file hash; the file scanner is one connector among others. One instance serves one source.
/// <see cref="IPagedSourceConnector"/> lists a large source page by page.
/// </summary>
public interface ISourceConnector
{
    /// <summary>Stable id of the connector type, for example <c>filesystem</c>.</summary>
    string Id { get; }

    /// <summary>
    /// Lists the source. Problems with single documents are part of the result, not exceptions; a scan with
    /// <see cref="SourceScan.IsComplete"/> = false must not be used to delete missing documents.
    /// </summary>
    ValueTask<SourceScan> ScanAsync(CancellationToken cancellationToken = default);

    /// <summary>Reads one listed document. Throws <see cref="SourceReadException"/> when it cannot or must not be read (any more).</summary>
    ValueTask<SourceContent> ReadAsync(SourceEntry entry, CancellationToken cancellationToken = default);
}

/// <summary>One listed document.</summary>
/// <param name="Key">Opaque key, unique in the source (<see cref="DocumentKey"/>).</param>
/// <param name="ChangeToken">Cheap identity of the revision (<see cref="Engine.ChangeToken"/>), or null when the content must be read.</param>
public sealed record SourceEntry(string Key, string? ChangeToken)
{
    /// <summary>Open document kind (<see cref="DocumentKind"/>) when the connector knows it without reading.</summary>
    public string? Kind { get; init; }

    /// <summary>Size in bytes when the connector knows it.</summary>
    public long? SizeBytes { get; init; }

    /// <summary>Last change when the connector knows it.</summary>
    public DateTimeOffset? ModifiedAt { get; init; }
}

/// <summary>The result of a scan. <see cref="Entries"/> are ordered by key (ordinal).</summary>
/// <param name="Entries">The documents of the source, ordered by key (ordinal).</param>
public sealed record SourceScan(IReadOnlyList<SourceEntry> Entries)
{
    /// <summary>Selected documents that were left out on purpose; never silent.</summary>
    public IReadOnlyList<SkippedSourceEntry> Skipped { get; init; } = [];

    /// <summary>Parts of the source that could not be listed: the scan is incomplete.</summary>
    public IReadOnlyList<SourceProblem> Problems { get; init; } = [];

    /// <summary>
    /// Parts of the source that could not be read, when the connector knows how the keys of their documents begin: only their documents are
    /// kept, and missing documents of the other parts are removed. The scan is incomplete.
    /// </summary>
    public IReadOnlyList<UnreadSourcePart> UnreadParts { get; init; } = [];

    /// <summary>Remarks that do not make the scan incomplete, for example an invalid ignore pattern.</summary>
    public IReadOnlyList<SourceProblem> Notices { get; init; } = [];

    /// <summary>False when a part of the source could not be listed. Documents missing from such a scan may still exist: keep them.</summary>
    public bool IsComplete => Problems.Count == 0 && UnreadParts.Count == 0;

    /// <summary>True when the source holds files of a cloud drive, so that reading may download them.</summary>
    public bool IsCloudBacked { get; init; }
}

/// <summary>Why a selected document was not listed.</summary>
public enum SourceSkipReason
{
    /// <summary>Larger than the size limit of the source.</summary>
    TooLarge,

    /// <summary>The content is only in the cloud and the source is configured not to download it.</summary>
    CloudPlaceholder,

    /// <summary>A link the source is configured not to follow, or one that is broken or leads back to a folder above it.</summary>
    Link,
}

/// <summary>A selected document (or a link to a folder) that was not listed.</summary>
/// <param name="Key">The key the entry would have had.</param>
/// <param name="Reason">Why it was left out.</param>
/// <param name="SizeBytes">Its size, when known.</param>
public sealed record SkippedSourceEntry(string Key, SourceSkipReason Reason, long? SizeBytes = null);

/// <summary>
/// A problem with one part of a source. The message contains neither key nor path; <see cref="Key"/> says where it happened and is
/// null for the source itself.
/// </summary>
/// <param name="Key">Where the problem happened; null for the source itself.</param>
/// <param name="Message">What happened, without key or path.</param>
public sealed record SourceProblem(string? Key, EngineMessage Message);

/// <summary>The content of a document: text when the connector has text, otherwise a stream of bytes to decode or to parse.</summary>
public sealed class SourceContent : IAsyncDisposable
{
    private SourceContent(string? text, Stream? stream)
    {
        Text = text;
        Stream = stream;
    }

    /// <summary>The text, or null when <see cref="Stream"/> is set.</summary>
    public string? Text { get; }

    /// <summary>The bytes, or null when <see cref="Text"/> is set. Disposed with this object.</summary>
    public Stream? Stream { get; }

    /// <summary>Content the connector already has as text.</summary>
    public static SourceContent FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new SourceContent(text, null);
    }

    /// <summary>Content as bytes; the stream is disposed with the returned object.</summary>
    public static SourceContent FromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new SourceContent(null, stream);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => Stream?.DisposeAsync() ?? ValueTask.CompletedTask;
}

/// <summary>A document of a source cannot or must not be read. The message contains neither key nor path.</summary>
public sealed class SourceReadException(EngineMessage message, Exception? innerException = null)
    : IOException(message.EnglishText, innerException), IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = message;
}
