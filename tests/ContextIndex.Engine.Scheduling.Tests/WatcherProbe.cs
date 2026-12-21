// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using ContextIndex.Engine.Scheduling.Watching;

namespace ContextIndex.Engine.Scheduling.Tests;

/// <summary>TEMPORARY diagnostic: records every raw watcher event of the "silent about ignored files" steps. Runs only in the probe step.</summary>
public sealed class WatcherProbe
{
    [Fact]
    public async Task Probe()
    {
        var output = Environment.GetEnvironmentVariable("WATCHER_PROBE_OUT");
        if (string.IsNullOrEmpty(output))
        {
            return;
        }
        var iterations = int.Parse(Environment.GetEnvironmentVariable("WATCHER_PROBE_ITERATIONS") ?? "100", CultureInfo.InvariantCulture);
        var report = new List<string>();
        var extra = 0;
        for (var i = 0; i < iterations; i++)
        {
            using var folder = new TemporaryFolder();
            var clock = Stopwatch.StartNew();
            var log = new ConcurrentQueue<string>();
            void Note(string what) => log.Enqueue(string.Create(CultureInfo.InvariantCulture, $"  {clock.Elapsed.TotalMilliseconds,8:F1} {what}"));
            string Rel(string path) => path.StartsWith(folder.Path, StringComparison.Ordinal) ? "<root>" + path[folder.Path.Length..] : "OUTSIDE " + path;

            Directory.CreateDirectory(Path.Combine(folder.Path, "bin"));
            Note("mkdir bin");
            using var raw = new FileSystemWatcher(folder.Path)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            raw.Changed += (_, e) => Note("raw Changed " + Rel(e.FullPath));
            raw.Created += (_, e) => Note("raw Created " + Rel(e.FullPath));
            raw.Deleted += (_, e) => Note("raw Deleted " + Rel(e.FullPath));
            raw.Renamed += (_, e) => Note("raw Renamed " + Rel(e.OldFullPath) + " -> " + Rel(e.FullPath));
            raw.Error += (_, e) => Note("raw Error " + e.GetException().GetType().Name);
            raw.EnableRaisingEvents = true;
            Note("raw watching");
            var signals = new BlockingCollection<ChangeSignal>();
            using var watch = new FileSystemChangeWatcher().Watch(
                new WatchFolder(folder.Path) { Extensions = [".md"], IgnoredFolderNames = ["bin"] },
                signal =>
                {
                    Note("SIGNAL " + signal);
                    signals.Add(signal);
                });
            Note("product watching");
            Directory.CreateDirectory(Path.Combine(folder.Path, "sub"));
            Note("mkdir sub");
            Note("took " + await Task.Run(() => signals.TryTake(out var signal, TimeSpan.FromSeconds(30)) ? signal : (ChangeSignal?)null));
            File.WriteAllText(Path.Combine(folder.Path, "bin", "a.md"), "ignored");
            Note("write bin/a.md");
            File.WriteAllText(Path.Combine(folder.Path, "sub", "index.db"), "ignored");
            Note("write sub/index.db");
            foreach (var name in new[] { "first", "second" })
            {
                Directory.CreateDirectory(Path.Combine(folder.Path, name));
                Note("mkdir " + name);
                var took = await Task.Run(() => signals.TryTake(out var signal, TimeSpan.FromSeconds(30)) ? signal : (ChangeSignal?)null);
                Note("took " + took);
            }
            var left = signals.Count;
            Note("left after the two folders: " + left);
            await Task.Delay(1000);
            Note("left after 1 s more: " + signals.Count);
            if (left > 0 || signals.Count > 0)
            {
                extra++;
                report.Add($"iteration {i}: EXTRA (test would fail: {left > 0})");
                report.AddRange(log);
            }
            else if (i < 2)
            {
                report.Add($"iteration {i}: ok");
                report.AddRange(log);
            }
        }
        File.WriteAllLines(output, [$"{Environment.OSVersion} {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture} iterations {iterations} extra {extra}", .. report]);
    }
}

/// <summary>TEMPORARY: the test before the change, to measure both in the same run.</summary>
public sealed class WatcherProbeOld
{
    [Fact]
    public async Task Old_silent_about_ignored_files()
    {
        using var folder = new TemporaryFolder();
        Directory.CreateDirectory(Path.Combine(folder.Path, "bin"));
        Directory.CreateDirectory(Path.Combine(folder.Path, "sub"));
        var signals = new BlockingCollection<ChangeSignal>();
        using var watch = new FileSystemChangeWatcher().Watch(
            new WatchFolder(folder.Path) { Extensions = [".md"], IgnoredFolderNames = ["bin"] }, signals.Add);
        File.WriteAllText(Path.Combine(folder.Path, "bin", "a.md"), "ignored");
        File.WriteAllText(Path.Combine(folder.Path, "sub", "index.db"), "ignored");
        foreach (var name in new[] { "first", "second" })
        {
            Directory.CreateDirectory(Path.Combine(folder.Path, name));
            Assert.Equal(ChangeSignal.Changed, await Task.Run(() => signals.TryTake(out var signal, TimeSpan.FromSeconds(30)) ? signal : (ChangeSignal?)null));
        }
        Assert.Empty(signals);
    }
}
