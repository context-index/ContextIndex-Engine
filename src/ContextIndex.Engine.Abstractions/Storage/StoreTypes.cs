// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Storage;

/// <summary>How a store is opened.</summary>
public enum StoreOpenMode
{
    /// <summary>Reading and writing.</summary>
    ReadWrite,

    /// <summary>Never writes; every write entry point throws <see cref="StoreReadOnlyException"/>.</summary>
    ReadOnly,
}

/// <summary>Whether the store may create or replace its schema when it opens.</summary>
public enum StoreUpgradePolicy
{
    /// <summary>
    /// A missing schema is created; an outdated one is converted in place (<see cref="StoreInfo.UpgradedFromSchemaVersion"/>), and reset
    /// only when its content cannot be converted.
    /// </summary>
    AllowUpgrades,

    /// <summary>The schema is never changed; a missing or outdated schema fails the open.</summary>
    NoUpgrades,
}

/// <summary>
/// What the store reported when it opened. An older index is converted in place without loss: <see cref="UpgradedFromSchemaVersion"/> has
/// its version, and the engine raises <c>StoreUpgraded</c>. <see cref="WasReset"/> is true only when this open discarded the content (an
/// outdated schema that cannot be converted); the engine then raises <c>IndexReset</c>. When several stores open an outdated index at the
/// same time, only one converts or resets it.
/// A <see cref="FormatFingerprint"/> different from the engine's format raises <c>RebuildRequired</c>.
/// </summary>
/// <param name="FormatFingerprint">The engine format the content was built by, or null when the store has none.</param>
/// <param name="SchemaVersion">The schema version of the store.</param>
/// <param name="WasReset">True when this open discarded the content.</param>
public sealed record StoreInfo(string? FormatFingerprint, int SchemaVersion, bool WasReset)
{
    /// <summary>
    /// The public store id: 32 random hexadecimal digits, made when the store was created and kept inside it. It is
    /// not derived from a path, a name or a secret, so hosts may show and log it. It stays the same when the file is renamed or moved
    /// and in every copy of the file (see <see cref="IndexStoreBase.RenewInstanceIdAsync"/>). It changes when an engine upgrade resets
    /// the schema: <see cref="PreviousInstanceId"/> then has the old id. Null when a store opened read-only has none yet.
    /// </summary>
    public string? InstanceId { get; init; }

    /// <summary>With <see cref="WasReset"/>: the id before the reset, or null when the store had none.</summary>
    public string? PreviousInstanceId { get; init; }

    /// <summary>The store is a sealed edition: it never changes and opens only with <see cref="StoreOpenMode.ReadOnly"/>.</summary>
    public bool IsSealed { get; init; }

    /// <summary>
    /// The schema version the content had before this open converted it in place; null when this open converted nothing. It equals
    /// <see cref="SchemaVersion"/> when only the layout within the version changed. The content, the ids and <see cref="InstanceId"/> stay;
    /// no document is read again and no embedding is computed again.
    /// </summary>
    public int? UpgradedFromSchemaVersion { get; init; }
}

/// <summary>
/// One sweep run over a source: keys marked seen survive, <c>RemoveUnseenAsync</c> deletes the rest.
/// <see cref="StoreState"/> belongs to the store that created the run.
/// </summary>
public sealed class SweepRun
{
    /// <summary>Created by the store that starts the sweep.</summary>
    public SweepRun(string collectionId, Guid sourceId, long runId, object? storeState = null)
    {
        CollectionId = collectionId;
        SourceId = sourceId;
        RunId = runId;
        StoreState = storeState;
    }

    /// <summary>The collection that is swept.</summary>
    public string CollectionId { get; }

    /// <summary>The source that is swept.</summary>
    public Guid SourceId { get; }

    /// <summary>Number of the run, given by the store.</summary>
    public long RunId { get; }

    /// <summary>What the store needs to continue the run; only the store reads it.</summary>
    public object? StoreState { get; }
}

/// <summary>Counts and sizes of a collection; a null size means the store does not know it.</summary>
/// <param name="Documents">Number of documents.</param>
/// <param name="Chunks">Number of passages.</param>
/// <param name="Vectors">Number of vectors, or null when the store does not know.</param>
/// <param name="SizeBytes">Size in bytes, or null when the store does not know.</param>
public sealed record StoreStatistics(long Documents, long Chunks, long? Vectors, long? SizeBytes)
{
    /// <summary>Number of facts, or null when the store does not know. They are not part of <see cref="SizeBytes"/>.</summary>
    public long? Facts { get; init; }
}

/// <summary>
/// A read snapshot: several reads of one state of the store. Read through <see cref="Reader"/>.
/// <list type="bullet">
/// <item>Feature <see cref="StoreFeature.ReadSnapshot"/> Native: the snapshot holds a read transaction. Every read through
/// <see cref="Reader"/> sees the state of the moment the snapshot began, whatever is written meanwhile; no retry is needed.
/// Keep it short and dispose it: the store cannot release older data while it is held, and may close an unused one
/// (<see cref="EngineMessageCodes.ReadSnapshotExpired"/>).</item>
/// <item>Emulated: <see cref="Reader"/> is the store itself. A multi-call read is consistent when <see cref="IsCurrentAsync"/>
/// still returns true at its end; otherwise the caller repeats it.</item>
/// </list>
/// </summary>
public sealed class ReadSnapshot : IAsyncDisposable
{
    private readonly Func<CancellationToken, ValueTask<bool>> _isCurrent;
    private readonly Func<ValueTask>? _release;
    private int _disposed;

