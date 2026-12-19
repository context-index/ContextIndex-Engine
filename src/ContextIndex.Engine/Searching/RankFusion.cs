// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

namespace ContextIndex.Engine.Searching;

/// <summary>Reciprocal rank fusion: a passage scores 1 / (60 + rank) in every ranking that contains it, ranks from 1.</summary>
internal static class RankFusion
{
    public const int K = 60;

    /// <summary>
    /// Fuses the rankings, best first. Equal scores are ordered by document id, then chunk id, so the same index and query always give
    /// the same order.
    /// </summary>
    public static List<FusedHit> Fuse(IReadOnlyList<KeywordHit> keyword, IReadOnlyList<IReadOnlyList<VectorHit>> vectorRankings)
    {
        var fused = new Dictionary<long, FusedHit>();

        FusedHit Add(long chunkId, long documentId, int index)
        {
            if (!fused.TryGetValue(chunkId, out var hit))
            {
                fused[chunkId] = hit = new FusedHit(chunkId, documentId);
            }
            hit.Score += 1.0 / (K + index + 1);
            return hit;
        }

        for (var i = 0; i < keyword.Count; i++)
        {
            Add(keyword[i].ChunkId, keyword[i].DocumentId, i).KeywordScore = keyword[i].Score;
        }
        foreach (var ranking in vectorRankings)
        {
            for (var i = 0; i < ranking.Count; i++)
            {
                Add(ranking[i].ChunkId, ranking[i].DocumentId, i).VectorScore = ranking[i].Score;
            }
        }
        return [.. fused.Values.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.DocumentId).ThenBy(hit => hit.ChunkId)];
    }

    /// <summary>Keeps the best passage of every document, in the given order, and counts the others.</summary>
    public static List<FusedHit> GroupByDocument(List<FusedHit> ordered)
    {
        var best = new Dictionary<long, FusedHit>();
        var grouped = new List<FusedHit>();
        foreach (var hit in ordered)
        {
            if (best.TryGetValue(hit.DocumentId, out var kept))
            {
                kept.OtherMatches++;
            }
            else
            {
                best[hit.DocumentId] = hit;
                grouped.Add(hit);
            }
        }
        return grouped;
    }
}

internal sealed class FusedHit(long chunkId, long documentId)
{
    public long ChunkId { get; } = chunkId;

    public long DocumentId { get; } = documentId;

    public double Score { get; set; }

    public double? KeywordScore { get; set; }

    public double? VectorScore { get; set; }

    public int OtherMatches { get; set; }
}
