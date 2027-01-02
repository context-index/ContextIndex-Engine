<!-- Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026-2027 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Store.PostgreSql

The index store of ContextIndex Engine in a schema of a PostgreSQL database: full-text search with word stems for 29 languages, vector
search with [pgvector](https://github.com/pgvector/pgvector), read snapshots, a run journal and a write lease for several processes. For
hosts that already run a PostgreSQL server; applications with a local index use `ContextIndex.Engine.Store.Sqlite`.

## Install

```
dotnet add package ContextIndex.Engine.Store.PostgreSql --prerelease
```

<!-- snippet: params string connectionString -->
```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Store.PostgreSql;
using Npgsql;

await using var dataSource = NpgsqlDataSource.Create(connectionString);
await using var engine = await EngineBuilder.Create()
    .UseStore(new PostgreSqlIndexStore(dataSource, "books_index"))
    .UseRunJournal(new PostgreSqlRunJournal(dataSource, "books_index"))
    .OpenAsync();
```

## What the server needs

- A database with the encoding UTF8. The tests run on PostgreSQL 18 with pgvector 0.8.
- The extension `vector`. An administrator installs it once per database: `CREATE EXTENSION vector`.
- A user who owns the schema of the index, or may create it. Give every index a schema of its own;
  an index holds any number of collections, which are written at the same time.
- More than one connection in the pool: every running write, every open read snapshot and every write lease holds one.

A host that only searches needs only `SELECT`: open with `StoreOpenMode.ReadOnly` and use the grants in
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#postgresql-store), which also shows how to
make a signed SQLite edition of an index.

The schema contains the text of the indexed documents. Access to it is controlled by the server's own rights; the engine does not encrypt it
unless the store is wrapped in `ValueProtectingIndexStore` (`docs/PACKAGES.md`, "Encrypting stored values").

How words, languages and vectors are searched: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#postgresql-store).

## What it needs

- The .NET 11 SDK or runtime and `ContextIndex.Engine` to use the store with.
- A PostgreSQL server with the `vector` extension (pgvector); see "What the server needs" below. No native file in the package.

An older index is upgraded in place automatically on open, without loss, but needs extra free disk space while it runs; measured figures
are in `docs/STORE-MIGRATION-POLICY.md` of this package (also at
[Store schema changes](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/design/STORE-MIGRATION-POLICY.md)).

## Related packages

- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): the engine that uses the store
- [`ContextIndex.Engine.Store.Sqlite`](https://www.nuget.org/packages/ContextIndex.Engine.Store.Sqlite): the local alternative: one file, no server
- [`ContextIndex.Engine.Testing`](https://www.nuget.org/packages/ContextIndex.Engine.Testing): the contract tests this store passes

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