    /// <summary>Creates a snapshot. Stores call it; a host gets one from <see cref="IndexStoreBase.BeginReadSnapshotAsync"/>.</summary>
    /// <param name="collectionId">The collection <paramref name="generation"/> belongs to.</param>
    /// <param name="generation">The collection's generation in the snapshot.</param>
    /// <param name="reader">The open store whose reads run inside the snapshot; the store itself when nothing is held.</param>
    /// <param name="isCurrent">Whether the collection is still in the state of the snapshot; false after a schema reset.</param>
    /// <param name="release">Ends the held transaction; called at most once.</param>
    public ReadSnapshot(
        string collectionId,
        long generation,
        IndexStoreBase reader,
        Func<CancellationToken, ValueTask<bool>> isCurrent,
        Func<ValueTask>? release = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(isCurrent);
        CollectionId = collectionId;
        Generation = generation;
        Reader = reader;
        _isCurrent = isCurrent;
        _release = release;
    }

    /// <summary>The collection the snapshot watches.</summary>
    public string CollectionId { get; }

    /// <summary>Generation of the collection in the snapshot.</summary>
    public long Generation { get; }

    /// <summary>
    /// The store to read from. The snapshot owns it: callers do not dispose it and do not use it after disposing the snapshot.
    /// A reader of a Native snapshot is read-only.
    /// </summary>
    public IndexStoreBase Reader { get; }

    /// <summary>
    /// True while the collection has not changed since the snapshot began. False after a committed write, after a schema reset, and
    /// once the snapshot was disposed or closed by the store.
    /// </summary>
    public async ValueTask<bool> IsCurrentAsync(CancellationToken cancellationToken = default) =>
        Volatile.Read(ref _disposed) == 0 && await _isCurrent(cancellationToken);

    /// <summary>Ends the snapshot. Calling it again does nothing.</summary>
    public ValueTask DisposeAsync() =>
        Interlocked.Exchange(ref _disposed, 1) == 0 && _release is not null ? _release() : ValueTask.CompletedTask;

    /// <summary>The same snapshot with another reader; it replaces this instance, which must not be used any more.</summary>
    internal ReadSnapshot WithReader(IndexStoreBase reader) => new(CollectionId, Generation, reader, _isCurrent, _release);
}

/// <summary>A vector of an exported chunk, addressed by the chunk's ordinal (store ids do not travel).</summary>
/// <param name="ChunkOrdinal">The ordinal of the chunk the vector belongs to.</param>
/// <param name="Model">The embedding model.</param>
/// <param name="Vector">The vector.</param>
public sealed record ExportedVector(int ChunkOrdinal, string Model, ReadOnlyMemory<float> Vector);

/// <summary>One document of the neutral transfer format: the document with its chunks, plus its vectors.</summary>
/// <param name="Document">The document with its chunks.</param>
/// <param name="Vectors">Its vectors.</param>
public sealed record ExportedDocument(IndexDocument Document, IReadOnlyList<ExportedVector> Vectors);

/// <summary>Receives the documents of an export.</summary>
public interface IStoreExportWriter
{
    /// <summary>Receives one document.</summary>
    ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken);
}

/// <summary>Supplies the documents of an import.</summary>
public interface IStoreImportReader
{
    /// <summary>The documents to import.</summary>
    IAsyncEnumerable<ExportedDocument> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>What an import wrote.</summary>
/// <param name="Documents">Number of documents written.</param>
/// <param name="Vectors">Number of vectors written.</param>
/// <param name="CollectionIds">The collections the documents went to.</param>
/// <param name="Rejected">The documents that were refused.</param>
public sealed record ImportResult(int Documents, int Vectors, IReadOnlyList<string> CollectionIds, IReadOnlyList<DocumentRejection> Rejected);

/// <summary>A node of a collection's graph (for example a code symbol), optionally tied to a document key.</summary>
/// <param name="Id">The id of the node, unique within the collection.</param>
/// <param name="Kind">What the node is (for example a code symbol kind).</param>
/// <param name="Label">The text shown for the node.</param>
public sealed record GraphNode(string Id, string Kind, string Label)
{
    /// <summary>Source of the document the node belongs to, or null.</summary>
    public Guid? SourceId { get; init; }

    /// <summary>Key of the document the node belongs to, or null.</summary>
    public string? DocumentKey { get; init; }
}

/// <summary>A directed edge between two nodes of the same collection.</summary>
/// <param name="FromId">The id of the node the edge starts at.</param>
/// <param name="ToId">The id of the node it ends at.</param>
/// <param name="Kind">What the edge means (for example a call or a containment).</param>
public sealed record GraphEdge(string FromId, string ToId, string Kind);

/// <summary>The whole graph of a collection.</summary>
/// <param name="Nodes">The nodes.</param>
/// <param name="Edges">The edges between them.</param>
public sealed record GraphData(IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges)
{
    /// <summary>A graph without nodes.</summary>
    public static readonly GraphData Empty = new([], []);
}
