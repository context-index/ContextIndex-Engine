// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Searching;

/// <summary>Reciprocal rank fusion: a passage scores 1 / (<see cref="K"/> + rank) in every ranking that contains it, ranks from 1.</summary>
internal static class RankFusion
{
    /// <summary>
    /// The constant of reciprocal rank fusion. The larger it is, the more being in two rankings counts against being high in one: with 60,
    /// often used elsewhere, a passage at rank 40 of both came before the first of only one, and queries of unconnected words, which one
    /// search answers far better than the other, lost the right passage (<c>docs/MEASUREMENTS.md</c>).
    /// </summary>
    public const int K = 10;

    /// <summary>
    /// Fuses the rankings, best first: one keyword ranking and one vector ranking per model, each over all searched stores. A ranking
    /// per store would count the keyword search once per store and the vector search once. Equal scores are ordered by store, document
    /// id and chunk id, so the same indexes and query always give the same order.
    /// </summary>
    public static List<FusedHit> Fuse(
        IReadOnlyList<(int Store, KeywordHit Hit)> keywordRanking,
        IEnumerable<IReadOnlyList<(int Store, VectorHit Hit)>> vectorRankings)
    {
        var fused = new Dictionary<(int Store, long ChunkId), FusedHit>();

        FusedHit Add(int store, long chunkId, long documentId, int index)
        {
            if (!fused.TryGetValue((store, chunkId), out var hit))
            {
                fused[(store, chunkId)] = hit = new FusedHit(store, chunkId, documentId);
            }
            hit.Score += 1.0 / (K + index + 1);
            return hit;
        }

        for (var i = 0; i < keywordRanking.Count; i++)
        {
            var (store, hit) = keywordRanking[i];
            Add(store, hit.ChunkId, hit.DocumentId, i).KeywordScore = hit.Score;
        }
        foreach (var ranking in vectorRankings)
        {
            for (var i = 0; i < ranking.Count; i++)
            {
                var (store, hit) = ranking[i];
                Add(store, hit.ChunkId, hit.DocumentId, i).VectorScore = hit.Score;
            }
        }
        return
        [
            .. fused.Values.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Store).ThenBy(hit => hit.DocumentId).ThenBy(hit => hit.ChunkId),
        ];
    }

    /// <summary>Keeps the best passage of every document, in the given order, and counts the others.</summary>
    public static List<FusedHit> GroupByDocument(List<FusedHit> ordered)
    {
        var best = new Dictionary<(int Store, long DocumentId), FusedHit>();
        var grouped = new List<FusedHit>();
        foreach (var hit in ordered)
        {
            if (best.TryGetValue((hit.Store, hit.DocumentId), out var kept))
            {
                kept.OtherMatches++;
            }
            else
            {
                best[(hit.Store, hit.DocumentId)] = hit;
                grouped.Add(hit);
            }
        }
        return grouped;
    }
}

internal sealed class FusedHit(int store, long chunkId, long documentId)
{
    /// <summary>The position of the hit's store among the searched stores; 0 in a search over one store.</summary>
    public int Store { get; } = store;

    public long ChunkId { get; } = chunkId;

    public long DocumentId { get; } = documentId;

    public double Score { get; set; }

    public double? KeywordScore { get; set; }

    public double? VectorScore { get; set; }

    public int OtherMatches { get; set; }
}
