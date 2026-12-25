// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Store.PostgreSql;
using Npgsql;

namespace OldFormatFixtures;

/// <summary>Fills a schema of a test database with the earlier engine; pg_dump then turns it into the fixture.</summary>
internal static class PostgreSqlFixture
{
    public static async Task FillAsync(string schema)
    {
        await using var source = NpgsqlDataSource.Create(
            Environment.GetEnvironmentVariable("CONTEXTINDEX_TEST_POSTGRES")
            ?? throw new InvalidOperationException("Set CONTEXTINDEX_TEST_POSTGRES to a test database."));
        await using var store = new PostgreSqlIndexStore(source, schema);
        await store.OpenAsync();
        await Content.FillAsync(store);
    }
}
