<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Store schema changes

Status: describes the behaviour of the code as it is, and the steps of a schema change. It gives **no compatibility guarantee**; see the
[open decision](#open-the-owner-must-decide-the-compatibility-guarantee-level) at the end.

## What has a version

| Content | Version, today | Where it is stored | An older one | A newer one |
|---|---|---|---|---|
| SQLite index | `SqliteIndexStore.SchemaVersion` = 2 | `PRAGMA user_version` | discarded and created empty | open refused, `StoreSchemaNewer` |
| PostgreSQL index | `PostgreSqlIndexStore.SchemaVersion` = 2 | a property in the schema | emptied, new tables | open refused, `StoreSchemaNewer` |
| Facts (SQLite / PostgreSQL) | `SqliteFactSchema.Version` = 1 / `PostgreSqlFactSchema.Version` = 2 | a property of the index | read as no facts, and discarded by the next write of facts that may upgrade; passages and vectors stay | reads and writes of facts refused, `StoreSchemaNewer` |
| Engine format of the content | `EngineFormat.Current` = `contextindex-engine-format-1` | a property of the index | nothing changes, `RebuildRequired` | the same: any other value |
| Conversations | part of the table name, `chat_turn_1` | the table | not read | not read |
| Run journal | part of the table name, `run_journal_1` | the table | not read | not read |
| Sealed edition | the schema version of its index, also in the signed manifest | header and manifest | refused | refused |

There is no migration of index content anywhere: nothing converts an old schema into a new one. This is what
[API compatibility](../API-COMPATIBILITY.md) says about the layout of an index.

## Opening a SQLite index

`SqliteIndexStore.OpenCoreAsync` reads `user_version` and compares it with `SchemaVersion`. `IndexStoreBase.OpenAsync` turns
`StoreOpenMode.ReadOnly` into `StoreUpgradePolicy.NoUpgrades`; the default is `ReadWrite` with `AllowUpgrades`.

| The file | `AllowUpgrades` (default) | `NoUpgrades` or read-only |
|---|---|---|
| does not exist | created | `StoreSchemaMissing` |
| version 0 | the tables are created; tables with the engine's names are dropped first | `StoreSchemaMissing` |
| version 1 (older) | `BeforeReset` is called when the host set it, then the content is **discarded**; `WasReset` | `StoreSchemaOutdated`, unchanged |
| version 2 | opened | opened |
| version 3 or later | `StoreSchemaNewer`, unchanged | `StoreSchemaNewer`, unchanged |

The reset (`SqliteSchema.ResetIfOlderAsync`) runs in one transaction under the write lock, so of several processes only the first one resets. It drops
the index, keyword, graph and fact tables and the meta values. It keeps the collection generations (raised by one) and the last passage id, because
open vector indexes compare them, and it writes a new instance id (`PreviousInstanceId` has the old one). Conversations and the run journal in the
same file stay.

`PostgreSqlIndexStore` follows the same rules. It has no `BeforeReset`.

## Why a default open of an old file reports `RebuildRequired = false`

`RebuildRequired` answers one question: *is there content that another engine format built?* It does not answer *was content lost?*

1. `EngineStoreOpener.OpenAsync` opens the store with the default `AllowUpgrades`.
2. The store finds an older schema version and discards the content. The stored format fingerprint is a property of the index, so it goes too.
3. The store returns `WasReset = true` and no fingerprint. The opener raises the event `IndexReset`, when it was given an event sink.
4. A writable store without a fingerprint gets the engine's, and the result is `RebuildRequired = false`: the index is empty and current, and
   nothing in it is of another format.

`IndexEngine.RebuildRequired` and the host status take their value from this result, so they are false as well, and index runs are not blocked.
`SqliteEngineEventTests.A_file_of_an_older_schema_is_reset_and_raises_IndexReset_once` fixes this behaviour.

`RebuildRequired = true` is the other case: the schema version is current and the fingerprint differs. The content stays and searches work, index
runs fail with `StoreRebuildRequired` until `IndexEngine.RebuildAsync`.

**What a host has to do with this today.** A schema reset shows only as `StoreInfo.WasReset` (`EngineStoreOpenResult.Info`) and the `IndexReset`
event. A host that feeds the index from its own record of what changed has to watch one of them and send everything again. A host that must not lose
the content opens with `NoUpgrades` first, or sets `SqliteIndexStore.BeforeReset` and keeps a copy.

The introduction of the [changelog](../../CHANGELOG.md) says that for a change of the index format "the store reports `RebuildRequired`". That is true
for a change of the engine format, not for a change of a schema version.

## Two layouts under SQLite version 2

Files created after 0.1.0-preview.6 keep the vectors in a table with row ids and a keyword index without a copy of the text. Older files keep their
layout and are not converted; the statements of the store work on both. `SqliteSchema.IsUnchangedAsync` accepts either. Engines up to preview.6 read
and write a new file, but refuse a sealed edition made from one (`StoreDamaged`).

So a change of the layout does not always need a new version. It needs one when an engine that knows only one of the two layouts would read or write
wrong data in the other.

## What a change of a schema version requires

First decide which case it is:

| Change | What to do |
|---|---|
| New tables that older engines can ignore, such as the facts | a version of their own; do not raise `SchemaVersion` |
| Another layout that older engines read and write correctly | no new version; accept both layouts, test each with the statements of the released engine |
| The same tables, but content built in another way | raise `EngineFormat.Current`: `RebuildRequired`, nothing is deleted |
| Older engines would read or write wrong data | raise `SchemaVersion` of the store: every index is discarded and built again |

For a new `SchemaVersion`:

1. Raise the constant and say in its documentation comment what the version is for. SQLite and PostgreSQL have their own.
2. Create the new layout, and keep the reset complete: every table of every earlier version is dropped or emptied (`SqliteSchema.Tables`;
   PostgreSQL keeps a list of the tables of version 1). Keep what outlives a reset: generations and passage ids.
3. Update what checks a file exactly: `SqliteSchema.IsUnchangedAsync` and the allowed objects of `EditionContent`. Editions of the old version are
   refused, so publishers seal them again, and readers and publishers are updated together.
4. Note that an older engine refuses the new index (`StoreSchemaNewer`), so every process that shares it is updated together. A rollback to the
   older engine needs the copy from before, or a new index.
5. Test: an old file with `NoUpgrades` fails and is unchanged; with `AllowUpgrades` it is reset once, also with several stores at the same time;
   a newer file is refused; the store contract tests pass (`MarkSchemaOutdatedAsync` of the store factory).
6. Say in the [changelog](../../CHANGELOG.md), under "Index rebuild required", which indexes are affected, what is lost (passages, vectors, facts,
   meta values), what a host has to watch (`WasReset`) and what an older engine does. Update [API compatibility](../API-COMPATIBILITY.md) if the
   statement there no longer fits.

## Conversations and the run journal are different

An index can be built again from its sources. **Conversations cannot**: they exist only in their table. Their version is in the table name, so a new
layout `chat_turn_2` would be created beside `chat_turn_1`, and no code of today carries the old turns over: they would stay in the file and no longer
be shown. A change of this table therefore needs, in the same change:

- an explicit decision what happens with the stored turns (carry over, or announce the loss);
- the old table in the deletes, so that "delete" still removes everything of a subject;
- the new name in the tables that sealing drops (`SqliteIndexStore`, edition sealing), so that no conversation reaches an edition.

A change that only adds an index or a query needs no new name.

## Open: the owner must decide the compatibility guarantee level

Nothing above is a promise to applications. **Not decided** (a product commitment, for the owner):

- whether any range of versions of the engine is guaranteed to read an existing index;
- whether an upgrade of an index may discard it, as today, or a conversion is ever provided;
- whether stored conversations, which cannot be rebuilt, get a stronger guarantee than indexes;
- how long in advance a change that discards content is announced, and in which releases (preview, minor, patch) it is allowed.

Until then this page gives no answer to these questions.
