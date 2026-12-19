// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Runtime.CompilerServices;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Pdf.Tests;

/// <summary>The quality gate for Arabic text: how many words of the corpus are read right and in order, per font. The stored
/// files never change, so they must stay complete; the others depend on the browser and the fonts of the computer.</summary>
public sealed class ArabicCorpusTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Noto Naskh Arabic", 100, 100)]
    [InlineData("Noto Kufi Arabic", 100, 100)]
    [InlineData("Noto Sans Arabic", 100, 100)]
    [InlineData("Amiri", 100, 100)]
    public async Task Stored_files_reach_their_threshold(string font, int right, int plain) =>
        await GateAsync(font, await ArabicCorpus.StoredAsync(font), right, plain);

    [Theory]
    [InlineData("Arial", "arial.ttf", 98, 98)]
    [InlineData("Tahoma", "tahoma.ttf", 98, 98)]
    [InlineData("Times New Roman", "times.ttf", 98, 98)]
    [InlineData("Segoe UI", "segoeui.ttf", 98, 98)]
    public async Task Printed_files_reach_their_threshold(string font, string file, int right, int plain)
    {
        Assert.SkipUnless(ArabicCorpus.Browser is not null && ArabicCorpus.HasFont(file), $"Needs Microsoft Edge and the font {font}.");
        await GateAsync(font, await ArabicCorpus.PrintAsync(font, Ct), right, plain);
    }

    /// <summary>Not a test of the analyzer: writes the stored files again after a change of corpus.txt.</summary>
    [Fact]
    public async Task Print_the_stored_files_on_request()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CONTEXTINDEX_PRINT_ARABIC_CORPUS") == "1", "Set CONTEXTINDEX_PRINT_ARABIC_CORPUS=1 to print the files.");
        foreach (var font in ArabicCorpus.StoredFonts)
        {
            Assert.True(ArabicCorpus.HasFont(font.Replace(" ", "", StringComparison.Ordinal) + "-Regular.ttf"), $"{font} is not installed.");
            await File.WriteAllBytesAsync(Path.Combine(SourceFolder(), ArabicCorpus.FileName(font)), await ArabicCorpus.PrintAsync(font, Ct), Ct);
        }
    }

    private static string SourceFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private async Task GateAsync(string font, byte[] pdf, int right, int plain)
    {
        await using var content = SourceContent.FromStream(new MemoryStream(pdf));
        var document = await PdfAnalyzers.Create()[0].AnalyzeAsync(DocumentKind.Pdf, content, Ct);
        var lines = document.Text.Split('\n');
        Assert.Equal(ArabicCorpus.Pages.Count, document.Pages.Count);
        List<ArabicCorpus.Score> scores = [];
        for (var i = 0; i < document.Pages.Count; i++)
        {
            var end = i + 1 < document.Pages.Count ? document.Pages[i + 1].Line - 1 : lines.Length;
            var text = string.Join('\n', lines[(document.Pages[i].Line - 1)..end]);
            scores.Add(ArabicCorpus.Measure(ArabicCorpus.Pages[i], text));
            output.WriteLine(text + "\n");
        }
        scores.Add(new("all", scores.Sum(s => s.Words), scores.Sum(s => s.Right), scores.Sum(s => s.Plain), scores.Sum(s => s.Read)));
        foreach (var score in scores)
        {
            output.WriteLine($"SCORE {font,-18} {score.Page,-8} {score.Words,4} words, {score.Read,4} read, right {100.0 * score.Right / score.Words,5:0.0}%, without vowel marks {100.0 * score.Plain / score.Words,5:0.0}%");
        }
        var all = scores[^1];
        Assert.True(100 * all.Right >= right * all.Words && 100 * all.Plain >= plain * all.Words, $"{font}: {all}, expected at least {right}% and {plain}%.");
    }
}
