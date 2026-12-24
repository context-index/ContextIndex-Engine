// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Indexing;

/// <summary>
/// The pages of a source during one run. Only the current page is in memory. As a connector it reads the documents of that page and takes
/// their text from it when it has it.
/// </summary>
internal sealed class PagedListing(IPagedSourceConnector connector) : ISourceConnector, IAsyncDisposable
{
    private readonly Dictionary<string, SourceEntry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> _keptKeys = new(StringComparer.Ordinal);
    private IAsyncEnumerator<SourcePage>? _pages;
    private int _known;

    public string Id => connector.Id;

    /// <summary>The page the run works on.</summary>
    public SourcePage Page => _pages!.Current;

    /// <summary>Its number in this run, from 1.</summary>
    public int Number { get; private set; }

    /// <summary>The documents listed so far.</summary>
    public int Listed { get; private set; }

    /// <summary>Called when the run begins with a page.</summary>
    public Action? PageTaken { get; set; }

    /// <summary>What is known of the number of documents: what the connector said, or at least those listed so far.</summary>
    public int Total => Math.Max(_known, Listed);

    public List<SkippedSourceEntry> Skipped { get; } = [];

    public List<SourceProblem> Problems { get; } = [];

    public List<UnreadSourcePart> UnreadParts { get; } = [];

    public List<SourceProblem> Notices { get; } = [];

    /// <summary>
    /// Reads the first page of the run. Returns false when the connector no longer accepts the cursor: the run then starts with the first
    /// page of the source.
    /// </summary>
    public async ValueTask<bool> StartAsync(string? cursor, CancellationToken cancellationToken)
    {
        _pages = connector.ReadPagesAsync(cursor, cancellationToken).GetAsyncEnumerator(cancellationToken);
        try
        {
            await _pages.MoveNextAsync();
            return true;
        }
        catch (SourceCursorException) when (cursor is not null)
        {
            await _pages.DisposeAsync();
        }
        _pages = connector.ReadPagesAsync(null, cancellationToken).GetAsyncEnumerator(cancellationToken);
        await _pages.MoveNextAsync();
        return false;
    }

    /// <summary>The documents of all pages, with a null after each page. The next page is read when the null has been dealt with.</summary>
    public async IAsyncEnumerable<SourceItem?> ItemsAsync()
    {
        do
        {
            Take(Page);
            foreach (var entry in Page.Entries)
            {
                yield return new SourceItem(entry.Key, entry.ChangeToken);
            }
            yield return null;
        }
        while (await _pages!.MoveNextAsync());
    }

    private void Take(SourcePage page)
    {
        Number++;
        _entries.Clear();
        foreach (var entry in page.Entries)
        {
            _entries.TryAdd(entry.Key, entry);
        }
        if (page.RemainingCount is { } remaining)
        {
            _known = Listed + remaining;
        }
        Listed += page.Entries.Count;
        Skipped.AddRange(page.Skipped);
        _keptKeys.UnionWith(IndexPipeline.StillExisting(page.Skipped));
        Problems.AddRange(page.Problems);
        UnreadParts.AddRange(page.UnreadParts);
        Notices.AddRange(page.Notices);
        PageTaken?.Invoke();
    }

    /// <summary>An entry of the current page.</summary>
    public SourceEntry EntryOf(string key) => _entries[key];

    /// <summary>Whether a stored document that no page has stays: it was skipped, or its part could not be read.</summary>
    public bool Keeps(string key) => _keptKeys.Contains(key) || IndexPipeline.IsInUnreadPart(UnreadParts, key);

    public ValueTask<SourceScan> ScanAsync(CancellationToken cancellationToken = default) => connector.ScanAsync(cancellationToken);

    public ValueTask<SourceContent> ReadAsync(SourceEntry entry, CancellationToken cancellationToken = default) =>
        Page.Texts.TryGetValue(entry.Key, out var text)
            ? ValueTask.FromResult(SourceContent.FromText(text))
            : connector.ReadAsync(entry, cancellationToken);

    public ValueTask DisposeAsync() => _pages?.DisposeAsync() ?? ValueTask.CompletedTask;
}
