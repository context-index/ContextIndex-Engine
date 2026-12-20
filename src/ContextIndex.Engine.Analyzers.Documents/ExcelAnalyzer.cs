// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Analyzers.Documents.Office;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Documents;

/// <summary>
/// Excel files: every sheet is a section with its name as heading; a row is a line of its cells with a value. Formulas give their last
/// result. Numbers and dates stay as they are stored, so a date is the number of its day.
/// </summary>
internal sealed class ExcelAnalyzer(DocumentAnalyzerOptions options) : IDocumentAnalyzer
{
    public string Id => "excel";

    public string Version => "1";

    public IReadOnlyList<AnalyzerFormat> Formats { get; } =
        [new("xlsx", options.MaxOfficeBytes), new("xlsm", options.MaxOfficeBytes), new(DocumentKind.Spreadsheet, options.MaxOfficeBytes)];

    public ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default)
    {
        using var package = OfficePackage.Open(kind, content, options, cancellationToken);
        var text = new StructuredTextBuilder(kind, options.MaxTextCharacters);
        var relationships = package.Relationships(package.MainPart);
        var sheets = Sheets(package, kind);
        var strings = relationships.Values.FirstOrDefault(r => r.Type == "sharedStrings")?.Target;
        var shared = strings is null ? [] : SharedStrings(package, strings, kind);
        var cells = 0;
        foreach (var (name, id) in sheets)
        {
            if (relationships.TryGetValue(id, out var sheet) && sheet.Type == "worksheet")
            {
                cancellationToken.ThrowIfCancellationRequested();
                text.Heading(1, name);
                ReadSheet(package, sheet.Target, shared, text, kind, ref cells);
            }
        }
        // The name of the first sheet ("Sheet1") says nothing about the workbook.
        return ValueTask.FromResult(text.Build(null) with { Title = package.Title() });
    }

    private static List<(string Name, string Id)> Sheets(OfficePackage package, string kind)
    {
        var sheets = new List<(string, string)>();
        var isWorkbook = false;
        using var reader = package.Description(package.MainPart);
        while (reader is not null && reader.Read())
        {
            if (!reader.IsStart)
            {
                continue;
            }
            isWorkbook |= reader.Name == "workbook";
            if (reader.Name == "sheet" && reader.Attribute("id", withPrefix: true) is { } id)
            {
                sheets.Add((reader.Attribute("name") ?? "", id));
            }
        }
        return isWorkbook ? sheets : throw Refusals.Damaged(kind);
    }

    private List<string> SharedStrings(OfficePackage package, string part, string kind)
    {
        var strings = new List<string>();
        using var reader = package.Part(part);
        var value = new StringBuilder();
        long characters = 0;
        var inText = false;
        while (reader is not null && reader.Read())
        {
            if (inText && reader.Text is { } run)
            {
                characters += run.Length;
                if (characters > options.MaxTextCharacters)
                {
                    throw Refusals.TooComplex(kind, nameof(DocumentAnalyzerOptions.MaxTextCharacters), options.MaxTextCharacters);
                }
                value.Append(run);
            }
            if (reader is { IsStart: true, Name: "rPh" })
            {
                // How the text is pronounced.
                reader.Skip();
                continue;
            }
            if (reader.Name == "t" && (reader.IsStart || reader.IsEnd))
            {
                inText = !reader.IsEnd;
            }
            if (reader is { IsEnd: true, Name: "si" })
            {
                ThrowIfTooMany(strings.Count + 1, kind);
                // Here and not at every cell: one long text can be the value of millions of cells.
                strings.Add(Line(value.ToString()));
                value.Clear();
            }
        }
        return strings;
    }

    private void ReadSheet(
        OfficePackage package, string part, List<string> shared, StructuredTextBuilder text, string kind, ref int cells)
    {
        using var reader = package.Part(part);
        var row = new StringBuilder();
        var value = new StringBuilder();
        string? type = null;
        var inValue = false;
        var first = true;
        while (reader is not null && reader.Read())
        {
            if (inValue && reader.Text is { } run)
            {
                text.Collect(value, run);
            }
            if (reader.IsStart)
            {
                switch (reader.Name)
                {
                    case "rPh":
                        reader.Skip();
                        continue;
                    case "row":
                        row.Clear();
                        break;
                    case "c":
                        type = reader.Attribute("t");
                        value.Clear();
                        break;
                    // "t" is the text of a cell that does not use the shared strings.
                    case "v" or "t":
                        inValue = true;
                        break;
                }
            }
            if (!reader.IsEnd)
            {
                continue;
            }
            switch (reader.Name)
            {
                case "v" or "t":
                    inValue = false;
                    break;
                case "c" when ValueOf(type, value.ToString(), shared) is { Length: > 0 } cell:
                    ThrowIfTooMany(++cells, kind);
                    text.Collect(row, row.Length > 0 ? " | " : "");
                    text.Collect(row, cell);
                    break;
                case "row" when row.Length > 0:
                    if (first)
                    {
                        text.Paragraph(row.ToString());
                    }
                    else
                    {
                        text.Line(row.ToString());
                    }
                    first = false;
                    break;
            }
        }
    }

    private static string ValueOf(string? type, string value, List<string> shared)
    {
        return type switch
        {
            "s" => int.TryParse(value.AsSpan().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < shared.Count
                ? shared[index]
                : "",
            "b" when value.Length > 0 => value.Trim() == "1" ? "TRUE" : "FALSE",
            _ => Line(value),
        };
    }

    private static string Line(string text) => text.ReplaceLineEndings(" ").Trim();

    private void ThrowIfTooMany(int cells, string kind)
    {
        if (cells > options.MaxCells)
        {
            throw Refusals.TooComplex(kind, nameof(DocumentAnalyzerOptions.MaxCells), options.MaxCells);
        }
    }
}
