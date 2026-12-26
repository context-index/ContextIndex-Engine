// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Npgsql;

[assembly: AssemblyFixture(typeof(ContextIndex.Engine.Store.PostgreSql.Tests.PostgreSqlTestServer))]

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>
/// The test database: one new database with a random name per test run, created at the first use and dropped at the end. No other
/// database of the server is touched. <see cref="Variable"/> names the server; without it, or when the server does not answer, the
/// tests that need it are skipped with the reason.
/// </summary>
public sealed class PostgreSqlTestServer : IAsyncDisposable
{
    /// <summary>Environment variable with a connection string whose user may create databases and extensions.</summary>
    public const string Variable = "CONTEXTINDEX_TEST_POSTGRES";

    private static readonly Lazy<(NpgsqlDataSource? Source, string? SkipReason)> Database = new(Create);

    /// <summary>Seconds. The server starts a process for every connection, which took longer than the default of 15 on a busy computer.</summary>
    private const int ConnectTimeout = 120;

    /// <summary>Seconds. Creating the tables of an index took longer than the default of 30 on a busy computer.</summary>
    private const int CommandTimeout = 300;

    private static string? s_databaseName;

    /// <summary>The connections of the test database; skips the running test when there is none.</summary>
    public static NpgsqlDataSource DataSource
    {
        get
        {
            var (source, reason) = Database.Value;
            Assert.SkipWhen(source is null, reason ?? string.Empty);
            return source!;
        }
    }

    /// <summary>A data source of its own on the test database, for example with another user or pool size.</summary>
    public static NpgsqlDataSource CreateDataSource(Action<NpgsqlConnectionStringBuilder> change)
    {
        return NpgsqlDataSource.Create(ConnectionString(change));
    }

    /// <summary>The connection string of the test database, changed, for code that takes one.</summary>
    public static string ConnectionString(Action<NpgsqlConnectionStringBuilder> change)
    {
        _ = DataSource;
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Variable))
        {
            Database = s_databaseName,
            Timeout = ConnectTimeout,
            CommandTimeout = CommandTimeout,
        };
        change(settings);
        return settings.ConnectionString;
    }

    private static (NpgsqlDataSource?, string?) Create()
    {
        var server = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(server))
        {
            return (null, $"No PostgreSQL test server: set {Variable} to a connection string.");
        }
        var name = "contextindex_engine_tests_" + Guid.NewGuid().ToString("N");
        try
        {
            Execute(server, null, $"CREATE DATABASE \"{name}\" ENCODING 'UTF8' TEMPLATE template0");
        }
        catch (NpgsqlException exception) when (exception is not PostgresException)
        {
            return (null, $"The PostgreSQL test server in {Variable} does not answer.");
        }
        s_databaseName = name;
        try
        {
            Execute(server, name, "CREATE EXTENSION vector");
        }
        catch (PostgresException exception)
        {
            return (null, $"The PostgreSQL test server has no usable pgvector extension (SQLSTATE {exception.SqlState}).");
        }
        return (NpgsqlDataSource.Create(
            new NpgsqlConnectionStringBuilder(server)
            {
                Database = name,
                MaxPoolSize = 60,
                IncludeErrorDetail = true,
                Timeout = ConnectTimeout,
                CommandTimeout = CommandTimeout,
            }), null);
    }

    /// <remarks>Dropping a database waits for a checkpoint, which takes long on a slow disk.</remarks>
    private static void Execute(string server, string? database, string sql)
    {
        var settings = new NpgsqlConnectionStringBuilder(server) { Pooling = false, Timeout = ConnectTimeout, CommandTimeout = CommandTimeout };
        if (database is not null)
        {
            settings.Database = database;
        }
        using var connection = new NpgsqlConnection(settings.ToString());
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    public async ValueTask DisposeAsync()
    {
        if (!Database.IsValueCreated)
        {
            return;
        }
        if (Database.Value.Source is { } source)
        {
            await source.DisposeAsync();
        }
        if (s_databaseName is { } name)
        {
            Execute(Environment.GetEnvironmentVariable(Variable)!, null, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }
}
