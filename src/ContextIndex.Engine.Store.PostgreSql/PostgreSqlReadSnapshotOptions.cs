// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>Options of the read transactions behind <see cref="PostgreSqlIndexStore"/>'s read snapshots.</summary>
public sealed record PostgreSqlReadSnapshotOptions
{
    /// <summary>The default options.</summary>
    public static PostgreSqlReadSnapshotOptions Default { get; } = new();

    /// <summary>
    /// Time without a read after which a snapshot is closed: a held read transaction occupies a connection and keeps the server from
    /// removing old rows. <see cref="Timeout.InfiniteTimeSpan"/> turns it off.
    /// </summary>
    public TimeSpan IdleTimeout
    {
        get;
        init => field = value > TimeSpan.Zero || value == Timeout.InfiniteTimeSpan
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value));
    } = TimeSpan.FromMinutes(1);

    /// <summary>The clock; replaced in tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
