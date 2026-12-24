// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Facts;

namespace ContextIndex.Engine.Indexing;

/// <summary>Who makes facts in an index run: an extractor, or without one the analyzer with this id.</summary>
internal sealed record FactProducer(string Id, string Version, IFactExtractor? Extractor);

/// <summary>
/// The producers of an index run by document kind. Ids and versions are read once, so all documents of a run have the same.
/// </summary>
internal sealed class FactProducers
{
    private readonly AnalyzerSet _analyzers;
    private readonly FactProducer[] _extractors;
    private readonly Dictionary<IDocumentAnalyzer, FactProducer> _byAnalyzer = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string Kind, bool IsCertain), FactProducer[]> _byKind = [];

    /// <exception cref="ArgumentException">An id or a version breaks the rules, or two producers have the same id.</exception>
    public FactProducers(IndexPipelineOptions options, AnalyzerSet analyzers)
    {
        ArgumentNullException.ThrowIfNull(options.FactExtractors, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxFactsPerDocument, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxFactsPerDocument, FactRules.MaxFactsPerSet, nameof(options));
        _analyzers = analyzers;
        _extractors =
        [
            .. options.FactExtractors.Select(extractor =>
            {
                ArgumentNullException.ThrowIfNull(extractor, nameof(options));
                return new FactProducer(extractor.Id, extractor.Version, extractor);
            }),
        ];
        foreach (var analyzer in analyzers.All)
        {
            if (analyzer.FactsVersion is { } version)
            {
                _byAnalyzer.Add(analyzer, new FactProducer(analyzer.Id, version, null));
            }
        }
        FactProducer[] all = [.. _byAnalyzer.Values, .. _extractors];
        foreach (var producer in all)
        {
            if (FactRules.Validate(new FactSet(producer.Id, producer.Version, [])) is { } reason)
            {
                throw new ArgumentException($"A producer of facts is invalid: {reason.Args["Reason"]}.", nameof(options));
            }
        }
        if (all.DistinctBy(producer => producer.Id, StringComparer.Ordinal).Count() != all.Length)
        {
            throw new ArgumentException("Two producers of facts (extractors, or analyzers with a FactsVersion) have the same id.", nameof(options));
        }
        IsEmpty = all.Length == 0;
        Fingerprint = string.Join(',', all.OrderBy(producer => producer.Id, StringComparer.Ordinal).Select(producer => $"{producer.Id}:{producer.Version}"));
        Current = all.ToDictionary(producer => producer.Id, producer => producer.Version, StringComparer.Ordinal);
    }

    public bool IsEmpty { get; }

    /// <summary>Ids and versions, for the checkpoint of a source.</summary>
    public string Fingerprint { get; }

    /// <summary>Version by id.</summary>
    public IReadOnlyDictionary<string, string> Current { get; }

    /// <summary>
    /// Who has a set for a document of this kind. When only the text can tell the kind (<paramref name="isCertain"/> is false), all extractors
    /// have one: those that do not read the document get an empty one, or every run would have to look again.
    /// </summary>
    public IReadOnlyList<FactProducer> Of(string kind, bool isCertain)
    {
        if (IsEmpty)
        {
            return [];
        }
        if (!_byKind.TryGetValue((kind, isCertain), out var producers))
        {
            producers =
            [
                .. _analyzers.Find(kind) is { } found && _byAnalyzer.TryGetValue(found.Analyzer, out var analyzer) ? [analyzer] : Array.Empty<FactProducer>(),
                .. _extractors.Where(producer => !isCertain || producer.Extractor!.Reads(kind)),
            ];
            _byKind.Add((kind, isCertain), producers);
        }
        return producers;
    }
}
