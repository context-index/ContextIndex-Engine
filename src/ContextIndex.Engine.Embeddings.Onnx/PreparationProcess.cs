// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>Starts the helper for one preparation and waits for its answer. The helper and all it has started are gone at the end.</summary>
internal static class PreparationProcess
{
    private const int MaxLine = 1_024;

    private static readonly TimeSpan StartTime = TimeSpan.FromSeconds(30);

    /// <summary>For the end of the output after the end of the process: another process can still hold the pipe.</summary>
    private static readonly TimeSpan DrainTime = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The answer, or why there is none: <c>start</c>, <c>crash</c>, <c>time</c> or <c>answer</c> (it is damaged). The answer counts also when the
    /// process crashed after it: some libraries do that when they are unloaded.
    /// </summary>
    public static async Task<(string? Failure, PreparationAnswer? Answer)> RunAsync(
        OnnxHelperCommand command, PreparationRequest request, TimeSpan timeout, Action<int> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var job = OperatingSystem.IsWindows() ? WindowsJob.TryCreate(null) : null;
        using var process = new Process { StartInfo = StartInfo(command) };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or PlatformNotSupportedException)
        {
            return ("start", null);
        }
        // Nobody reads it, but the pipe must not fill up.
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
        var output = Task.CompletedTask;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                job?.Add(process);
            }
            if (!await IsReadyAsync(process.StandardOutput.BaseStream, cancellationToken))
            {
                return ("start", null);
            }
            using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            time.CancelAfter(timeout);
            output = ReadProgressAsync(process.StandardOutput.BaseStream, request.Marker, request.Shapes.Length, progress);
            try
            {
                // The input stays open: its end would end the helper.
                var input = process.StandardInput.BaseStream;
                await input.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request) + "\n"), time.Token);
                await input.FlushAsync(time.Token);
            }
            catch (IOException)
            {
                // The helper is gone.
            }
            await process.WaitForExitAsync(time.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ("time", null);
        }
        finally
        {
            await EndAsync(process);
            // Also what the helper has started and left behind.
            (job as IDisposable)?.Dispose();
            // Progress is not told after the end.
            await Task.WhenAll(output, errors).WaitAsync(DrainTime, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        try
        {
            return PreparationAnswer.Read<PreparationAnswer>(request.AnswerFile) is { } answer ? (null, answer) : ("crash", null);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return ("answer", null);
        }
    }

    private static ProcessStartInfo StartInfo(OnnxHelperCommand command)
    {
        var start = new ProcessStartInfo(command.FileName, [.. command.Arguments, OnnxHelper.Argument])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // From the first moment on, also for what a library does when it is loaded.
        start.Environment[OnnxTelemetry.Variable] = "1";
        if (OperatingSystem.IsWindows())
        {
            start.Environment[OnnxTelemetry.WindowsVariable] = "1";
        }
        start.Environment["DOTNET_gcServer"] = "0";
        start.Environment["DOTNET_DbgEnableMiniDump"] = "0";
        // Code that the environment of the app adds to every .NET process is not for the helper.
        start.Environment.Remove("DOTNET_STARTUP_HOOKS");
        return start;
    }

    private static async Task<bool> IsReadyAsync(Stream output, CancellationToken cancellationToken)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(StartTime);
        try
        {
            var start = new byte[OnnxHelper.Ready.Length];
            var length = await output.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, time.Token);
            return start.AsSpan(0, length).SequenceEqual(OnnxHelper.Ready);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Reads the output to its end. Only lines with the marker count: the library of a vendor can write anything, of any length.</summary>
    internal static async Task ReadProgressAsync(Stream output, string marker, int shapes, Action<int> progress)
    {
        var line = new StringBuilder();
        var buffer = new byte[4_096];
        int read;
        while ((read = await output.ReadAsync(buffer)) > 0)
        {
            foreach (var next in buffer.AsMemory(0, read).ToArray())
            {
                if (next != '\n')
                {
                    if (line.Length < MaxLine)
                    {
                        line.Append((char)next);
                    }
                    continue;
                }
                var text = line.ToString().TrimEnd('\r');
                line.Clear();
                if (text.StartsWith(marker + " ", StringComparison.Ordinal)
                    && int.TryParse(text.AsSpan(marker.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var place) && place < shapes)
                {
                    progress(place);
                }
            }
        }
    }

    /// <summary>Ends the process and what it has started.</summary>
    private static async Task EndAsync(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or AggregateException)
        {
            // It has ended already.
        }
        await process.WaitForExitAsync(CancellationToken.None);
    }
}
