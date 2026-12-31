// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>
/// How a store built on this package turns a PostgreSQL error into an engine exception with a stable code: no real full disk, lock or
/// corrupted index is needed, only the SQLSTATE PostgreSQL itself would report for one.
/// </summary>
public sealed class PostgreSqlFailuresTests
{
    private static PostgresException Of(string sqlState) => new(messageText: "message", severity: "ERROR", invariantSeverity: "ERROR", sqlState: sqlState);

    [Fact]
    public void A_full_disk_is_told_apart_from_other_failures() => Assert.Equal(EngineMessageCodes.StoreFull, Translated(PostgresErrorCodes.DiskFull));

    [Theory]
    [InlineData(PostgresErrorCodes.LockNotAvailable)]
    [InlineData(PostgresErrorCodes.DeadlockDetected)]
    [InlineData(PostgresErrorCodes.SerializationFailure)]
    [InlineData(PostgresErrorCodes.TooManyConnections)]
    public void A_busy_server_is_its_own_code(string sqlState) => Assert.Equal(EngineMessageCodes.StoreBusy, Translated(sqlState));

    [Theory]
    [InlineData(PostgresErrorCodes.DataCorrupted)]
    [InlineData(PostgresErrorCodes.IndexCorrupted)]
    public void A_damaged_index_is_its_own_code(string sqlState) => Assert.Equal(EngineMessageCodes.StoreDamaged, Translated(sqlState));

    [Theory]
    [InlineData(PostgresErrorCodes.InsufficientPrivilege)]
    [InlineData(PostgresErrorCodes.InvalidCatalogName)]
    [InlineData(PostgresErrorCodes.ReadOnlySqlTransaction)]
    [InlineData(PostgresErrorCodes.IoError)]
    public void A_server_that_cannot_be_reached_is_its_own_code(string sqlState) => Assert.Equal(EngineMessageCodes.StoreAccessFailed, Translated(sqlState));

    [Fact]
    public void An_unmapped_sql_state_is_the_generic_failure() => Assert.Equal(EngineMessageCodes.StoreFailed, Translated("99999"));

    [Fact]
    public void A_connection_failure_without_a_postgres_exception_cannot_be_reached() =>
        Assert.Equal(EngineMessageCodes.StoreAccessFailed, Translated(new NpgsqlException("lost")));

    [Fact]
    public void An_exception_that_is_not_from_npgsql_is_not_translated() => Assert.Null(PostgreSqlFailures.Translate(new InvalidOperationException()));

    private static string Translated(string sqlState) => Translated(Of(sqlState));

    private static string Translated(NpgsqlException exception) =>
        ((StoreFailureException)PostgreSqlFailures.Translate(exception)!).ErrorCode;
}
