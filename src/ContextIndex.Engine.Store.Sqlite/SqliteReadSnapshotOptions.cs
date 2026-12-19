// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>Options of the read transactions behind <see cref="SqliteIndexStore"/>'s read snapshots.</summary>
public sealed record SqliteReadSnapshotOptions
{
    public static SqliteReadSnapshotOptions Default { get; } = new();

    /// <summary>
    /// Time without a read after which a snapshot is closed: a held read transaction keeps the write-ahead log from being reset, so
    /// the log grows with every write. <see cref="Timeout.InfiniteTimeSpan"/> turns it off.
    /// </summary>
    public TimeSpan IdleTimeout
    {
        get;
        init => field = value > TimeSpan.Zero || value == Timeout.InfiniteTimeSpan
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value));
    } = TimeSpan.FromMinutes(1);

    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
