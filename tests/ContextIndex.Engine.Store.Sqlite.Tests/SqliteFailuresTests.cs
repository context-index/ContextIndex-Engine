// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>
/// How a store built on this package turns an SQLite error into an engine exception with a stable code: no real full disk, lock or damaged
/// file is needed, only the error code SQLite itself would report for one.
/// </summary>
public sealed class SqliteFailuresTests
{
    private static SqliteException Of(int errorCode) => new("message", errorCode);

    [Fact]
    public void A_full_disk_is_told_apart_from_other_failures() =>
        Assert.Equal(EngineMessageCodes.StoreFull, Translated(SQLitePCL.raw.SQLITE_FULL));

    [Theory]
    [InlineData(SQLitePCL.raw.SQLITE_BUSY)]
    [InlineData(SQLitePCL.raw.SQLITE_LOCKED)]
    public void A_busy_database_is_its_own_code(int errorCode) => Assert.Equal(EngineMessageCodes.StoreBusy, Translated(errorCode));

    [Theory]
    [InlineData(SQLitePCL.raw.SQLITE_CORRUPT)]
    [InlineData(SQLitePCL.raw.SQLITE_NOTADB)]
    public void A_damaged_file_is_its_own_code(int errorCode) => Assert.Equal(EngineMessageCodes.StoreDamaged, Translated(errorCode));

    [Theory]
    [InlineData(SQLitePCL.raw.SQLITE_PERM)]
    [InlineData(SQLitePCL.raw.SQLITE_READONLY)]
    [InlineData(SQLitePCL.raw.SQLITE_IOERR)]
    [InlineData(SQLitePCL.raw.SQLITE_CANTOPEN)]
    public void A_file_that_cannot_be_reached_is_its_own_code(int errorCode) => Assert.Equal(EngineMessageCodes.StoreAccessFailed, Translated(errorCode));

    [Fact]
    public void An_unmapped_error_is_the_generic_failure() => Assert.Equal(EngineMessageCodes.StoreFailed, Translated(SQLitePCL.raw.SQLITE_MISUSE));

    [Fact]
    public void An_exception_that_is_not_from_sqlite_is_not_translated() => Assert.Null(SqliteFailures.Translate(new InvalidOperationException()));

    private static string Translated(int errorCode) =>
        ((StoreFailureException)SqliteFailures.Translate(Of(errorCode))!).ErrorCode;
}
