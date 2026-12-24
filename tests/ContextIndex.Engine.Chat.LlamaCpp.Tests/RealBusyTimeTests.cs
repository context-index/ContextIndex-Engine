// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// The share of the time a real device computes. For a graphics processor it is what Windows counts for this process (<c>GPU Engine</c>), and needs
/// <c>CONTEXTINDEX_ENGINE_TEST_GPU_NATIVE</c> and the first model of <c>CONTEXTINDEX_ENGINE_TEST_GPU_GGUF</c> (<see cref="RealGpuShareTests"/>). For the
/// processor it is the processor time of this process, and needs <c>CONTEXTINDEX_ENGINE_TEST_GGUF</c>. Without them the tests are skipped. Run one of
/// the two at a time, with nothing else on the device: the native library is chosen once per process.
/// </summary>
[Collection(RealModelTests.Name)]
public sealed class RealBusyTimeTests
{
    private static readonly TimeSpan Measured = TimeSpan.FromSeconds(4);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_real_graphics_processor_computes_for_its_share_of_the_time(int answers)
    {
        var path = Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_TEST_GPU_GGUF")?.Split(';')[0];
        Assert.SkipWhen(
            string.IsNullOrEmpty(path) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_TEST_GPU_NATIVE")),
            "No model or no native folder for the graphics processor is named.");
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The counters are those of Windows.");
        LlamaCppNativeLibrary.ChooseGpuBuild(RealGpuShareTests.Build);
        var gpu = LlamaCppGpus.List().First(adapter => adapter.Kind == GpuKind.Discrete);
        using var counters = new GpuCounters(@"\GPU Engine(*)\Utilization Percentage");
        await MeasureAsync(
            new LlamaCppModelOptions(path!) { GpuLayers = LlamaCppModelOptions.AllGpuLayers, GpuId = gpu.Id },
            answers,
            percent => new ResourceLimits { MaxGpuTimePercent = percent },
            counters.Collect,
            _ =>
            {
                counters.Collect();
                // The engine that computes; the others only copy.
                return counters.Read(0).Values.DefaultIfEmpty().Max();
            });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task The_real_processor_computes_for_its_share_of_the_time(int answers)
    {
        const int threads = 4;
        var before = TimeSpan.Zero;
        await MeasureAsync(
            RealModelTests.Options with { Threads = threads },
            answers,
            percent => new ResourceLimits { MaxCpuTimePercent = percent },
            () => before = Environment.CpuUsage.TotalTime,
            elapsed => (Environment.CpuUsage.TotalTime - before) / elapsed / threads * 100);
    }

    /// <summary>One model for all percentages. Its answers run on while each limit is measured: a change counts from the next token.</summary>
    private static async Task MeasureAsync(
        LlamaCppModelOptions options, int answers, Func<int, ResourceLimits> limits, Action begin, Func<TimeSpan, double> end)
    {
        var budget = new ResourceBudget();
        // Before the native library is loaded: only then do the threads of the processor sleep while they rest.
        budget.SetLimits(WorkKind.Chat, limits(50));
        await using var model = await LlamaCppChatModel.OpenAsync(
            options with { Budget = budget, MaxParallelGenerations = answers, ContextTokens = 8192 }, Model.Ct);
        await model.LoadAsync(Model.Ct);
        budget.SetLimits(WorkKind.Chat, ResourceLimits.None);
        using var done = new CancellationTokenSource();
        var tokens = new int[answers];
        var running = Enumerable.Range(0, answers).Select(answer => Task.Run(async () =>
        {
            var request = new ChatModelRequest([new ChatMessage(ChatRole.User, "Count from 1 to 5000, one number per line.")])
            {
                MaxOutputTokens = 4000, Temperature = 0,
            };
            while (!done.IsCancellationRequested)
            {
                await foreach (var _ in model.GenerateAsync(request, done.Token))
                {
                    Interlocked.Increment(ref tokens[answer]);
                }
            }
        })).ToArray();
        var wrong = new List<string>();
        try
        {
            // The driver may compile its programs for the first token.
            var start = Stopwatch.StartNew();
            while (tokens.Min() == 0 && start.Elapsed < TimeSpan.FromSeconds(60))
            {
                Assert.All(running, task => Assert.False(task.IsCompleted, task.Exception?.ToString()));
                await Task.Delay(20, Model.Ct);
            }
            TestContext.Current.TestOutputHelper?.WriteLine($"first token of every answer, without a limit: {start.Elapsed.TotalSeconds:0.0} s");
            var full = 0.0;
            foreach (var percent in new[] { 100, 75, 50, 25 })
            {
                budget.SetLimits(WorkKind.Chat, limits(percent));
                await Task.Delay(1000, Model.Ct);
                Assert.All(running, task => Assert.False(task.IsCompleted, task.Exception?.ToString()));
                int[] first;
                TimeSpan elapsed;
                double share;
                do
                {
                    first = [.. tokens];
                    var watch = Stopwatch.StartNew();
                    begin();
                    await Task.Delay(Measured, Model.Ct);
                    elapsed = watch.Elapsed;
                    share = end(elapsed);
                }
                // Now and then Windows gives a share of billions of percent for an engine.
                while (share > 1000);
                full = percent == 100 ? share : full;
                var rates = tokens.Zip(first, (now, then) => (now - then) / elapsed.TotalSeconds).ToArray();
                TestContext.Current.TestOutputHelper?.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{DateTime.Now:HH:mm:ss} {answers} answer(s), limit {percent} %: measured {share:0.0} %; tokens/s {string.Join(" + ", rates.Select(rate => rate.ToString("0.0", CultureInfo.InvariantCulture)))}"));
                if (percent < 100 && (share > percent + 5 || share < (percent * Math.Min(full, 100) / 100) - 10))
                {
                    wrong.Add($"{share:0.0} % measured with a limit of {percent} %");
                }
                if (percent < 100 && rates.Min() < rates.Max() * 0.8)
                {
                    wrong.Add($"the answers do not share {percent} % equally");
                }
            }
        }
        finally
        {
            await done.CancelAsync();
            await Task.WhenAll(running).ContinueWith(_ => { }, TaskScheduler.Default);
        }
        Assert.Empty(wrong);
    }
}
