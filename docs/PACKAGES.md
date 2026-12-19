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
| `ContextIndex.Engine.Embeddings.Onnx` | net11.0 | `OnnxEmbeddingProvider` (local embeddings), `OnnxEmbeddingModels` (the embedding models of ContextIndex), `ExecutionProviders` (devices), `FolderModelSource`, JSON stores for speeds and hardware | Microsoft.ML.OnnxRuntime.Managed (the host adds the native package) |
| `ContextIndex.Engine.Testing` | net11.0 | REQUIRED/OPTIONAL store contract tests (abstract xunit.v3 classes with a store factory), run-journal contract tests (`RunJournalContractTests`), `InMemoryIndexStore` (every optional feature on the engine defaults), capability checks, fakes (`CallCountingIndexStore`, `FaultyRunJournal`); packable | xunit.v3.extensibility.core, xunit.v3.assert (no runner) |

Tests: `tests/ContextIndex.Engine.Tests` (rules, entry points, in-memory store, decorators, vector ranking, architecture and
closure), `tests/ContextIndex.Engine.Store.Sqlite.Tests` (SQLite store) and `tests/ContextIndex.Engine.Embeddings.Onnx.Tests`
(inference with a tiny generated model). The first two run the contract suites of
`ContextIndex.Engine.Testing`: a store's test project derives one class per suite with its `IStoreFactory`.
`benchmarks/ContextIndex.Engine.Benchmarks` measures the in-memory vector path (results in `MEASUREMENTS.md`).

## Planned (names only; no project yet)

| Package | Content |
|---|---|
| `ContextIndex.Engine.Analyzers.Documents` | Markdown, text, HTML, PDF (Arabic glyph extraction), Word, PowerPoint, Excel |
| `ContextIndex.Engine.Analyzers.Code` | code analyzers |
| `ContextIndex.Engine.Models` | model runtime core, catalogs, installer, downloads |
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

**Not part of the run:** embeddings. New passages are pending in the store (`GetPendingEmbeddingsPageAsync`). With
`EngineBuilder.UseEmbeddings(provider)`, `IndexEngine.SyncAsync` embeds them after a completed run. When that fails, the run stays
completed: `IndexRunResult.Warnings` has `EmbeddingIncomplete`, and the next call tries again. Without it, the host calls
`CollectionEmbedder` itself or searches by words only.

## Search by meaning

`ContextIndex.Engine.Embeddings.Onnx` computes vectors on the machine of the user. Its parts fit together through small contracts in
`Abstractions` (`ContextIndex.Engine.Embeddings`), so another provider can take its place.

| Part | Job |
|---|---|
| `IEmbeddingProvider` | turns texts into vectors; a text that fails gets an error, the others their vectors |
| `VectorSpace` | the identity of the vectors: model, revision, length, pooling, normalisation, passage prefix, token limit and format of the embedded text. Its `Id` is the model name in the store |
| `EmbeddingText` | the text embedded for a passage: title, headings and passage, at most 4,000 characters. `EmbeddingText.Format` is its version |
| `IEmbeddingModelSource` | says in which folder the files of a model are; `FolderModelSource` expects `<root>/<model id>/`. `ContextIndex.Engine.Models` implements it for installed models |
| `CollectionEmbedder` (in `Engine`) | gives the pending passages of a collection their vectors, page by page; failed passages stay pending |
| `VectorSpaceGuard` (in `Engine`) | records the space of a collection in the store. Another model fails with `VectorSpaceMismatch` until the host sets `AllowSpaceChange`; a search with another model gets a warning |
| `IProbeVectorStore` | keeps the vectors of three texts to check devices against; `StoreProbeVectors` (in `Engine`) keeps them in the index |
| `ISpeedSampleStore`, `IHardwareProfileStore` | measured speeds and the devices that were found; `JsonSpeedSampleStore` and `JsonHardwareProfileStore` keep them in files |

**Devices.** The processor is the default. `ExecutionProviders.DirectMl()` and `Cuda()` need the matching native package from the host; a
host can add others with `IExecutionProviderModule`. With `DeviceUse.First` the first device that works is used. With `All`, every device
works that returns the same vectors as the first one (cosine 0.999 over five short texts). `OnnxEmbeddingProvider.Devices` says what
became of each.

With `OnnxEmbeddingOptions.ProbeVectors = new StoreProbeVectors(store)`, the first load of a model stores the vectors of three short texts in
the index. Every later load compares each device with them. A device below cosine 0.99 is refused with `EmbeddingDeviceMismatch` and the next
one is tried, so a fallback never mixes unlike vectors in one index. To embed an index again with a refused device, call
`StoreProbeVectors.RemoveAsync(provider.ProbeKey)` and remove the old vectors. A provider for several stores needs one `IProbeVectorStore`
of the host. Without the option, devices are compared with each other only.

**Memory.** The model is loaded by the first call and unloaded after `UnloadAfter` (10 minutes) without use. `MemoryBudgetBytes` limits the
working memory of the inferences that run at the same time. It works with an estimate, not with measured memory, and does not include the
weights of the model.

**Native library.** The package depends on `Microsoft.ML.OnnxRuntime.Managed` only, version 1.24.4 or newer. The host adds the native
package of the same version.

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
  streamed document, the first reading counts as `Chunk` and the second as `Write`. `CollectionEmbedder` reports `Embed`, once per run.
- **Several stores.** `StoreSet` (`ContextIndex.Engine.Stores`) opens registered stores on demand, keeps a limited number open, closes idle
  ones, shares one memory limit for loaded vectors and answers one `SearchQuery` over all of them. A store that fails is listed in
  `StoreSetSearchResult.Failures`; the others still answer. Vector hits are merged by score, keyword hits by rank (scores of different
  indexes are not comparable). Call `UnregisterAsync` before renaming or deleting the folder of a store.
- **Sealed editions.** `SqliteIndexStore.SealAsync` writes a compact read-only copy of an index to one new file. It opens from a file, also
  in a folder without write access, or from a stream (read into memory, at most `MaxEditionStreamBytes`). Every write fails with
  `StoreReadOnly`, opening it for writing with `StoreSealed`, and an edition of another schema version with `StoreSchemaOutdated`.
  The seal protects against accidental changes; it is not a signature and does not prove who made the file.
