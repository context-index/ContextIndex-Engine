// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Text;

namespace ContextIndex.Engine.Testing.Processes;

/// <summary>
/// One test of this assembly run in a process of its own, for a test that has to end a process in the middle of its work. The test it starts
/// skips itself unless the variables given here are set.
/// </summary>
internal sealed class ChildTestProcess : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    private readonly Process _process;
    private readonly StringBuilder _output = new();

    public ChildTestProcess(Type type, string test, params (string Name, string Value)[] variables)
    {
        var start = new ProcessStartInfo("dotnet", [type.Assembly.Location, "-method", type.FullName + "." + test])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var (name, value) in variables)
        {
            start.Environment[name] = value;
        }
        _process = Process.Start(start)!;
        _process.OutputDataReceived += Append;
        _process.ErrorDataReceived += Append;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    /// <summary>Waits until <paramref name="reached"/> says that the process is where it has to be; fails when it ends before.</summary>
    public async Task WaitUntilAsync(Func<Task<bool>> reached, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (!await reached())
        {
            if (_process.HasExited || Stopwatch.GetElapsedTime(started) > Limit)
            {
                lock (_output)
                {
                    Assert.Fail($"The child process {(_process.HasExited ? "ended" : "did not get there")}:{Environment.NewLine}{_output}");
                }
            }
            await Task.Delay(5, cancellationToken);
        }
    }

    /// <summary>Ends the process at once, as a crash or the task manager does: no handler of it runs.</summary>
    public async Task KillAsync(CancellationToken cancellationToken)
    {
        Assert.False(_process.HasExited, "The process ended before it was killed.");
        _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync(cancellationToken);
    }

    public void Dispose()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit();
        }
        _process.Dispose();
    }

    private void Append(object sender, DataReceivedEventArgs line)
    {
        lock (_output)
        {
            _output.AppendLine(line.Data);
        }
    }
}
