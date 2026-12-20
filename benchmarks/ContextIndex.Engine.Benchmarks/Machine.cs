// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>What the numbers were measured on. Only facts the process can read itself; no computer, user or folder name.</summary>
internal static class Machine
{
    public static string Summary => string.Create(CultureInfo.InvariantCulture,
        $"Machine: {Processor}, {Environment.ProcessorCount} logical CPUs, {TotalMemoryBytes / 1048576} MB RAM, {RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}; Release build: {!IsDebug}");

    public static long TotalMemoryBytes => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    public static bool IsDebug =>
#if DEBUG
        true;
#else
        false;
#endif

    public static string Processor
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return (Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string)?.Trim() ?? "unknown";
            }
            const string info = "/proc/cpuinfo";
            return (File.Exists(info) ? File.ReadLines(info).FirstOrDefault(line => line.StartsWith("model name", StringComparison.Ordinal)) : null)
                ?.Split(':', 2)[1].Trim() ?? "unknown";
        }
    }

    /// <summary>Share of the physical memory in use by all programs, in percent; null when the system does not say.</summary>
    public static double? MemoryLoadPercent
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
                return GlobalMemoryStatusEx(ref status) ? status.Load : null;
            }
            if (!File.Exists("/proc/meminfo"))
            {
                return null;
            }
            var values = File.ReadLines("/proc/meminfo").Select(line => line.Split([':', ' '], StringSplitOptions.RemoveEmptyEntries))
                .ToDictionary(parts => parts[0], parts => double.Parse(parts[1], CultureInfo.InvariantCulture), StringComparer.Ordinal);
            return 100 * (1 - values["MemAvailable"] / values["MemTotal"]);
        }
    }

    /// <summary>
    /// The speed of the disk the data lies on: sequential writing and reading back 1 GB (the read may come from the cache of the system), and the
    /// median time of 200 small writes that are flushed to the disk, which is what a commit costs.
    /// </summary>
    public static (double WriteMegabytesPerSecond, double FlushedWriteMilliseconds) ProbeDisk(string folder)
    {
        var path = Path.Combine(folder, "disk-probe.tmp");
        try
        {
            var block = new byte[4 * 1024 * 1024];
            new Random(1).NextBytes(block);
            var watch = Stopwatch.StartNew();
            using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1))
            {
                for (var i = 0; i < 256; i++)
                {
                    file.Write(block);
                }
                file.Flush(flushToDisk: true);
            }
            var megabytesPerSecond = 1024 / watch.Elapsed.TotalSeconds;
            var times = new double[200];
            using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1))
            {
                for (var i = 0; i < times.Length; i++)
                {
                    watch.Restart();
                    file.Write(block.AsSpan(0, 4096));
                    file.Flush(flushToDisk: true);
                    times[i] = watch.Elapsed.TotalMilliseconds;
                }
            }
            return (megabytesPerSecond, Statistics.Percentile(times, 0.5));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

internal static class Statistics
{
    /// <summary>Nearest rank: the smallest value that at least this share of the values does not exceed.</summary>
    public static double Percentile(IEnumerable<double> values, double share)
    {
        var sorted = values.Order().ToArray();
        return sorted[Math.Clamp((int)Math.Ceiling(share * sorted.Length) - 1, 0, sorted.Length - 1)];
    }
}
