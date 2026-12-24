// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.ObjectModel;
using ContextIndex.Engine.Embeddings.Onnx;

namespace ContextIndex.Engine.Embeddings;

/// <summary>One comparison of devices: the rounds, the time limit and the devices that fail.</summary>
internal sealed class DeviceComparison(IReadOnlyList<IEmbeddingExecutor> devices, string[] texts, EmbeddingCalibrationOptions options)
{
    private const int WarmUpRounds = 2;

    private readonly Candidate[] _candidates = [.. devices.Select(device => new Candidate(device))];
    private readonly string[][] _batches = [.. texts.Chunk(options.BatchTexts)];
    private readonly TimeProvider _time = options.TimeProvider;

    private IEnumerable<Candidate> Working => _candidates.Where(candidate => candidate.Failure is null);

    /// <summary>Whether a failure ended the comparison for all devices.</summary>
    private bool IsStopped => options.StopAtFirstFailure && _candidates.Any(candidate => candidate.Failure is not null);

    public async Task<EmbeddingCalibration> RunAsync(CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(options.WarmUpTimeLimit ?? options.TimeLimit, _time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            for (var round = 0; round < WarmUpRounds; round++)
            {
                await RoundAsync(_candidates, TimeSpan.Zero, stop.Token);
            }
            if (options.WarmUpTimeLimit is not null)
            {
                // Has no effect when the warm-up took too long: the limit stays reached.
                limit.CancelAfter(options.TimeLimit);
            }
            for (var round = 0; round < options.Rounds && Working.Any() && !IsStopped; round++)
            {
                await RoundAsync(round % 2 == 0 ? _candidates : _candidates.Reverse(), options.MinRoundTime, stop.Token);
                if (IsStopped)
                {
                    break;
                }
                // Only now: a round that the time limit or a failure cuts off would leave some devices with one measurement more than the others.
                foreach (var candidate in Working)
                {
                    candidate.Rounds.Add(candidate.Latest!);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Without the caller's wish to stop it was the time limit, and the complete rounds count.
            cancellationToken.ThrowIfCancellationRequested();
        }

        Candidate[] measured = [.. Working.Where(candidate => candidate.Rounds.Count > 0)];
        return new EmbeddingCalibration(
            Array.AsReadOnly(Array.ConvertAll(measured, candidate => candidate.MedianRound())),
            IsStopped ? null : EmbeddingCalibrator.FindFastest(
                Array.ConvertAll(measured, candidate => (candidate.Device.DeviceId, candidate.Rounds.Select(round => round.TextsPerSecond).ToArray())), options.MinLead))
        {
            Rounds = measured.Length == 0 ? 0 : measured[0].Rounds.Count,
            Failures = Array.AsReadOnly(_candidates.Select(candidate => candidate.Failure).OfType<EmbeddingDeviceStatus>().ToArray()),
            Exceptions = new ReadOnlyDictionary<string, Exception>(_candidates.Where(candidate => candidate.Exception is not null)
                .ToDictionary(candidate => candidate.Device.DeviceId, candidate => candidate.Exception!, StringComparer.Ordinal)),
            MeasuredAt = _time.GetUtcNow(),
        };
    }

    private async Task RoundAsync(IEnumerable<Candidate> order, TimeSpan atLeast, CancellationToken stop)
    {
        foreach (var candidate in order)
        {
            if (candidate.Failure is null && !IsStopped)
            {
                await MeasureAsync(candidate, atLeast, stop);
            }
        }
    }

    /// <summary>
    /// Whole passes over the texts, with as many calls at the same time as the device takes. A pass begins while the last calls of the one before
    /// still run, as in an index run, so a device is not measured with idle places.
    /// </summary>
    private async Task MeasureAsync(Candidate candidate, TimeSpan atLeast, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var gate = new Lock();
        Exception? failure = null;
        var (next, passes, tokens) = (0, 1, 0L);
        var running = new List<Task>();
        var started = _time.GetTimestamp();
        try
        {
            var calls = Math.Min(candidate.Device.MaxConcurrentBatches, EmbeddingCalibrator.MaxCalls);
            if (calls < 1)
            {
                throw new EmbeddingException(EngineMessage.Create(EngineMessageCodes.EmbeddingDeviceUnavailable, ("Error", "MaxConcurrentBatches")));
            }
            while (running.Count < calls)
            {
                // Threads of their own: a busy thread pool would start the calls late, and the device would seem slower than it is.
                running.Add(Task.Factory.StartNew(WorkAsync, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap());
            }
        }
        catch (Exception exception)
        {
            // Also too many threads for the system. The calls that run end before the next device begins.
            await FailAsync(exception);
        }
        await Task.WhenAll(running);
        var duration = _time.GetElapsedTime(started);
        // First: what a device reports after it was stopped is not a fault of the device.
        stop.ThrowIfCancellationRequested();
        if (failure is null)
        {
            candidate.Latest = new EmbeddingDeviceMeasurement(candidate.Device.DeviceId, checked(passes * texts.Length), tokens, duration);
        }
        else
        {
            candidate.Fail(failure);
        }

        async Task WorkAsync()
        {
            try
            {
                while (NextBatch() is { } batch)
                {
                    var results = await candidate.Device.EmbedPassagesAsync(batch, ended.Token);
                    if (results.Count != batch.Length)
                    {
                        throw new InvalidOperationException("The device returned another number of results than texts.");
                    }
                    // A device that fails at once would look like the fastest one.
                    if (results.FirstOrDefault(result => result.Error is not null) is { } failed)
                    {
                        throw new EmbeddingException(failed.Error!);
                    }
                    Interlocked.Add(ref tokens, results.Sum(result => (long)result.Tokens));
                }
            }
            catch (Exception exception)
            {
                await FailAsync(exception);
            }
        }

        // The first failure says what happened; the other calls then only report that they were stopped.
        async Task FailAsync(Exception exception)
        {
            Interlocked.CompareExchange(ref failure, exception, null);
            await ended.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        string[]? NextBatch()
        {
            lock (gate)
            {
                if (ended.IsCancellationRequested)
                {
                    return null;
                }
                if (next == _batches.Length)
                {
                    if (_time.GetElapsedTime(started) >= atLeast)
                    {
                        return null;
                    }
                    (next, passes) = (0, passes + 1);
                }
                return _batches[next++];
            }
        }
    }

    private sealed class Candidate(IEmbeddingExecutor device)
    {
        public IEmbeddingExecutor Device => device;

        public List<EmbeddingDeviceMeasurement> Rounds { get; } = [];

        public EmbeddingDeviceMeasurement? Latest { get; set; }

        public EmbeddingDeviceStatus? Failure { get; private set; }

        public Exception? Exception { get; private set; }

        public void Fail(Exception exception)
        {
            Exception = exception;
            var code = (exception as EmbeddingException)?.ErrorCode;
            Failure = new EmbeddingDeviceStatus(
                device.DeviceId, code == EngineMessageCodes.EmbeddingDeviceLost ? EmbeddingDeviceState.Lost : EmbeddingDeviceState.Failed)
            {
                Error = code ?? exception.GetType().Name,
            };
        }

        public EmbeddingDeviceMeasurement MedianRound() =>
            Rounds.OrderBy(round => round.TextsPerSecond).ElementAt(EmbeddingCalibrator.MedianIndex(Rounds.Count));
    }
}
