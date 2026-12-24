// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// The share of a real graphics processor, measured with the counters Windows keeps for this process. Needs one or more GGUF chat models in
/// <c>CONTEXTINDEX_ENGINE_TEST_GPU_GGUF</c> (separated by <c>;</c>; they are in memory at the same time) and the folder of a Vulkan or CUDA build
/// (with <c>llama.dll</c>) in <c>CONTEXTINDEX_ENGINE_TEST_GPU_NATIVE</c>; without them it is skipped. Optional:
/// <c>CONTEXTINDEX_ENGINE_TEST_GPU_CONTEXT</c> (tokens, 8192) and <c>CONTEXTINDEX_ENGINE_TEST_GPU_PERCENT</c> (30, 50 and 70). Run it alone: the
/// native library is chosen once per process.
/// </summary>
[Collection(RealModelTests.Name)]
public sealed partial class RealGpuShareTests
{
    private const double MiB = 1 << 20;

    /// <summary>One function for all tests: another one is refused once the library is loaded.</summary>
    private static readonly Func<IReadOnlyList<LlamaCppBuild>, IReadOnlyList<LlamaCppBuild>> Build = _ =>
        [new LlamaCppBuild(File.Exists(Path.Combine(Setting("NATIVE")!, "ggml-cuda.dll")) ? LlamaCppBuildKind.Cuda : LlamaCppBuildKind.Vulkan, Setting("NATIVE")!)];

    private static string? Setting(string name) => Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_TEST_GPU_" + name);

    public static TheoryData<int> Percentages =>
        [.. (Setting("PERCENT") ?? "30;50;70").Split(';').Select(percent => int.Parse(percent, CultureInfo.InvariantCulture))];

    [Theory]
    [MemberData(nameof(Percentages))]
    public async Task Models_on_a_real_graphics_processor_stay_within_their_share(int percent)
    {
        var paths = Setting("GGUF");
        Assert.SkipWhen(string.IsNullOrEmpty(paths) || string.IsNullOrEmpty(Setting("NATIVE")), "No models or no native folder for the graphics processor are named.");
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The counters are those of Windows.");
        LlamaCppNativeLibrary.ChooseGpuBuild(Build);
        var context = int.Parse(Setting("CONTEXT") ?? "8192", CultureInfo.InvariantCulture);
        var gpus = LlamaCppGpus.List();
        Assert.NotNull(LlamaCppNativeLibrary.LoadedGpuBuild);
        var gpu = gpus.First(adapter => adapter.Kind == GpuKind.Discrete);
        var budget = new ResourceBudget();
        budget.SetLimits(WorkKind.Chat, new ResourceLimits { GpuLimits = [new GpuLimit(gpu.Id, percent)] });
        var limit = gpu.MemoryBytes / 100 * percent;
        Write($"{LlamaCppNativeLibrary.LoadedGpuBuild.Kind}, {gpu.Name}, {gpu.MemoryBytes / MiB:0} MiB; {percent} % are {limit / MiB:0} MiB; context {context}");

        var open = new List<IAsyncDisposable>();
        var gone = new List<string>();
        Write($"  before the first model: {GpuMemory.Read().Dedicated / MiB:0} MiB, counted with it");
        var before = default(GpuMemory);
        try
        {
            foreach (var path in paths!.Split(';'))
            {
                var watch = Stopwatch.StartNew();
                var options = new LlamaCppModelOptions(path)
                {
                    ContextTokens = context, GpuLayers = LlamaCppModelOptions.AllGpuLayers, GpuId = gpu.Id, Budget = budget,
                };
                var model = await LlamaCppChatModel.OpenAsync(options, Model.Ct);
                open.Add(model);
                await model.LoadAsync(Model.Ct);
                var loaded = GpuMemory.Read();

                // The answer may fill the whole context window. It stays open, so that its context is in memory beside the next model.
                var answer = model.GenerateAsync(
                    new ChatModelRequest([new ChatMessage(ChatRole.User, "Count from 1 to 1000.")]) { MaxOutputTokens = int.MaxValue, Temperature = 0 },
                    Model.Ct).GetAsyncEnumerator(Model.Ct);
                open.Add(answer);
                var peak = loaded;
                for (var part = 0; part < 6 && await answer.MoveNextAsync(); part++)
                {
                    var now = GpuMemory.Read();
                    peak = now.Dedicated > peak.Dedicated ? now : peak;
                }
                var status = model.Status;
                var memory = LlamaModelMemory.Read(options, model.Info.ContextTokens)!;
                var estimate = memory.BytesFor(status.GpuLayers);
                var contexts = Math.Min(status.GpuLayers, status.ModelLayers - 1) * memory.ContextBytesPerLayer;
                var used = peak.Dedicated - before.Dedicated;
                Write(
                    $"  {Path.GetFileName(path)}: {status.GpuLayers} of {status.ModelLayers} layers; estimate {estimate / MiB:0} MiB "
                    + $"(weights {(estimate - memory.FixedBytes - contexts) / MiB:0}, contexts {contexts / MiB:0}, buffers {memory.FixedBytes / MiB:0}); measured {used / MiB:0} MiB "
                    + $"(weights {(loaded.Dedicated - before.Dedicated) / MiB:0}, answer {(peak.Dedicated - loaded.Dedicated) / MiB:0}); memory of the computer for it {(peak.Shared - before.Shared) / MiB:0} MiB; "
                    + $"{watch.Elapsed.TotalSeconds:0} s");
                if (used > limit)
                {
                    gone.Add($"{Path.GetFileName(path)} takes {used / MiB:0} MiB of {limit / MiB:0}");
                }
                before = peak;
            }
        }
        finally
        {
            foreach (var item in Enumerable.Reverse(open))
            {
                await item.DisposeAsync();
            }
        }
        Assert.Empty(gone);
    }

