<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Indexes of earlier formats

Writes the fixtures of `tests/ContextIndex.Engine.Store.Sqlite.Tests/OldFormats` and
`tests/ContextIndex.Engine.Store.PostgreSql.Tests/OldFormats` with the engine that had the format. `Content.cs` is the content; the tests compile
it too and compare an upgraded index with a new one that holds the same. A fixture is written once and then never changed.

A published version (SQLite, variants `plain`, `memory`, `protected` as far as that version has them):

```
dotnet run --project tools/old-format-fixtures -p:EngineVersion=0.1.0-preview.6 -- sqlite <file.db> [variant]
```

PostgreSQL, into a schema of the database named by `CONTEXTINDEX_TEST_POSTGRES`, then dumped:

```
dotnet run --project tools/old-format-fixtures -p:EngineVersion=0.1.0-preview.5 -- postgres fixture_preview5
pg_dump -n fixture_preview5 --inserts --rows-per-insert=100 --no-owner --no-privileges <database>
```

From the dump keep the statements from `CREATE SCHEMA` on, without comments, empty lines and lines that begin with a backslash; add the licence
header as SQL comments. The schema name must stay `fixture_<name of the file>`: the tests replace it.

A version that was never published (`v1.db`: SQLite version 1, commit `bda1c1d`) is built from its sources, extracted outside the repository:

```
git archive bda1c1d | tar -x -C <folder>
dotnet run --project tools/old-format-fixtures -p:EngineSource=<folder> -- sqlite v1.db
```
