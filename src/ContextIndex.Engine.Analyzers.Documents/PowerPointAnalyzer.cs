// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Analyzers.Documents.Office;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Documents;

/// <summary>
/// PowerPoint files: every slide is a page with its title as heading, then its text, tables (one line per row) and speaker notes.
/// </summary>
internal sealed class PowerPointAnalyzer(DocumentAnalyzerOptions options) : IDocumentAnalyzer
{
    public string Id => "powerpoint";

    public string Version => "1";

    public IReadOnlyList<AnalyzerFormat> Formats { get; } =
        [new("pptx", options.MaxOfficeBytes), new("pptm", options.MaxOfficeBytes), new(DocumentKind.Presentation, options.MaxOfficeBytes)];

    public ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default)
    {
        using var package = OfficePackage.Open(kind, content, options, cancellationToken);
        var text = new StructuredTextBuilder(kind, options.MaxTextCharacters);
        var relationships = package.Relationships(package.MainPart);
        var number = 0;
        foreach (var id in SlideIds(package, kind))
        {
            number++;
            if (!relationships.TryGetValue(id, out var slide))
            {
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            text.StartPage(number);
            ReadSlide(package, slide.Target, text, isNotes: false);
            if (package.Relationships(slide.Target).Values.FirstOrDefault(r => r.Type == "notesSlide") is { } notes)
            {
                ReadSlide(package, notes.Target, text, isNotes: true);
            }
        }
        return ValueTask.FromResult(text.Build(package.Title()));
    }

    /// <summary>The relationship ids of the slides in their order.</summary>
    private static List<string> SlideIds(OfficePackage package, string kind)
    {
        var ids = new List<string>();
        var isPresentation = false;
        using var reader = package.Description(package.MainPart);
        while (reader is not null && reader.Read())
        {
            if (!reader.IsStart)
            {
                continue;
            }
            isPresentation |= reader.Name == "presentation";
            // The attribute "id" without a prefix is the number of the slide.
            if (reader.Name == "sldId" && reader.Attribute("id", withPrefix: true) is { } id)
            {
                ids.Add(id);
            }
        }
        return isPresentation ? ids : throw Refusals.Damaged(kind);
    }

    private static void ReadSlide(OfficePackage package, string part, StructuredTextBuilder text, bool isNotes)
    {
        using var reader = package.Part(part);
        // The title may stand anywhere in the slide, so the rest waits for it.
        var title = new StringBuilder();
        var body = new StringBuilder();
        var paragraph = new StringBuilder();
        var cells = 0;
        var inText = false;
        var inCell = false;
        string? placeholder = null;
        while (reader is not null && reader.Read())
        {
            if (inText && reader.Text is { } value)
            {
                text.Collect(paragraph, value);
            }
            if (reader.IsStart)
            {
                switch (reader.Name)
                {
                    case "Fallback":
                        reader.Skip();
                        continue;
                    case "sp":
                        placeholder = null;
                        break;
                    case "ph":
                        // A placeholder without a type holds content.
                        placeholder = reader.Attribute("type") ?? "body";
                        break;
                    case "t":
                        inText = true;
                        break;
                    case "br":
                        text.Collect(paragraph, inCell ? " " : "\n");
                        break;
                    case "tr":
                        cells = 0;
                        break;
                    case "tc":
                        inCell = true;
                        text.Collect(paragraph, cells++ == 0 ? "" : paragraph.Length > 0 && paragraph[^1] == ' ' ? "| " : " | ");
                        break;
                }
            }
            if (!reader.IsEnd)
            {
                continue;
            }
            switch (reader.Name)
            {
                case "t":
                    inText = false;
                    break;
                case "sp":
                    placeholder = null;
                    break;
                case "tc":
                    inCell = false;
                    break;
                case "p" when inCell:
                    // The next paragraph of the cell, if there is one, goes on in the same line.
                    text.Collect(paragraph, paragraph.Length > 0 && paragraph[^1] != ' ' ? " " : "");
                    break;
                case "p" or "tr":
                    var target = !isNotes && placeholder is "title" or "ctrTitle" ? title : body;
                    // Notes pages repeat the slide number, the date and the header.
                    if (!isNotes || placeholder is null or "body")
                    {
                        var line = paragraph.ToString().Trim();
                        text.Collect(target, target.Length > 0 && line.Length > 0 ? "\n" : "");
                        text.Collect(target, line);
                    }
                    paragraph.Clear();
                    break;
            }
        }
        text.Heading(1, title.ToString());
        text.Paragraph(body.ToString());
    }
}
