<!-- Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public. -->
# Proposal: read snapshots bound to a held read transaction

Status: proposal (not implemented). Design 3.3 lists "read snapshot via a read transaction" for the SQLite reference store.

## Today

`IndexStoreBase.BeginReadSnapshotAsync(collection)` returns a `ReadSnapshot` with the collection's generation. A caller makes
several reads and then asks `IsCurrentAsync()`; when the generation moved it repeats the reads. The emulated default and
`SqliteIndexStore` both work this way (SQLite reads the transactional counter, so the stamp is exact). Nothing is held open.

What this does not give: a multi-call read that is consistent without a retry loop, and a guarantee of progress under a steady
stream of writes (a reader can be asked to retry again and again).

## Why it is not just a SQLite change

Holding one SQLite read transaction is easy; making the engine's reads use it is the problem. Every read entry point
(`GetDocument(s)Async`, `FindDocumentAsync`, `ListDocumentsAsync`, `GetChunksAsync`, `GetDocumentChunkPageAsync`,
`GetSectionsAsync`, `GetDocumentContentAsync`, `KeywordSearchAsync`, `ReadVectorsAsync`, `GetVectorsAsync`, ...) opens its own
connection. A snapshot only helps if those reads run inside it, so the contract has to say how a read is bound to a snapshot.

## Options

| | Shape | Contract change | Cost |
|---|---|---|---|
| A | `ReadSnapshot.Reader`: an `IndexStoreBase` opened read-only whose reads run inside the snapshot. Default: the store itself (today's behaviour, `IsCurrentAsync` still works). | one new property (additive, non-breaking) | SQLite: a snapshot-bound reader (below), about 200 lines and tests |
| B | Every read member gets an optional `ReadSnapshot?` parameter. | about 14 signatures (breaking for stores and PublicAPI) | large; every store implements it |
| C | Keep the generation stamp only. | none | none; readers keep the retry loop |

**Recommendation: A.** It keeps the store contract stable, the default stays correct for every store, and stores that can hold a
read transaction (SQLite, PostgreSQL with `REPEATABLE READ`) opt in.

## Option A for SQLite, in detail

- `BeginReadSnapshotCoreAsync` opens a dedicated connection and runs `BEGIN DEFERRED;` plus one read (for example the generation
  of the collection). In WAL mode (the store's journal mode) the read transaction pins that database state; writers continue.
  The transaction is started with SQL rather than `BeginTransaction()` so that commands need no transaction object.
- The reader is a `SqliteIndexStore` built over that connection: its connection source returns the held connection instead of a
  new pooled one, calls are serialised (one SQLite connection is not thread-safe), and it is opened `ReadOnly`, so the entry
  points reject writes. `ReadSnapshot.DisposeAsync` ends the transaction (`ROLLBACK`) and closes the connection.
- The store's read methods change from `await using var connection = await OpenConnectionAsync(...)` to a lease that does not
  dispose a held connection; this is a mechanical change of about 25 methods.
- Vector search on the reader ranks a snapshot-local `InMemoryVectorIndex` or falls back to the store's shared index plus a
  generation check (to be decided; the shared index may be newer than the snapshot).
- Limits: a long-held read transaction stops WAL checkpoints from shrinking the WAL file. Snapshots must be short (one page of
  results, one export); the reader gets an idle timeout after which it is closed and `IsCurrentAsync` returns false.

## Contract tests (OPTIONAL, ReadSnapshot Native)

- A write committed after `BeginReadSnapshotAsync` is invisible to every read through `snapshot.Reader` and visible after dispose.
- Writes are not blocked while a snapshot is held (WAL).
- The reader rejects writes with `StoreReadOnly`.
- Emulated stores: `snapshot.Reader` is the store and `IsCurrentAsync` reports a moved generation (today's test).

## Open question for the owner

Implement option A in the next phase, or keep option C until a host needs consistent multi-call reads? Recommendation: A, in the
same phase as the documents read surface (design 3.5), which is its first user.
