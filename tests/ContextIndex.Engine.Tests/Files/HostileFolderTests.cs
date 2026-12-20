// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Tests.Files;

/// <summary>Folders somebody prepared to read what is not theirs or to keep the engine busy.</summary>
public sealed class HostileFolderTests : IDisposable
{
    private static readonly ScanPolicy InsideLinks = new() { SymbolicLinks = LinkMode.WithinRoot, Junctions = LinkMode.WithinRoot };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "engine-hostile-" + Guid.NewGuid().ToString("N")[..8]);

    public HostileFolderTests() => Directory.CreateDirectory(_root);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string key, string content = "text\n")
    {
        var path = Path.Combine(_root, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>Links to folders, all at once: a junction on Windows (needs no privilege), a symbolic link elsewhere.</summary>
    private void LinkFolders(params (string Link, string Target)[] links)
    {
        foreach (var (link, target) in links)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_root, link))!);
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(Path.Combine(_root, link), Path.Combine(_root, target));
            }
        }
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        var script = Path.Combine(_root, "links.cmd");
        File.WriteAllLines(script, links.Select(l => $"@mklink /J \"{Path.Combine(_root, l.Link)}\" \"{Path.Combine(_root, l.Target)}\" >nul || exit /b 1"));
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c \"{script}\"") { UseShellExecute = false, CreateNoWindow = true })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        File.Delete(script);
    }

    private FileSystemConnector Connector(ScanPolicy policy) => new(FileSource.Create(Guid.NewGuid(), _root, policy));

    private async Task<SourceScan> ScanAsync(ScanPolicy policy) => await Connector(policy).ScanAsync(Ct);

    private async Task<string> RefusalOfAsync(string key)
    {
        var error = await Assert.ThrowsAsync<SourceReadException>(
            async () => await (await Connector(InsideLinks).ReadAsync(new SourceEntry(key, null), Ct)).DisposeAsync());
        return error.EngineMessage.Code;
    }

    [Fact]
    public async Task The_git_folder_is_not_reachable_through_a_link_or_by_its_key()
    {
        Write("a.md");
        Write(".git/config.md", "token\n");
        LinkFolders(("docs/vault", ".git"));
        Assert.Equal(["a.md"], (await ScanAsync(InsideLinks)).Entries.Select(e => e.Key));
        Assert.Equal(EngineMessageCodes.SourceKeyInvalid, await RefusalOfAsync(".git/config.md"));
        Assert.Equal(EngineMessageCodes.SourceKeyInvalid, await RefusalOfAsync(".GIT/config.md"));
        Assert.Equal(EngineMessageCodes.SourceDocumentMoved, await RefusalOfAsync("docs/vault/config.md"));
    }

    [Fact]
    public async Task The_git_folder_is_left_out_whatever_its_case()
    {
        Write("a.md");
        Write("sub/.Git/config.md");
        Assert.Equal(["a.md"], (await ScanAsync(new ScanPolicy())).Entries.Select(e => e.Key));
    }

    [Theory]
    [InlineData("NUL")]
    [InlineData("con")]
    [InlineData("COM1")]
    [InlineData("LPT\u00B9.txt")]
    [InlineData("sub/aux.md")]
    [InlineData("CONIN$")]
    [InlineData("conout$.md")]
    [InlineData("a.md.")]
    [InlineData("a.md ")]
    [InlineData("sub./a.md")]
    public async Task Windows_device_names_and_names_windows_changes_are_refused(string key)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has device names.");
        Write("a.md");
        Write("sub/a.md");
        Assert.True(await RefusalOfAsync(key) is EngineMessageCodes.SourceDocumentUnreadable or EngineMessageCodes.SourceDocumentMoved);
    }

    [Fact]
    public async Task Names_that_only_look_like_devices_are_read()
    {
        string[] keys = ["COM0.md", "COM10.md", "console.md", "nul-values.md"];
        foreach (var key in keys)
        {
            Write(key);
            await using var content = await Connector(new ScanPolicy()).ReadAsync(new SourceEntry(key, null), Ct);
            Assert.NotNull(content.Stream);
        }
    }

    [Fact]
    public async Task Links_that_multiply_the_paths_do_not_multiply_the_work()
    {
        // Every folder has two links to the next one: 2^14 ways to one file.
        const int depth = 14;
        Write($"f{depth}/a.md");
        LinkFolders([.. Enumerable.Range(0, depth).SelectMany(i => new[] { ($"f{i}/x", $"f{i + 1}"), ($"f{i}/y", $"f{i + 1}") })]);
        var scan = await ScanAsync(InsideLinks);
        Assert.Contains(scan.Entries, entry => entry.Key == $"f{depth}/a.md");
        Assert.InRange(scan.Entries.Count, 2, 40);
        Assert.Contains(scan.Skipped, skipped => skipped.Reason == SourceSkipReason.Link);
    }

    [Fact]
    public async Task A_huge_ignore_file_is_reported_and_not_applied()
    {
        Write("a.md");
        Write(".gitignore", string.Concat(Enumerable.Range(0, 60_000).Select(i => $"file-{i}.md\n")));
        var scan = await ScanAsync(new ScanPolicy { Extensions = ["md"] });
        Assert.Equal(["a.md"], scan.Entries.Select(e => e.Key));
        var problem = Assert.Single(scan.Problems);
        Assert.Equal((".gitignore", EngineMessageCodes.IgnoreFileUnreadable), (problem.Key, problem.Message.Code));
    }

    [Theory]
    [InlineData("a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*b")]
    [InlineData("**/**/**/a/**/a/**/a/**/b")]
    [InlineData("/*/*a*/*a*/**/*a*a*a*b/**")]
    public void A_pattern_costs_no_more_than_its_length_times_the_path(string pattern)
    {
        var matcher = new IgnoreMatcher(ignoreCase: true);
        matcher.Add(Enumerable.Repeat(pattern, 1_000));
        var path = string.Concat(Enumerable.Repeat("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/", 8)) + new string('a', 200);
        var watch = Stopwatch.StartNew();
        Assert.False(matcher.IsIgnored(path));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
    }

    [Theory]
    [InlineData("*.log", "a.log b/c.log", "a.logs a.log.txt log")]
    [InlineData("build", "build a/build", "builds a/rebuild")]
    [InlineData("/build", "build", "a/build")]
    [InlineData("a/*/c", "a/b/c", "a/c a/b/b/c x/a/b/c")]
    [InlineData("a/**/c", "a/c a/b/c a/b/b/c", "a/bc ac")]
    [InlineData("**/c/d", "c/d a/c/d a/b/c/d", "a/xc/d")]
    [InlineData("a/**", "a/b a/b/c", "b/a ab")]
    [InlineData("?.md", "a.md b/c.md", "ab.md .md")]
    [InlineData("[a-c]x[!0-9]", "axy Cxz b/bxz", "dxy ax1")]
    [InlineData("a[!b]c", "axc", "abc a/c")]
    [InlineData("\\*\\[x\\].md", "*[x].md", "a[x].md x.md")]
    [InlineData("ÄÖ*.md", "äöü.md", "ao.md")]
    [InlineData("***.tmp", "a.tmp", "a.tm")]
    public void Patterns_mean_what_they_mean_in_git(string pattern, string ignored, string listed)
    {
        var matcher = new IgnoreMatcher(ignoreCase: true);
        Assert.Empty(matcher.Add([pattern]));
        Assert.All(ignored.Split(' '), path => Assert.True(matcher.IsIgnored(path), path));
        Assert.All(listed.Split(' '), path => Assert.False(matcher.IsIgnored(path), path));
    }

    [Fact]
    public async Task An_ignore_file_that_is_a_link_is_reported_and_not_read()
    {
        Write("a.md");
        Write("rules.txt", "*.md\n");
        try
        {
            File.CreateSymbolicLink(Path.Combine(_root, ".gitignore"), Path.Combine(_root, "rules.txt"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Creating a symbolic link needs a privilege on this machine.");
        }
        var scan = await ScanAsync(new ScanPolicy { Extensions = ["md"] });
        Assert.Equal(["a.md"], scan.Entries.Select(e => e.Key));
        Assert.Equal(EngineMessageCodes.IgnoreFileUnreadable, Assert.Single(scan.Problems).Message.Code);
    }

    [Fact]
    public async Task Many_ignore_files_have_one_common_limit()
    {
        var rules = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"f{i}\n"));
        Write("a/.gitignore", rules);
        Write("b/.gitignore", rules);
        Write("c/.gitignore", rules);
        var scan = await ScanAsync(new ScanPolicy { Extensions = ["md"] });
        Assert.Equal(EngineMessageCodes.IgnoreFileUnreadable, Assert.Single(scan.Problems).Message.Code);
    }
}
