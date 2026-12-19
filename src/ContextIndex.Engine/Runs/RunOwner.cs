// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace ContextIndex.Engine.Runs;

/// <summary>
/// Identifies the process of a run: hashed computer name, process id and process start time (a process id alone is reused).
/// </summary>
internal static class RunOwner
{
    /// <summary>Linux derives the start time from the clock; readings in two processes can differ slightly.</summary>
    private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(2);

    private static readonly string Machine = ContentHash.Compute(Environment.MachineName)[..16];

    public static string Current { get; } = CreateCurrent();

    public static string Format(int processId, DateTime startedUtc) =>
        string.Create(CultureInfo.InvariantCulture, $"{Machine}:{processId}:{startedUtc.Ticks}");

    /// <summary>False only when the process has certainly ended. Another computer or an unknown format counts as alive.</summary>
    public static bool IsAlive(string owner)
    {
        var parts = owner.Split(':');
        if (parts.Length != 3 || parts[0] != Machine
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
            || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var startTicks))
        {
            return true;
        }
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited
                && Math.Abs(process.StartTime.ToUniversalTime().Ticks - startTicks) <= StartTolerance.Ticks;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return false; // No such process, or it ended just now.
        }
        catch (Exception exception) when (exception is Win32Exception or NotSupportedException)
        {
            return true; // It exists and may not be inspected (another user's process).
        }
    }

    private static string CreateCurrent()
    {
        using var process = Process.GetCurrentProcess();
        return Format(process.Id, process.StartTime.ToUniversalTime());
    }
}
