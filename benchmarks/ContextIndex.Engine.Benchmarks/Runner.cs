// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>Runs the measurements one after the other, each repetition in a new process, and writes one CSV file per area.</summary>
internal static class Runner
{
    private const string Header = "case,scale,repetition,metric,value,unit,note";

    private static readonly int[] FileCounts = [1_000, 10_000, 100_000];
    private static readonly int[] Passages = [10_000, 100_000, 500_000];

    /// <param name="Name">The measurement in <see cref="Cases"/>.</param>
    /// <param name="Arguments">Its arguments; they are the column "scale".</param>
    /// <param name="Once">A preparation that is not repeated.</param>
    private sealed record Step(string Name, string[] Arguments, bool Once = false);

    private sealed record Options
    {
        public string Work { get; init; } = Path.Combine(Path.GetTempPath(), "contextindex-benchmarks");

        public string Results { get; init; } = Path.Combine("benchmarks", "results");

        public int Repetitions { get; init; } = 3;

        public double MaxMemoryLoad { get; init; } = 80;

        public int MaxCount { get; init; } = int.MaxValue;

        public double MaxMinutes { get; init; } = 60;

        public bool Resume { get; init; }

        public double StopAfter { get; init; } = double.MaxValue;

        public string[]? Only { get; init; }
    }

    public static async Task<int> RunAllAsync(string[] args)
    {
        if (Machine.IsDebug)
        {
            Console.Error.WriteLine("Build in Release: the numbers of a Debug build mean nothing.");
            return 2;
        }
        var options = Parse(args);
        Directory.CreateDirectory(options.Work);
        Directory.CreateDirectory(options.Results);
        Console.WriteLine(Machine.Summary);
        var failures = 0;
        var total = Stopwatch.StartNew();
        foreach (var (area, steps) in Areas())
        {
            if (options.Only?.Contains(area) == false)
            {
                continue;
            }
            var file = Path.Combine(options.Results, area + ".csv");
            var done = options.Resume && File.Exists(file)
                ? File.ReadLines(file).Skip(1).Select(line => string.Join(',', line.Split(',')[..3])).ToHashSet(StringComparer.Ordinal)
                : [];
            var pending =
                (from step in steps
                 where step.Arguments.All(argument => !int.TryParse(argument, out var count) || count <= options.MaxCount)
                 from repetition in Enumerable.Range(1, step.Once ? 1 : options.Repetitions)
                 where !done.Contains($"{step.Name},{string.Join(' ', step.Arguments)},{Text(repetition)}")
                 select (Step: step, Repetition: repetition)).ToArray();
            if (pending.Length == 0)
            {
                continue;
            }
            if (done.Count == 0)
            {
                await File.WriteAllTextAsync(file, Header + "\n");
            }
            foreach (var (step, repetition) in pending)
            {
                if (total.Elapsed.TotalMinutes >= options.StopAfter)
                {
                    // The work folder stays as it is: the next run needs the prepared indexes.
                    Console.WriteLine($"Stopped before {step.Name} {string.Join(' ', step.Arguments)}; go on with --resume true.");
                    return 3;
                }
                failures += await RunStepAsync(step, repetition, file, options) ? 0 : 1;
            }
            Clean(options.Work);
        }
        Console.WriteLine(failures == 0 ? "All measurements finished." : $"{failures} measurements failed.");
        return failures == 0 ? 0 : 1;
    }

