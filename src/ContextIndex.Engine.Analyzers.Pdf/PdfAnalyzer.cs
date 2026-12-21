// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Analyzers.Pdf;

/// <summary>PDF files: the text of every page. A scan without a text layer has no text.</summary>
internal sealed class PdfAnalyzer(PdfAnalyzerOptions options, PdfHelperCommand helper) : IDocumentAnalyzer
{
    private const int MaxTitleLength = 300;

    private readonly SemaphoreSlim _helpers = new(options.MaxHelpers);

    public string Id => "pdf";

    public string Version => "1";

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
            answer = await HelperProcess.ReadAsync(helper, options, stream, cancellationToken);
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
        return new AnalyzedDocument(text.ToString()) { Title = title.Length is > 0 and <= MaxTitleLength ? title : null, Pages = pages };
    }
}
