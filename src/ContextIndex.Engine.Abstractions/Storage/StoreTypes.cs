// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

namespace ContextIndex.Engine.Storage;

/// <summary>How a store is opened (design 3.3, Q10).</summary>
public enum StoreOpenMode
{
    ReadWrite,

    /// <summary>Never writes; every write entry point throws <see cref="StoreReadOnlyException"/>.</summary>
    ReadOnly,
}

/// <summary>Whether the store may create or replace its schema when it opens.</summary>
public enum StoreUpgradePolicy
{
    /// <summary>A missing schema is created; an outdated one is reset (indexes are rebuilt, never migrated).</summary>
    AllowUpgrades,

    /// <summary>The schema is never changed; a missing or outdated schema fails the open.</summary>
    NoUpgrades,
}

/// <summary>
/// What the store reported when it opened. <see cref="WasReset"/> is true when the store discarded its content (outdated schema);
/// the engine then raises <c>IndexReset</c>. A <see cref="FormatFingerprint"/> different from the engine's format raises
/// <c>RebuildRequired</c>.
/// </summary>
public sealed record StoreInfo(string? FormatFingerprint, int SchemaVersion, bool WasReset);

/// <summary>
/// One sweep run over a source (design 3.3, Q2): keys marked seen survive, <c>RemoveUnseenAsync</c> deletes the rest.
/// <see cref="StoreState"/> belongs to the store that created the run.
/// </summary>
public sealed class SweepRun
{
    public SweepRun(string collectionId, Guid sourceId, long runId, object? storeState = null)
    {
        CollectionId = collectionId;
        SourceId = sourceId;
        RunId = runId;
        StoreState = storeState;
    }

    public string CollectionId { get; }

    public Guid SourceId { get; }

    public long RunId { get; }

    public object? StoreState { get; }
}

/// <summary>Counts and sizes of a collection; a null size means the store does not know it.</summary>
public sealed record StoreStatistics(long Documents, long Chunks, long? Vectors, long? SizeBytes);

/// <summary>
/// A read snapshot (design 3.3): a multi-call read is consistent when <see cref="IsCurrentAsync"/> still returns true at its end;
/// otherwise the caller repeats the read.
/// </summary>
public sealed class ReadSnapshot : IAsyncDisposable
{
    private readonly Func<CancellationToken, ValueTask<long>> _currentGeneration;
    private readonly Func<ValueTask>? _release;

    public ReadSnapshot(
        string collectionId,
        long generation,
        Func<CancellationToken, ValueTask<long>> currentGeneration,
        Func<ValueTask>? release = null)
    {
        CollectionId = collectionId;
        Generation = generation;
        _currentGeneration = currentGeneration;
        _release = release;
    }

    public string CollectionId { get; }

    public long Generation { get; }

    public async ValueTask<bool> IsCurrentAsync(CancellationToken cancellationToken = default) =>
        await _currentGeneration(cancellationToken) == Generation;

    public ValueTask DisposeAsync() => _release?.Invoke() ?? ValueTask.CompletedTask;
}

/// <summary>A vector of an exported chunk, addressed by the chunk's ordinal (store ids do not travel).</summary>
public sealed record ExportedVector(int ChunkOrdinal, string Model, ReadOnlyMemory<float> Vector);

/// <summary>One document of the neutral transfer format: the document with its chunks, plus its vectors.</summary>
public sealed record ExportedDocument(IndexDocument Document, IReadOnlyList<ExportedVector> Vectors);

/// <summary>Receives the documents of an export.</summary>
public interface IStoreExportWriter
{
    ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken);
}

/// <summary>Supplies the documents of an import.</summary>
public interface IStoreImportReader
{
    IAsyncEnumerable<ExportedDocument> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>What an import wrote.</summary>
public sealed record ImportResult(int Documents, int Vectors, IReadOnlyList<string> CollectionIds, IReadOnlyList<DocumentRejection> Rejected);

/// <summary>A node of a collection's graph (for example a code symbol), optionally tied to a document key.</summary>
public sealed record GraphNode(string Id, string Kind, string Label)
{
    public Guid? SourceId { get; init; }

    public string? DocumentKey { get; init; }
}

/// <summary>A directed edge between two nodes of the same collection.</summary>
public sealed record GraphEdge(string FromId, string ToId, string Kind);

/// <summary>The whole graph of a collection.</summary>
public sealed record GraphData(IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges)
{
    public static readonly GraphData Empty = new([], []);
}
