// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ContextIndex.Engine.Testing;

/// <summary>The robustness tests measure time and memory of the process, so nothing else runs beside them.</summary>
#pragma warning disable xUnit1073 // Some test projects include this file without using the collection.
[CollectionDefinition(nameof(Robustness), DisableParallelization = true)]
public sealed class Robustness;
#pragma warning restore xUnit1073

/// <summary>What reading one hostile input cost and how it ended.</summary>
/// <param name="Failure">The exception, or null when it was read.</param>
/// <param name="Elapsed">The time.</param>
/// <param name="AllocatedBytes">Managed memory allocated in total.</param>
/// <param name="PeakGrowthBytes">How much the working set of the process grew at its highest point.</param>
internal sealed record HostileResult(Exception? Failure, TimeSpan Elapsed, long AllocatedBytes, long PeakGrowthBytes);

/// <summary>
/// Broken and hostile bytes, made in the tests and the same in every run. <c>CONTEXTINDEX_ENGINE_FUZZ</c> multiplies the random cases for a
/// long run; <c>CONTEXTINDEX_ENGINE_ROBUSTNESS_LOG</c> names a file that gets the measured numbers.
/// </summary>
internal static class HostileInput
{
    private const int JunkBytes = 100_000;

    private static readonly Lock LogGate = new();

