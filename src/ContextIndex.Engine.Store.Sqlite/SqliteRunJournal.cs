// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text.Json;
using ContextIndex.Engine.Runs;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>
/// A run journal in an SQLite file. Use a file of its own: in the index file, the journal has to wait for long index writes. It also
/// works there, and the history then survives a schema reset of the index. The table is created on first use.
/// </summary>
public sealed class SqliteRunJournal : IRunJournal, IAsyncDisposable
{
    // The version is part of the name, because user_version belongs to the index schema.
    internal const string TableName = "run_journal_1";

    private const string CreateTable = """
        CREATE TABLE IF NOT EXISTS run_journal_1(
            id TEXT PRIMARY KEY,
            collection_id TEXT NOT NULL,
            source_id TEXT,
            state TEXT NOT NULL,
            owner TEXT,
            started_ticks INTEGER NOT NULL,
            finished_ticks INTEGER,
            duration_ticks INTEGER,
            reason_code TEXT,
            counts TEXT NOT NULL,
            stages TEXT NOT NULL) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS run_journal_1_started ON run_journal_1(started_ticks);
        """;

    private const string Insert = """
        INSERT INTO run_journal_1(
            id, collection_id, source_id, state, owner, started_ticks, finished_ticks, duration_ticks, reason_code, counts, stages)
        VALUES(
            @Id, @CollectionId, @SourceId, @State, @Owner, @StartedTicks, @FinishedTicks, @DurationTicks, @ReasonCode, @Counts, @Stages)
        """;

    private const string Select = """
        SELECT id AS Id, collection_id AS CollectionId, source_id AS SourceId, state AS State, owner AS Owner,
            started_ticks AS StartedTicks, finished_ticks AS FinishedTicks, duration_ticks AS DurationTicks,
            reason_code AS ReasonCode, counts AS Counts, stages AS Stages
        FROM run_journal_1
        """;

    private readonly string _connectionString;
    private readonly SemaphoreSlim _createGate = new(1, 1);
    private volatile bool _created;