    private static IEnumerable<(string Area, Step[] Steps)> Areas()
    {
        yield return ("machine", [new Step("disk", [])]);
        foreach (var (kind, counts) in new[] { ("text", FileCounts), ("csharp", FileCounts), ("pdf", [100, 300]) })
        {
            yield return ("index-" + kind, [.. counts.Select(count => new Step("index", [kind, Text(count)]))]);
        }
        yield return ("hostile", [.. HostileFiles.Variants.Select(variant => new Step("hostile", [variant]))]);
        yield return ("search",
        [
            .. from count in Passages
               from set in new[] { "random", "clustered" }
               from step in new[] { new Step("prepare", [set, Text(count)], Once: true), new Step("search", [set, Text(count)]) }
               select step,
        ]);
        yield return ("rebuild",
        [
            // With vectors the time grows with the square of the passages (docs/PERFORMANCE.md), so 100,000 are measured without them.
            new Step("prepare", ["random", "5000"], Once: true),
            new Step("rebuild", ["5000", "alone"]),
            new Step("prepare", ["random", "10000"], Once: true),
            new Step("rebuild", ["10000", "alone"]),
            new Step("rebuild", ["10000", "searching"]),
            new Step("prepare", ["random", "20000"], Once: true),
            new Step("rebuild", ["20000", "alone"]),
            new Step("prepare", [Cases.NoVectors, "100000"], Once: true),
            new Step("rebuild", ["100000", Cases.NoVectors]),
        ]);
        yield return ("embed", [.. new[] { 10_000, 25_000, 50_000 }.Select(count => new Step("embed", [Text(count)]))]);
        yield return ("sizes", [new Step("sizes", ["100000"])]);
        yield return ("vector-limits",
        [
            .. new[] { 1_000_000, 2_000_000, 4_000_000, 5_500_000, 5_600_000 }.Select(count => new Step("vector-limit", [Text(count)])),
            new Step("vector-budget", ["1000000", "256"]),
        ]);
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Cases.PostgresVariable)))
        {
            Console.WriteLine($"PostgreSQL is not measured: {Cases.PostgresVariable} is not set.");
            yield break;
        }
        yield return ("postgres",
        [
            .. from count in Passages
               from step in new[]
               {
                   new Step("postgres-prepare", ["clustered", Text(count)], Once: true),
                   new Step("postgres-search", ["clustered", Text(count), "exact"]),
                   new Step("postgres-search", ["clustered", Text(count), "approximate"]),
               }
               select step,
        ]);
    }

    private static async Task<bool> RunStepAsync(Step step, int repetition, string file, Options options)
    {
        var name = string.Join(' ', [step.Name, .. step.Arguments]);
        await WaitForMemoryAsync(options.MaxMemoryLoad);
        var busy = await ProcessorLoadAsync();
        var watch = Stopwatch.StartNew();
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} {name}, repetition {repetition}");
        var (exitCode, output) = await RunChildAsync(["case", step.Name, options.Work, .. step.Arguments], TimeSpan.FromMinutes(options.MaxMinutes));
        var rows = new StringBuilder();
        void Row(string metric, string value, string unit, string note) => rows.Append(CultureInfo.InvariantCulture,
            $"{step.Name},{string.Join(' ', step.Arguments)},{repetition},{metric},{value},{unit},{note.Replace(',', ';')}\n");
        foreach (var line in output.Where(line => line.StartsWith(Cases.ResultPrefix, StringComparison.Ordinal)))
        {
            var parts = line[Cases.ResultPrefix.Length..].TrimEnd('\r').Split('\t');
            Row(parts[0], parts[1], parts[2], parts[3]);
        }
        if (busy is { } load)
        {
            Row("other_processor_load_before", load.ToString("0.#", CultureInfo.InvariantCulture), "percent", "");
        }
        if (exitCode != 0)
        {
            Row("failed", exitCode.ToString(CultureInfo.InvariantCulture), "exit code", "");
            Console.Error.WriteLine($"{name} failed with exit code {exitCode}.");
        }
        await File.AppendAllTextAsync(file, rows.ToString());
        Console.WriteLine($"         {watch.Elapsed.TotalSeconds:F0} s");
        return exitCode == 0;
    }

    /// <summary>Starts this program again and returns its output. It is stopped when it takes longer than the limit.</summary>
    public static async Task<(int ExitCode, string[] Output)> RunChildAsync(string[] arguments, TimeSpan? limit = null)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(Runner).Assembly.Location);
        }
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        using var timer = new CancellationTokenSource(limit ?? Timeout.InfiniteTimeSpan);
        try
        {
            await process.WaitForExitAsync(timer.Token);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine($"Stopped after {limit?.TotalMinutes:F0} minutes.");
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
        return (process.ExitCode, (await output).Split('\n'));
    }

    /// <summary>The other programs on the computer go first: nothing starts while its memory is nearly used up.</summary>
    private static async Task WaitForMemoryAsync(double limit)
    {
        while (Machine.MemoryLoadPercent is { } load && load > limit)
        {
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} waiting: {load:F0}% of the memory is in use");
            await Task.Delay(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>How busy the processors are with other work just before a measurement, in percent; null when the system does not say.</summary>
    private static async Task<double?> ProcessorLoadAsync()
    {
        if (!OperatingSystem.IsWindows() || !GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return null;
        }
        await Task.Delay(2_000);
        GetSystemTimes(out var idleAfter, out var kernelAfter, out var userAfter);
        // The kernel time includes the idle time.
        double all = kernelAfter - kernel + userAfter - user;
        return 100 * (all - (idleAfter - idle)) / all;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    private static Options Parse(string[] args)
    {
        var options = new Options();
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException("No value for " + args[i]);
            options = args[i] switch
            {
                "--work" => options with { Work = Path.GetFullPath(value) },
                "--results" => options with { Results = Path.GetFullPath(value) },
                "--repetitions" => options with { Repetitions = int.Parse(value, CultureInfo.InvariantCulture) },
                "--max-memory-load" => options with { MaxMemoryLoad = double.Parse(value, CultureInfo.InvariantCulture) },
                "--max-count" => options with { MaxCount = int.Parse(value, CultureInfo.InvariantCulture) },
                "--resume" => options with { Resume = bool.Parse(value) },
                "--stop-after" => options with { StopAfter = double.Parse(value, CultureInfo.InvariantCulture) },
                "--max-minutes" => options with { MaxMinutes = double.Parse(value, CultureInfo.InvariantCulture) },
                "--only" => options with { Only = value.Split(',') },
                _ => throw new ArgumentException("Unknown option " + args[i]),
            };
        }
        return options;
    }

    private static string Text(int count) => count.ToString(CultureInfo.InvariantCulture);

    /// <summary>Deletes what the measurements of an area left in the work folder, by the names they use.</summary>
    private static void Clean(string work)
    {
        foreach (var pattern in new[] { "corpus-*", "hostile-*", "prepared-*", "run-*" })
        {
            foreach (var folder in Directory.EnumerateDirectories(work, pattern).ToArray())
            {
                Directory.Delete(folder, recursive: true);
            }
            foreach (var file in Directory.EnumerateFiles(work, pattern).ToArray())
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>Prints the median, the smallest and the largest value of every metric of the result files.</summary>
    public static void Summarize(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*.csv").Order(StringComparer.Ordinal))
        {
            Console.WriteLine($"\n{Path.GetFileNameWithoutExtension(file)}\n");
            Console.WriteLine("| Case | Metric | Median | Min | Max | Unit | Note |\n|---|---|---:|---:|---:|---|---|");
            var rows = File.ReadLines(file).Skip(1).Select(line => line.Split(','));
            foreach (var group in rows.GroupBy(cells => (Case: cells[0] + " " + cells[1], Metric: cells[3], Unit: cells[5])))
            {
                var values = group.Select(cells => double.Parse(cells[4], CultureInfo.InvariantCulture)).ToArray();
                var notes = string.Join("; ", group.Select(cells => cells[6]).Where(note => note.Length > 0).Distinct());
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"| {group.Key.Case} | {group.Key.Metric} | {Statistics.Percentile(values, 0.5):0.##} | {values.Min():0.##} | {values.Max():0.##} | {group.Key.Unit} | {notes} |"));
            }
        }
    }
}
