// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Collections.Concurrent;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Scheduling.Watching;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Scheduling.Tests;

/// <summary>The virtual clock, the delays, the change filter, the real folder watcher and the closure of the package.</summary>
public sealed class ClockAndWatcherTests
{
    [Fact]
    public void The_virtual_clock_fires_timers_in_the_order_of_their_times()
    {
        var clock = new VirtualTimeProvider();
        var start = clock.GetUtcNow();
        var fired = new List<string>();
        void Note(string name) => fired.Add($"{name}@{(clock.GetUtcNow() - start).TotalSeconds}");
        using var late = clock.CreateTimer(_ => Note("late"), null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
        using var periodic = clock.CreateTimer(_ => Note("periodic"), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        ITimer? nested = null;
        using var outer = clock.CreateTimer(
            _ => nested = clock.CreateTimer(_ => Note("nested"), null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan),
            null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(["periodic@2", "nested@3", "periodic@4", "late@5"], fired);
        Assert.Equal(TimeSpan.FromSeconds(5), clock.GetElapsedTime(0));
        Assert.Equal(1, clock.ActiveTimers);
        periodic.Dispose();
        Assert.False(periodic.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
        Assert.Equal(0, clock.ActiveTimers);
        nested!.Dispose();
    }

    [Fact]
    public void Delays_double_up_to_the_longest()
    {
        var delays = new RetryDelays(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));
        Assert.Equal([1, 2, 4, 5, 5], new[] { 1, 2, 3, 4, int.MaxValue }.Select(attempt => delays.After(attempt).TotalSeconds));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RunScheduler(new FakeExecutor(), new SchedulerOptions { FailureRetry = new(TimeSpan.Zero, TimeSpan.Zero) }));
    }

    [Theory]
    [InlineData("notes/a.md", true, true)]
    [InlineData("notes/a.MD", true, true)]
    [InlineData("index.db", false, true)]
    [InlineData("v1.2", false, true)]
    [InlineData("LICENSE", true, true)]
    [InlineData("sub/.gitignore", true, true)]
    [InlineData(".git/index.md", false, false)]
    [InlineData("sub/.git", true, false)]
    [InlineData("bin/a.md", false, false)]
    [InlineData("bin", true, false)]
    [InlineData("bin.md", true, true)]
    [InlineData("", true, true)]
    public void The_filter_knows_which_paths_matter(string relative, bool asFile, bool asFolder)
    {
        var root = SchedulerHarness.FolderPath("root");
        var filter = new ChangeFilter(new WatchFolder(root + Path.DirectorySeparatorChar) { Extensions = ["md"], IgnoredFolderNames = ["bin"] });
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal((asFile, asFolder), (filter.FileMatters(path), filter.FolderMatters(path)));
    }

    [Fact]
    public void The_filter_compares_folders_as_the_system_does()
    {
        var root = SchedulerHarness.FolderPath("Root");
        var filter = new ChangeFilter(new WatchFolder(root) { IgnoredFolderNames = ["bin"] });
        var ignoresCase = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        Assert.Equal(!ignoresCase, filter.FileMatters(Path.Combine(root.ToUpperInvariant(), "BIN", "a.md")));
    }

    [Fact]
    public void Network_paths_are_recognised()
    {
        Assert.False(FileSystemChangeWatcher.IsNetworkPath(Path.GetTempPath()));
        if (OperatingSystem.IsWindows())
        {
            Assert.True(FileSystemChangeWatcher.IsNetworkPath(@"\\server\share\books"));
            Assert.True(FileSystemChangeWatcher.IsNetworkPath(@"\\?\UNC\server\share"));
            Assert.False(FileSystemChangeWatcher.IsNetworkPath(@"\\?\" + Path.GetTempPath()));
        }
    }

    [Fact]
    public void A_source_gives_its_folder_and_filter()
    {
        var root = SchedulerHarness.FolderPath("books");
        var source = FileSource.Create(Guid.NewGuid(), root, ScanPolicy.Code);
        var schedule = CollectionSchedule.Watch(new CollectionSpec("c", [source]) { StoreId = "s" });
        Assert.Equal(new CollectionRef("c", "s"), schedule.Collection);
        var folder = Assert.Single(schedule.WatchedFolders);
        Assert.Equal((root, true, true), (folder.Path, folder.Extensions.Contains(".md"), folder.IgnoredFolderNames.Contains("node_modules")));
    }

    [Fact]
    public async Task The_real_watcher_reports_changes_that_matter()
    {
        using var folder = new TemporaryFolder();
        Directory.CreateDirectory(Path.Combine(folder.Path, "bin"));
        var signals = new BlockingCollection<ChangeSignal>();
        using var watch = new FileSystemChangeWatcher().Watch(
            new WatchFolder(folder.Path) { Extensions = [".md"], IgnoredFolderNames = ["bin"] }, signals.Add);
        Assert.True(watch.IsReliable);

        async Task ExpectAsync(Action change)
        {
            while (signals.TryTake(out _))
            {
            }
            change();
            Assert.Equal(ChangeSignal.Changed, await Task.Run(() => signals.TryTake(out var signal, TimeSpan.FromSeconds(30)) ? signal : (ChangeSignal?)null));
        }

        var file = Path.Combine(folder.Path, "a.md");
        await ExpectAsync(() => File.WriteAllText(file, "one"));
        await ExpectAsync(() => File.AppendAllText(file, "two"));
        await ExpectAsync(() => File.Move(file, Path.Combine(folder.Path, "A.md")));
        await ExpectAsync(() => Directory.CreateDirectory(Path.Combine(folder.Path, "v1.2")));
        await ExpectAsync(() => Directory.Move(Path.Combine(folder.Path, "v1.2"), Path.Combine(folder.Path, "v1.3")));
        await ExpectAsync(() => Directory.Delete(Path.Combine(folder.Path, "v1.3")));
    }

    [Fact]
    public async Task The_real_watcher_is_silent_about_ignored_files()
    {
        // macOS may still report what happened in the folder just before the watch started (FSEvents starts "now", but the events of the
        // last moments can come after that). So before the watch only the ignored folder is made: its late event must be silent too.
        using var folder = new TemporaryFolder();
        Directory.CreateDirectory(Path.Combine(folder.Path, "bin"));
        var signals = new BlockingCollection<ChangeSignal>();
        using var watch = new FileSystemChangeWatcher().Watch(
            new WatchFolder(folder.Path) { Extensions = [".md"], IgnoredFolderNames = ["bin"] }, signals.Add);
        async Task ExpectOneFolderAsync(string name)
        {
            Directory.CreateDirectory(Path.Combine(folder.Path, name));
            Assert.Equal(ChangeSignal.Changed, await Task.Run(() => signals.TryTake(out var signal, TimeSpan.FromSeconds(30)) ? signal : (ChangeSignal?)null));
        }

        await ExpectOneFolderAsync("sub");
        File.WriteAllText(Path.Combine(folder.Path, "bin", "a.md"), "ignored");
        File.WriteAllText(Path.Combine(folder.Path, "sub", "index.db"), "ignored");

        // Events come in order: when the ones of the two folders arrive, the ones before them were not reported. Creating a folder is one
        // event on every system; writing a file is one or more.
        await ExpectOneFolderAsync("first");
        await ExpectOneFolderAsync("second");
        Assert.Empty(signals);
    }

    [Fact]
    public void A_missing_folder_cannot_be_watched() =>
        Assert.ThrowsAny<Exception>(() => new FileSystemChangeWatcher().Watch(new WatchFolder(SchedulerHarness.FolderPath(Guid.NewGuid().ToString("N"))), _ => { }));

    [Fact]
    public void The_package_brings_only_the_engine()
    {
        var closure = PackageClosure.Closure("ContextIndex.Engine.Scheduling");
        Assert.Equal(["ContextIndex.Engine", "ContextIndex.Engine.Abstractions"], closure.Projects);
        Assert.Empty(closure.Packages);
        Assert.DoesNotContain("ContextIndex.Engine.Scheduling", PackageClosure.Closure("ContextIndex.Engine").Projects);
    }
}

internal sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("engine-scheduling-").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
