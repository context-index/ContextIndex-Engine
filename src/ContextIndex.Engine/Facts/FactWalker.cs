// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Facts;

/// <summary>
/// One <see cref="FactWalk"/>, breadth first. Every level asks the store for the relations of its things, up to 1,000 keys at once, and for the
/// collections that declare their targets. All collection ids are those of the application.
/// </summary>
internal sealed class FactWalker(IndexStoreBase reader, CollectionScope scope, FactWalk walk)
{
    private const int MaxDepth = 8;
    private const int MaxRelations = 10_000;

    /// <summary>The most keys of one query (<see cref="FactQuery.Keys"/>).</summary>
    private const int KeysPerQuery = 1_000;

    private const int SmallestPage = 100;

    /// <summary>How many times larger the next page of the same query is.</summary>
    private const int PageGrowth = 4;

    /// <summary>A page of declarations that is not full has all of them; the many declarations of a common key are not read to the end.</summary>
    private const int DeclarationPage = 2_000;

    /// <summary>How many relations are read for each one that belongs to the walk.</summary>
    private const int ReadFactor = 10;

    private readonly Dictionary<FactNode, Reached> _reached = [];
    private readonly List<FactNode> _nodes = [];
    private readonly HashSet<long> _relationIds = [];
    private readonly List<StoredFact> _relations = [];

    /// <summary>The collections that declare a key, for every key the walk has asked for.</summary>
    private readonly Dictionary<string, HashSet<string>> _declared = new(StringComparer.Ordinal);

    private readonly long _maxRead = Math.Max(MaxRelations, (long)walk.MaxRelations * ReadFactor);
    private long _read;
    private bool _isTruncated;

    private sealed class Reached(int depth, int certainty, bool isFollowed)
    {
        public int Depth { get; } = depth;

        public int Certainty { get; set; } = certainty;

        public bool IsFollowed { get; set; } = isFollowed;
    }

