// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Indexing;

/// <summary>The sets made for one document, and what went wrong. A set with a problem is in both lists.</summary>
internal sealed record DocumentFacts(IReadOnlyList<FactSet> Sets, IReadOnlyList<EngineMessage> Problems)
{
    public static readonly DocumentFacts None = new([], []);
}

/// <summary>
/// Makes the facts of one document that was read. It is asked after the decision whether the document changed, so an extractor works only when
/// its facts are needed.
/// </summary>
internal sealed class DocumentFactReader(IndexPipelineOptions options, IndexRunContext run, string kind)
{
    /// <summary>The document for the extractors; null when it was too large to be held in memory.</summary>
    public FactDocument? Document { get; init; }

    /// <summary>What the analyzer found.</summary>
    public IReadOnlyList<DocumentFact> Analyzed { get; init; } = [];

    /// <summary>The largest document the analyzer reads, when this one is larger and was read as text.</summary>
    public long? ExceededAnalyzerBytes { get; init; }

    /// <summary>Where the passages of the document are.</summary>
    public PassagePlaces Places { get; init; } = PassagePlaces.None;

    public async ValueTask<DocumentFacts> ReadAsync(IReadOnlyList<FactProducer> producers, CancellationToken cancellationToken)
    {
        if (producers.Count == 0)
        {
            return DocumentFacts.None;
        }
        using var measured = run.Measure(EngineStage.Facts);
        measured.Count = 1;
        var sets = new List<FactSet>(producers.Count);
        var problems = new List<EngineMessage>();
        foreach (var producer in producers)
        {
            var (facts, problem, isFinal) = await ReadAsync(producer, cancellationToken);
            if (problem is not null)
            {
                problems.Add(problem);
            }
            if (isFinal)
            {
                sets.Add(new FactSet(producer.Id, producer.Version, facts) { Problem = problem });
            }
        }
        return new DocumentFacts(sets, problems);
    }

    /// <summary>The facts of one producer. Not final: the next run asks again, so nothing is stored.</summary>
    private async ValueTask<(IReadOnlyList<DocumentFact> Facts, EngineMessage? Problem, bool IsFinal)> ReadAsync(
        FactProducer producer, CancellationToken cancellationToken)
    {
        if (producer.Extractor is { } reader && !reader.Reads(kind))
        {
            return ([], null, true);
        }
        if ((producer.Extractor is null ? ExceededAnalyzerBytes : Document is null ? options.MaxBufferedBytes : null) is { } limit)
        {
            return ([], EngineMessage.Create(EngineMessageCodes.FactsTextTooLarge, ("Producer", producer.Id), ("LimitBytes", limit)), true);
        }
        using var timeout = new CancellationTokenSource(options.MaxAnalysisTime);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            var found = producer.Extractor is { } extractor ? await extractor.ExtractAsync(Document!, linked.Token) : Analyzed;
            if (found.Count > options.MaxFactsPerDocument)
            {
                return ([], EngineMessage.Create(EngineMessageCodes.FactsTooMany, ("Producer", producer.Id), ("Limit", options.MaxFactsPerDocument)), true);
            }
            DocumentFact[] facts = [.. found.Select(Places.Complete)];
            var invalid = FactRules.Validate(new FactSet(producer.Id, producer.Version, facts)) ?? (
                producer.Extractor is not SectionFactExtractor
                && facts.Any(fact => fact.Kind.StartsWith(FactRules.ReservedKindPrefix, StringComparison.Ordinal))
                    ? EngineMessage.Create(
                        EngineMessageCodes.FactInvalid, ("Producer", producer.Id), ("Reason", "the kind begins with the reserved prefix engine."))
                    : null);
            return (invalid is null ? facts : [], invalid, true);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return ([], EngineMessage.Create(
                EngineMessageCodes.FactsTimeout, ("Producer", producer.Id),
                ("LimitSeconds", options.MaxAnalysisTime.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture))), false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Whatever an extractor throws, the text of the document is good. The exception may contain it, so it is not reported.
            return ([], EngineMessage.Create(EngineMessageCodes.FactsFailed, ("Producer", producer.Id)), false);
        }
    }
}

/// <summary>Finds the passage and the page of a line.</summary>
/// <param name="passages">The lines of every passage in order, also when the passages themselves carry none.</param>
/// <param name="pages">The pages, ordered by line.</param>
/// <param name="keepsLines">The lines are lines of the source.</param>
internal sealed class PassagePlaces(IReadOnlyList<LineRange> passages, IReadOnlyList<TextPage> pages, bool keepsLines)
{
    public static readonly PassagePlaces None = new([], [], keepsLines: false);

    private Dictionary<int, int>? _firstPassages;

    /// <summary>
    /// The fact with the passage and the page of its first line. Lines that are not those of the source go. A fact with only a page gets the
    /// first passage of the page.
    /// </summary>
    public DocumentFact Complete(DocumentFact fact)
    {
        if (fact is null || (fact.Lines is { } given && (given.Start < 1 || given.End < given.Start)) || fact.Page < 1)
        {
            // Invalid: the set is refused with the reason.
            return fact!;
        }
        if (fact.Lines is { } lines)
        {
            return fact with { PassageOrdinal = PassageAt(lines.Start), Page = PageAt(lines.Start), Lines = keepsLines ? lines : null };
        }
        var page = pages.Count == 0 ? null : fact.Page;
        return fact with { Page = page, PassageOrdinal = page is null ? null : FirstPassageOf(page.Value) };
    }

    /// <summary>The index of the passage with a line, or null.</summary>
    public int? PassageAt(int line)
    {
        // The first passage that ends at the line or later: of a line that was cut, the one with its beginning.
        int low = 0, high = passages.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (passages[middle].End < line)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return low < passages.Count && passages[low].Start <= line ? low : null;
    }

    private int? PageAt(int line)
    {
        // The last page that starts at the line or before.
        int low = 0, high = pages.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (pages[middle].Line <= line)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return low == 0 ? null : pages[low - 1].Number;
    }

    private int? FirstPassageOf(int page)
    {
        if (_firstPassages is null)
        {
            _firstPassages = [];
            for (var i = 0; i < passages.Count; i++)
            {
                if (PageAt(passages[i].Start) is { } number)
                {
                    _firstPassages.TryAdd(number, i);
                }
            }
        }
        return _firstPassages.TryGetValue(page, out var first) ? first : null;
    }
}
