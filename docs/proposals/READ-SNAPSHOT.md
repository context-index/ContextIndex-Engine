<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Read snapshots bound to a held read transaction

Status: implemented (option A).

## The contract

```csharp
await using var snapshot = await store.BeginReadSnapshotAsync(collectionId, cancellationToken);
var document = await snapshot.Reader.FindDocumentAsync(collectionId, sourceId, key, cancellationToken);
var text = await snapshot.Reader.GetDocumentContentAsync(document!.Id, cancellationToken);
```

Reads are bound to a snapshot through `ReadSnapshot.Reader`, an `IndexStoreBase`.

| | `ReadSnapshot` Native | `ReadSnapshot` Emulated (default) |
|---|---|---|
| `Reader` | a read-only store whose reads run in one read transaction | the store itself |
| Consistency of several reads | guaranteed, no retry | ask `IsCurrentAsync` at the end, repeat the reads when it is false |
| Writers while it is held | not blocked; their writes are invisible to the reader | visible at once |
| Write through `Reader` | `StoreReadOnlyException` | allowed (it is the store) |
| After dispose | `Reader` throws `ObjectDisposedException` | the store stays usable |

`IsCurrentAsync` answers "is the collection still in the state of the snapshot?". It is false after a committed write, after a schema
reset (also when the rebuilt collection's counter reaches the old value again), and once the snapshot is disposed or closed.

The snapshot owns its reader: callers dispose the snapshot, not the reader. Through a decorator, the reader of an emulated snapshot is
the decorator; the reader of a native snapshot is the inner store's own, so its reads bypass the decorator.
This is accepted: a logging or metrics decorator does not see reads made through a native snapshot. A hook to wrap the reader is added
only when a decorator needs it.

## SQLite

- The snapshot has a read-only connection of its own, outside the pool, and starts `BEGIN DEFERRED;`. SQLite pins the state at the
  first read, which the store does before it returns the snapshot. Closing the connection always ends the transaction.
- The reader is a `SqliteIndexStore` over that connection. Its uses are serialised (a connection is not thread-safe); concurrent
  calls wait for each other. `LoadVectorsAsync` pages on a reader, so other reads can run inside the loop.
- Vector search uses the live store's shared in-memory index when the collection is unchanged before and after the search.
  Otherwise the reader loads an index of its own for the snapshot's state and drops it at the end: the first such search costs a
  full load and the memory of one more index.
- A held read transaction keeps the write-ahead log from being reset, so the log grows with every write. Keep snapshots short (one
  page of results, one export). A snapshot without a read for `SqliteReadSnapshotOptions.IdleTimeout` (default one minute) is closed:
  reads then throw `StoreUnavailableException` with the code `ReadSnapshotExpired`. Disposing the store closes its snapshots.
- Schema resets: `store_props` holds a random `instance_id`, written whenever the schema is created. A snapshot compares it and the
  schema version together with the generation. Files without the property keep working (no schema version change).
- A reset also carries two counters over: each collection's generation (raised by one) and the last chunk id. `InMemoryVectorIndex`
  compares only the generation and refreshes by chunk id, so an index loaded before a reset by another process notices the reset and
  keeps no old vector. When several processes open an outdated or new file at the same time, only the first one resets it: the
  version is read again under the write lock. Deleting the file itself starts both counters again; close every store on it first.

## Other stores

- A store that can hold a read transaction overrides `BeginReadSnapshotCoreAsync` and declares the feature Native.
- `PostgreSqlIndexStore` holds a `REPEATABLE READ` transaction that exports its snapshot; every read imports it on a connection of its
  own. A cancelled or failed statement ends a PostgreSQL transaction, so reads on the held connection itself would end the snapshot.
- A store that discards its content when it opens must keep its generations rising and must not reuse chunk ids, because vector
  indexes rely on both.

## Contract tests

`OptionalStoreContractTests` of `ContextIndex.Engine.Testing`: later writes are hidden from every read member, writers are not blocked,
consistency under a steady writer, concurrent and nested reads, rejected writes, dispose, and schema resets (snapshots and loaded
vector indexes). The reset tests need `IStoreFactory.MarkSchemaOutdatedAsync`; a factory that does not implement it skips that part.

## Options that were considered

| | Shape | Why not |
|---|---|---|
| B | every read member gets an optional `ReadSnapshot?` parameter | about 14 changed signatures, every store implements it |
| C | keep the generation stamp only | readers keep the retry loop and have no guarantee of progress |
