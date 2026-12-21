// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Files;

namespace ContextIndex.Engine.Tests.Files;

/// <summary>The ignore matcher as applications use it: public, with the semantics its documentation promises, and the scanner's results.</summary>
public sealed class IgnoreMatcherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "engine-ignore-" + Guid.NewGuid().ToString("N")[..8]);

    public IgnoreMatcherTests() => Directory.CreateDirectory(_root);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Applications_can_use_the_matcher_of_the_engine()
    {
        Assert.True(typeof(IgnoreMatcher).IsPublic);
        Assert.True(typeof(IgnoreMatcher).IsSealed);
    }

    [Fact]
    public void Later_patterns_win_and_an_ignored_folder_hides_everything_below_it()
    {
        var matcher = new IgnoreMatcher(ignoreCase: false);
        Assert.Empty(matcher.Add(["# a comment", "", "*.log", "!keep.log", "out/", "/root.txt", "docs/**/draft-*.md", "trailing.md   "]));
        Assert.Equal(6, matcher.Count);
        Assert.True(matcher.IsIgnored("a.log"));
        Assert.True(matcher.IsIgnored("sub/b.log"));
        Assert.False(matcher.IsIgnored("keep.log"));
        // A negation does not bring back a file below an ignored folder.
        Assert.True(matcher.IsIgnored("out/keep.log"));
        Assert.True(matcher.IsIgnored("a/out", isFolder: true));
        Assert.False(matcher.IsIgnored("a/out"));
        Assert.True(matcher.IsIgnored("root.txt"));
        Assert.False(matcher.IsIgnored("sub/root.txt"));
        Assert.True(matcher.IsIgnored("docs/draft-1.md"));
        Assert.True(matcher.IsIgnored("docs/a/b/draft-2.md"));
        Assert.False(matcher.IsIgnored("other/draft-1.md"));
        Assert.True(matcher.IsIgnored("trailing.md"));
        Assert.False(matcher.IsIgnored("A.LOG"));
        Assert.True(new IgnoreMatcher(ignoreCase: true) is var folded && folded.Add(["*.log"]).Count == 0 && folded.IsIgnored("A.LOG"));
    }

    [Fact]
    public void Patterns_of_a_folder_apply_only_below_it_and_invalid_ones_are_reported_by_line()
    {
        var matcher = new IgnoreMatcher(ignoreCase: false);
        Assert.Equal([2, 4], matcher.Add(["/gen/", "[z-a]", "*.tmp", new string('x', 1001)], "sub"));
        Assert.True(matcher.IsIgnored("sub/gen/a.md"));
        Assert.False(matcher.IsIgnored("gen/a.md"));
        Assert.True(matcher.IsIgnored("sub/deeper/a.tmp"));
        Assert.False(matcher.IsIgnored("a.tmp"));
        matcher.AddFolderNames(["node_modules", "a*b"]);
        Assert.True(matcher.IsIgnored("x/node_modules/y.js"));
        // Folder names are exact: no wildcards.
        Assert.False(matcher.IsIgnored("aXb/y.js"));
        Assert.True(matcher.IsIgnored("a*b/y.js"));
        Assert.Throws<ArgumentNullException>(() => matcher.IsIgnored(null!));
        Assert.Throws<ArgumentNullException>(() => matcher.Add(null!));
    }

    [Fact]
    public async Task The_matcher_gives_the_results_of_the_scanner()
    {
        string[] files = ["a.md", "b.tmp.md", "sub/c.tmp.md", "sub/keep.tmp.md", "sub/gen/d.md", "gen/e.md", "docs/x/f.md", "docs/g.md"];
        foreach (var file in files)
        {
            Write(file, "text\n");
        }
        string[] rootRules = ["*.tmp.md", "docs/*/"];
        string[] subRules = ["!keep.tmp.md", "/gen/"];
        Write(".gitignore", string.Join('\n', rootRules) + "\n");
        Write("sub/.gitignore", string.Join('\n', subRules) + "\n");
        var scan = await new FileSystemConnector(FileSource.Create(Guid.NewGuid(), _root, ScanPolicy.Documents)).ScanAsync(Ct);

        var matcher = new IgnoreMatcher(OperatingSystem.IsWindows());
        matcher.Add(rootRules);
        matcher.Add(subRules, "sub");
        Assert.Equal(scan.Entries.Select(entry => entry.Key), files.Where(file => !matcher.IsIgnored(file)).Order(StringComparer.Ordinal));
        Assert.Equal(["a.md", "docs/g.md", "gen/e.md", "sub/keep.tmp.md"], scan.Entries.Select(entry => entry.Key));
    }

    private void Write(string key, string content)
    {
        var path = Path.Combine(_root, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
