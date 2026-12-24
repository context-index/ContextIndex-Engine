// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Rebuilding;

/// <summary>
/// Copies what a run cannot make from the version in use to the one that was built: the facts of the application, and the links it set on the
/// relations of an extractor. It reads them as an export does: a query would leave out links to collections it does not name.
/// </summary>
/// <param name="store">The store of both versions.</param>
/// <param name="madeByRuns">The version of every producer whose facts the run makes. Its sets are already there.</param>
/// <param name="batchSize">Documents written at once.</param>
/// <param name="events">Is told when the store keeps no facts this engine can read.</param>
internal sealed class FactSetCopier(
    IndexStoreBase store, IReadOnlyDictionary<string, string> madeByRuns, int batchSize, IEngineEventSink? events) : IStoreExportWriter
{
    /// <summary>Facts written at once, unless one document has more.</summary>
    private const int MaxFactsPerWrite = 10_000;

    /// <summary>The documents of the new version with their content hashes.</summary>
    private readonly Dictionary<(Guid SourceId, string Key), string> _built = [];
    private readonly List<FactSetWrite> _batch = [];
    private readonly List<FactLinkUpdate> _links = [];
    private string _target = "";
    private int _documents, _facts;
    private bool _targetHasLinks;
    private long _pending;

    /// <summary>
    /// Copies the sets of every document whose content is the same in both versions. Sets of a document the new version does not have go with it.
    /// </summary>
    /// <param name="from">Stored id of the version in use.</param>
    /// <param name="to">Stored id of the new version.</param>
    /// <param name="sourceIds">The sources of the new version.</param>
    /// <param name="cancellationToken">Ends the copy; the next rebuild begins it again.</param>
    /// <returns>The sets that could not be copied although the new version has their document.</returns>
    public async ValueTask<long> RunAsync(string from, string to, IReadOnlyList<Guid> sourceIds, CancellationToken cancellationToken)
    {
        if (!store.Capabilities.IsCallable(StoreFeature.Facts))
        {
            return 0;
        }
        try
        {
            // What an interrupted rebuild copied may be out of date by now.
            foreach (var producer in (await ReadSetsAsync(to, sourceIds, cancellationToken)).Select(set => set.Producer).Distinct(StringComparer.Ordinal))
            {
                await store.DeleteFactSetsAsync(to, producer, cancellationToken);
            }
            var sets = await ReadSetsAsync(from, sourceIds, cancellationToken);
            // Links the extractor gives, or an interrupted rebuild copied: the application may have taken them back.
            _targetHasLinks = await HasLinksAsync(to, cancellationToken);
            if (sets.Count == 0 && !_targetHasLinks && !await HasLinksAsync(from, cancellationToken))
            {
                return 0;
            }
            foreach (var sourceId in sourceIds)
            {
                foreach (var state in await store.GetDocumentStatesAsync(to, sourceId, cancellationToken))
                {
                    _built[(sourceId, state.Key)] = state.ContentHash;
                }
            }
            if (!store.Capabilities.IsCallable(StoreFeature.Transfer))
            {
                return sets.Count(set => _built.ContainsKey((set.SourceId, set.Key)));
            }
            _target = to;
            await store.ExportAsync(from, this, cancellationToken);
            await FlushAsync(cancellationToken);
            return _pending;
        }
        catch (StoreUnavailableException exception) when (FactRenewal.HasNoUsableTables(exception))
        {
            // Those of a newer engine, for example: an index without facts for this one.
            StoreFeatureNotices.ReportOnce(store, StoreFeature.Facts, events, CapabilityLevel.NotSupported);
            return 0;
        }
    }

    /// <inheritdoc/>
    public async ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken)
    {
        var source = document.Document;
        FactSet[] sets = [.. (source.FactSets ?? []).Where(set => IsCopied(set.Producer))];
        FactSet[] linked =
        [
            .. (source.FactSets ?? []).Where(set => IsMadeAgain(set)
                && set.Facts.Any(fact => fact.Link is not null || (_targetHasLinks && fact.Target is not null))),
        ];
        if (sets.Length + linked.Length == 0 || !_built.TryGetValue((source.SourceId, source.Key), out var contentHash))
        {
            return;
        }
        if (contentHash != source.ContentHash)
        {
            _pending += sets.Length;
            return;
        }
        var passages = sets.Any(set => set.Facts.Any(HasPlace)) ? await ReadPassagesAsync(source.SourceId, source.Key, cancellationToken) : [];
        var places = new PassagePlaces([.. passages.Select(passage => passage.Lines)], [], keepsLines: true);
        foreach (var set in sets)
        {
            _batch.Add(new FactSetWrite(source.SourceId, source.Key, contentHash, set with { Facts = [.. set.Facts.Select(Move)] }));
            _facts += set.Facts.Count;
        }
        foreach (var set in linked)
        {
            await ReadLinksAsync(source.SourceId, source.Key, set, cancellationToken);
        }
        if (++_documents >= batchSize || _facts + _links.Count >= MaxFactsPerWrite)
        {
            await FlushAsync(cancellationToken);
        }

        // Passages may be cut in another way now. Without lines nobody can say where the fact went.
        DocumentFact Move(DocumentFact fact) => fact.PassageOrdinal is null
            ? fact
            : fact with { PassageOrdinal = HasPlace(fact) && places.PassageAt(fact.Lines!.Value.Start) is { } index ? passages[index].Ordinal : null };
    }

    private static bool HasPlace(DocumentFact fact) => fact is { PassageOrdinal: not null, Lines: not null };

    /// <summary>
    /// Whether the set of a producer is copied. Not those of <see cref="SectionFactExtractor"/>, also when the application no longer uses it: the
    /// engine makes them again whenever they are wanted.
    /// </summary>
    private bool IsCopied(string producer) => producer != SectionFactExtractor.ProducerId && !madeByRuns.ContainsKey(producer);

    /// <summary>Whether the run made the same set: the same version finds the same facts in the same text.</summary>
    private bool IsMadeAgain(FactSet set) => madeByRuns.TryGetValue(set.Producer, out var version) && version == set.Version;

    /// <summary>Whether a relation has a link, so that it is worth reading the old version.</summary>
    private async ValueTask<bool> HasLinksAsync(string storedId, CancellationToken cancellationToken)
    {
        if (madeByRuns.Count == 0)
        {
            return false;
        }
        var query = new FactQuery(new SearchFilter([storedId])) { Shape = FactShape.Relations, Limit = IndexStoreBase.MaxListLimit };
        while (true)
        {
            var page = await store.FindFactsAsync(query, cancellationToken);
            if (page.Items.Any(item => item.IsLinkHidden || item.Fact.Link is not null))
            {
                return true;
            }
            if (page.NextCursor is null)
            {
                return false;
            }
            query = query with { AfterId = page.NextCursor };
        }
    }

    /// <summary>Finds the relations of a set in the new version that have another link than in the old one: the application had decided.</summary>
    private async ValueTask ReadLinksAsync(Guid sourceId, string key, FactSet old, CancellationToken cancellationToken)
    {
        // The same relation can be stated several times; they come in the same order.
        var decided = new Dictionary<(string, string, string), Queue<FactLink?>>();
        foreach (var fact in old.Facts.Where(fact => fact.Target is not null))
        {
            var relation = (fact.Kind, fact.Key, fact.Target!);
            if (!decided.TryGetValue(relation, out var links))
            {
                decided.Add(relation, links = []);
            }
            links.Enqueue(fact.Link);
        }
        var query = new FactQuery(new SearchFilter([_target]))
        {
            Document = new FactDocumentRef(_target, sourceId, key), Producers = [old.Producer], Shape = FactShape.Relations,
            Limit = IndexStoreBase.MaxListLimit,
        };
        while (true)
        {
            var page = await store.FindFactsAsync(query, cancellationToken);
            foreach (var item in page.Items)
            {
                if (decided.TryGetValue((item.Fact.Kind, item.Fact.Key, item.Fact.Target!), out var links) && links.TryDequeue(out var link)
                    && (item.IsLinkHidden || item.Fact.Link != link))
                {
                    _links.Add(new FactLinkUpdate(item.Id, link));
                }
            }
            if (page.NextCursor is null)
            {
                return;
            }
            query = query with { AfterId = page.NextCursor };
        }
    }

    private async ValueTask<List<(Guid SourceId, string Key, string Producer)>> ReadSetsAsync(
        string storedId, IReadOnlyList<Guid> sourceIds, CancellationToken cancellationToken)
    {
        var sets = new List<(Guid, string, string)>();
        foreach (var sourceId in sourceIds)
        {
            var states = await store.GetFactSetStatesAsync(storedId, sourceId, cancellationToken);
            sets.AddRange(states.Where(state => IsCopied(state.Producer)).Select(state => (sourceId, state.Key, state.Producer)));
        }
        return sets;
    }

    /// <summary>The passages of a document in the new version that have lines, in order.</summary>
    private async ValueTask<List<(LineRange Lines, int Ordinal)>> ReadPassagesAsync(Guid sourceId, string key, CancellationToken cancellationToken)
    {
        var passages = new List<(LineRange, int)>();
        if (await store.FindDocumentAsync(_target, sourceId, key, cancellationToken) is not { } document)
        {
            return passages;
        }
        var next = 0;
        while (true)
        {
            var page = await store.GetDocumentChunkPageAsync(document.Id, next, IndexStoreBase.MaxListLimit, cancellationToken);
            foreach (var chunk in page)
            {
                if (chunk.Lines is { } lines)
                {
                    passages.Add((lines, chunk.Ordinal));
                }
            }
            if (page.Count < IndexStoreBase.MaxListLimit)
            {
                return passages;
            }
            next = page[^1].Ordinal + 1;
        }
    }

    private async ValueTask FlushAsync(CancellationToken cancellationToken)
    {
        if (_batch.Count > 0)
        {
            _pending += (await store.ReplaceFactSetsAsync(_target, _batch, cancellationToken)).Rejected.Count;
        }
        if (_links.Count > 0)
        {
            await store.SetFactLinksAsync(_target, _links, cancellationToken);
        }
        _batch.Clear();
        _links.Clear();
        _documents = _facts = 0;
    }
}
