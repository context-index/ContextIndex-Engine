// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>
/// An index file of an older schema version that cannot be converted, just before the store discards its content
/// (<see cref="SqliteIndexStore.BeforeReset"/>). Nobody
/// else can write to the file meanwhile.
/// </summary>
public sealed class SqliteOutdatedIndex
{
    private volatile bool _isOver;

    internal SqliteOutdatedIndex(string databasePath, long schemaVersion)
    {
        DatabasePath = databasePath;
        SchemaVersion = schemaVersion;
    }

    /// <summary>
    /// The index file. A copy of the file alone can lack the latest writes, which may still be in the write-ahead log beside it: use
    /// <see cref="CopyToAsync"/>.
    /// </summary>
    public string DatabasePath { get; }

    /// <summary>The schema version of the content.</summary>
    public long SchemaVersion { get; }

    /// <summary>
    /// Writes the complete old content to a new SQLite file, with every table as it is: protected values stay protected. The file belongs to the
    /// application; the engine never opens or deletes it.
    /// </summary>
    /// <param name="path">The new file. An existing one is never replaced.</param>
    /// <param name="cancellationToken">Cancels before the copy begins; a copy that runs is finished.</param>
    /// <exception cref="IOException">The file exists or cannot be created.</exception>
    /// <exception cref="InvalidOperationException">The callback has ended.</exception>
    public async ValueTask CopyToAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (_isOver)
        {
            throw new InvalidOperationException("The old content can be copied only inside the callback.");
        }
        var target = Path.GetFullPath(path);
        // Creates the file or fails: SQLite takes an empty file for a new database.
        await using (new FileStream(target, FileMode.CreateNew, FileAccess.Write))
        {
        }
        try
        {
            // A copy of a large file takes a while: not on the caller's thread.
            await Task.Run(() => Copy(DatabasePath, target), CancellationToken.None);
        }
        catch
        {
            File.Delete(target);
            throw;
        }
    }

    internal void End() => _isOver = true;

    private static void Copy(string source, string target)
    {
        // A reader of its own: the writer that is about to reset the file has written nothing yet.
        using var from = Open(source, SqliteOpenMode.ReadOnly);
        using var to = Open(target, SqliteOpenMode.ReadWrite);
        from.BackupDatabase(to);
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = (int)EditionSeal.LockWait.TotalSeconds,
        }.ToString());
        connection.Open();
        return connection;
    }
}
