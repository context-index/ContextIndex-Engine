// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Analyzers.Pdf;

/// <summary>PDF files: the text of every page. A scan without a text layer has no text; its pages are reported as such.</summary>
internal sealed class PdfAnalyzer(PdfAnalyzerOptions options, PdfHelperCommand helper) : IDocumentAnalyzer
{
    private const int MaxTitleLength = 300;

    private readonly SemaphoreSlim _helpers = new(options.MaxHelpers);

    /// <summary>Helpers that wait for the next document; they end after <see cref="IdleTime"/>.</summary>
    private readonly List<HelperProcess> _idle = [];

    private int _started;

    /// <summary>How long a helper that may read more documents waits for the next one.</summary>
    internal static readonly TimeSpan IdleTime = TimeSpan.FromSeconds(30);

    /// <summary>The clock of <see cref="IdleTime"/>; replaced in tests.</summary>
    internal TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>Helper processes started so far.</summary>
    internal int HelpersStarted => Volatile.Read(ref _started);

    /// <summary>Helpers that wait for a document now. One that waited too long leaves before its process has ended and is reported.</summary>
    internal int IdleHelpers
    {
        get
        {
            lock (_idle)
            {
                return _idle.Count;
            }
        }
    }

    public string Id => "pdf";

    public string Version => "2";

    public IReadOnlyList<AnalyzerFormat> Formats { get; } = [new(DocumentKind.Pdf, options.MaxPdfBytes)];

