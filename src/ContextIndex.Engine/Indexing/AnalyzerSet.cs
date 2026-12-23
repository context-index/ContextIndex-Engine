// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;

namespace ContextIndex.Engine.Indexing;

/// <summary>The analyzers of a pipeline by document kind. For a kind with several analyzers the last one counts.</summary>
internal sealed class AnalyzerSet
{
    private readonly Dictionary<string, (IDocumentAnalyzer Analyzer, AnalyzerFormat Format)> _byKind = new(StringComparer.Ordinal);

    public AnalyzerSet(IReadOnlyList<IDocumentAnalyzer> analyzers)
    {
        foreach (var analyzer in analyzers)
        {
            foreach (var format in analyzer.Formats)
            {
                _byKind[format.Kind] = (analyzer, format);
            }
        }
        // Part of the checkpoint of a source: it counts only for a run with the same analyzers.
        Fingerprint = string.Join(',', _byKind.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}={pair.Value.Analyzer.Id}:{pair.Value.Analyzer.Version}"));
    }

    public string Fingerprint { get; }

    /// <summary>The analyzers that read at least one kind, each once.</summary>
    public IEnumerable<IDocumentAnalyzer> All => _byKind.Values.Select(found => found.Analyzer).Distinct<IDocumentAnalyzer>(ReferenceEqualityComparer.Instance);

    public (IDocumentAnalyzer Analyzer, AnalyzerFormat Format)? Find(string kind) =>
        _byKind.TryGetValue(kind, out var found) ? found : null;
}
