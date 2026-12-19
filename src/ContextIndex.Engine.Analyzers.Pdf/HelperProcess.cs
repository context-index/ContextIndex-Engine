// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace ContextIndex.Engine.Analyzers.Pdf;

/// <summary>How the work of a helper process ended.</summary>
internal enum HelperOutcome
{
    Answered,
    Unavailable,
    Crashed,
    Timeout,
    TooMuchMemory,
    TooMuchOutput,
}

/// <param name="Outcome">How the process ended.</param>
/// <param name="Text">What it answered; only with <see cref="HelperOutcome.Answered"/>.</param>
/// <param name="Cause">For the host's log.</param>
internal sealed record HelperAnswer(HelperOutcome Outcome, PdfText? Text = null, Exception? Cause = null);

/// <summary>
/// One helper process for one document. The process ends with this call, whatever happens. Its memory is limited three times: by the heap
/// limit of .NET in the helper, which then answers itself; on Windows by a job object for the whole process; everywhere by a watchdog.
/// </summary>
internal static class HelperProcess
{
    /// <summary>What the process needs beside the .NET heap: the runtime, compiled code and stacks.</summary>
    private const long RuntimeBytes = 128L * 1024 * 1024;

    private static readonly TimeSpan StartTime = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan WatchInterval = TimeSpan.FromMilliseconds(50);

    public static async Task<HelperAnswer> ReadAsync(
        PdfHelperCommand command, PdfAnalyzerOptions options, Stream document, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var job = OperatingSystem.IsWindows() ? WindowsJob.TryCreate(options.MaxMemoryBytes) : null;
        using var process = new Process { StartInfo = StartInfo(command, options) };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or PlatformNotSupportedException)
        {
            return new HelperAnswer(HelperOutcome.Unavailable, Cause: exception);
        }
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var watching = new CancellationTokenSource();
        var watchdog = WatchMemoryAsync(process, options.MaxMemoryBytes, watching.Token);
        // A crash writes its stack there. Nobody reads it, but the pipe must not fill up.
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
        var ready = false;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                job?.Add(process);
            }
            var output = process.StandardOutput.BaseStream;
            time.CancelAfter(StartTime);
            if (!await IsReadyAsync(output, time.Token))
            {
                return new HelperAnswer(HelperOutcome.Unavailable);
            }
            ready = true;
            time.CancelAfter(options.MaxReadTime);
            await SendAsync(document, process.StandardInput.BaseStream, time.Token);
            // At most six bytes for a character (\u0000), and the names and numbers of the pages.
            var answer = await ReceiveAsync(output, (6L * options.MaxTextCharacters) + (64L * options.MaxPages) + 65_536, time.Token);
            if (answer is null)
            {
                return new HelperAnswer(HelperOutcome.TooMuchOutput);
            }
            await process.WaitForExitAsync(time.Token);
            if (process.ExitCode == 0 && JsonSerializer.Deserialize<PdfText>(answer, PdfText.Json) is { } text)
            {
                return new HelperAnswer(HelperOutcome.Answered, text);
            }
            return new HelperAnswer(await watchdog ? HelperOutcome.TooMuchMemory : HelperOutcome.Crashed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new HelperAnswer(ready ? HelperOutcome.Timeout : HelperOutcome.Unavailable);
        }
        catch (JsonException exception)
        {
            return new HelperAnswer(HelperOutcome.Crashed, Cause: exception);
        }
        finally
        {
            Kill(process);
            await process.WaitForExitAsync(CancellationToken.None);
            await watching.CancelAsync();
            await watchdog;
            await ((Task)errors).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static ProcessStartInfo StartInfo(PdfHelperCommand command, PdfAnalyzerOptions options)
    {
        var start = new ProcessStartInfo(command.FileName,
        [
            .. command.Arguments, PdfHelper.Argument,
            options.MaxPages.ToString(CultureInfo.InvariantCulture), options.MaxTextCharacters.ToString(CultureInfo.InvariantCulture),
        ])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // Settings of the .NET runtime. Its numbers are hexadecimal.
        start.Environment["DOTNET_GCHeapHardLimit"] = (options.MaxMemoryBytes - RuntimeBytes).ToString("X", CultureInfo.InvariantCulture);
        start.Environment["DOTNET_gcServer"] = "0";
        start.Environment["DOTNET_gcConcurrent"] = "0";
        start.Environment["DOTNET_DbgEnableMiniDump"] = "0";
        // It pays off only in a process that lives longer.
        start.Environment["DOTNET_TieredPGO"] = "0";
        // Code that the environment of the app adds to every .NET process is not for the helper.
        start.Environment.Remove("DOTNET_STARTUP_HOOKS");
        return start;
    }

    private static async Task<bool> IsReadyAsync(Stream output, CancellationToken cancellationToken)
    {
        var start = new byte[PdfHelper.Ready.Length];
        var length = await output.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellationToken);
        return start.AsSpan(0, length).SequenceEqual(PdfHelper.Ready);
    }

    /// <summary>Sends the length and the file. The input stays open: the helper ends when it closes.</summary>
    private static async Task SendAsync(Stream document, Stream input, CancellationToken cancellationToken)
    {
        var buffer = new byte[1 << 16];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, checked((int)document.Length));
        var length = sizeof(int);
        while (length > 0)
        {
            try
            {
                await input.WriteAsync(buffer.AsMemory(0, length), cancellationToken);
                await input.FlushAsync(cancellationToken);
            }
            catch (IOException)
            {
                // The helper is gone; how it ended says why.
                return;
            }
            // Outside: an error of the source is not one of the helper.
            length = await document.ReadAsync(buffer, cancellationToken);
        }
    }

    /// <summary>Everything the helper writes, or null when it is more than the limit.</summary>
    private static async Task<MemoryStream?> ReceiveAsync(Stream output, long limit, CancellationToken cancellationToken)
    {
        var answer = new MemoryStream();
        var buffer = new byte[1 << 16];
        int read;
        while ((read = await output.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (answer.Length + read > Math.Min(limit, Array.MaxLength))
            {
                return null;
            }
            answer.Write(buffer, 0, read);
        }
        answer.Position = 0;
        return answer;
    }

    /// <summary>Ends the process when it uses more memory than allowed. True when it did.</summary>
    private static async Task<bool> WatchMemoryAsync(Process process, long maxBytes, CancellationToken cancellationToken)
    {
        try
        {
            while (!process.HasExited)
            {
                process.Refresh();
                if (process.WorkingSet64 > maxBytes)
                {
                    Kill(process);
                    return true;
                }
                await Task.Delay(WatchInterval, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or Win32Exception)
        {
            // Told to stop, or the process ended between two lines.
        }
        return false;
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill();
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            // It has ended already.
        }
    }
}
