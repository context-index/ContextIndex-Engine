// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>A role of its own with the grants of <c>docs/PACKAGES.md</c> on one schema; dropped with the test.</summary>
internal sealed class PostgreSqlReader : IAsyncDisposable
{
    private readonly string _role = "contextindex_reader_" + Guid.NewGuid().ToString("N")[..16];
    private readonly string _secret = Guid.NewGuid().ToString("N");
    private bool _created;

    /// <summary>For the environment variable of <c>export-postgres</c>, after <see cref="CreateAsync"/>.</summary>
    public string ConnectionString { get; private set; } = string.Empty;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The connections of the role; skips the test when the test user may not create roles. The schema has to hold an index, and the test
    /// user has to own it.
    /// </summary>
    public async Task<NpgsqlDataSource> CreateAsync(string schema)
    {
        try
        {
            await PostgreSqlStoreFactory.ExecuteAsync($"CREATE ROLE {_role} LOGIN PASSWORD '{_secret}'", Ct);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            Assert.Skip("The test user may not create roles.");
        }
        _created = true;
        var database = await PostgreSqlStoreFactory.ScalarAsync<string>("SELECT current_database()", Ct);
        var owner = await PostgreSqlStoreFactory.ScalarAsync<string>("SELECT current_user::text", Ct);
        await PostgreSqlStoreFactory.ExecuteAsync(
            $"""
            GRANT CONNECT ON DATABASE "{database}" TO {_role};
            GRANT USAGE ON SCHEMA {schema} TO {_role};
            GRANT SELECT ON ALL TABLES IN SCHEMA {schema} TO {_role};
            ALTER DEFAULT PRIVILEGES FOR ROLE "{owner}" IN SCHEMA {schema} GRANT SELECT ON TABLES TO {_role};
            ALTER ROLE {_role} SET default_transaction_read_only = on;
            """,
            Ct);
        void AsReader(NpgsqlConnectionStringBuilder settings)
        {
            settings.Username = _role;
            settings.Password = _secret;
        }
        var reader = new NpgsqlConnectionStringBuilder(PostgreSqlTestServer.ConnectionString(AsReader));
        ConnectionString = reader.ConnectionString;
        return NpgsqlDataSource.Create(reader);
    }

    public async ValueTask DisposeAsync()
    {
        if (_created)
        {
            // Its grants go first: a role with privileges cannot be dropped.
            await PostgreSqlStoreFactory.ExecuteAsync($"DROP OWNED BY {_role}; DROP ROLE {_role}", CancellationToken.None);
        }
    }
}
