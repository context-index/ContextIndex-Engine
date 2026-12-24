// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Indexing;

/// <summary>Which facts of a source an index run has to make: the sets that are missing or have another version.</summary>
internal sealed class FactRenewal
{
    /// <summary>A content hash no document has.</summary>
    private const string NoContent = "none";

    private readonly Func<string, IReadOnlyList<FactProducer>> _producersOf;
    private readonly HashSet<(string Key, string Producer)> _current = [];

    private FactRenewal(Func<string, IReadOnlyList<FactProducer>> producersOf) => _producersOf = producersOf;

    /// <summary>
    /// Reads what the store has. Null when the store keeps no facts, may not create their tables, or has those of a newer engine: the run goes
    /// on without facts, and the host is told once.
    /// </summary>
    public static async ValueTask<FactRenewal?> BeginAsync(
        IndexStoreBase store,
        string collectionId,
        Guid sourceId,
        FactProducers producers,
        Func<string, IReadOnlyList<FactProducer>> producersOf,
        IEngineEventSink? events,
        CancellationToken cancellationToken)
    {
        if (!store.Capabilities.IsCallable(StoreFeature.Facts))
        {
            StoreFeatureNotices.ReportOnce(store, StoreFeature.Facts, events);
            return null;
        }
        try
        {
            var renewal = new FactRenewal(producersOf);
            var states = await store.GetFactSetStatesAsync(collectionId, sourceId, cancellationToken);
            foreach (var state in states)
            {
                if (producers.Current.TryGetValue(state.Producer, out var version) && version == state.Version)
                {
                    renewal._current.Add((state.Key, state.Producer));
                }
            }
            if (states.Count == 0)
            {
                // Perhaps there are no tables yet, and this store may not create them. A set for a document that does not exist finds out and
                // writes nothing. Better now than after the extractors have read every document.
                var (id, producerVersion) = producers.Current.First();
                await store.ReplaceFactSetsAsync(
                    collectionId, [new FactSetWrite(sourceId, NoContent, NoContent, new FactSet(id, producerVersion, []))], cancellationToken);
            }
            return renewal;
        }
        catch (StoreUnavailableException exception) when (HasNoUsableTables(exception))
        {
            StoreFeatureNotices.ReportOnce(store, StoreFeature.Facts, events, CapabilityLevel.NotSupported);
            return null;
        }
    }

    /// <summary>Whether a call failed because the tables of the facts are missing, or are those of another engine.</summary>
    public static bool HasNoUsableTables(StoreUnavailableException exception) =>
        exception.EngineMessage.Code is EngineMessageCodes.StoreSchemaMissing or EngineMessageCodes.StoreSchemaOutdated
            or EngineMessageCodes.StoreSchemaNewer;

    /// <summary>All producers that have a set for the document.</summary>
    public IReadOnlyList<FactProducer> Of(string key) => _producersOf(key);

    /// <summary>The producers whose set the stored document does not have in the current version.</summary>
    public IReadOnlyList<FactProducer> MissingOf(string key)
    {
        var producers = _producersOf(key);
        foreach (var producer in producers)
        {
            if (!_current.Contains((key, producer.Id)))
            {
                return [.. producers.Where(candidate => !_current.Contains((key, candidate.Id)))];
            }
        }
        return [];
    }
}
