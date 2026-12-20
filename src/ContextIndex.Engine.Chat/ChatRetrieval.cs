// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Stores;

namespace ContextIndex.Engine.Chat;

/// <summary>Where a question is searched.</summary>
/// <param name="CollectionIds">The collections.</param>
public sealed record ChatSearchScope(IReadOnlyList<string> CollectionIds)
{
    /// <summary>The stores to search when the engine has several; null: all.</summary>
    public IReadOnlyList<StoreTarget>? Stores { get; init; }

    /// <summary>Only documents of these sources; null: every source.</summary>
    public IReadOnlyList<Guid>? SourceIds { get; init; }

    /// <summary>Only documents of these kinds; null: every kind.</summary>
    public IReadOnlyList<string>? Kinds { get; init; }

    /// <summary>Only documents in these languages; null: every language.</summary>
    public IReadOnlyList<string>? Languages { get; init; }

    /// <summary>How passages are found.</summary>
    public SearchMode Mode { get; init; } = SearchMode.Hybrid;

    /// <summary>The most passages to find. The token budget can leave some of them out of the prompt.</summary>
    public int MaxPassages { get; init; } = 8;
}

/// <summary>A found passage.</summary>
/// <param name="Hit">The search hit with the passage and where it comes from.</param>
public sealed record ChatPassage(SearchHit Hit)
{
    /// <summary>The store of the passage when the engine has several.</summary>
    public string? StoreId { get; init; }
}

/// <summary>The passages for a question, best first.</summary>
/// <param name="Passages">The passages, best first.</param>
public sealed record ChatRetrievalResult(IReadOnlyList<ChatPassage> Passages)
{
    /// <summary>Why passages may be missing.</summary>
    public IReadOnlyList<EngineMessage> Warnings { get; init; } = [];
}

/// <summary>
/// Finds the passages for a question. A host wraps <see cref="EngineChatRetriever"/> to check permissions, mask secrets or add its own ranking.
/// </summary>
public interface IChatRetriever
{
    /// <summary>Finds passages.</summary>
    ValueTask<ChatRetrievalResult> RetrieveAsync(string text, ChatSearchScope scope, CancellationToken cancellationToken = default);
}

/// <summary>Searches an <see cref="IndexEngine"/> with one store or several. The engine stays the caller's: it is not disposed.</summary>
public sealed class EngineChatRetriever : IChatRetriever
{
    private readonly IndexEngine _engine;

    /// <summary>Creates a retriever over an open engine.</summary>
    public EngineChatRetriever(IndexEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        _engine = engine;
    }

    /// <summary>Finds passages. Of a longer text the first <see cref="SearchQuery.MaxTextLength"/> code units are searched.</summary>
    public async ValueTask<ChatRetrievalResult> RetrieveAsync(
        string text, ChatSearchScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(scope);
        var query = new SearchQuery(PromptText.Cut(text, SearchQuery.MaxTextLength), scope.CollectionIds, scope.Mode)
        {
            SourceIds = scope.SourceIds,
            Kinds = scope.Kinds,
            Languages = scope.Languages,
            Limit = scope.MaxPassages,
            // Several passages of one document can be needed for one answer.
            GroupByDocument = false,
        };
        if (_engine.Stores is null)
        {
            if (scope.Stores is not null)
            {
                throw new ArgumentException("The engine has one store: the scope must not name stores.", nameof(scope));
            }
            var result = await _engine.SearchAsync(query, cancellationToken);
            return new ChatRetrievalResult([.. result.Hits.Select(hit => new ChatPassage(hit))]) { Warnings = result.Warnings };
        }
        var results = await _engine.SearchStoresAsync(query, scope.Stores, cancellationToken);
        return new ChatRetrievalResult([.. results.Hits.Select(hit => new ChatPassage(hit.Hit) { StoreId = hit.StoreId })])
        {
            Warnings = [.. results.Warnings, .. results.Failures.Select(failure => failure.Reason)],
        };
    }
}