    private static void Write(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    /// <summary>What this process has of the memory of all graphics processors.</summary>
    private readonly partial record struct GpuMemory(long Dedicated, long Shared)
    {
        public static GpuMemory Read()
        {
            Check(PdhOpenQuery(null, 0, out var query));
            try
            {
                Check(PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Dedicated Usage", 0, out var dedicated));
                Check(PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Shared Usage", 0, out var shared));
                Check(PdhCollectQueryData(query));
                return new GpuMemory(Sum(dedicated), Sum(shared));
            }
            finally
            {
                _ = PdhCloseQuery(query);
            }
        }

        /// <summary>One instance for each adapter: <c>pid_1234_luid_..._phys_0</c>.</summary>
        private static unsafe long Sum(nint counter)
        {
            const uint large = 0x400, moreData = 0x800007D2;
            uint size = 0;
            var result = PdhGetFormattedCounterArray(counter, large, ref size, out _, null);
            if (result != moreData)
            {
                Check(result);
                return 0;
            }
            var buffer = new byte[size + 4096];
            size = (uint)buffer.Length;
            fixed (byte* start = buffer)
            {
                Check(PdhGetFormattedCounterArray(counter, large, ref size, out var count, start));
                long sum = 0;
                for (var item = 0; item < count; item++)
                {
                    // PDH_FMT_COUNTERVALUE_ITEM: the name, the state, the value.
                    var at = start + (item * 24);
                    if (Marshal.PtrToStringUni(*(nint*)at)!.StartsWith($"pid_{Environment.ProcessId}_", StringComparison.Ordinal))
                    {
                        sum += *(long*)(at + 16);
                    }
                }
                return sum;
            }
        }

        private static void Check(uint result) => Assert.True(result == 0, $"PDH: {result:x8}");

        [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
        private static partial uint PdhOpenQuery(string? source, nint data, out nint query);

        [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
        private static partial uint PdhAddEnglishCounter(nint query, string path, nint data, out nint counter);

        [LibraryImport("pdh.dll")]
        private static partial uint PdhCollectQueryData(nint query);

        [LibraryImport("pdh.dll")]
        private static partial uint PdhCloseQuery(nint query);

        [LibraryImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
        private static unsafe partial uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint size, out uint count, byte* items);
    }
}