    public async ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default)
    {
        if (content.Stream is not { } stream || !await IsPdfAsync(stream, cancellationToken))
        {
            throw Refused(EngineMessageCodes.DocumentDamaged);
        }
        HelperAnswer answer;
        await _helpers.WaitAsync(cancellationToken);
        try
        {
            answer = await ReadAsync(stream, cancellationToken);
        }
        finally
        {
            _helpers.Release();
        }
        return answer.Outcome switch
        {
            HelperOutcome.Unavailable => throw Refused(EngineMessageCodes.DocumentReaderUnavailable, answer.Cause),
            HelperOutcome.Crashed => throw Refused(EngineMessageCodes.DocumentReaderCrashed, answer.Cause),
            HelperOutcome.Timeout => throw new SourceReadException(EngineMessage.Create(
                EngineMessageCodes.DocumentTimeout, ("Format", DocumentKind.Pdf),
                ("LimitSeconds", options.MaxReadTime.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)))),
            HelperOutcome.TooMuchMemory => throw TooComplex(nameof(options.MaxMemoryBytes), options.MaxMemoryBytes),
            HelperOutcome.TooMuchOutput => throw TooComplex(nameof(options.MaxTextCharacters), options.MaxTextCharacters),
            _ => answer.Text!.Failure switch
            {
                PdfFailure.None => Build(answer.Text),
                PdfFailure.Encrypted => throw Refused(EngineMessageCodes.DocumentEncrypted),
                PdfFailure.Memory => throw TooComplex(nameof(options.MaxMemoryBytes), options.MaxMemoryBytes),
                PdfFailure.Pages => throw TooComplex(nameof(options.MaxPages), options.MaxPages),
                PdfFailure.Characters => throw TooComplex(nameof(options.MaxTextCharacters), options.MaxTextCharacters),
                PdfFailure.PageTreeDepth => throw TooComplex("PageTreeDepth", PdfHelper.MaxPageTreeDepth),
                PdfFailure.FormDepth => throw TooComplex("FormDepth", PdfHelper.MaxFormDepth),
                _ => throw Refused(EngineMessageCodes.DocumentDamaged),
            },
        };
    }

    /// <summary>
    /// Reads the document in a helper that waits, or in a new one. A helper reads the next document only when it answered this one itself,
    /// wrote nothing else (<see cref="HelperProcess.IsClean"/>) and
    /// is within <see cref="PdfAnalyzerOptions.MaxDocumentsPerHelper"/> and <see cref="PdfAnalyzerOptions.MaxHelperLifetime"/>; any other end
    /// ends the process, so a crash, a timeout or too much memory costs only this document.
    /// </summary>
    private async Task<HelperAnswer> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var process = await TakeIdleAsync();
        if (process is null)
        {
            var starting = Stopwatch.GetTimestamp();
            (process, var cause) = await HelperProcess.StartAsync(helper, options, cancellationToken);
            if (process is null)
            {
                options.Events?.Publish(new PdfHelperEnded(PdfHelperEnd.NotStarted, 0, Stopwatch.GetElapsedTime(starting)));
                return new HelperAnswer(HelperOutcome.Unavailable, Cause: cause);
            }
            Interlocked.Increment(ref _started);
            options.Events?.Publish(new PdfHelperStarted(Stopwatch.GetElapsedTime(starting)));
        }
        HelperAnswer answer;
        try
        {
            answer = await process.ReadAsync(stream, options, cancellationToken);
        }
        catch (Exception exception)
        {
            await EndAsync(process, exception is OperationCanceledException ? PdfHelperEnd.Cancelled : PdfHelperEnd.Failed);
            throw;
        }
        var clean = process.IsClean;
        if (answer.KeepsHelper && clean
            && process.Documents < options.MaxDocumentsPerHelper && process.Age < options.MaxHelperLifetime)
        {
            var documents = process.Documents;
            lock (_idle)
            {
                _idle.Add(process);
            }
            _ = EndWhenIdleAsync(process, documents);
        }
        else
        {
            await EndAsync(process, answer switch
            {
                { Outcome: HelperOutcome.Timeout } => PdfHelperEnd.Timeout,
                { Outcome: HelperOutcome.TooMuchMemory } or { Text.Failure: PdfFailure.Memory } => PdfHelperEnd.TooMuchMemory,
                { Outcome: HelperOutcome.TooMuchOutput } => PdfHelperEnd.TooMuchOutput,
                { Outcome: HelperOutcome.Answered } when clean => PdfHelperEnd.Done,
                _ => PdfHelperEnd.Crashed,
            });
        }
        return answer;
    }

    /// <summary>Ends a helper and reports why.</summary>
    private async ValueTask EndAsync(HelperProcess process, PdfHelperEnd reason)
    {
        await process.DisposeAsync();
        options.Events?.Publish(new PdfHelperEnded(reason, process.Documents, process.Age));
    }

    private async Task<HelperProcess?> TakeIdleAsync()
    {
        while (true)
        {
            HelperProcess process;
            lock (_idle)
            {
                if (_idle.Count == 0)
                {
                    return null;
                }
                process = _idle[^1];
                _idle.RemoveAt(_idle.Count - 1);
            }
            var clean = process.IsClean;
            if (clean && process.Age < options.MaxHelperLifetime)
            {
                return process;
            }
            await EndAsync(process, clean ? PdfHelperEnd.Done : PdfHelperEnd.Crashed);
        }
    }

    /// <summary>Ends a helper that got no new document in <see cref="IdleTime"/>.</summary>
    private async Task EndWhenIdleAsync(HelperProcess process, int documents)
    {
        await Task.Delay(IdleTime, TimeProvider, CancellationToken.None);
        lock (_idle)
        {
            if (process.Documents != documents || !_idle.Remove(process))
            {
                return;
            }
        }
        await EndAsync(process, PdfHelperEnd.Idle);
    }

    /// <summary>PDF readers accept other bytes before the signature.</summary>
    private static async ValueTask<bool> IsPdfAsync(Stream stream, CancellationToken cancellationToken)
    {
        var start = new byte[1024];
        var length = await stream.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellationToken);
        stream.Position = 0;
        return start.AsSpan(0, length).IndexOf("%PDF-"u8) >= 0;
    }

    private static SourceReadException Refused(string code, Exception? cause = null) =>
        new(EngineMessage.Create(code, ("Format", DocumentKind.Pdf)), cause);

    private static SourceReadException TooComplex(string limit, long maximum) => new(EngineMessage.Create(
        EngineMessageCodes.DocumentTooComplex, ("Format", DocumentKind.Pdf), ("Limit", limit), ("Maximum", maximum)));

    /// <summary>Pages are separated by a blank line. Control characters become spaces.</summary>
    private static AnalyzedDocument Build(PdfText answer)
    {
        var text = new StringBuilder();
        var pages = new List<TextPage>();
        var line = 1;
        foreach (var page in answer.Pages)
        {
            var content = page.Text.ReplaceLineEndings("\n").Trim('\n').TrimEnd();
            if (string.IsNullOrWhiteSpace(content))
            {
                continue;
            }
            if (text.Length > 0)
            {
                text.Append("\n\n");
                line += 2;
            }
            pages.Add(new TextPage(line, page.Number));
            foreach (var c in content)
            {
                line += c == '\n' ? 1 : 0;
                text.Append(char.IsControl(c) && c is not ('\n' or '\t') ? ' ' : c);
            }
        }
        var title = string.Join(' ', string.Concat((answer.Title ?? "").Select(c => char.IsControl(c) ? ' ' : c))
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return new AnalyzedDocument(text.ToString())
        {
            Title = title.Length is > 0 and <= MaxTitleLength ? title : null,
            Headings = [.. answer.Headings.Select(heading => HeadingOf(heading, pages))],
            PageCount = answer.PageCount,
            Pages = pages,
            PagesWithoutTextLayer = answer.PagesWithoutTextLayer,
        };
    }

    /// <summary>
    /// A heading of the outline as <see cref="TextHeading"/>: its line is that of the first page at or after the one it points to (the
    /// nearest with text, for one that points to a blank page or past the last page with text), its <see cref="TextHeading.Page"/> the
    /// one from the outline itself, which the line can miss.
    /// </summary>
    private static TextHeading HeadingOf(PdfHeadingInfo heading, List<TextPage> pages) =>
        new((pages.FirstOrDefault(page => page.Number >= heading.PageNumber) ?? pages.LastOrDefault())?.Line ?? 1, heading.Level, heading.Title)
        {
            Page = heading.PageNumber,
        };
}
