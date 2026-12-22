// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Analyzers.Pdf.Tests;

/// <summary>Every helper process is reported when it starts and when it ends, with why, and never with content.</summary>
public sealed class PdfEventTests
{
    /// <summary>In the texts of the files and in the path of a helper. Not a hexadecimal digit, so no Guid contains it.</summary>
    private const string Marker = "QX7Z";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<AnalyzedDocument> ReadAsync(IDocumentAnalyzer analyzer, byte[] bytes)
    {
        await using var content = SourceContent.FromStream(new MemoryStream(bytes));
        return await analyzer.AnalyzeAsync(DocumentKind.Pdf, content, Ct);
    }

    [Fact]
    public void The_events_of_the_package_carry_no_free_text()
    {
        Assert.Equal(
            [typeof(PdfHelperEnded), typeof(PdfHelperStarted)],
            EngineEventContract.EventTypes(typeof(PdfAnalyzers).Assembly));
        Assert.Empty(EngineEventContract.FindViolations(typeof(PdfAnalyzers).Assembly));
    }

    [Fact]
    public async Task A_helper_is_reported_when_it_starts_when_it_read_its_documents_and_when_it_waited_too_long()
    {
        var sink = new ContentScanningEventSink(Marker);
        var analyzer = (PdfAnalyzer)Assert.Single(PdfAnalyzers.Create(new PdfAnalyzerOptions
        {
            MaxHelpers = 1, MaxDocumentsPerHelper = 2, Events = sink,
        }));
        // No helper waits too long before the test says so, however slow the machine is.
        var time = new ManualTime();
        analyzer.TimeProvider = time;
        for (var i = 0; i < 3; i++)
        {
            Assert.Contains(Marker, (await ReadAsync(analyzer, PdfFile.Pages($"{Marker} page {i}"))).Text, StringComparison.Ordinal);
        }
        time.Advance(PdfAnalyzer.IdleTime - TimeSpan.FromTicks(1));
        Assert.Equal((1, 3), (analyzer.IdleHelpers, sink.Events.Count));
        time.Advance(TimeSpan.FromTicks(1));
        // The event follows the end of the process, which is later than the helper leaves IdleHelpers.
        var watch = Stopwatch.StartNew();
        while (sink.Events.Count < 4 && watch.Elapsed < TimeSpan.FromMinutes(1))
        {
            await Task.Delay(20, Ct);
        }
        Assert.Equal(0, analyzer.IdleHelpers);

        var events = sink.Events;
        Assert.Equal(
            [typeof(PdfHelperStarted), typeof(PdfHelperEnded), typeof(PdfHelperStarted), typeof(PdfHelperEnded)],
            events.Select(e => e.GetType()));
        Assert.Equal((PdfHelperEnd.Done, 2), Reason(events[1]));
        Assert.Equal((PdfHelperEnd.Idle, 1), Reason(events[3]));
        Assert.All(events.OfType<PdfHelperStarted>(), started => Assert.True(started.Duration > TimeSpan.Zero));
        Assert.Empty(sink.Findings);
    }

    [Fact]
    public async Task A_helper_that_does_not_start_or_breaks_the_protocol_is_reported_without_content()
    {
        var sink = new ContentScanningEventSink(Marker);
        var missing = new PdfHelperCommand(Path.Combine(AppContext.BaseDirectory, $"{Marker}-no-such-helper"), [$"--{Marker}"]);
        var refused = await Assert.ThrowsAsync<SourceReadException>(
            () => ReadAsync(Assert.Single(PdfAnalyzers.Create(new PdfAnalyzerOptions { Helper = missing, Events = sink })), PdfFile.Pages(Marker)));
        Assert.Equal(EngineMessageCodes.DocumentReaderUnavailable, refused.EngineMessage.Code);
        Assert.Equal((PdfHelperEnd.NotStarted, 0), Reason(Assert.Single(sink.Events)));

        var fake = Assert.Single(PdfAnalyzers.Create(new PdfAnalyzerOptions
        {
            Helper = PdfAnalyzerTests.FakeHelper, MaxHelpers = 1, MaxDocumentsPerHelper = 100, Events = sink,
        }));
        var crashed = await Assert.ThrowsAsync<SourceReadException>(() => ReadAsync(fake, PdfFile.Pages($"{Marker} WRONG-REQUEST")));
        Assert.Equal(EngineMessageCodes.DocumentReaderCrashed, crashed.EngineMessage.Code);
        Assert.Equal((PdfHelperEnd.Crashed, 1), Reason(sink.Events[^1]));
        Assert.Empty(sink.Findings);
    }

    private static (PdfHelperEnd Reason, int Documents) Reason(EngineEvent engineEvent)
    {
        var ended = Assert.IsType<PdfHelperEnded>(engineEvent);
        return (ended.Reason, ended.Documents);
    }
}
