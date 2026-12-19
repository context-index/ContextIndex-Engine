// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.WebSearch;

/// <summary>Keeps a pause between the starts of two requests to one host.</summary>
internal sealed class HostRateLimiter(TimeSpan interval, TimeProvider time)
{
    private const int PruneAbove = 1024;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _free = new(StringComparer.OrdinalIgnoreCase);
    private readonly long _interval = (long)(interval.TotalSeconds * time.TimestampFrequency);

    /// <summary>The hosts that are remembered.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _free.Count;
            }
        }
    }

    /// <summary>Takes the next free place and returns the time until it; null when it is not free within <paramref name="longest"/>.</summary>
    public TimeSpan? Reserve(string host, TimeSpan longest)
    {
        if (_interval == 0)
        {
            return TimeSpan.Zero;
        }
        lock (_gate)
        {
            var now = time.GetTimestamp();
            var start = _free.TryGetValue(host, out var free) ? Math.Max(free, now) : now;
            var wait = time.GetElapsedTime(now, start);
            if (wait >= longest)
            {
                return null;
            }
            if (_free.Count >= PruneAbove)
            {
                foreach (var (old, until) in _free)
                {
                    if (until <= now)
                    {
                        _free.Remove(old);
                    }
                }
            }
            _free[host] = start + _interval;
            return wait;
        }
    }
}
