// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Vectors;

/// <summary>
/// One memory limit for many <see cref="InMemoryVectorIndex"/>es: pass it as
/// <see cref="InMemoryVectorIndexOptions.Budget"/>. When the loaded indexes exceed <see cref="MaxBytes"/>, the least recently searched
/// ones unload; they load again at their next search. An index that is larger than the whole budget is not kept: every search loads
/// it. The budget counts what stays loaded (<see cref="InMemoryVectorIndex.LoadedBytes"/>, an approximation), not what running
/// searches are still loading or reading.
/// </summary>
public sealed class VectorMemoryBudget
{
    private readonly Lock _gate = new();
    private readonly Dictionary<InMemoryVectorIndex, (long Bytes, long LastUse)> _loaded = [];
    private long _loadedBytes;
    private long _clock;

    /// <summary>Creates a limit of <paramref name="maxBytes"/> bytes.</summary>
    public VectorMemoryBudget(long maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);
        MaxBytes = maxBytes;
    }

    /// <summary>The limit in bytes.</summary>
    public long MaxBytes { get; }

    /// <summary>The bytes of all loaded indexes; never above <see cref="MaxBytes"/>.</summary>
    public long LoadedBytes
    {
        get
        {
            lock (_gate)
            {
                return _loadedBytes;
            }
        }
    }

    /// <summary>Unloads every index, for example under memory pressure. Returns how many were loaded.</summary>
    public int UnloadAll()
    {
        lock (_gate)
        {
            var count = _loaded.Count;
            foreach (var index in _loaded.Keys)
            {
                index.Drop();
            }
            _loaded.Clear();
            _loadedBytes = 0;
            return count;
        }
    }

    internal void Touch(InMemoryVectorIndex index)
    {
        lock (_gate)
        {
            if (_loaded.TryGetValue(index, out var entry))
            {
                _loaded[index] = entry with { LastUse = ++_clock };
            }
        }
    }

    /// <summary>
    /// Publishes what <paramref name="index"/> holds now and unloads others until the budget fits. The index changes its state under
    /// the budget's lock, so the count always matches what is loaded.
    /// </summary>
    internal void Update(InMemoryVectorIndex index, long bytes, Action publish)
    {
        lock (_gate)
        {
            publish();
            Forget(index);
            if (bytes <= 0)
            {
                return;
            }
            _loaded[index] = (bytes, ++_clock);
            _loadedBytes += bytes;
            while (_loadedBytes > MaxBytes)
            {
                // The index itself is the most recently used one: it goes last.
                var victim = _loaded.MinBy(entry => entry.Value.LastUse).Key;
                victim.Drop();
                Forget(victim);
            }
        }
    }

    private void Forget(InMemoryVectorIndex index)
    {
        if (_loaded.Remove(index, out var entry))
        {
            _loadedBytes -= entry.Bytes;
        }
    }
}
