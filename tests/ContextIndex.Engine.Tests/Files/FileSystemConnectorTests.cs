// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Text;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Tests.Files;

/// <summary>The file connector and its <see cref="ScanPolicy"/>: selection, links, cloud files, reading, change tokens.</summary>
public sealed class FileSystemConnectorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "engine-files-" + Guid.NewGuid().ToString("N")[..8]);

    public FileSystemConnectorTests() => Directory.CreateDirectory(Source);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Source => Path.Combine(_root, "source");

    private string Outside => Path.Combine(_root, "outside");

    public void Dispose()
    {
        // A recursive delete removes links, never what is behind them.
        Directory.Delete(_root, recursive: true);
    }

    private static string Write(string folder, string key, string content = "text\n")
    {
        var path = Path.Combine(folder, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private void Write(params string[] keys)
    {
        foreach (var key in keys)
        {
            Write(Source, key);
        }
    }

    private FileSystemConnector Connector(ScanPolicy policy) => new(FileSource.Create(Guid.NewGuid(), Source, policy));

    private async Task<SourceScan> ScanAsync(ScanPolicy policy) => await Connector(policy).ScanAsync(Ct);

    private static string[] Keys(SourceScan scan) => [.. scan.Entries.Select(e => e.Key)];

    private static async Task<string> ReadAsync(ISourceConnector connector, SourceEntry entry)
    {
        await using var content = await connector.ReadAsync(entry, Ct);
        using var reader = new StreamReader(content.Stream!);
        return await reader.ReadToEndAsync(Ct);
    }

    private static async Task AssertRefusedAsync(string code, ISourceConnector connector, SourceEntry entry)
    {
        var error = await Assert.ThrowsAsync<SourceReadException>(async () => await connector.ReadAsync(entry, Ct));
        Assert.Equal(code, error.EngineMessage.Code);
        Assert.DoesNotContain(entry.Key, error.Message, StringComparison.Ordinal);
    }

    /// <summary>A link to a folder: a junction on Windows (needs no privilege), a symbolic link elsewhere.</summary>
    private static void LinkFolder(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private static void SymbolicLink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Creating a symbolic link needs a privilege on this machine.");
        }
    }

    private static ScanPolicy FolderLinks(ScanPolicy policy, LinkMode mode) => policy with { SymbolicLinks = mode, Junctions = mode };

    [Fact]
    public async Task The_code_profile_leaves_out_build_output_dependencies_generated_and_secret_files()
    {
        Write(
            "README.md", "src/App.cs", "src/App.g.cs", "bin/App.cs", "src/obj/x.cs", "node_modules/a/index.js", "packages/ui/index.ts",
            "packages/Lib.13.0.1/a.cs", "a.egg-info/x.py", "Dockerfile", "scripts/deploy", "tools/deploy", ".git/config.yml", ".env", ".env.example",
            "config/app.secrets.json", ".ssh/a.yml", "manual.pdf", "go.sum", "image.png");
        var scan = await ScanAsync(ScanPolicy.Code);
        Assert.Equal([".env.example", "Dockerfile", "README.md", "packages/ui/index.ts", "scripts/deploy", "src/App.cs"], Keys(scan));
        Assert.True(scan.IsComplete);
        Assert.Empty(scan.Skipped);
        Assert.False(scan.IsCloudBacked);
        Assert.Equal(["dotenv", "dockerfile", "markdown", "typescript", "file", "csharp"], scan.Entries.Select(e => e.Kind));
    }

    [Fact]
    public async Task The_documents_profile_lists_a_folder_named_bin_and_leaves_out_only_system_folders()
    {
        Write("bin/book.pdf", "build/notes.md", "node_modules/guide.txt", "كتب/الفصل الأول.docx", ".git/a.md", ".svn/a.md", "$RECYCLE.BIN/a.md", "App.cs", "secrets.txt");
        Assert.Equal(["bin/book.pdf", "build/notes.md", "node_modules/guide.txt", "كتب/الفصل الأول.docx"], Keys(await ScanAsync(ScanPolicy.Documents)));
    }

    [Fact]
    public async Task Own_extensions_folder_names_and_patterns_apply()
    {
        Write("a.MD", "b.xyz", "c.txt", "x[1]/d.md", "x1/d.md", "drafts/e.md", "drafts/keep.md", "deep/drafts/f.md");
        var policy = new ScanPolicy
        {
            Extensions = ["md", ".xyz"], IgnoredFolderNames = ["x[1]"], IgnoreGlobs = ["/drafts/*", "!/drafts/keep.md", "[z-a]"],
        };
        var scan = await ScanAsync(policy);
        Assert.Equal(["a.MD", "b.xyz", "deep/drafts/f.md", "drafts/keep.md", "x1/d.md"], Keys(scan));
        var notice = Assert.Single(scan.Notices);
        Assert.Null(notice.Key);
        Assert.Equal((EngineMessageCodes.IgnorePatternInvalid, "3"), (notice.Message.Code, notice.Message.Args["Line"]));
        Assert.True(scan.IsComplete);
        Assert.Equal(8, (await ScanAsync(new ScanPolicy())).Entries.Count);
    }

    [Fact]
    public async Task Git_ignore_files_apply_at_every_level_unless_turned_off()
    {
        Write("a.md", "b.tmp.md", "sub/c.tmp.md", "sub/keep.tmp.md", "sub/gen/d.md", "gen/e.md");
        Write(Source, ".gitignore", "*.tmp.md\n");
        Write(Source, "sub/.gitignore", "!keep.tmp.md\n/gen/\n[z-a]\n");
        var scan = await ScanAsync(ScanPolicy.Documents);
        Assert.Equal(["a.md", "gen/e.md", "sub/keep.tmp.md"], Keys(scan));
        Assert.Equal("sub/.gitignore", Assert.Single(scan.Notices).Key);
        Assert.Equal(6, (await ScanAsync(ScanPolicy.Documents with { RespectGitIgnore = false })).Entries.Count);
    }

    [Fact]
    public async Task A_file_above_the_limit_is_reported_and_one_that_grew_is_refused()
    {
        Write(Source, "big.md", new string('x', 101));
        Write(Source, "small.md", new string('x', 100));
        var connector = Connector(ScanPolicy.Documents with { MaxFileSizeBytes = 100 });
        var scan = await connector.ScanAsync(Ct);
        Assert.Equal(new SkippedSourceEntry("big.md", SourceSkipReason.TooLarge, 101), Assert.Single(scan.Skipped));
        var entry = Assert.Single(scan.Entries);
        Assert.Equal((100L, "markdown"), (entry.SizeBytes, entry.Kind));
        Assert.Equal(100, (await ReadAsync(connector, entry)).Length);
        Write(Source, "small.md", new string('x', 101));
        await AssertRefusedAsync(EngineMessageCodes.DocumentTooLarge, connector, entry);
    }

    [Fact]
    public async Task Entries_are_sorted_by_key_and_two_scans_are_equal()
    {
        Write("b.md", "a/z.md", "a.md", "B.txt", "a/b/c.md", "ä.md", "ب.md");
        var first = await ScanAsync(ScanPolicy.Documents);
        Assert.Equal(Keys(first).Order(StringComparer.Ordinal), Keys(first));
        Assert.Equal(first.Entries, (await ScanAsync(ScanPolicy.Documents)).Entries);
    }

    [Fact]
    public async Task The_change_token_follows_time_and_size()
    {
        var path = Write(Source, "a.md", "one");
        var time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, time);
        var token = Assert.Single((await ScanAsync(ScanPolicy.Documents)).Entries).ChangeToken;
        Assert.Equal($"mtime-size:{time.Ticks}:3", token);
        Assert.Null(ChangeToken.Validate(token));

        File.WriteAllText(path, "two!");
        File.SetLastWriteTimeUtc(path, time);
        var resized = Assert.Single((await ScanAsync(ScanPolicy.Documents)).Entries).ChangeToken;
        File.SetLastWriteTimeUtc(path, time.AddTicks(-10_000_000));
        var older = Assert.Single((await ScanAsync(ScanPolicy.Documents)).Entries).ChangeToken;
        Assert.Equal(3, new[] { token, resized, older }.Distinct().Count());
    }

    [Fact]
    public async Task A_missing_source_folder_is_an_incomplete_scan_not_an_empty_one()
    {
        var connector = new FileSystemConnector(FileSource.Create(Guid.NewGuid(), Path.Combine(_root, "unplugged"), ScanPolicy.Documents));
        var scan = await connector.ScanAsync(Ct);
        Assert.Empty(scan.Entries);
        Assert.False(scan.IsComplete);
        Assert.Equal(EngineMessageCodes.SourceUnavailable, Assert.Single(scan.Problems).Message.Code);
        await AssertRefusedAsync(EngineMessageCodes.SourceUnavailable, connector, new SourceEntry("guide.md", null));
    }

    [Fact]
    public async Task Links_are_skipped_by_default_and_reported()
    {
        Write("a.md");
        Write(Outside, "canary.md");
        LinkFolder(Path.Combine(Source, "linked"), Outside);
        LinkFolder(Path.Combine(Source, "node_modules"), Outside);
        foreach (var policy in new[] { ScanPolicy.Documents, ScanPolicy.Code })
        {
            var scan = await ScanAsync(policy);
            Assert.Equal(["a.md"], Keys(scan));
            // An ignored link is ignored, not reported.
            Assert.Equal(policy == ScanPolicy.Code ? ["linked"] : ["linked", "node_modules"], scan.Skipped.Select(s => s.Key));
            Assert.All(scan.Skipped, s => Assert.Equal(SourceSkipReason.Link, s.Reason));
            Assert.True(scan.IsComplete);
        }
        await AssertRefusedAsync(EngineMessageCodes.SourceDocumentMoved, Connector(ScanPolicy.Documents), new SourceEntry("linked/canary.md", null));
    }

    [Fact]
    public async Task Links_within_the_root_are_followed_only_inside_it()
    {
        Write("real/a.md");
        Write(Outside, "canary.md");
        LinkFolder(Path.Combine(Source, "inside"), Path.Combine(Source, "real"));
        LinkFolder(Path.Combine(Source, "leaves"), Outside);
        // A sibling whose name only begins like the source folder is outside.
        Write(Source + "-2", "canary.md");
        LinkFolder(Path.Combine(Source, "sibling"), Source + "-2");
        var connector = Connector(FolderLinks(ScanPolicy.Documents, LinkMode.WithinRoot));
        var scan = await connector.ScanAsync(Ct);
        Assert.Equal(["inside/a.md", "real/a.md"], Keys(scan));
        Assert.Equal(["leaves", "sibling"], scan.Skipped.Select(s => s.Key));
        Assert.Equal("text\n", await ReadAsync(connector, scan.Entries[0]));
        await AssertRefusedAsync(EngineMessageCodes.SourceDocumentMoved, connector, new SourceEntry("leaves/canary.md", null));
    }

    [Fact]
    public async Task Followed_links_never_form_an_endless_walk()
    {
        Write("a/b/c.md");
        Write(Outside, "d.md");
        LinkFolder(Path.Combine(Source, "a", "b", "self"), Source);
        LinkFolder(Path.Combine(Source, "a", "b", "above"), _root);
        LinkFolder(Path.Combine(Source, "out"), Outside);
        LinkFolder(Path.Combine(Outside, "back"), Path.Combine(Source, "a"));
        LinkFolder(Path.Combine(Outside, "again"), Outside);
        var connector = Connector(FolderLinks(ScanPolicy.Documents, LinkMode.Follow));
        var scan = await connector.ScanAsync(Ct);
        Assert.Equal(["a/b/c.md", "out/back/b/c.md", "out/d.md"], Keys(scan));
        Assert.Equal(["a/b/above", "a/b/self", "out/again", "out/back/b/above", "out/back/b/self"], scan.Skipped.Select(s => s.Key));
        foreach (var entry in scan.Entries)
        {
            Assert.Equal("text\n", await ReadAsync(connector, entry));
        }
    }

    [Fact]
    public async Task Secrets_are_not_reached_through_followed_links()
    {
        Write(Path.Combine(Outside, ".ssh"), "config.md");
        LinkFolder(Path.Combine(Source, "harmless"), Path.Combine(Outside, ".ssh"));
        var connector = Connector(FolderLinks(ScanPolicy.Documents, LinkMode.Follow));
        var scan = await connector.ScanAsync(Ct);
        Assert.Empty(scan.Entries);
        Assert.Equal("harmless", Assert.Single(scan.Skipped).Key);
        await AssertRefusedAsync(EngineMessageCodes.SourceDocumentMoved, connector, new SourceEntry("harmless/config.md", null));
    }

    [Fact]
    public async Task A_linked_file_is_listed_with_the_time_and_size_of_its_target()
    {
        var target = Write(Outside, "target.md", "target text");
        var secret = Write(Outside, "server.key");
        SymbolicLink(Path.Combine(Source, "link.md"), target);
        SymbolicLink(Path.Combine(Source, "secret.md"), secret);
        SymbolicLink(Path.Combine(Source, "broken.md"), Path.Combine(Outside, "missing.md"));
        Assert.Empty((await ScanAsync(ScanPolicy.Documents)).Entries);
        var connector = Connector(ScanPolicy.Documents with { SymbolicLinks = LinkMode.Follow });
        var scan = await connector.ScanAsync(Ct);
        var entry = Assert.Single(scan.Entries);
        Assert.Equal(("link.md", 11L), (entry.Key, entry.SizeBytes));
        Assert.Equal(FileSystemConnector.ChangeTokenOf(File.GetLastWriteTimeUtc(target), 11), entry.ChangeToken);
        Assert.Equal("target text", await ReadAsync(connector, entry));
        Assert.Equal(["broken.md", "secret.md"], scan.Skipped.Select(s => s.Key));
    }

    [Fact]
    public async Task A_folder_replaced_by_a_link_after_the_scan_is_not_read()
    {
        Write("docs/guide.md");
        Write(Outside, "guide.md", "OUTSIDE");
        var connector = Connector(ScanPolicy.Documents);
        var entry = Assert.Single((await connector.ScanAsync(Ct)).Entries);
        Assert.Equal("text\n", await ReadAsync(connector, entry));
        Directory.Delete(Path.Combine(Source, "docs"), recursive: true);
        await AssertRefusedAsync(EngineMessageCodes.SourceDocumentUnreadable, connector, entry);
        LinkFolder(Path.Combine(Source, "docs"), Outside);
        await AssertRefusedAsync(EngineMessageCodes.SourceDocumentMoved, connector, entry);
    }

    /// <summary>Opening a named pipe waits until somebody writes to it: one file in a folder could stop every run for good.</summary>
    [Fact]
    public async Task A_named_pipe_is_no_document_and_never_blocks_a_run()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Named pipes lie in folders only on Unix.");
        Write(Source, "guide.md");
        Write(Source, "empty.md", "");
        var connector = Connector(ScanPolicy.Documents with { RespectGitIgnore = true });
        foreach (var name in new[] { "pipe.md", ".gitignore" })
        {
            using var process = Process.Start(new ProcessStartInfo("mkfifo", [Path.Combine(Source, name)]))!;
            await process.WaitForExitAsync(Ct);
            Assert.Equal(0, process.ExitCode);
        }

        var scan = await connector.ScanAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(20), Ct);
        Assert.Equal(["empty.md", "guide.md"], Keys(scan));
        Assert.Equal(EngineMessageCodes.IgnoreFileUnreadable, Assert.Single(scan.Problems).Message.Code);
        await AssertRefusedAsync(EngineMessageCodes.SourceDocumentUnreadable, connector, new SourceEntry("pipe.md", null))
            .WaitAsync(TimeSpan.FromSeconds(20), Ct);
        // The file became a pipe after the scan.
        File.Delete(Path.Combine(Source, "guide.md"));
        File.Move(Path.Combine(Source, "pipe.md"), Path.Combine(Source, "guide.md"));
        await AssertRefusedAsync(EngineMessageCodes.SourceDocumentUnreadable, connector, new SourceEntry("guide.md", null))
            .WaitAsync(TimeSpan.FromSeconds(20), Ct);
    }

    /// <summary>A link to an endless device would fill the memory.</summary>
    [Fact]
    public async Task A_gitignore_that_leads_to_a_device_is_not_read()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Devices lie in folders only on Unix.");
        Write(Source, "guide.md");
        SymbolicLink(Path.Combine(Source, ".gitignore"), "/dev/null");
        var scan = await ScanAsync(ScanPolicy.Documents with { RespectGitIgnore = true });
        Assert.Equal(["guide.md"], Keys(scan));
        Assert.Equal(EngineMessageCodes.IgnoreFileUnreadable, Assert.Single(scan.Problems).Message.Code);
    }

    [Theory]
    [InlineData("../outside/canary.md")]
    [InlineData("a/../../outside/canary.md")]
    [InlineData("./a.md")]
    [InlineData("a//b.md")]
    [InlineData("/a.md")]
    [InlineData("")]
    [InlineData(".env")]
    public async Task Keys_that_name_no_file_of_the_source_are_refused(string key)
    {
        Write(Outside, "canary.md");
        Write("a.md", ".env");
        var error = await Assert.ThrowsAsync<SourceReadException>(
            async () => await Connector(new ScanPolicy()).ReadAsync(new SourceEntry(key, null), Ct));
        Assert.Equal(EngineMessageCodes.SourceKeyInvalid, error.EngineMessage.Code);
    }

    [Fact]
    public async Task On_windows_drives_streams_and_backslashes_are_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows paths.");
        Write("a.md");
        foreach (var key in new[] { @"C:\Windows\win.ini", "C:/Windows/win.ini", "a.md:stream", @"..\outside\canary.md" })
        {
            await AssertRefusedAsync(EngineMessageCodes.SourceKeyInvalid, Connector(new ScanPolicy()), new SourceEntry(key, null));
        }
    }

    [Fact]
    public async Task A_long_path_is_listed_and_read()
    {
        var key = string.Concat(Enumerable.Repeat(new string('d', 60) + "/", 6)) + "file.md";
        Write(key);
        var connector = Connector(ScanPolicy.Documents);
        var entry = Assert.Single((await connector.ScanAsync(Ct)).Entries);
        Assert.Equal(key, entry.Key);
        Assert.Equal("text\n", await ReadAsync(connector, entry));
    }

    [Fact]
    public async Task Cloud_placeholders_are_listed_by_default_and_skipped_on_request()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Files on demand exist on Windows.");
        Write("local.md");
        Write("cloud.md");
        // The attribute of offline files; the recall attributes of cloud drives can only be set by a cloud drive.
        File.SetAttributes(Path.Combine(Source, "cloud.md"), FileAttributes.Offline);
        var scan = await ScanAsync(ScanPolicy.Documents);
        Assert.Equal(["cloud.md", "local.md"], Keys(scan));
        Assert.True(scan.IsCloudBacked);
        Assert.Equal("text\n", await ReadAsync(Connector(ScanPolicy.Documents), scan.Entries[0]));

        var connector = Connector(ScanPolicy.Documents with { CloudPlaceholders = CloudPlaceholderMode.Skip });
        var skipping = await connector.ScanAsync(Ct);
        Assert.Equal(["local.md"], Keys(skipping));
        Assert.Equal(("cloud.md", SourceSkipReason.CloudPlaceholder), (skipping.Skipped[0].Key, skipping.Skipped[0].Reason));
        Assert.True(skipping.IsCloudBacked);
        await AssertRefusedAsync(EngineMessageCodes.SourceDocumentNotDownloaded, connector, scan.Entries[0]);
    }

    [Theory]
    [InlineData(0xA000000Cu, nameof(LinkKind.Symbolic))]
    [InlineData(0xA0000003u, nameof(LinkKind.Junction))]
    [InlineData(0x9000001Au, nameof(LinkKind.Cloud))]
    [InlineData(0x9000601Au, nameof(LinkKind.Cloud))]
    [InlineData(0x9000F01Au, nameof(LinkKind.Cloud))]
    [InlineData(0x8000001Bu, nameof(LinkKind.Other))] // app execution alias
    [InlineData(0xA000001Du, nameof(LinkKind.Other))] // link of the Windows subsystem for Linux
    public void Reparse_points_are_told_apart_by_their_tag(uint tag, string kind)
    {
        Assert.Equal(kind, RealPath.KindOfTag(tag).ToString());
        Assert.Equal(LinkKind.Other, RealPath.KindOfTag(null));
        Assert.True(RealPath.IsPlaceholder((FileAttributes)0x00400000));
        Assert.True(RealPath.IsPlaceholder((FileAttributes)0x00040000));
        Assert.False(RealPath.IsPlaceholder(FileAttributes.Archive | FileAttributes.ReparsePoint));
    }

    [Fact]
    public async Task Cancellation_stops_a_scan()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await Connector(new ScanPolicy()).ScanAsync(cancelled.Token));
    }

    [Fact]
    public void A_source_checks_its_folder_and_names()
    {
        Assert.Throws<ArgumentException>(() => FileSource.Create(Guid.NewGuid(), "relative", ScanPolicy.Code));
        Assert.Throws<ArgumentException>(
            () => FileSource.Create(Guid.NewGuid(), Source, new ScanPolicy { IgnoredFolderNames = ["a/b"] }));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FileSource.Create(Guid.NewGuid(), Source, new ScanPolicy { MaxFileSizeBytes = 0 }));
    }

    [Fact]
    public void Sources_may_not_overlap_also_not_through_a_link()
    {
        Write("inner/a.md");
        Write(Outside, "a.md");
        Directory.CreateDirectory(Source + "-2");
        LinkFolder(Path.Combine(_root, "alias"), Path.Combine(Source, "inner"));
        FileSource.ThrowIfOverlapping([At(Source), At(Outside), At(Source + "-2")]);
        foreach (var other in new[] { Source, Source + Path.DirectorySeparatorChar, Path.Combine(Source, "inner"), Path.Combine(_root, "alias"), _root })
        {
            var error = Assert.Throws<EngineValidationException>(() => FileSource.ThrowIfOverlapping([At(Outside + "-x"), At(Source), At(other)]));
            Assert.Equal(EngineMessageCodes.SourcesOverlap, error.EngineMessage.Code);
        }

        static FileSource At(string path) => FileSource.Create(Guid.NewGuid(), path, ScanPolicy.Documents);
    }

    [Theory]
    [InlineData("docs/a.markdown", "markdown")]
    [InlineData("CMakeLists.txt", "cmake")]
    [InlineData("notes.txt", "text")]
    [InlineData("book.PDF", "pdf")]
    [InlineData("photo.JPG", "image")]
    [InlineData("App.csproj", "msbuild")]
    [InlineData("data.parquet", "parquet")]
    [InlineData("Dockerfile.dev", "dockerfile")]
    [InlineData("LICENSE", "file")]
    public void Kinds_follow_the_name(string path, string kind) => Assert.Equal(kind, FileKinds.ForPath(path));

    [Theory]
    [InlineData("#!/usr/bin/env python3", "python")]
    [InlineData("#!/usr/bin/env -S deno run\r", "typescript")]
    [InlineData("\uFEFF#!/bin/bash", "shell")]
    [InlineData("#!/opt/python3.12", "python")]
    [InlineData("#!/usr/bin/env", "file")]
    [InlineData("#!", "file")]
    [InlineData("text", "file")]
    public void The_shebang_tells_the_kind_of_a_script(string firstLine, string kind) =>
        Assert.Equal(kind, FileKinds.ForPath("scripts/run", firstLine));

    /// <summary>Three sources in one collection, one far from the others; unchanged files are never opened.</summary>
    [Fact]
    public async Task Scanned_files_are_indexed_searched_skipped_when_unchanged_and_kept_when_a_source_is_missing()
    {
        Write(Source, "one/book.md", "# كِتَاب\n\nالدرس الأول\n");
        Write(Source, "two/bin/notes.md", "orange\n");
        Write(Outside, "lesson.md", "lemon\n");
        FileSource[] sources =
        [
            .. new[] { Path.Combine(Source, "one"), Path.Combine(Source, "two"), Outside }
                .Select(path => FileSource.Create(Guid.NewGuid(), path, ScanPolicy.Documents)),
        ];
        FileSource.ThrowIfOverlapping(sources);
        await using var store = new InMemoryIndexStore();
        await store.OpenAsync(StoreOpenMode.ReadWrite, cancellationToken: Ct);

        async Task<SyncResult[]> SyncAllAsync()
        {
            var results = new List<SyncResult>();
            foreach (var source in sources)
            {
                var connector = new FileSystemConnector(source);
                var scan = await connector.ScanAsync(Ct);
                var entries = scan.Entries.ToDictionary(e => e.Key);
                results.Add(await SourceSynchronizer.SyncAsync(
                    store, "shelf", source.Id, scan.Entries.Select(e => new SourceItem(e.Key, e.ChangeToken)).ToAsyncEnumerable(),
                    async (item, _) =>
                    {
                        var entry = entries[item.Key];
                        var text = TextDecoder.Decode(Encoding.UTF8.GetBytes(await ReadAsync(connector, entry))).Content;
                        var chunks = ChunkSearchText.Apply(TextChunker.Chunk(text), item.Key, item.Key).ToArray();
                        return new ExtractedDocument(entry.Kind!, text, chunks);
                    },
                    new SyncOptions { RemoveMissing = scan.IsComplete }, Ct));
            }
            return [.. results];
        }

        Assert.All(await SyncAllAsync(), r => Assert.Equal((1, 1), (r.Extracted, r.Reindexed)));
        Assert.All(await SyncAllAsync(), r => Assert.Equal((1, 0), (r.Skipped, r.Extracted)));
        var document = await store.FindDocumentAsync("shelf", sources[0].Id, "book.md", Ct);
        var chunk = Assert.Single(await store.GetDocumentChunkPageAsync(document!.Id, 0, 10, Ct));
        Assert.Equal(("# كِتَاب\n\nالدرس الأول", new LineRange(1, 3)), (chunk.Text, chunk.Lines!.Value));
        Assert.Contains("# كتاب", chunk.SearchText, StringComparison.Ordinal);

        Directory.Move(Outside, Outside + "-unplugged");
        Assert.Equal(0, (await SyncAllAsync())[2].Removed);
        Directory.CreateDirectory(Outside);
        Assert.Equal(1, (await SyncAllAsync())[2].Removed);
    }
}
