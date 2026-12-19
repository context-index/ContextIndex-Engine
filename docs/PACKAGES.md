<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Packages

All packages are named `ContextIndex.Engine.*` and share one version (lockstep, SemVer, `0.x` previews first). No package is
published yet.

## In this repository now

| Package | Target frameworks | Content | Third-party dependencies |
|---|---|---|---|
| `ContextIndex.Engine.Abstractions` | net10.0; net11.0 | document model (`DocumentKey`, `DocumentKind`, `ChangeToken`, `ContentHash`), `IndexStoreBase`, `DelegatingIndexStore` (decorator base), `StoreCapabilities`, `EngineMessage`, engine events and the `IEngineEventSink` port, search contracts (`SearchQuery`, `SearchResult`, `Citation`, `PassageRef`), the `IRunJournal` and `IWriteLease` ports, the source connector contract (`ISourceConnector`) | none |
| `ContextIndex.Engine` | net11.0 | the facade (`EngineBuilder`, `IndexEngine`), `EngineStoreOpener` and `EngineFormat` (rebuild and reset events), change-token/content-hash skip rules, `SourceSynchronizer`, `IndexPipeline` (one run over the sources of a collection), `InMemoryVectorIndex` (int8 ranking, float32 re-rank, incremental refresh) and `VectorIndexTrimmer` (idle and memory-pressure unloading), `HybridSearcher` (keyword and vector search fused by rank), `IndexRunner` (every run ends in a terminal state; recovery of runs left by a dead process), `InMemoryRunJournal`, text decoding and chunking (`TextChunker`, `StreamingTextChunker`), `FileSystemConnector` with `ScanPolicy` | none |
| `ContextIndex.Engine.Store.Sqlite` | net11.0 | `SqliteIndexStore`: the complete reference store, every feature native; read snapshots hold a read transaction (`proposals/READ-SNAPSHOT.md`); `SqliteRunJournal`: the run journal in an SQLite file | Microsoft.Data.Sqlite (SQLitePCLRaw bundle), Dapper |
| `ContextIndex.Engine.Models` | net11.0 | `ModelCatalog` (models with pinned files), `ModelInstaller` (downloads and local folders, verified and activated in one step, model states), `HuggingFaceClient` (file lists and downloads) | none |
| `ContextIndex.Engine.Testing` | net11.0 | REQUIRED/OPTIONAL store contract tests (abstract xunit.v3 classes with a store factory), run-journal contract tests (`RunJournalContractTests`), `InMemoryIndexStore` (every optional feature on the engine defaults), capability checks, fakes (`CallCountingIndexStore`, `FaultyRunJournal`); packable | xunit.v3.extensibility.core, xunit.v3.assert (no runner) |

Tests: `tests/ContextIndex.Engine.Tests` (rules, entry points, in-memory store, decorators, vector ranking, architecture and
closure), `tests/ContextIndex.Engine.Store.Sqlite.Tests` (SQLite store) and `tests/ContextIndex.Engine.Models.Tests` (installer and
downloads, with a fake server). The first two run the contract suites of
`ContextIndex.Engine.Testing`: a store's test project derives one class per suite with its `IStoreFactory`.
`benchmarks/ContextIndex.Engine.Benchmarks` measures the in-memory vector path (results in `MEASUREMENTS.md`).

## Planned (names only; no project yet)

| Package | Content |
|---|---|
| `ContextIndex.Engine.Analyzers.Documents` | Markdown, text, HTML, PDF (Arabic glyph extraction), Word, PowerPoint, Excel |
| `ContextIndex.Engine.Analyzers.Code` | code analyzers |
| `ContextIndex.Engine.Models` (rest) | model runtime core: devices, placement, residency; chat models |
| `ContextIndex.Engine.Embeddings.Onnx` | ONNX embeddings (managed ONNX Runtime only; the host picks the native package) |
| `ContextIndex.Engine.Store.PostgreSql` | PostgreSQL store with native vector search |
| `ContextIndex.Engine.Scheduling` | work queue, lanes, watcher, interval scheduler (proposes work; the host consents) |
| `ContextIndex.Engine.Chat` | chat orchestration with host-approved tools |
| `ContextIndex.Engine.Chat.LlamaCpp` | llama.cpp backend (the host adds the native backends) |
| `ContextIndex.Engine.WebSearch` | web search provider and page fetcher |
| `ContextIndex.Engine.Hosting` | dependency-injection registration and hosted-service adapters |

