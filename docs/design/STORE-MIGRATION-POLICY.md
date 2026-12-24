<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Store schema changes

Status: the guarantee decided by the owner and the way the code keeps it.

**An index of an older format is always upgraded in place automatically, without loss.** The first open that may upgrade converts it: no passage,
vector, keyword entry, fact or meta value is lost, no document is read again and no embedding is computed again. The index keeps its id, its
passage ids and its generations. A reset is reported only when the content cannot be converted because the index is damaged (a table or column that
every engine of that version wrote is missing). No released format is exempt.

## What has a version

| Content | Version, today | Where it is stored | An older one | A newer one |
|---|---|---|---|---|
| SQLite index | `SqliteIndexStore.SchemaVersion` = 2 | `PRAGMA user_version` | converted in place | open refused, `StoreSchemaNewer` |
| PostgreSQL index | `PostgreSqlIndexStore.SchemaVersion` = 2 | a property in the schema | converted into the tables of version 2 | open refused, `StoreSchemaNewer` |
| Facts (SQLite / PostgreSQL) | `SqliteFactSchema.Version` = 1 / `PostgreSqlFactSchema.Version` = 2 | a property of the index | PostgreSQL version 1: converted with the index | reads and writes of facts refused, `StoreSchemaNewer` |
| Engine format of the content | `EngineFormat.Current` = `contextindex-engine-format-1` | a property of the index | nothing is deleted, `RebuildRequired` | the same: any other value |
| Conversations | part of the table name, `chat_turn_1` | the table | there is none | not read |
| Run journal | part of the table name, `run_journal_1` | the table | there is none | not read |
| Sealed edition | the schema version of its index, also in the signed manifest | header and manifest | never written; see below | refused |

## Every format an engine has written

| Written by | SQLite | PostgreSQL |
|---|---|---|
| builds before 0.1.0-preview.1 | version 1: converted to 2 | version 1 |
| 0.1.0-preview.1 to preview.4 | version 2, earlier layout: converted to the compact one | version 1: converted to 2 |
| 0.1.0-preview.5 | the same, with facts and conversations in the file | version 1 with facts version 1: both converted |
| 0.1.0-preview.6 | version 2, earlier layout, keyword index in the file or in memory, optionally protected values: converted | version 2, current |
| this engine | version 2, compact layout | version 2 |

The test projects of both stores hold an index written by these engines (`OldFormats`, made with
[tools/old-format-fixtures](../../tools/old-format-fixtures/README.md)) and check that everything is there after the upgrade.

## What an open reports

| The index | `AllowUpgrades` (default) | `NoUpgrades` or read-only |
|---|---|---|
| does not exist | created | `StoreSchemaMissing` |
| older version | converted: `StoreInfo.UpgradedFromSchemaVersion`, the event `StoreUpgraded` | `StoreSchemaOutdated`, unchanged |
| SQLite version 2, earlier layout | converted: `UpgradedFromSchemaVersion` = 2, `StoreUpgraded` | opened as it is |
| current | opened | opened |
| newer version | `StoreSchemaNewer`, unchanged | `StoreSchemaNewer`, unchanged |
| older version that is damaged | reset: `StoreInfo.WasReset`, the event `IndexReset` | `StoreSchemaOutdated`, unchanged |

`WasReset` and `IndexReset` mean that content is gone; an upgrade never sets them. A host that keeps a record of what it has indexed need not do
anything after an upgrade.

## How a conversion runs

- It runs under the write lock in one transaction. When it fails or is interrupted (an error, a full disk, a process that ends), the index is as it
  was, and the next open tries again. Of several stores that open the same index together, one converts it.
- It copies with SQL inside the database. SQLite builds the keyword index again from the passages; PostgreSQL copies the words of the keyword
  index with the passages. Both need free space of about the size of the index while they run.
- It takes longer than a normal open on a large index. In PostgreSQL other processes wait at most `WriteLockTimeout` for the write lock, so their
  open or write can fail while a conversion runs and succeeds when tried again.
