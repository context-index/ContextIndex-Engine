// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>
/// Turns Npgsql errors into engine exceptions with a stable error code. The message names only the SQLSTATE: the server's own text can
/// contain names, values and addresses and stays in the inner exception.
/// </summary>
internal static class PostgreSqlFailures
{
    /// <summary>For a stored value that the engine never writes.</summary>
    public static StoreFailureException Damaged() => new(new EngineMessage(EngineMessageCodes.StoreDamaged));

    public static Exception? Translate(Exception exception) => exception is NpgsqlException npgsql
        ? new StoreFailureException(MessageOf(npgsql), npgsql)
        : null;

    /// <summary>A server that cannot hold an index.</summary>
    public static StoreFailureException Unusable(string reason, Exception? exception = null) =>
        new(EngineMessage.Create(EngineMessageCodes.StoreFailed, ("Error", reason)), exception);

    /// <summary>Whether ending a transaction failed only because its connection is lost: the server has ended it then.</summary>
    public static bool IsConnectionGone(Exception exception) => exception is NpgsqlException or InvalidOperationException;

    /// <summary>Runs an operation of a class that has no <c>TranslateFailure</c> hook.</summary>
    public static async ValueTask<T> GuardAsync<T>(Func<ValueTask<T>> operation)
    {
        try
        {
            return await operation();
        }
        catch (NpgsqlException exception)
        {
            throw Translate(exception)!;
        }
    }

    /// <summary>
    /// Reads a row the engine wrote. A value in another form means that the index was damaged or changed by something else.
    /// </summary>
    public static T Stored<TReader, T>(TReader reader, Func<TReader, T> read)
    {
        try
        {
            return read(reader);
        }
        catch (Exception exception) when (exception is FormatException or JsonException or InvalidCastException or OverflowException
            or ArgumentException or InvalidOperationException)
        {
            throw new StoreFailureException(new EngineMessage(EngineMessageCodes.StoreDamaged), exception);
        }
    }

    private static EngineMessage MessageOf(NpgsqlException exception) => exception is not PostgresException
        ? new(EngineMessageCodes.StoreAccessFailed)
        : exception.SqlState switch
        {
            // Lock timeout, deadlock, serialization failure, too many connections.
            PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure
                or PostgresErrorCodes.TooManyConnections => new(EngineMessageCodes.StoreBusy),
            PostgresErrorCodes.DataCorrupted or PostgresErrorCodes.IndexCorrupted => new(EngineMessageCodes.StoreDamaged),
            PostgresErrorCodes.DiskFull => new(EngineMessageCodes.StoreFull),
            PostgresErrorCodes.InsufficientPrivilege or PostgresErrorCodes.InvalidCatalogName or PostgresErrorCodes.ReadOnlySqlTransaction
                or PostgresErrorCodes.IoError => new(EngineMessageCodes.StoreAccessFailed),
            // Connection failures, refused logins, a server that shuts down.
            ['0', '8', ..] or ['2', '8', ..] or ['5', '7', 'P', ..] => new(EngineMessageCodes.StoreAccessFailed),
            var state => EngineMessage.Create(EngineMessageCodes.StoreFailed, ("Error", "PostgreSQL " + state)),
        };
}