## Opening an index, synchronising and searching

```csharp
await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore(path))
    .UseRunJournal(journal)          // optional; default: in memory
    .OpenAsync(ct);
engine.SetCollection(new CollectionSpec("books", [FileSource.Create(sourceId, folder, ScanPolicy.Documents)]));
IndexRunResult run = await engine.SyncAsync("books", cancellationToken: ct);
SearchResult result = await engine.SearchAsync(new SearchQuery(text, ["books"]), ct);
```

With `UseStores(StoreSet)` a collection names its store (`CollectionSpec.StoreId`), `SyncAsync` takes the store id, and `SearchStoresAsync`
searches several stores at once. The engine owns what it was given: disposing it cancels running work, waits for it and closes the stores.
The engine does not store the collections; the host sets them after every start.

## Indexing a collection

`IndexPipeline.RunAsync(collectionId, sources)` brings one collection up to date in one journaled run. A source is a folder
(`FileSource`) or the host's own connector (`ConnectorSource`).

1. **List.** The connector lists its documents. When a part cannot be listed, the report has `IsComplete = false` and nothing is removed.
2. **Skip.** A document with the stored change token is not opened. Without a token, or in a repair run (`IgnoreChangeTokens`), it is read
   and compared by content hash; equal content keeps its passages and vectors.
3. **Read and cut.** Bytes are decoded (byte order mark, UTF-8, else Windows-1252) and cut at headings, paragraphs, declarations or keys. A
   document above `MaxBufferedBytes` (1 MiB) is streamed: read once for its hash and once while the store writes it. Both ways give the same
   passages.
4. **Write.** Documents are committed in batches. Then the documents that are gone are removed.

| Case | Result |
|---|---|
| A document cannot be read, or changes while it is read | reported in `Rejected`; its indexed version stays |
| Binary, generated, or a format without a reader (PDF, Office, images) | reported in `Rejected`; an older indexed text is removed |
| Larger than the limit of the source, or only in the cloud | reported in `Skipped`; its indexed version stays |
| The connector or the store fails | the run ends `Failed` with the error code; committed documents stay |
| Cancelled | the run ends `Cancelled`; committed documents stay, nothing is removed |
| Another run writes to the collection | the run ends `Cancelled` with `IndexingElsewhere`, also as an event |
| The store is read-only or has another engine format | the run ends `Failed` with `StoreReadOnly` or `StoreRebuildRequired` |

**Resuming.** The next run continues after an interrupted one. Documents with change tokens need nothing for that. For the others the store's
meta keeps the last committed key (`engine.run.<source>.checkpoint`) until a run finishes. A resumed run does not read the documents
before it again (`SyncResult.Resumed`), so a change made to one of them after the interruption is found by the run after it.

**Several processes.** The default write lease works inside one process. When several processes open the same index, the host sets
`IndexPipelineOptions.WriteLease`.

**Not part of the run:** embeddings. New passages are pending in the store (`GetPendingEmbeddingsPageAsync`).

## Installing models

`ContextIndex.Engine.Models` brings model files into one folder and reports whether they can be used. `ContextIndex.Engine` does not
reference it; the host creates a `ModelInstaller` beside the engine.

```csharp
var installer = await ModelInstaller.OpenAsync(new ModelInstallerOptions { ModelsFolder = folder, AcceptLicenceAsync = AskUser });
await installer.InstallAsync("multilingual-e5-small", new HuggingFaceClient(http), progress, ct);      // download
await installer.InstallFromDirectoryAsync(bundledFolder, manifest, progress, ct);                      // shipped with the application
ModelStatus status = await installer.GetSearchModelStatusAsync(verifyContent: false, ct);
```

