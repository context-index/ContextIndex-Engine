// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using ContextIndex.Engine.Sources;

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
/// <see cref="HelperAnswer.KeepsHelper"/>, when it is not <see cref="IsClean"/>, and after an exception, the process must be disposed,
/// which ends it.
/// </summary>
internal sealed class HelperProcess : IAsyncDisposable
{
    /// <summary>What the process needs beside the .NET heap: the runtime, compiled code and stacks.</summary>
    private const long RuntimeBytes = 128L * 1024 * 1024;

    private const int HeaderBytes = PdfHelper.HeaderBytes;

    private static readonly TimeSpan StartTime = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan WatchInterval = TimeSpan.FromMilliseconds(50);

    private readonly Process _process;
    private readonly IDisposable? _job;
    private readonly long _maxAnswerBytes;
    private readonly CancellationTokenSource _watching = new();
    private readonly Task<bool> _watchdog;
    private readonly Task _errors;
    private readonly long _started = Stopwatch.GetTimestamp();

    /// <summary>
    /// The answers the helper wrote: the number of the request and the text; null text: longer than allowed. One at a time: a helper that
    /// writes answers nobody takes waits, and its memory is not the host's.
    /// </summary>
    private readonly Channel<(long Request, byte[]? Text)> _answers = Channel.CreateBounded<(long, byte[]?)>(
        new BoundedChannelOptions(1) { SingleReader = true, SingleWriter = true });

    private Task _receiving = Task.CompletedTask;

    /// <summary>Bytes the helper wrote after it was ready, and bytes of the answers taken from <see cref="_answers"/>.</summary>
    private long _received, _taken;

    private HelperProcess(Process process, WindowsJob? job, PdfAnalyzerOptions options)
    {
        _process = process;
        _job = job;
        // At most six bytes for a character (\u0000), and the names and numbers of the pages.
        _maxAnswerBytes = Math.Min((6L * options.MaxTextCharacters) + (64L * options.MaxPages) + 65_536, Array.MaxLength);
        _watchdog = WatchMemoryAsync(process, options.MaxMemoryBytes, _watching.Token);
        // A crash writes its stack there. Nobody reads it, but the pipe must not fill up.
        _errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
    }

    /// <summary>Documents given to this process.</summary>
    public int Documents { get; private set; }

    public TimeSpan Age => Stopwatch.GetElapsedTime(_started);

