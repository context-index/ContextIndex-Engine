// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>Measuring one device: whole passes with the batches of the provider, stopped by a failure or by the caller.</summary>
public sealed class DeviceMeasurementTests : IDisposable
{
    private static readonly EmbeddingDeviceTuning Defaults = new();

    /// <summary>Ends a test that would wait for ever. No test that passes comes near it.</summary>
    private static readonly TimeSpan Never = TimeSpan.FromMinutes(2);

    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IEmbeddingTokenizer Tokenizer => EmbeddingTokenizer.Load(Path.Combine(_files.Folder, "tokenizer.json"));

    public void Dispose() => _files.Dispose();

    private Task<OnnxEmbeddingSession> OpenAsync(IExecutionProviderModule device) =>
        OnnxEmbeddingSession.OpenAsync(TestModel.Definition, new ModelFolderLease(_files.Folder), device, Tokenizer, Ct);

    /// <summary>A text of this many tokens, the special ones included.</summary>
    private static int[] Text(int tokens) => [2, .. Enumerable.Repeat(4, tokens - 2), 3];

    private static TextBatch[] Batches(int count) => [.. Enumerable.Range(0, count).Select(_ => new TextBatch([Text(3)], 3))];

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task One_pass_counts_every_text_once_and_not_the_warm_up()
    {
        var device = new ProfiledDevice(_files.Root, concurrent: true);
        int[][] texts = [Text(3), Text(20), Text(5), Text(16), Text(4)];
        using (var session = await OpenAsync(device))
        {
            var measured = session.Measure(texts, new EmbeddingDeviceTuning { MaxBatchTokens = 32 }, TimeSpan.Zero, Ct);
            Assert.Equal((device.DeviceId, 5, 48L), (measured.DeviceId, measured.Texts, measured.Tokens));
            Assert.True(measured.Duration > TimeSpan.Zero);
            Assert.Equal(5 / measured.Duration.TotalSeconds, measured.TextsPerSecond, 6);
        }
        // The long text alone, then two batches of two; and the warm-up.
        Assert.Equal(3 + 1, Assert.Single(device.FreedSessions()).Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Whole_passes_run_until_the_time_is_reached(int parallel)
    {
        var device = new ProfiledDevice(_files.Root, concurrent: true);
        int[][] texts = [.. Enumerable.Range(3, 7).Select(Text)];
        EmbeddingDeviceMeasurement measured;
        using (var session = await OpenAsync(device))
        {
            measured = session.Measure(
                texts, new EmbeddingDeviceTuning { MaxBatchTokens = 32, ParallelBatches = parallel }, TimeSpan.FromMilliseconds(50), Ct);
        }
        Assert.True(measured.Duration >= TimeSpan.FromMilliseconds(50), measured.Duration.ToString());
        Assert.Equal(0, measured.Texts % texts.Length);
        var passes = measured.Texts / texts.Length;
        Assert.Equal(passes * texts.Sum(text => (long)text.Length), measured.Tokens);
        Assert.Equal(1 + 4 * passes, Assert.Single(device.FreedSessions()).Count);
    }

    /// <summary>A speed is of use only when the provider then runs the same batches.</summary>
    [Theory]
    [InlineData(true, null)]
    [InlineData(true, 1)]
    [InlineData(true, 64)]
    [InlineData(true, 100)]
    [InlineData(false, 100)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_batches_are_those_of_the_provider(bool batches, int? maxBatchTokens)
    {
        var tuning = new EmbeddingDeviceTuning { MaxBatchTokens = maxBatchTokens };
        string[] texts = [.. Enumerable.Range(0, 60).Select(i => string.Join(' ', Enumerable.Repeat("red", 1 + i * 7 % 30)))];
        var measured = new ProfiledDevice(Directory.CreateDirectory(Path.Combine(_files.Root, "measured")).FullName, true, batches);
        using (var session = await OpenAsync(measured))
        {
            var tokenizer = Tokenizer;
            session.Measure([.. texts.Select(text => tokenizer.Encode(text, TestModel.Definition.MaxInputTokens))], tuning, TimeSpan.Zero, Ct);
        }
        var used = new ProfiledDevice(Directory.CreateDirectory(Path.Combine(_files.Root, "used")).FullName, true, batches);
        var options = new OnnxEmbeddingOptions { Devices = [ExecutionProviders.WithTuning(used, tuning)] };
        await using (var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, options))
        {
            await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        }
        var probes = batches ? 6 : 5;
        Assert.Equal(Assert.Single(used.FreedSessions()).Count - probes, Assert.Single(measured.FreedSessions()).Count - 1);
    }

    [Fact]
    public void Batches_have_texts_of_similar_length_and_a_text_alone_has_no_padding()
    {
        Assert.Equal([(1, 40), (2, 32), (2, 16)], Form(64));
        Assert.Equal([(5, 48)], Form(48 * 5));
        Assert.Equal([(1, 40), (1, 20), (1, 17), (1, 16), (1, 3)], Form(1));

        static IEnumerable<(int, int)> Form(int maxBatchTokens) =>
            BatchMeasuring.Form([Text(3), Text(20), Text(40), Text(16), Text(17)], maxBatchTokens).Select(batch => (batch.Texts.Length, batch.PaddedLength));
    }

    /// <summary>Each batch waits for the two others: with fewer inferences at the same time the test would end in the timeout.</summary>
    [Fact]
    public void Parallel_batches_run_at_the_same_time()
    {
        using var together = new Barrier(3);
        var calls = 0;
        var (passes, _) = BatchMeasuring.Run(Batches(3), 3, TimeSpan.Zero, (_, stop) =>
        {
            // The first call is the warm-up, which runs alone.
            if (Interlocked.Increment(ref calls) > 1)
            {
                Assert.True(together.SignalAndWait(Never, stop));
            }
        }, Ct);
        Assert.Equal((1, 4), (passes, calls));
    }

    /// <summary>
    /// With more workers than batches the next pass begins while the last one runs, as with an endless list of texts. The clock stands until all
    /// four workers are in an inference, however late their threads start, and then reaches the end: a third pass never begins.
    /// </summary>
    [Fact]
    public void Workers_do_not_wait_for_the_end_of_a_pass()
    {
        var atLeast = TimeSpan.FromSeconds(1);
        var clock = new ManualTime();
        using var together = new Barrier(4, _ => clock.Advance(atLeast));
        var calls = 0;
        var measured = BatchMeasuring.Run(Batches(2), 4, atLeast, (_, stop) =>
        {
            // The first call is the warm-up, which runs alone.
            if (Interlocked.Increment(ref calls) > 1)
            {
                Assert.True(together.SignalAndWait(Never, stop));
            }
        }, Ct, clock);
        Assert.Equal((2, atLeast), measured);
        Assert.Equal(1 + 2 * 2, calls);
    }

    [Fact]
    public void A_failure_stops_the_others_and_is_the_one_reported()
    {
        using var together = new Barrier(3);
        var calls = 0;
        var running = 0;
        var exception = Assert.Throws<InvalidDataException>(() => BatchMeasuring.Run(Batches(3), 3, TimeSpan.MaxValue, (_, stop) =>
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                return;
            }
            Interlocked.Increment(ref running);
            try
            {
                together.SignalAndWait(stop);
                if (call == 3)
                {
                    throw new InvalidDataException("the cause");
                }
                stop.WaitHandle.WaitOne();
                stop.ThrowIfCancellationRequested();
            }
            finally
            {
                Interlocked.Decrement(ref running);
            }
        }, Ct));
        Assert.Equal("the cause", exception.Message);
        // Nothing uses the session any more when the call returns.
        Assert.Equal((4, 0), (calls, running));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_ends_the_measurement_without_a_result(int parallel)
    {
        using var session = await OpenAsync(ExecutionProviders.Cpu);
        var tuning = new EmbeddingDeviceTuning { ParallelBatches = parallel };
        using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var exception = Assert.ThrowsAny<OperationCanceledException>(() => session.Measure([Text(8)], tuning, TimeSpan.MaxValue, cancelled.Token));
        Assert.Equal(cancelled.Token, exception.CancellationToken);
        Assert.ThrowsAny<OperationCanceledException>(() => session.Measure([Text(8)], tuning, TimeSpan.Zero, cancelled.Token));
        Assert.Equal(1, session.Measure([Text(8)], tuning, TimeSpan.Zero, Ct).Texts);
    }

    /// <summary>The first text fails in the warm-up, the second one in the pass.</summary>
    [Theory]
    [InlineData(9)]
    [InlineData(3)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_failed_inference_ends_the_measurement_and_leaves_the_session_usable(int length)
    {
        using var session = await OpenAsync(ExecutionProviders.Cpu);
        int[] failing = [2, .. Enumerable.Repeat(900, length - 2), 3];
        var tuning = new EmbeddingDeviceTuning { ParallelBatches = 2 };
        var exception = Assert.Throws<EmbeddingException>(() => session.Measure([Text(5), failing], tuning, TimeSpan.MaxValue, Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, exception.ErrorCode);
        Assert.NotNull(session.Run([Text(5)], 5, Ct)[0]);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Where_a_session_runs_one_inference_several_at_the_same_time_are_refused()
    {
        foreach (var batches in new[] { true, false })
        {
            var device = new ProfiledDevice(Directory.CreateDirectory(Path.Combine(_files.Root, batches.ToString())).FullName, false, batches);
            using (var session = await OpenAsync(device))
            {
                Assert.Throws<ArgumentException>("tuning", () => session.Measure([Text(3)], new EmbeddingDeviceTuning { ParallelBatches = 2 }, TimeSpan.Zero, Ct));
                Assert.Equal(1, session.Measure([Text(3)], new EmbeddingDeviceTuning { ParallelBatches = 1 }, TimeSpan.Zero, Ct).Texts);
                // The default of the options for the processor does not apply here.
                session.Measure([.. Enumerable.Repeat(Text(3), 50)], Defaults, TimeSpan.FromMilliseconds(20), Ct);
            }
            Assert.False(ProfiledDevice.Overlaps(Assert.Single(device.FreedSessions())));
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_arguments_are_checked()
    {
        var session = await OpenAsync(ExecutionProviders.Cpu);
        void Refused(string argument, IReadOnlyList<int[]> texts, EmbeddingDeviceTuning tuning, TimeSpan atLeast) =>
            Assert.Equal(argument, Assert.ThrowsAny<ArgumentException>(() => session.Measure(texts, tuning, atLeast, Ct)).ParamName);

        Refused("texts", null!, Defaults, TimeSpan.Zero);
        Refused("texts", [], Defaults, TimeSpan.Zero);
        Refused("texts", [Text(3), null!], Defaults, TimeSpan.Zero);
        Refused("texts", [Text(3), []], Defaults, TimeSpan.Zero);
        Refused("texts", [[2, -7, 3]], Defaults, TimeSpan.Zero);
        Refused("tuning", [Text(3)], null!, TimeSpan.Zero);
        Refused("atLeast", [Text(3)], Defaults, TimeSpan.FromTicks(-1));

        session.Dispose();
        Assert.Throws<ObjectDisposedException>(() => session.Measure([Text(3)], Defaults, TimeSpan.Zero, Ct));
    }

    /// <summary>An application stores the result and compares a later one with it.</summary>
    [Fact]
    public void A_measurement_can_be_stored_as_json()
    {
        var measured = new EmbeddingDeviceMeasurement("directml:0", 300, 12_345, TimeSpan.FromSeconds(1.5));
        Assert.Equal(200, measured.TextsPerSecond);
        Assert.Equal(measured, JsonSerializer.Deserialize<EmbeddingDeviceMeasurement>(JsonSerializer.Serialize(measured)));
        Assert.Equal(0, new EmbeddingDeviceMeasurement("cpu", 1, 3, TimeSpan.Zero).TextsPerSecond);
    }
}
