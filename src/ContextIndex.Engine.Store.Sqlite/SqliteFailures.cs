// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Data;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>Turns SQLite errors into engine exceptions with a stable error code.</summary>
internal static class SqliteFailures
{
    /// <summary>For a stored value that the engine never writes.</summary>
    public static StoreFailureException Damaged() => new(new EngineMessage(EngineMessageCodes.StoreDamaged));

    public static Exception? Translate(Exception exception) => exception is SqliteException sqlite
        ? new StoreFailureException(MessageOf(sqlite), sqlite)
        : null;

    /// <summary>A file that could not be read outside SQLite (the header of an index file).</summary>
    public static StoreFailureException AccessFailed(Exception exception) =>
        new(new EngineMessage(EngineMessageCodes.StoreAccessFailed), exception);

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
            or ArgumentException or InvalidOperationException or DataException)
        {
            throw new StoreFailureException(new EngineMessage(EngineMessageCodes.StoreDamaged), exception);
        }
    }

    /// <summary>As <see cref="Stored{TReader, T}"/>, for a query that converts the values itself. It must not run code of the caller.</summary>
    public static async Task<T> StoredAsync<T>(Task<T> query)
    {
        try
        {
            return await query;
        }
        catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException or DataException)
        {
            throw new StoreFailureException(new EngineMessage(EngineMessageCodes.StoreDamaged), exception);
        }
    }

    private static EngineMessage MessageOf(SqliteException exception) => exception.SqliteErrorCode switch
    {
        SQLitePCL.raw.SQLITE_BUSY or SQLitePCL.raw.SQLITE_LOCKED => new(EngineMessageCodes.StoreBusy),
        SQLitePCL.raw.SQLITE_CORRUPT or SQLitePCL.raw.SQLITE_NOTADB => new(EngineMessageCodes.StoreDamaged),
        SQLitePCL.raw.SQLITE_FULL => new(EngineMessageCodes.StoreFull),
        SQLitePCL.raw.SQLITE_PERM or SQLitePCL.raw.SQLITE_READONLY or SQLitePCL.raw.SQLITE_IOERR or SQLitePCL.raw.SQLITE_CANTOPEN =>
            new(EngineMessageCodes.StoreAccessFailed),
        var code => EngineMessage.Create(EngineMessageCodes.StoreFailed, ("Error", "SQLite " + code)),
    };
}
