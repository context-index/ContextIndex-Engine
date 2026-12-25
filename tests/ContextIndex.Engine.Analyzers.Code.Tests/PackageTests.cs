// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Analyzers.Code.Tests;

public sealed class CodeExceptionTests : EngineExceptionTests
{
    protected override Assembly[] Assemblies => [typeof(DocumentKey).Assembly, typeof(CodeAnalyzers).Assembly];
}

/// <summary>The package as a whole: what it brings to an app, and its analyzers in the engine.</summary>
public sealed class PackageTests(ITestOutputHelper output)
{
    private const string Package = "ContextIndex.Engine.Analyzers.Code";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Only_this_package_brings_the_parsers()
    {
        var closure = PackageClosure.Closure(Package);
        Assert.Equal(["Microsoft.CodeAnalysis.Analyzers", "Microsoft.CodeAnalysis.Common", "Microsoft.CodeAnalysis.CSharp", "TreeSitter.DotNet"], closure.Packages);
        Assert.Equal(["ContextIndex.Engine", "ContextIndex.Engine.Abstractions"], closure.Projects);
        Assert.Equal(["Microsoft.NETCore.App"], closure.FrameworkReferences);
        Assert.All(PackageClosure.OtherPackages(Package), project => Assert.DoesNotContain(Package, PackageClosure.Closure(project).Projects));
    }

    [Theory]
    [InlineData("win-x64")]
    [InlineData("win-arm64")]
    [InlineData("linux-x64")]
    [InlineData("linux-arm64")]
    [InlineData("osx-x64")]
    [InlineData("osx-arm64")]
    public void Every_platform_has_the_native_files_of_every_grammar(string runtime)
    {
        var size = PackageClosure.MeasureDeployment(Package, runtime);
        output.WriteLine($"{runtime}: engine {size.EngineAssemblies:N0}, packages {size.PackageAssemblies:N0}, native {size.NativeAssets:N0} bytes, {size.NativeFiles.Count} files");
        string[] grammars = ["typescript", "tsx", "javascript", "python", "java", "go", "rust", "php", "ruby", "c", "cpp"];
        var names = size.NativeFiles.Select(file => Path.GetFileNameWithoutExtension(file).Replace("libtree", "tree", StringComparison.Ordinal)).ToArray();
        Assert.Contains("tree-sitter", names);
        Assert.All(grammars, grammar => Assert.Contains("tree-sitter-" + grammar, names));
    }

    [Fact]
    public void Every_format_has_one_analyzer_and_wrong_limits_are_rejected()
    {
        var kinds = CodeAnalyzers.Default.SelectMany(analyzer => analyzer.Formats).Select(format => format.Kind).ToArray();
        Assert.Equal(kinds.Distinct(), kinds);
        Assert.Equal(22, kinds.Length);
        Assert.Equal(CodeAnalyzers.Default.Count, CodeAnalyzers.Default.Select(analyzer => analyzer.Id).Distinct().Count());
        Assert.Throws<ArgumentOutOfRangeException>(() => CodeAnalyzers.Create(new CodeAnalyzerOptions { MaxFileBytes = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => CodeAnalyzers.Create(new CodeAnalyzerOptions { MaxFileBytes = long.MaxValue }));
        Assert.Throws<ArgumentOutOfRangeException>(() => CodeAnalyzers.Create(new CodeAnalyzerOptions { MaxParserMemoryBytes = 0 }));
    }

    [Fact]
    public async Task A_folder_of_code_is_indexed_and_searched()
    {
        var root = Directory.CreateTempSubdirectory("contextindex-engine-code-").FullName;
        try
        {
            void Write(string name, string text) => File.WriteAllText(Path.Combine(root, name), text);
            Write("Order.cs", "namespace Shop;\r\n\r\n/// <summary>Keeps saffron.</summary>\r\nclass Order\r\n{\r\n    void Ship(int volcano) { }\r\n}\r\n");
            Write("schema.sql", "CREATE TABLE harbour (id int);\n");
            Write("app.py", "class Garden:\n    def water(self): pass\n");
            Write("Deep.cs", "class C { int x = " + new string('(', 100_000) + "; }");
            Write("large.sql", "CREATE TABLE meadow (id int);\n" + string.Concat(Enumerable.Repeat("-- x\n", 40_000)));
            var events = new RecordingSink();
            await using var engine = await EngineBuilder.Create()
                .UseStore(new InMemoryStoreFactory().Create("main")).UseEvents(events)
                .AddAnalyzers(CodeAnalyzers.Create(new CodeAnalyzerOptions { MaxFileBytes = 150_000 })).OpenAsync(Ct);
            engine.SetCollection(new CollectionSpec("c", [FileSource.Create(Guid.NewGuid(), root, ScanPolicy.Code)]));
            var run = await engine.SyncAsync("c", cancellationToken: Ct);
            Assert.Null(run.Exception);
            Assert.Equal(IndexRunState.Completed, run.Run.State);
            var documents = Assert.Single(run.Sources).Documents;
            Assert.Equal(4, documents.Reindexed);
            var rejected = Assert.Single(documents.Rejected);
            Assert.Equal(("Deep.cs", EngineMessageCodes.DocumentTooComplex), (rejected.Key, rejected.Reason.Code));

            async Task<Citation> FindAsync(string text) =>
                Assert.Single((await engine.SearchAsync(new SearchQuery(text, ["c"], SearchMode.Keyword), Ct)).Hits).Citation;
            var order = await FindAsync("saffron");
            Assert.Equal("Order.cs", order.Passage.DocumentKey);
            Assert.Equal("app.py", (await FindAsync("water")).Passage.DocumentKey);
            Assert.Equal("schema.sql", (await FindAsync("harbour")).Passage.DocumentKey);
            Assert.Equal("large.sql", (await FindAsync("meadow")).Passage.DocumentKey);
            Assert.Contains(events.Stages, stage => stage == EngineStage.Parse);

            Assert.Equal(4, (await engine.SyncAsync("c", cancellationToken: Ct)).Sources[0].Documents.Skipped);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Declarations_are_no_headings_and_do_not_split_passages()
    {
        var root = Directory.CreateTempSubdirectory("contextindex-engine-code-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "Order.cs"), "class Order\n{\n    void Ship() { }\n    void Close() { }\n}\n");
            await using var store = new InMemoryStoreFactory().Create("main");
            await using var engine = await EngineBuilder.Create().UseStore(store).AddAnalyzers(CodeAnalyzers.Default).OpenAsync(Ct);
            var source = FileSource.Create(Guid.NewGuid(), root, ScanPolicy.Code) with
            {
                Chunking = new ChunkerOptions { SectionSplit = SectionSplit.OnEveryHeading },
            };
            engine.SetCollection(new CollectionSpec("c", [source]));
            Assert.Null((await engine.SyncAsync("c", cancellationToken: Ct)).Exception);

            var document = Assert.Single((await store.ListDocumentsAsync(new DocumentListQuery("c"), Ct)).Items);
            Assert.Equal(1, document.ChunkCount);
            Assert.Empty(document.Headings);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class RecordingSink : IEngineEventSink
    {
        public List<EngineStage> Stages { get; } = [];

        public void Publish(EngineEvent engineEvent)
        {
            if (engineEvent is StageMeasured measured)
            {
                lock (Stages)
                {
                    Stages.Add(measured.Stage);
                }
            }
        }
    }
}