- SQLite version 1 must be converted before the engine can use it: a failure fails the open. The earlier layout of version 2 works as it is: when
  the conversion cannot run (another writer, a full disk), the store opens the file as it is, reports no upgrade, and a later open tries again.
  After it the file is compacted (`VACUUM`); when that fails, later writes use the free pages.
- PostgreSQL builds approximate (HNSW) vector indexes only in `MaintainVectorIndexAsync`. A converted index has none until the next call; until
  then vector searches are exact.
- The old PostgreSQL tables (names that end in `_1`) are emptied and stay in the schema. A process with an older engine must not use the schema any
  more: it refuses the index (`StoreSchemaNewer`), and what an already open store of it writes into the old tables is not read by anyone.
- A sealed edition is never written, because its signature covers its layout. An edition of an earlier layout of the current version is read as it
  is.

## Two layouts under SQLite version 2

Files created after 0.1.0-preview.6 keep the vectors in a table with row ids and a keyword index without a copy of the text. Older files are
converted to this layout; the statements of the store work on both, so a store that may not upgrade reads them as they are.
`SqliteSchema.IsUnchangedAsync` accepts either. Engines up to preview.6 read and write the new layout, but refuse a sealed edition made from one
(`StoreDamaged`).

So a change of the layout does not always need a new version. It needs one when an engine that knows only one of the two layouts would read or write
wrong data in the other.

## What a change of a schema version requires

First decide which case it is:

| Change | What to do |
|---|---|
| New tables that older engines can ignore, such as the facts | a version of their own; do not raise `SchemaVersion` |
| Another layout that older engines read and write correctly | no new version; accept both layouts and convert the earlier one |
| The same tables, but content built in another way | raise `EngineFormat.Current`: `RebuildRequired`. A rebuild computes vectors again, so this needs a decision of the owner |
| Older engines would read or write wrong data | raise `SchemaVersion` of the store and write the conversion from every earlier version |

For a new `SchemaVersion`:

1. Raise the constant and say in its documentation comment what the version is for. SQLite and PostgreSQL have their own.
2. Write the conversion (`SqliteSchema.Upgrade.cs`, `PostgreSqlSchema.Upgrade.cs`) from **every** earlier version, in the transaction of the update,
   without calling a model or a source. Keep ids and generations. Keep the reset of a damaged index complete.
3. A new version of the facts needs a conversion of the earlier facts too.
4. Update what checks a file exactly: `SqliteSchema.IsUnchangedAsync` and the allowed objects of `EditionContent`. Editions of an older version
   cannot be converted: decide how they stay readable before the version is raised.
5. Note that an older engine refuses the converted index (`StoreSchemaNewer`), so every process that shares it is updated together.
6. Test: add a fixture of the version that was current before (`tools/old-format-fixtures`); everything is there after the upgrade; an old index
   with `NoUpgrades` fails and is unchanged; an interrupted conversion leaves it unchanged; of several stores one converts it; a newer index is
   refused; the store contract tests pass.
7. Say in the [changelog](../../CHANGELOG.md) what is converted and what an older engine does.

## Conversations and the run journal are different

An index can be built again from its sources. **Conversations cannot**: they exist only in their table. Their version is in the table name, so a new
layout `chat_turn_2` would be created beside `chat_turn_1`, and no code of today carries the old turns over: they would stay in the file and no longer
be shown. A change of this table therefore needs, in the same change:

- an explicit decision what happens with the stored turns (carry over, or announce the loss);
- the old table in the deletes, so that "delete" still removes everything of a subject;
- the new name in the tables that sealing drops (`SqliteIndexStore`, edition sealing), so that no conversation reaches an edition.

A change that only adds an index or a query needs no new name.

## Not decided

The guarantee above covers upgrades. Still open for the owner: whether an older engine is ever guaranteed to read an index that a newer one has
converted, and what happens to stored conversations when their table gets a new layout (see above).
