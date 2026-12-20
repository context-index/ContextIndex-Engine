// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Runs;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>
/// A run journal in a PostgreSQL schema. It can use the schema of an index: the history then survives a schema reset, and it never
/// waits for index writes. The table is created on first use.
/// </summary>
public sealed class PostgreSqlRunJournal : IRunJournal
{
    private const string Columns =
        "id, collection_id, source_id, state, owner, started_ticks, finished_ticks, duration_ticks, reason_code, counts, stages";

    private readonly NpgsqlDataSource _source;
    private readonly PostgreSqlSchema _schema;
    private readonly string _table;
    private volatile bool _created;

    /// <summary>Creates a journal in a schema; the schema and the table are created when they are first needed.</summary>
    /// <param name="dataSource">The connections. The journal never disposes it.</param>
    /// <param name="schema">The schema, with the rules of <see cref="PostgreSqlIndexStore(NpgsqlDataSource, string)"/>.</param>
    public PostgreSqlRunJournal(NpgsqlDataSource dataSource, string schema = PostgreSqlIndexStore.DefaultSchema)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _schema = new PostgreSqlSchema(schema);
        _source = dataSource;
        // The version is part of the name: the journal is not reset with the index.
        _table = _schema.Name + ".run_journal_1";
    }

    /// <inheritdoc/>
    public async ValueTask StartAsync(IndexRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        CollectionId.ThrowIfInvalid(run.CollectionId);
        if (run.State != IndexRunState.Running)
        {
            throw new ArgumentException("A run starts in state Running.", nameof(run));
        }
        if (await WriteAsync(run, "ON CONFLICT (id) DO NOTHING", cancellationToken) == 0)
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
        // One statement, so that two processes cannot both end the run.
        return await WriteAsync(run, $"""
            ON CONFLICT (id) DO UPDATE SET
                state = excluded.state, finished_ticks = excluded.finished_ticks, duration_ticks = excluded.duration_ticks,
                reason_code = excluded.reason_code, counts = excluded.counts, stages = excluded.stages
            WHERE j.state = '{nameof(IndexRunState.Running)}'
            """, cancellationToken) > 0;
    }

    /// <inheritdoc/>
    public async ValueTask<IndexRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default) =>
        (await ReadAsync("WHERE id = $1", [runId], cancellationToken)).SingleOrDefault();

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<IndexRun>> ListAsync(RunListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, RunListQuery.MaxLimit, nameof(query));
        return await ReadAsync(
            "WHERE ($1 IS NULL OR collection_id = $1) AND ($2 IS NULL OR state = $2) ORDER BY started_ticks DESC, id LIMIT $3",
            [Sql.Text(query.CollectionId), Sql.Text(query.State?.ToString()), query.Limit], cancellationToken);
    }

    private ValueTask<int> WriteAsync(IndexRun run, string onConflict, CancellationToken cancellationToken) =>
        PostgreSqlFailures.GuardAsync(async () =>
        {
            await using var connection = await OpenAsync(cancellationToken);
            return await connection.ExecuteAsync(
                $"INSERT INTO {_table} AS j ({Columns}) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11) {onConflict}",
                [
                    run.Id, run.CollectionId, run.SourceId ?? (object)System.Data.DbType.Guid, run.State.ToString(), Sql.Text(run.Owner),
                    run.StartedAt.UtcTicks, run.FinishedAt?.UtcTicks ?? (object)System.Data.DbType.Int64,
                    run.Duration?.Ticks ?? (object)System.Data.DbType.Int64, Sql.Text(run.ReasonCode),
                    JsonSerializer.Serialize(run.Counts), JsonSerializer.Serialize(run.Stages),
                ],
                cancellationToken);
        });

    private ValueTask<List<IndexRun>> ReadAsync(string where, object[] values, CancellationToken cancellationToken) =>
        PostgreSqlFailures.GuardAsync(async () =>
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = connection.Command($"SELECT {Columns} FROM {_table} {where}", values);
            var runs = new List<IndexRun>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                runs.Add(ReadRun(reader));
            }
            return runs;
        });

    private static IndexRun ReadRun(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetGuid(0),
        CollectionId = reader.GetString(1),
        SourceId = reader.IsDBNull(2) ? null : reader.GetGuid(2),
        State = Enum.Parse<IndexRunState>(reader.GetString(3)),
        Owner = reader.GetText(4),
        StartedAt = new DateTimeOffset(reader.GetInt64(5), TimeSpan.Zero),
        FinishedAt = reader.IsDBNull(6) ? null : new DateTimeOffset(reader.GetInt64(6), TimeSpan.Zero),
        Duration = reader.IsDBNull(7) ? null : TimeSpan.FromTicks(reader.GetInt64(7)),
        ReasonCode = reader.GetText(8),
        Counts = JsonSerializer.Deserialize<RunCounts>(reader.GetString(9)) ?? RunCounts.Empty,
        Stages = JsonSerializer.Deserialize<List<RunStage>>(reader.GetString(10)) ?? [],
    };

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = await _source.OpenConnectionAsync(cancellationToken);
        try
        {
            if (!_created)
            {
                await CreateAsync(connection, cancellationToken);
                _created = true;
            }
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task CreateAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        if (await connection.ScalarAsync<bool>("SELECT to_regclass($1) IS NOT NULL", [_table], cancellationToken))
        {
            return;
        }
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Also takes the setup lock, so that journals starting together create the table once.
        await _schema.CreateSchemaAsync(connection, cancellationToken);
        await connection.ExecuteAsync(
            $"""
            CREATE TABLE IF NOT EXISTS {_table}(
                id uuid PRIMARY KEY,
                collection_id text COLLATE "C" NOT NULL,
                source_id uuid,
                state text COLLATE "C" NOT NULL,
                owner text COLLATE "C",
                started_ticks bigint NOT NULL,
                finished_ticks bigint,
                duration_ticks bigint,
                reason_code text COLLATE "C",
                counts text COLLATE "C" NOT NULL,
                stages text COLLATE "C" NOT NULL);
            CREATE INDEX IF NOT EXISTS run_journal_1_started ON {_table}(started_ticks);
            """,
            [], cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