    /// <summary>The number of random cases of a test.</summary>
    public static int Rounds(int usual) =>
        int.TryParse(Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_FUZZ"), NumberStyles.None, CultureInfo.InvariantCulture, out var factor)
        && factor > 0
            ? usual * factor
            : usual;

    /// <summary>Contents that are no file of any format, and every kind of damage to a valid one.</summary>
    public static IEnumerable<(string Name, byte[] Bytes)> Damaged(byte[] valid, int rounds, int seed = 7)
    {
        var random = new Random(seed);
        var junk = new byte[JunkBytes];
        random.NextBytes(junk);
        yield return ("empty", []);
        yield return ("one byte", [valid[0]]);
        yield return ("zero bytes", new byte[JunkBytes]);
        yield return ("random bytes", junk);
        yield return ("random bytes behind the signature", [.. valid.AsSpan(0, Math.Min(16, valid.Length)), .. junk]);
        yield return ("invalid UTF-8", Enumerable.Repeat((byte)0xC3, JunkBytes).ToArray());
        yield return ("half a UTF-16 character", [0xFF, 0xFE, .. Enumerable.Repeat<byte>(0xD8, JunkBytes)]);
        yield return ("half a UTF-32 character", [0xFF, 0xFE, 0, 0, .. Enumerable.Repeat<byte>(0xD8, 5)]);
        yield return ("twice", [.. valid, .. valid]);
        yield return ("zeros behind it", [.. valid, .. new byte[JunkBytes]]);
        foreach (var length in new[] { 4, 8, 22, valid.Length / 4, valid.Length / 2, valid.Length - 22, valid.Length - 1 }.Where(n => n > 0 && n < valid.Length))
        {
            yield return ($"cut to {length} bytes", valid[..length]);
        }
        for (var round = 0; round < rounds; round++)
        {
            var bytes = valid.ToArray();
            var at = random.Next(bytes.Length);
            var length = random.Next(1, Math.Max(2, Math.Min(200, bytes.Length - at)));
            switch (round % 5)
            {
                case 0:
                    for (var i = 0; i <= round % 8; i++)
                    {
                        bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                    }
                    break;
                case 1:
                    bytes.AsSpan(at, Math.Min(length, bytes.Length - at)).Clear();
                    break;
                case 2:
                    bytes.AsSpan(at, Math.Min(length, bytes.Length - at)).Fill(0xFF);
                    break;
                case 3:
                    bytes = [.. bytes.AsSpan(0, at), .. new byte[length], .. bytes.AsSpan(at)];
                    break;
                default:
                    // A part is missing.
                    bytes = [.. bytes.AsSpan(0, at), .. bytes.AsSpan(Math.Min(bytes.Length, at + length))];
                    break;
            }
            yield return ($"damage {round}", bytes);
        }
    }

    /// <summary>A text of pieces in random order.</summary>
    public static string Soup(IReadOnlyList<string> pieces, int length, int seed)
    {
        var random = new Random(seed);
        var text = new StringBuilder(length + 100);
        while (text.Length < length)
        {
            // Runs of one piece reach states that a mixture does not.
            var piece = pieces[random.Next(pieces.Count)];
            for (var i = random.Next(8) == 0 ? random.Next(200) : 0; i >= 0; i--)
            {
                text.Append(piece);
            }
        }
        return text.ToString();
    }

    public static string Repeat(string piece, int length) =>
        new StringBuilder(length + piece.Length).Insert(0, piece, Math.Max(1, length / piece.Length)).ToString();

    /// <summary>
    /// Runs one read with a time limit. A read that does not even notice the cancellation fails the test instead of blocking the run.
    /// </summary>
    public static async Task<HostileResult> MeasureAsync(string name, Func<CancellationToken, Task> read, TimeSpan limit)
    {
        GC.Collect();
        using var process = Process.GetCurrentProcess();
        var before = process.WorkingSet64;
        var peak = before;
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        time.CancelAfter(limit);
        var watch = Stopwatch.StartNew();
        var work = Task.Run(() => read(time.Token));
        while (!work.IsCompleted)
        {
            await Task.WhenAny(work, Task.Delay(20));
            process.Refresh();
            peak = Math.Max(peak, process.WorkingSet64);
            if (watch.Elapsed > limit + TimeSpan.FromSeconds(30))
            {
                Report($"{name}: HANGS, not cancelled after {watch.Elapsed.TotalSeconds:0} s");
                Assert.Fail($"{name}: did not end and did not notice its cancellation.");
            }
        }
        watch.Stop();
        Exception? failure = null;
        try
        {
            await work;
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        var result = new HostileResult(failure, watch.Elapsed, GC.GetTotalAllocatedBytes(precise: true) - allocated, peak - before);
        Report(string.Create(CultureInfo.InvariantCulture,
            $"{name}: {Outcome(failure)}, {result.Elapsed.TotalSeconds:0.00} s, {result.AllocatedBytes >> 20} MB allocated, peak +{result.PeakGrowthBytes >> 20} MB"));
        Assert.False(failure is OperationCanceledException, $"{name}: took longer than {limit.TotalSeconds:0} s.");
        return result;
    }

    /// <summary>
    /// Reads many inputs. Every one is read or ends in an exception that <paramref name="isAllowed"/> accepts; the test fails with all others.
    /// </summary>
    public static async Task ReadAllAsync(
        string name, IEnumerable<(string Name, byte[] Bytes)> inputs, Func<byte[], CancellationToken, Task> read, Func<Exception, bool> isAllowed,
        TimeSpan limit)
    {
        var (count, refused) = (0, 0);
        var wrong = new SortedDictionary<string, string>(StringComparer.Ordinal);
        await MeasureAsync(name, async cancellationToken =>
        {
            foreach (var (input, bytes) in inputs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                count++;
                var watch = Stopwatch.StartNew();
                try
                {
                    await read(bytes, cancellationToken);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    refused++;
                    if (!isAllowed(exception))
                    {
                        wrong.TryAdd($"{exception.GetType().Name} in {exception.TargetSite?.DeclaringType?.Name}", input);
                        // The type alone does not say where an intermittent one came from (for an array index it names only ThrowHelpers).
                        Report($"{name}: UNCODED in {input}: {exception}");
                    }
                }
                if (watch.Elapsed > TimeSpan.FromSeconds(5))
                {
                    Report($"{name}: SLOW {input}, {watch.Elapsed.TotalSeconds:0} s");
                }
            }
        }, limit * Rounds(1));
        Report($"{name}: {count} inputs, {refused} refused");
        foreach (var (exception, input) in wrong)
        {
            Report($"{name}: UNCODED {exception} ({input})");
        }
        Assert.True(wrong.Count == 0, $"{name}: {string.Join("; ", wrong.Select(pair => $"{pair.Key} ({pair.Value})"))}");
    }

    private static string Outcome(Exception? failure) => failure switch
    {
        null => "done",
        IEngineMessageException coded => coded.ErrorCode,
        _ => failure.GetType().Name,
    };

    /// <summary>Writes a line to the test output and to the log. Before a native call it names the input that ended the process.</summary>
    public static void Report(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        if (Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_ROBUSTNESS_LOG") is { Length: > 0 } path)
        {
            lock (LogGate)
            {
                // Not AppendAllText: the line may contain half a UTF-16 character.
                using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                file.Write(Encoding.UTF8.GetBytes(line + "\n"));
            }
        }
    }
}