    /// <summary>
    /// The process runs and wrote nothing but the answers that were taken. Only such a helper may get the next document: anything else it
    /// wrote would be taken for the answer of the next one.
    /// </summary>
    public bool IsClean => !_process.HasExited && Interlocked.Read(ref _received) == _taken;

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
        var helper = new HelperProcess(process, job, options);
        var ready = false;
        Exception? refusal = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                job?.Add(process);
            }
            using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            time.CancelAfter(StartTime);
            var greeting = new byte[PdfHelper.Ready.Length];
            var length = await process.StandardOutput.BaseStream.ReadAtLeastAsync(
                greeting, greeting.Length, throwOnEndOfStream: false, time.Token);
            ready = greeting.AsSpan(0, length).SequenceEqual(PdfHelper.Ready);
            if (greeting.AsSpan(0, length).SequenceEqual(PdfHelper.StartedAfterVelopack))
            {
                refusal = new InvalidOperationException(PdfHelper.VelopackStartedFirst);
            }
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
        if (!ready)
        {
            return (null, refusal);
        }
        helper._receiving = helper.ReceiveAsync(process.StandardOutput.BaseStream);
        return (helper, null);
    }

    /// <summary>
    /// Reads one document. Throws <see cref="SourceReadException"/> with <see cref="EngineMessageCodes.SourceDocumentChanged"/> when the
    /// stream has more or fewer bytes than its length.
    /// </summary>
    public async Task<HelperAnswer> ReadAsync(Stream document, PdfAnalyzerOptions options, CancellationToken cancellationToken)
    {
        Documents++;
        var request = BinaryPrimitives.ReadInt64LittleEndian(RandomNumberGenerator.GetBytes(sizeof(long)));
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(options.MaxReadTime);
        try
        {
            await SendAsync(request, document, _process.StandardInput.BaseStream, time.Token);
            (long Request, byte[]? Text) answer;
            try
            {
                answer = await _answers.Reader.ReadAsync(time.Token);
            }
            catch (ChannelClosedException)
            {
                // The process has ended; how it ended says why.
                await _process.WaitForExitAsync(time.Token);
                return new HelperAnswer(await _watchdog ? HelperOutcome.TooMuchMemory : HelperOutcome.Crashed);
            }
            if (answer.Text is null)
            {
                return new HelperAnswer(HelperOutcome.TooMuchOutput);
            }
            _taken += HeaderBytes + answer.Text.Length;
            // A helper answers what it was asked, once; any other answer is not to be trusted.
            if (answer.Request != request)
            {
                return new HelperAnswer(HelperOutcome.Crashed);
            }
            return PdfText.Parse(new MemoryStream(answer.Text)) is { } text
                ? new HelperAnswer(HelperOutcome.Answered, text)
                : new HelperAnswer(HelperOutcome.Crashed);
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
        // A receiver that waits to hand over an answer nobody takes stops with the channel.
        _answers.Writer.TryComplete();
        await _receiving;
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
            options.MinTextLettersPerPage.ToString(CultureInfo.InvariantCulture),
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

    /// <summary>
    /// Sends the number of the request, the length and exactly that many bytes. A stream that ends before or goes on after its length has
    /// changed while it was read; the helper then waits for bytes or holds a file that is not the document, so it must end.
    /// </summary>
    private static async Task SendAsync(long request, Stream document, Stream input, CancellationToken cancellationToken)
    {
        var remaining = checked((int)document.Length);
        var buffer = new byte[1 << 16];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, request);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(sizeof(long)), remaining);
        var count = HeaderBytes;
        while (true)
        {
            try
            {
                await input.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                if (remaining == 0)
                {
                    await input.FlushAsync(cancellationToken);
                    break;
                }
            }
            catch (IOException)
            {
                // The helper is gone; how it ended says why.
                return;
            }
            // Outside: an error of the source is not one of the helper.
            count = await document.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), cancellationToken);
            if (count == 0)
            {
                throw Changed();
            }
            remaining -= count;
        }
        if (await document.ReadAsync(buffer.AsMemory(0, 1), cancellationToken) > 0)
        {
            throw Changed();
        }
    }

    private static SourceReadException Changed() => new(new EngineMessage(EngineMessageCodes.SourceDocumentChanged));

    /// <summary>
    /// Reads everything the helper writes, as answers, until its output ends. It also reads while the helper waits for a document, so that
    /// <see cref="IsClean"/> sees any byte it writes unasked.
    /// </summary>
    private async Task ReceiveAsync(Stream output)
    {
        var header = new byte[HeaderBytes];
        try
        {
            while (await output.ReadAsync(header.AsMemory(0, 1)) == 1)
            {
                Interlocked.Increment(ref _received);
                if (await output.ReadAtLeastAsync(header.AsMemory(1), HeaderBytes - 1, throwOnEndOfStream: false) < HeaderBytes - 1)
                {
                    break;
                }
                Interlocked.Add(ref _received, HeaderBytes - 1);
                var size = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(sizeof(long)));
                if (size < 0 || size > _maxAnswerBytes)
                {
                    await _answers.Writer.WriteAsync((0, null));
                    break;
                }
                var text = new byte[size];
                if (await output.ReadAtLeastAsync(text, size, throwOnEndOfStream: false) < size)
                {
                    break;
                }
                Interlocked.Add(ref _received, size);
                await _answers.Writer.WriteAsync((BinaryPrimitives.ReadInt64LittleEndian(header), text));
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or ChannelClosedException)
        {
            // The process has ended.
        }
        finally
        {
            _answers.Writer.TryComplete();
        }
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