| State | Meaning | What helps |
|---|---|---|
| `Usable` | installed; `Folder` has the files | |
| `Missing` | not installed, or the catalog now pins other files | install |
| `Corrupt` | a file or `model.json` is missing or changed | install again: intact files are kept, only the others are transferred |
| `Incompatible` | the model needs another engine format (`EngineFormat`) | a newer engine |
| `NeedsLicenceAcceptance` | installed, but the acceptance of its licence is not recorded | install again: asks, and transfers nothing |

A status compares names and sizes. With `verifyContent` it also computes every checksum, which reads the whole model.

**Steps.** Files are collected in `.staging/<id>`, checked against size and SHA-256, and `model.json` is written. Then one rename makes
the model visible as `<id>`. If a version is already installed, it is moved to `.replaced/<id>` first; when the process dies between these
two renames, the next start moves it back. `OpenAsync` removes everything else an interrupted installation left.

**Downloads** are kept in `.downloads/<id>` until all files are complete. After a lost connection, a cancellation or a restart, the next
installation continues them. A partial download that was not continued for 7 days is removed (`PartialDownloadLifetime`).

**Several installations.** A lock file in `.locks` lets one installation per model work, also across processes. The others wait and then
find the model installed; cancel them to stop waiting.

**Manifests** are checked before anything is written: ids and paths that leave the folder of the model or that a platform does not allow
are refused, and a manifest cannot replace the files the catalog pins.

**Licence.** For a licence with `RequiresAcceptance`, `AcceptLicenceAsync` is asked before the transfer. Without it, the model is not
installed. The answer is recorded with the licence, so a changed licence is asked again.

**Network.** Only `HuggingFaceClient` uses it, and only when it is called. It needs HTTPS and follows redirects to
`AllowedDownloadHosts` only. The access token is sent to the base address only and appears in no message. The `HttpClient`, with its proxy
and time limits, belongs to the host.

**Events.** Each installation publishes one `ModelInstallFinished` (outcome, duration, bytes, error code). Progress goes to the
`IProgress` of the call.

**Catalog.** `ModelCatalog.BuiltIn` has the embedding models of ContextIndex. Vector size, pooling and prefixes are not part of it yet; they
come with the embeddings package.

## Requirements of library hosts

- **Error codes.** Every exception type of the engine implements `IEngineMessageException`; `ErrorCode` is one of the constants in
  `EngineMessageCodes`. Codes are stable: an existing code is never renamed or reused. Wrong use of the API throws the plain .NET
  exceptions (`ArgumentException`, `InvalidOperationException`, `ObjectDisposedException`), which have no code. Store failures arrive
  as `StoreFailureException` with the original exception as `InnerException`; its message never contains a path.
- **Public store id.** `StoreInfo.InstanceId` is 32 random lower-case hexadecimal digits, stored in the index itself. It is derived from
  no path, name or secret, so it may be shown and logged. It survives reopening, moving and renaming, and changes when the index is
  reset (`IndexReset` reports the old and the new id). A copied file has the same id until the copy calls `RenewInstanceIdAsync`.
  An index opened read-only that has no id yet reports none.
- **Timing events.** `StageMeasured` reports searches (`EngineStage.Search`) and writes (`EngineStage.Write`): one event per search, also
  over several stores, and one per index run when `SyncOptions.Run` is set. `IndexPipeline` also reports `Parse` (opening, reading and decoding) and `Chunk`. Of a
  streamed document, the first reading counts as `Chunk` and the second as `Write`.
- **Several stores.** `StoreSet` (`ContextIndex.Engine.Stores`) opens registered stores on demand, keeps a limited number open, closes idle
  ones, shares one memory limit for loaded vectors and answers one `SearchQuery` over all of them. A store that fails is listed in
  `StoreSetSearchResult.Failures`; the others still answer. Vector hits are merged by score, keyword hits by rank (scores of different
  indexes are not comparable). Call `UnregisterAsync` before renaming or deleting the folder of a store.
- **Sealed editions.** `SqliteIndexStore.SealAsync` writes a compact read-only copy of an index to one new file. It opens from a file, also
  in a folder without write access, or from a stream (read into memory, at most `MaxEditionStreamBytes`). Every write fails with
  `StoreReadOnly`, opening it for writing with `StoreSealed`, and an edition of another schema version with `StoreSchemaOutdated`.
  The seal protects against accidental changes; it is not a signature and does not prove who made the file.
