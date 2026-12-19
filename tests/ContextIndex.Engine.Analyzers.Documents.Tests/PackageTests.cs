// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Analyzers.Documents.Tests;

public sealed class DocumentsExceptionTests : EngineExceptionTests
{
    protected override Assembly[] Assemblies => [typeof(DocumentKey).Assembly, typeof(DocumentAnalyzers).Assembly];
}

/// <summary>The package as a whole: what it brings to an app, and its analyzers in the engine.</summary>
public sealed class PackageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_package_brings_one_managed_library_and_no_native_file()
    {
        const string Package = "ContextIndex.Engine.Analyzers.Documents";
        var closure = PackageClosure.Closure(Package);
        Assert.Empty(PackageClosure.FindBanned(closure));
        Assert.Equal(["AngleSharp"], closure.Packages);
        Assert.Equal(["ContextIndex.Engine", "ContextIndex.Engine.Abstractions"], closure.Projects);
        Assert.Equal(["Microsoft.NETCore.App"], closure.FrameworkReferences);
        Assert.Empty(PackageClosure.MeasureDeployment(Package, "win-x64").NativeFiles);
        Assert.Empty(PackageClosure.MeasureDeployment(Package, "linux-arm64").NativeFiles);
    }

    [Fact]
    public void Every_format_has_one_analyzer_and_wrong_limits_are_rejected()
    {
        var kinds = DocumentAnalyzers.Default.SelectMany(analyzer => analyzer.Formats).Select(format => format.Kind).ToArray();
        Assert.Equal(kinds.Distinct(), kinds);
        Assert.Throws<ArgumentOutOfRangeException>(() => DocumentAnalyzers.Create(new DocumentAnalyzerOptions { MaxTextCharacters = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DocumentAnalyzers.Create(new DocumentAnalyzerOptions { MaxHtmlBytes = long.MaxValue }));
    }

    [Fact]
    public async Task A_folder_of_documents_is_indexed_and_searched()
    {
        var root = Directory.CreateTempSubdirectory("contextindex-engine-documents-").FullName;
        try
        {
            void Write(string name, byte[] bytes) => File.WriteAllBytes(Path.Combine(root, name), bytes);
            Write("plan.docx", OfficeFile.Word(
                OfficeFile.Paragraph("Network", "berschrift1") + OfficeFile.Paragraph("Open the firewall.") + OfficeFile.Paragraph("كَتَبَ الدرس")).ToBytes());
            Write("talk.pptx", OfficeFile.PowerPoint(OfficeFile.Shape("title", "Intro"), OfficeFile.Shape("title", "Volcano")).ToBytes());
            Write("prices.xlsx", OfficeFile.Excel(["<t>Saffron</t>"], ("Spices", "<row><c t=\"s\"><v>0</v></c><c><v>12</v></c></row>")).ToBytes());
            Write("page.html", "<title>Page</title><script>var invisible;</script><h1>Garden</h1><p>Roses"u8.ToArray());
            Write("notes.md", "Harbour\n=======\n\nShips."u8.ToArray());
            Write("broken.docx", "PK\u0003\u0004"u8.ToArray());
            await using var engine = await EngineBuilder.Create()
                .UseStore(new InMemoryStoreFactory().Create("main")).AddAnalyzers(DocumentAnalyzers.Default).OpenAsync(Ct);
            engine.SetCollection(new CollectionSpec("c", [FileSource.Create(Guid.NewGuid(), root, ScanPolicy.Documents)]));
            var run = await engine.SyncAsync("c", cancellationToken: Ct);
            Assert.Null(run.Exception);
            Assert.Equal(IndexRunState.Completed, run.Run.State);
            var documents = Assert.Single(run.Sources).Documents;
            Assert.Equal(5, documents.Reindexed);
            var rejected = Assert.Single(documents.Rejected);
            Assert.Equal(("broken.docx", EngineMessageCodes.DocumentDamaged), (rejected.Key, rejected.Reason.Code));

            // The in-memory store compares the case of the words.
            async Task<Citation> FindAsync(string text) =>
                Assert.Single((await engine.SearchAsync(new SearchQuery(text, ["c"], SearchMode.Keyword), Ct)).Hits).Citation;
            Assert.Equal("plan.docx", (await FindAsync("firewall")).Passage.DocumentKey);
            Assert.Equal("plan.docx", (await FindAsync("كتب")).Passage.DocumentKey);
            Assert.Equal("prices.xlsx", (await FindAsync("Saffron")).Passage.DocumentKey);
            Assert.Equal("page.html", (await FindAsync("Roses")).Passage.DocumentKey);
            Assert.Equal("notes.md", (await FindAsync("Ships")).Passage.DocumentKey);
            var slide = await FindAsync("Volcano");
            Assert.Equal(("talk.pptx", 2), (slide.Passage.DocumentKey, slide.Page));
            Assert.Empty((await engine.SearchAsync(new SearchQuery("invisible", ["c"], SearchMode.Keyword), Ct)).Hits);

            Assert.Equal(5, (await engine.SyncAsync("c", cancellationToken: Ct)).Sources[0].Documents.Skipped);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
