// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>The counters Windows keeps for the graphics processors, as far as they belong to this process.</summary>
internal sealed partial class GpuCounters : IDisposable
{
    private readonly nint _query;
    private readonly nint[] _counters;

    public GpuCounters(params string[] paths)
    {
        Check(PdhOpenQuery(null, 0, out _query));
        _counters = [.. paths.Select(path =>
        {
            Check(PdhAddEnglishCounter(_query, path, 0, out var counter));
            return counter;
        })];
    }

    /// <summary>Takes a sample. A counter of a share needs two, and is the mean between them.</summary>
    public void Collect() => Check(PdhCollectQueryData(_query));

    /// <summary>The values of a counter by instance: <c>pid_1234_luid_..._phys_0</c>, for an engine also its number and kind.</summary>
    public unsafe Dictionary<string, double> Read(int counter)
    {
        const uint asDouble = 0x200, withoutCap = 0x8000, moreData = 0x800007D2, noData = 0x800007D5;
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        uint size = 0;
        var result = PdhGetFormattedCounterArray(_counters[counter], asDouble | withoutCap, ref size, out _, null);
        if (result != moreData)
        {
            Assert.True(result is 0 or noData, $"PDH: {result:x8}");
            return values;
        }
        var buffer = new byte[size + 4096];
        size = (uint)buffer.Length;
        fixed (byte* start = buffer)
        {
            Check(PdhGetFormattedCounterArray(_counters[counter], asDouble | withoutCap, ref size, out var count, start));
            for (var item = 0; item < count; item++)
            {
                // PDH_FMT_COUNTERVALUE_ITEM: the name, the state, the value. State 0 and 1: valid.
                var at = start + (item * 24);
                var name = Marshal.PtrToStringUni(*(nint*)at)!;
                if (*(uint*)(at + 8) <= 1 && name.StartsWith($"pid_{Environment.ProcessId}_", StringComparison.Ordinal))
                {
                    values[name] = values.GetValueOrDefault(name) + *(double*)(at + 16);
                }
            }
        }
        return values;
    }

    public void Dispose() => _ = PdhCloseQuery(_query);

    private static void Check(uint result) => Assert.True(result == 0, $"PDH: {result:x8}");

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhOpenQuery(string? source, nint data, out nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounter(nint query, string path, nint data, out nint counter);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCloseQuery(nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static unsafe partial uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint size, out uint count, byte* items);
}