    /// <summary>Creates a journal in a database file; the file is created when it is first needed.</summary>
    public SqliteRunJournal(string databasePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(databasePath);
        DatabasePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = true, DefaultTimeout = 5 }.ToString();
    }

    /// <summary>Path of the database file.</summary>
    public string DatabasePath { get; }

    /// <inheritdoc/>
    public async ValueTask StartAsync(IndexRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        CollectionId.ThrowIfInvalid(run.CollectionId);
        if (run.State != IndexRunState.Running)
        {
            throw new ArgumentException("A run starts in state Running.", nameof(run));
        }
        var added = await TranslateAsync(async () =>
        {
            await using var connection = await OpenAsync(cancellationToken);
            return await connection.ExecuteAsync(new CommandDefinition(
                Insert + " ON CONFLICT(id) DO NOTHING;", Row.From(run), cancellationToken: cancellationToken));
        });
        if (added == 0)
        {
            throw new InvalidOperationException("The run is already in the journal.");
        }
    }

    /// <inheritdoc/>
    public async ValueTask<bool> FinishAsync(IndexRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        CollectionId.ThrowIfInvalid(run.CollectionId);
        if (run.State == IndexRunState.Running)
        {
            throw new ArgumentException("A run ends in a terminal state.", nameof(run));
        }
        return await TranslateAsync(async () =>
        {
            await using var connection = await OpenAsync(cancellationToken);
            // One statement, so that two processes cannot both end the run.
            var changed = await connection.ExecuteAsync(new CommandDefinition(
                Insert + $"""
                 ON CONFLICT(id) DO UPDATE SET
                    state = excluded.state, finished_ticks = excluded.finished_ticks, duration_ticks = excluded.duration_ticks,
                    reason_code = excluded.reason_code, counts = excluded.counts, stages = excluded.stages
                WHERE run_journal_1.state = '{nameof(IndexRunState.Running)}';
                """,
                Row.From(run), cancellationToken: cancellationToken));
            return changed > 0;
        });
    }

    /// <inheritdoc/>
    public async ValueTask<IndexRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        return await TranslateAsync(async () =>
        {
            await using var connection = await OpenAsync(cancellationToken);
            var row = await SqliteFailures.StoredAsync(connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
                Select + " WHERE id = @id;", new { id = Text(runId) }, cancellationToken: cancellationToken)));
            return row is null ? null : SqliteFailures.Stored(row, static row => row.ToRun());
        });
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<IndexRun>> ListAsync(RunListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, RunListQuery.MaxLimit, nameof(query));
        return await TranslateAsync<IReadOnlyList<IndexRun>>(async () =>
        {
            await using var connection = await OpenAsync(cancellationToken);
            var rows = await SqliteFailures.StoredAsync(connection.QueryAsync<Row>(new CommandDefinition(
                Select + """
                 WHERE (@collectionId IS NULL OR collection_id = @collectionId) AND (@state IS NULL OR state = @state)
                ORDER BY started_ticks DESC, id LIMIT @limit;
                """,
                new { collectionId = query.CollectionId, state = query.State?.ToString(), limit = query.Limit },
                cancellationToken: cancellationToken)));
            return [.. rows.Select(row => SqliteFailures.Stored(row, static row => row.ToRun()))];
        });
    }

    /// <summary>Closes the pooled connections, so that the file can be moved or deleted.</summary>
    public ValueTask DisposeAsync()
    {
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
        return ValueTask.CompletedTask;
    }

    private static async ValueTask<T> TranslateAsync<T>(Func<ValueTask<T>> operation)
    {
        try
        {
            return await operation();
        }
        catch (SqliteException exception)
        {
            throw SqliteFailures.Translate(exception)!;
        }
    }

    private async ValueTask<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            if (!_created)
            {
                await CreateAsync(connection, cancellationToken);
            }
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async ValueTask CreateAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await _createGate.WaitAsync(cancellationToken);
        try
        {
            if (!_created)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "PRAGMA journal_mode = WAL; " + CreateTable, cancellationToken: cancellationToken));
                _created = true;
            }
        }
        finally
        {
            _createGate.Release();
        }
    }

    private static string Text(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private sealed class Row
    {
        public string Id { get; set; } = string.Empty;

        public string CollectionId { get; set; } = string.Empty;

        public string? SourceId { get; set; }

        public string State { get; set; } = string.Empty;

        public string? Owner { get; set; }

        public long StartedTicks { get; set; }

        public long? FinishedTicks { get; set; }

        public long? DurationTicks { get; set; }

        public string? ReasonCode { get; set; }

        public string Counts { get; set; } = string.Empty;

        public string Stages { get; set; } = string.Empty;

        public static Row From(IndexRun run) => new()
        {
            Id = Text(run.Id),
            CollectionId = run.CollectionId,
            SourceId = run.SourceId is { } source ? Text(source) : null,
            State = run.State.ToString(),
            Owner = run.Owner,
            StartedTicks = run.StartedAt.UtcTicks,
            FinishedTicks = run.FinishedAt?.UtcTicks,
            DurationTicks = run.Duration?.Ticks,
            ReasonCode = run.ReasonCode,
            Counts = JsonSerializer.Serialize(run.Counts),
            Stages = JsonSerializer.Serialize(run.Stages),
        };

        public IndexRun ToRun() => new()
        {
            Id = Guid.ParseExact(Id, "D"),
            CollectionId = CollectionId,
            SourceId = SourceId is null ? null : Guid.ParseExact(SourceId, "D"),
            State = Enum.Parse<IndexRunState>(State),
            Owner = Owner,
            StartedAt = new DateTimeOffset(StartedTicks, TimeSpan.Zero),
            FinishedAt = FinishedTicks is { } finished ? new DateTimeOffset(finished, TimeSpan.Zero) : null,
            Duration = DurationTicks is { } duration ? TimeSpan.FromTicks(duration) : null,
            ReasonCode = ReasonCode,
            Counts = JsonSerializer.Deserialize<RunCounts>(Counts) ?? RunCounts.Empty,
            Stages = JsonSerializer.Deserialize<List<RunStage>>(Stages) ?? [],
        };
    }
}