    public static void Check(FactWalk walk, IReadOnlyList<string> collectionIds)
    {
        ArgumentNullException.ThrowIfNull(walk.Start, nameof(walk));
        if (walk.Start.Count is 0 or > KeysPerQuery
            || walk.Start.Any(node => node?.Key is null || !collectionIds.Contains(node.CollectionId, StringComparer.Ordinal)))
        {
            throw new ArgumentException("A walk starts at 1 to 1,000 keys in collections of its filter.", nameof(walk));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(walk.MaxDepth, 1, nameof(walk));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(walk.MaxDepth, MaxDepth, nameof(walk));
        ArgumentOutOfRangeException.ThrowIfLessThan(walk.MaxRelations, 1, nameof(walk));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(walk.MaxRelations, MaxRelations, nameof(walk));
        ArgumentOutOfRangeException.ThrowIfLessThan(walk.MinCertainty, 0, nameof(walk));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(walk.MinCertainty, DocumentFact.MaxCertainty, nameof(walk));
        if (!Enum.IsDefined(walk.Direction))
        {
            throw new ArgumentOutOfRangeException(nameof(walk));
        }
    }

    public async ValueTask<FactGraph> RunAsync(CancellationToken cancellationToken)
    {
        foreach (var node in walk.Start)
        {
            Reach(node, 0, DocumentFact.MaxCertainty, isFollowed: true);
        }
        for (var depth = 0; depth < walk.MaxDepth && !_isTruncated; depth++)
        {
            FactNode[] level = [.. _nodes.Where(node => _reached[node] is { IsFollowed: true } reached && reached.Depth == depth)];
            if (level.Length == 0)
            {
                break;
            }
            if (walk.Direction != FactDirection.Incoming)
            {
                await FollowOutgoingAsync(level, depth, cancellationToken);
            }
            if (walk.Direction != FactDirection.Outgoing && !_isTruncated)
            {
                await FollowIncomingAsync(level, depth, cancellationToken);
            }
        }
        return new FactGraph(
            [.. _nodes.Select(node => new FactGraphNode(node, _reached[node].Depth, _reached[node].Certainty))], _relations, _isTruncated);
    }

    private async ValueTask FollowOutgoingAsync(FactNode[] level, int depth, CancellationToken cancellationToken)
    {
        // A relation belongs to the key in its own collection, so every collection is asked for its own keys only.
        foreach (var collection in level.GroupBy(node => node.CollectionId, StringComparer.Ordinal))
        {
            foreach (var keys in collection.Select(node => node.Key).Chunk(KeysPerQuery))
            {
                var query = Relations(walk.Filter with { CollectionIds = [collection.Key] }) with { Keys = keys };
                await foreach (var page in PagesAsync(query, cancellationToken))
                {
                    await FindDeclarationsAsync(page.Select(TargetOf).OfType<FactNode>().Select(node => node.Key), cancellationToken);
                    foreach (var relation in page)
                    {
                        if (!Add(relation))
                        {
                            return;
                        }
                        var from = _reached[new FactNode(relation.CollectionId, relation.Fact.Key)];
                        foreach (var target in LeadsTo(relation))
                        {
                            Reach(target, depth + 1, Math.Min(from.Certainty, relation.Fact.Certainty),
                                isFollowed: _declared[target.Key].Contains(target.CollectionId));
                        }
                    }
                }
                if (_isTruncated)
                {
                    return;
                }
            }
        }
    }

    private async ValueTask FollowIncomingAsync(FactNode[] level, int depth, CancellationToken cancellationToken)
    {
        foreach (var keys in level.Select(node => node.Key).Distinct(StringComparer.Ordinal).Chunk(KeysPerQuery))
        {
            // Where a key is declared decides which of the relations with this target lead to the thing of this level.
            await FindDeclarationsAsync(keys, cancellationToken);
            await foreach (var page in PagesAsync(Relations(walk.Filter) with { Targets = keys }, cancellationToken))
            {
                foreach (var relation in page)
                {
                    // The path of a relation that leads to several things of this level is as certain as the best of them.
                    int? certainty = null;
                    foreach (var target in LeadsTo(relation))
                    {
                        if (_reached.TryGetValue(target, out var to) && to.Depth == depth && to.IsFollowed)
                        {
                            certainty = Math.Max(certainty ?? 0, to.Certainty);
                        }
                    }
                    if (certainty is null)
                    {
                        continue;
                    }
                    if (!Add(relation))
                    {
                        return;
                    }
                    Reach(new FactNode(relation.CollectionId, relation.Fact.Key), depth + 1, Math.Min(certainty.Value, relation.Fact.Certainty),
                        isFollowed: true);
                }
            }
            if (_isTruncated)
            {
                return;
            }
        }
    }

    private FactQuery Relations(SearchFilter filter) => new(filter)
    {
        Shape = FactShape.Relations,
        Kinds = walk.Kinds,
        MinCertainty = walk.MinCertainty,
        LinkScope = walk.Filter.CollectionIds,
    };

    /// <summary>
    /// The pages of a query. The first is as large as the relations still allowed. Every further one is larger than the one before: most relations
    /// read did not belong to the walk then, and a store may have to find all matches again for each page. Ends the walk when it has read too many.
    /// </summary>
    private async IAsyncEnumerable<IReadOnlyList<StoredFact>> PagesAsync(
        FactQuery query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // One more than allowed tells whether there are more.
        for (var limit = walk.MaxRelations - _relations.Count + 1; ; limit *= PageGrowth)
        {
            limit = Math.Clamp(limit, SmallestPage, IndexStoreBase.MaxListLimit);
            var page = await FactReads.FindAsync(reader, scope, query with { Limit = limit }, cancellationToken);
            _read += page.Items.Count;
            yield return page.Items;
            if (page.NextCursor is not { } next)
            {
                yield break;
            }
            if (_read >= _maxRead)
            {
                _isTruncated = true;
                yield break;
            }
            query = query with { AfterId = next };
        }
    }

    /// <summary>False when the walk has all relations it may have; it then ends.</summary>
    private bool Add(StoredFact relation)
    {
        if (_relationIds.Contains(relation.Id))
        {
            return true;
        }
        if (_relations.Count == walk.MaxRelations)
        {
            _isTruncated = true;
            return false;
        }
        _relationIds.Add(relation.Id);
        _relations.Add(relation);
        return true;
    }

    private void Reach(FactNode node, int depth, int certainty, bool isFollowed)
    {
        if (!_reached.TryGetValue(node, out var reached))
        {
            _reached.Add(node, new Reached(depth, certainty, isFollowed));
            _nodes.Add(node);
        }
        else if (reached.Depth == depth)
        {
            reached.Certainty = Math.Max(reached.Certainty, certainty);
            reached.IsFollowed |= isFollowed;
        }
    }

    /// <summary>The link of a relation, or its target in its own collection; null when it leads nowhere the reader may see.</summary>
    private static FactNode? TargetOf(StoredFact relation) =>
        relation.IsLinkHidden ? null
        : relation.Fact.Link is not { } link ? new FactNode(relation.CollectionId, relation.Fact.Target!)
        : link.Key is null ? null
        : new FactNode(link.CollectionId ?? relation.CollectionId, link.Key);

    /// <summary>The things a relation leads to. The declarations of its target are known.</summary>
    private IEnumerable<FactNode> LeadsTo(StoredFact relation)
    {
        if (TargetOf(relation) is not { } target)
        {
            return [];
        }
        // A link is a decision. Without one, a key that its own collection does not declare is looked for in the others.
        return relation.Fact.Link is not null || _declared[target.Key] is not { Count: > 0 } collections || collections.Contains(target.CollectionId)
            ? [target]
            : collections.Order(StringComparer.Ordinal).Select(collectionId => new FactNode(collectionId, target.Key));
    }

    private async ValueTask FindDeclarationsAsync(IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        foreach (var chunk in keys.Where(key => !_declared.ContainsKey(key)).Distinct(StringComparer.Ordinal).ToArray().Chunk(KeysPerQuery))
        {
            foreach (var key in chunk)
            {
                _declared.Add(key, new HashSet<string>(StringComparer.Ordinal));
            }
            if (await FindDeclarationsAsync(walk.Filter, chunk, null, DeclarationPage, cancellationToken) is null)
            {
                continue;
            }
            // Some keys have very many declarations. One is enough for each collection, so a key that was found is not asked for again.
            foreach (var collectionId in scope.StoredIds.Keys)
            {
                var filter = walk.Filter with { CollectionIds = [collectionId] };
                long? after = null;
                string[] left = chunk;
                while ((left = [.. left.Where(key => !_declared[key].Contains(collectionId))]).Length > 0)
                {
                    after = await FindDeclarationsAsync(filter, left, after, Math.Clamp(left.Length * 2, SmallestPage, DeclarationPage), cancellationToken);
                    if (after is null)
                    {
                        break;
                    }
                }
            }
        }
    }

    /// <summary>Reads one page of declarations. Returns the cursor of the next one.</summary>
    private async ValueTask<long?> FindDeclarationsAsync(
        SearchFilter filter, string[] keys, long? after, int limit, CancellationToken cancellationToken)
    {
        var page = await FactReads.FindAsync(
            reader, scope, new FactQuery(filter) { Shape = FactShape.Declarations, Keys = keys, AfterId = after, Limit = limit }, cancellationToken);
        foreach (var declaration in page.Items)
        {
            _declared[declaration.Fact.Key].Add(declaration.CollectionId);
        }
        return page.NextCursor;
    }
}
