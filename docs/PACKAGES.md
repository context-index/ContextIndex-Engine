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
| `ContextIndex.Engine.WebSearch` | net11.0 | `SearxngSearchProvider` (`IWebSearchProvider`), `WebPageFetcher` (`IWebPageFetcher`), `WebSearchService` (search, then read the best pages), `WebOperationMeasured`. It references only Abstractions | AngleSharp (only its HTML tokenizer) |
| `ContextIndex.Engine.Testing` | net11.0 | REQUIRED/OPTIONAL store contract tests (abstract xunit.v3 classes with a store factory), run-journal contract tests (`RunJournalContractTests`), `InMemoryIndexStore` (every optional feature on the engine defaults), capability checks, fakes (`CallCountingIndexStore`, `FaultyRunJournal`); packable | xunit.v3.extensibility.core, xunit.v3.assert (no runner) |

Tests: `tests/ContextIndex.Engine.Tests` (rules, entry points, in-memory store, decorators, vector ranking, architecture and
closure), `tests/ContextIndex.Engine.WebSearch.Tests` (web search against a local fake web) and
`tests/ContextIndex.Engine.Store.Sqlite.Tests` (SQLite store). The first and the last run the contract suites of
`ContextIndex.Engine.Testing`: a store's test project derives one class per suite with its `IStoreFactory`.
`benchmarks/ContextIndex.Engine.Benchmarks` measures the in-memory vector path (results in `MEASUREMENTS.md`).

## Planned (names only; no project yet)

| Package | Content |
|---|---|
| `ContextIndex.Engine.Analyzers.Documents` | Markdown, text, HTML, PDF (Arabic glyph extraction), Word, PowerPoint, Excel |
| `ContextIndex.Engine.Analyzers.Code` | code analyzers |
| `ContextIndex.Engine.Models` | model runtime core, catalogs, installer, downloads |
| `ContextIndex.Engine.Embeddings.Onnx` | ONNX embeddings (managed ONNX Runtime only; the host picks the native package) |
| `ContextIndex.Engine.Store.PostgreSql` | PostgreSQL store with native vector search |
| `ContextIndex.Engine.Scheduling` | work queue, lanes, watcher, interval scheduler (proposes work; the host consents) |
| `ContextIndex.Engine.Chat` | chat orchestration with host-approved tools |
| `ContextIndex.Engine.Chat.LlamaCpp` | llama.cpp backend (the host adds the native backends) |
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

## Web search

`WebSearchService.SearchAsync(question)` asks an `IWebSearchProvider`, reads the best pages with an `IWebPageFetcher` and returns `WebSource`s.
A page that cannot be read contributes the snippet of the provider and says why (`PageError`). Both parts also work alone.

**Provider.** `SearxngSearchProvider` uses the JSON interface of a SearXNG instance. The host names the instance; there is no default. Naming it
allows requests to this host and port, also in the own network. Redirects of the instance are not followed.

**Which addresses a page may have.** A search result or a redirect can name any address, so every one is checked.

| Address | Read |
|---|---|
| public, https, standard port | yes |
| public, http | only with `AllowHttp` |
| public, another port; other schemes; sign-in data in the URL | no (`WebUrlNotAllowed`) |
| loopback, private, link-local, carrier-grade NAT, multicast, reserved and transition ranges, cloud metadata services | no (`WebAddressBlocked`) |
| host and port in `InternalTargets` | yes, also with http; not after a redirect from a public page |

- A host name is resolved once per connection (`IWebHostResolver`), all answers are checked, and the connection goes to a checked one. A name
  that changes its address between check and use (DNS rebinding) therefore gains nothing.
- A host name in `InternalTargets` opens loopback and private addresses, never link-local ones and metadata services. An IP address opens
  exactly itself. There are no wildcards and no ranges.
- No proxy is used, because it would resolve the name itself. On a computer that reaches the internet only through a proxy, pages cannot be read.

**Limits of the page fetcher**

| Limit | Default | When it is reached |
|---|---|---|
| `Timeout`, for a page with all redirects and waiting | 15 s | `WebTimeout` |
| `MaxBytes`, after decompression | 2 MiB | the beginning is used, `IsTruncated` |
| `MaxTextLength` | 100,000 code units | the text is cut, `IsTruncated` |
| `MaxRedirects` | 5 | `WebTooManyRedirects` |
| `MinHostInterval`, between two requests to one host | 1 s | the request waits; `WebHostBusy` when its turn comes after the time limit |
| `ContentTypes` | HTML, XHTML, plain text, Markdown | `WebContentTypeNotAllowed` |

**Text of a page.** Scripts, styles, form controls and hidden elements are left out, and so are invisible characters. The content is the `main`
element, else the `article` elements, else the smallest part with two thirds of the text outside links; navigation, header and footer of
the page are left out. The page is read token by token, without a document tree, so deep nesting cannot exhaust the stack. Text hidden by a style sheet
or added by a script is not recognised. The encoding comes from the byte order mark, the header, the page itself, or is UTF-8, else
Windows-1252.

**Untrusted text.** Titles, snippets and texts have the type `UntrustedText`; its `ToString()` shows only the length. A host reads `Value`
on purpose. For the Chat package, a tool with `ToolEffect.Network` returns `WebSearchResult.ToUntrustedText().Value`; Chat marks tool results
as data. The URL is foreign too: it can contain words for a reader or a model.

**What leaves the computer.** The provider gets the question, at most 400 code units, after `QueryFilter`. Servers see the user agent the host
sets and the address of the computer. No cookies, sign-in data, referrer or trace headers are sent.

**Not included:** `robots.txt`, rendering of pages that need scripts, PDF files, other search providers.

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
- **Web timing.** `WebOperationMeasured` (package WebSearch) reports every search and every page once, also cancelled and failed ones: duration,
  waiting, bytes, redirects and the error code. It contains no address and no query.
- **Several stores.** `StoreSet` (`ContextIndex.Engine.Stores`) opens registered stores on demand, keeps a limited number open, closes idle
  ones, shares one memory limit for loaded vectors and answers one `SearchQuery` over all of them. A store that fails is listed in
  `StoreSetSearchResult.Failures`; the others still answer. Vector hits are merged by score, keyword hits by rank (scores of different
  indexes are not comparable). Call `UnregisterAsync` before renaming or deleting the folder of a store.
- **Sealed editions.** `SqliteIndexStore.SealAsync` writes a compact read-only copy of an index to one new file. It opens from a file, also
  in a folder without write access, or from a stream (read into memory, at most `MaxEditionStreamBytes`). Every write fails with
  `StoreReadOnly`, opening it for writing with `StoreSealed`, and an edition of another schema version with `StoreSchemaOutdated`.
  The seal protects against accidental changes; it is not a signature and does not prove who made the file.
