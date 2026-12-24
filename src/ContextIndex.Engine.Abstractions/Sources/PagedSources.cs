// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;

namespace ContextIndex.Engine.Sources;

/// <summary>
/// A connector that lists its documents page by page, for a source that is too large or too slow to list as a whole. An index run commits
/// every page, stores the cursor of the next one as its checkpoint, and an interrupted run goes on there. Implement
/// <see cref="ReadPageAsync"/> and <see cref="ISourceConnector.ReadAsync"/>; <see cref="ISourceConnector.ScanAsync"/> has an implementation that
/// reads all pages.
/// </summary>
public interface IPagedSourceConnector : ISourceConnector
{
    /// <summary>
    /// Lists the page a cursor names. The documents may come in any order, but every document on one page only.
    /// <list type="bullet">
    /// <item>A problem with one part of the source belongs into <see cref="SourcePage.UnreadParts"/>, so that the other parts go on. An exception
    /// fails the source; the pages before it stay committed, and the next run asks for the same page again.</item>
    /// <item>A cursor can be days old and from another process. Throw <see cref="SourceCursorException"/> when it is no longer usable, for example
    /// because the selection of the source has changed: the run then starts with the first page.</item>
    /// </list>
    /// </summary>
    /// <param name="cursor">The <see cref="SourcePage.NextCursor"/> of the page before; null: the first page.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    ValueTask<SourcePage> ReadPageAsync(string? cursor, CancellationToken cancellationToken = default);

    /// <inheritdoc/>
    async ValueTask<SourceScan> ISourceConnector.ScanAsync(CancellationToken cancellationToken)
    {
        var entries = new List<SourceEntry>();
        var skipped = new List<SkippedSourceEntry>();
        var problems = new List<SourceProblem>();
        var unreadParts = new List<UnreadSourcePart>();
        var notices = new List<SourceProblem>();
        await foreach (var page in this.ReadPagesAsync(null, cancellationToken))
        {
            entries.AddRange(page.Entries);
            skipped.AddRange(page.Skipped);
            problems.AddRange(page.Problems);
            unreadParts.AddRange(page.UnreadParts);
            notices.AddRange(page.Notices);
        }
        return new SourceScan([.. entries.OrderBy(entry => entry.Key, StringComparer.Ordinal)])
        {
            Skipped = skipped, Problems = problems, UnreadParts = unreadParts, Notices = notices,
        };
    }
}

/// <summary>One page of a source (<see cref="IPagedSourceConnector"/>).</summary>
public sealed class SourcePage
{
    /// <summary>The longest cursor, in characters.</summary>
    public const int MaxCursorLength = 8_192;

    /// <summary>Creates a page.</summary>
    /// <param name="entries">Its documents, in any order; may be empty also when more pages follow.</param>
    /// <param name="nextCursor">See <see cref="NextCursor"/>.</param>
    public SourcePage(IReadOnlyList<SourceEntry> entries, string? nextCursor)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Entries = entries;
        NextCursor = nextCursor;
    }

    /// <summary>The documents of the page.</summary>
    public IReadOnlyList<SourceEntry> Entries { get; }

    /// <summary>
    /// Names the next page; null: this is the last one. Only the connector knows what it means: the engine stores it and gives it back. It is
    /// 1 to <see cref="MaxCursorLength"/> characters of valid Unicode and must not hold a secret: the store keeps it as a meta value.
    /// </summary>
    public string? NextCursor { get; }

    /// <summary>
    /// Texts the connector already has, by document key. The other documents are read with <see cref="ISourceConnector.ReadAsync"/>, which must
    /// also be able to read these: other reads than an index run use it.
    /// </summary>
    public IReadOnlyDictionary<string, string> Texts { get; init; } = new Dictionary<string, string>();

    /// <summary>How many documents this page and all pages after it have, when that is cheap to know. For the progress only.</summary>
    public int? RemainingCount { get; init; }

    /// <summary>See <see cref="SourceScan.Skipped"/>.</summary>
    public IReadOnlyList<SkippedSourceEntry> Skipped { get; init; } = [];

    /// <summary>See <see cref="SourceScan.Problems"/>: with one, on any page, the run removes nothing.</summary>
    public IReadOnlyList<SourceProblem> Problems { get; init; } = [];

    /// <summary>See <see cref="SourceScan.UnreadParts"/>.</summary>
    public IReadOnlyList<UnreadSourcePart> UnreadParts { get; init; } = [];

    /// <summary>See <see cref="SourceScan.Notices"/>.</summary>
    public IReadOnlyList<SourceProblem> Notices { get; init; } = [];
}

/// <summary>
/// A part of a source that could not be read, for example one database of several. The run keeps the documents of the part and still
/// removes missing documents of the other parts.
/// </summary>
/// <param name="KeyPrefix">
/// How the keys of its documents begin (ordinal). End it with the separator of your keys, otherwise <c>sales</c> also names the documents of
/// <c>sales-archive</c>. An empty one names every document.
/// </param>
/// <param name="Message">What happened, without key or path.</param>
public sealed record UnreadSourcePart(string KeyPrefix, EngineMessage Message);

/// <summary>A connector does not accept a cursor (any more). The message does not contain the cursor.</summary>
public sealed class SourceCursorException(Exception? innerException = null)
    : IOException(new EngineMessage(EngineMessageCodes.SourceCursorRefused).EnglishText, innerException), IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = new(EngineMessageCodes.SourceCursorRefused);
}

/// <summary>Reads the pages of a connector.</summary>
public static class PagedSourceConnectorExtensions
{
    /// <summary>All pages from a cursor on. The next page is asked for when the caller is done with the one before.</summary>
    /// <param name="connector">The connector.</param>
    /// <param name="cursor">Where to start; null: the first page.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">
    /// The connector broke the contract: no page, a cursor that is empty or too long, or one it has given before, which would never end.
    /// </exception>
    public static IAsyncEnumerable<SourcePage> ReadPagesAsync(
        this IPagedSourceConnector connector, string? cursor = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return ReadAsync(connector, cursor, cancellationToken);
    }

    private static async IAsyncEnumerable<SourcePage> ReadAsync(
        IPagedSourceConnector connector, string? cursor, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        if (cursor is not null)
        {
            used.Add(cursor);
        }
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await connector.ReadPageAsync(cursor, cancellationToken)
                ?? throw new InvalidOperationException("The connector returned no page.");
            cursor = page.NextCursor;
            if (cursor is { Length: 0 or > SourcePage.MaxCursorLength })
            {
                throw new InvalidOperationException("The connector returned a cursor that is empty or too long.");
            }
            if (cursor is not null && !used.Add(cursor))
            {
                throw new InvalidOperationException("The connector returned the same cursor twice.");
            }
            yield return page;
        }
        while (cursor is not null);
    }
}
