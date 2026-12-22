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
internal sealed record HelperAnswer(HelperOutcome Outcome, PdfText? Text = null, Exception? Cause = null)
{
    /// <summary>The helper is as it was before the document and may read the next one.</summary>
    public bool KeepsHelper => Outcome == HelperOutcome.Answered && Text!.Failure != PdfFailure.Memory;
}

/// <summary>
/// One helper process; it reads one document at a time. Its memory is limited three times: by the heap limit of .NET in the helper, which
/// then answers itself; on Windows by a job object for the whole process; everywhere by a watchdog. After any answer but one that
/// <see cref="HelperAnswer.KeepsHelper"/>, and after an exception, the process must be disposed, which ends it.
/// </summary>
internal sealed class HelperProcess : IAsyncDisposable
{
    /// <summary>What the process needs beside the .NET heap: the runtime, compiled code and stacks.</summary>
    private const long RuntimeBytes = 128L * 1024 * 1024;

    private static readonly TimeSpan StartTime = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan WatchInterval = TimeSpan.FromMilliseconds(50);

    private readonly Process _process;
    private readonly IDisposable? _job;
    private readonly CancellationTokenSource _watching = new();
    private readonly Task<bool> _watchdog;
    private readonly Task _errors;
    private readonly long _started = Stopwatch.GetTimestamp();

    private HelperProcess(Process process, WindowsJob? job, long maxMemoryBytes)
    {
        _process = process;
        _job = job;
        _watchdog = WatchMemoryAsync(process, maxMemoryBytes, _watching.Token);
        // A crash writes its stack there. Nobody reads it, but the pipe must not fill up.
        _errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
    }

    /// <summary>Documents given to this process.</summary>
    public int Documents { get; private set; }

    public TimeSpan Age => Stopwatch.GetElapsedTime(_started);

    public bool HasExited => _process.HasExited;

    /// <summary>Starts a helper and waits until it is ready. Null when it does not start or is no helper; the cause, when there is one.</summary>
    public static async Task<(HelperProcess? Helper, Exception? Cause)> StartAsync(
        PdfHelperCommand command, PdfAnalyzerOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var job = OperatingSystem.IsWindows() ? WindowsJob.TryCreate(options.MaxMemoryBytes) : null;
        var process = new Process { StartInfo = StartInfo(command, options) };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or PlatformNotSupportedException)
        {
            process.Dispose();
            (job as IDisposable)?.Dispose();
            return (null, exception);
        }
        var helper = new HelperProcess(process, job, options.MaxMemoryBytes);
        var ready = false;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                job?.Add(process);
            }
            using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            time.CancelAfter(StartTime);
            ready = await IsReadyAsync(process.StandardOutput.BaseStream, time.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            if (!ready)
            {
                await helper.DisposeAsync();
            }
        }
        return (ready ? helper : null, null);
    }

    /// <summary>Reads one document.</summary>
    public async Task<HelperAnswer> ReadAsync(Stream document, PdfAnalyzerOptions options, CancellationToken cancellationToken)
    {
        Documents++;
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(options.MaxReadTime);
        try
        {
            await SendAsync(document, _process.StandardInput.BaseStream, time.Token);
            // At most six bytes for a character (\u0000), and the names and numbers of the pages.
            var limit = Math.Min((6L * options.MaxTextCharacters) + (64L * options.MaxPages) + 65_536, Array.MaxLength);
            return await ReceiveAsync(limit, time.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new HelperAnswer(HelperOutcome.Timeout);
        }
        catch (JsonException exception)
        {
            return new HelperAnswer(HelperOutcome.Crashed, Cause: exception);
        }
    }

    /// <summary>Ends the process.</summary>
    public async ValueTask DisposeAsync()
    {
        Kill(_process);
        await _process.WaitForExitAsync(CancellationToken.None);
        await _watching.CancelAsync();
        await _watchdog;
        await _errors.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _process.Dispose();
        _job?.Dispose();
        _watching.Dispose();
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

    /// <summary>Sends the length and the file.</summary>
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

    /// <summary>The answer: its length, then the text. Without a whole answer the process has ended, and how it ended says why.</summary>
    private async Task<HelperAnswer> ReceiveAsync(long limit, CancellationToken cancellationToken)
    {
        var output = _process.StandardOutput.BaseStream;
        var length = new byte[sizeof(int)];
        if (await output.ReadAtLeastAsync(length, length.Length, throwOnEndOfStream: false, cancellationToken) == length.Length)
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (size < 0 || size > limit)
            {
                return new HelperAnswer(HelperOutcome.TooMuchOutput);
            }
            var answer = new byte[size];
            if (await output.ReadAtLeastAsync(answer, size, throwOnEndOfStream: false, cancellationToken) == size)
            {
                return PdfText.Parse(new MemoryStream(answer)) is { } text
                    ? new HelperAnswer(HelperOutcome.Answered, text)
                    : new HelperAnswer(HelperOutcome.Crashed);
            }
        }
        await _process.WaitForExitAsync(cancellationToken);
        return new HelperAnswer(await _watchdog ? HelperOutcome.TooMuchMemory : HelperOutcome.Crashed);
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
