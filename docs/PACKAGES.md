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
| `ContextIndex.Engine.Hosting` | net11.0 | the engine in a .NET generic host: `AddContextIndexEngine`, opening, running the scheduler and closing with the host, settings from the configuration, `EngineHost` with its health status. No other package needs it | none (the `Microsoft.Extensions` abstractions are part of .NET 11) |
| `ContextIndex.Engine.Scheduling` | net11.0 | `RunScheduler`: when the collections are synchronised (requests, file changes, rescans, retries, after a crash), with the ports `IRunConsent`, `IRunCondition`, `IScheduleStore` and `IChangeWatcher`; `FileSystemChangeWatcher`. The engine does not need it | none |
| `ContextIndex.Engine.Store.Sqlite` | net11.0 | `SqliteIndexStore`: the complete reference store, every feature native; read snapshots hold a read transaction (`proposals/READ-SNAPSHOT.md`); `SqliteRunJournal`: the run journal in an SQLite file | Microsoft.Data.Sqlite (SQLitePCLRaw bundle), Dapper |
| `ContextIndex.Engine.Testing` | net11.0 | REQUIRED/OPTIONAL store contract tests (abstract xunit.v3 classes with a store factory), run-journal contract tests (`RunJournalContractTests`), `InMemoryIndexStore` (every optional feature on the engine defaults), capability checks, fakes (`CallCountingIndexStore`, `FaultyRunJournal`), a virtual clock (`VirtualTimeProvider`); packable | xunit.v3.extensibility.core, xunit.v3.assert (no runner) |

Tests: `tests/ContextIndex.Engine.Tests` (rules, entry points, in-memory store, decorators, vector ranking, architecture and
closure) and `tests/ContextIndex.Engine.Store.Sqlite.Tests` (SQLite store). Both run the contract suites of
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
| `ContextIndex.Engine.Chat` | chat orchestration with host-approved tools |
| `ContextIndex.Engine.Chat.LlamaCpp` | llama.cpp backend (the host adds the native backends) |
| `ContextIndex.Engine.WebSearch` | web search provider and page fetcher |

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

## Scheduling index runs

`RunScheduler` (package `ContextIndex.Engine.Scheduling`) decides when `IndexEngine.SyncAsync` runs. The host sets one `CollectionSchedule` per
collection after every start and calls `RunAsync(stopToken)`. Stop it before the engine is disposed.

**Nothing starts unasked.** A run the host requests (`RequestRun`) starts without a question. Every other run is proposed to `IRunConsent`;
the default refuses all of them. `RunConsent.Approve` allows all.

**What starts a run**

| Trigger | When |
|---|---|
| `Manual` | `RequestRun`. Ends a pause, a block and a delay of the collection |
| `Change` | something changed in a watched folder, and then nothing for `ChangeQuietPeriod` (2 s), or `ChangeMaxDelay` (1 min) is over |
| `Rescan` | `RescanInterval` after the end of the last run |
| `Startup` | the scheduler starts and the collection is watched or has `RunAtStart`; also after its folders were replaced |
| `Resume` | the newest run of the collection in `SchedulerOptions.Journal` was interrupted by the end of its process |

A collection has at most one running and one waiting run. Further reasons join the waiting one. A change during a run starts another run
after it.

**Which one starts first.** The higher priority, then the collection that was served longest ago, then the one that waits longest. Every
`AgingInterval` (10 min) a waiting run rises by one priority. `MaxConcurrentRuns` (2) limits all runs together, a lane limits its own runs
inside that.

**How an attempt ends**

| Outcome | What follows |
|---|---|
| `Completed` | nothing, or the run that was wanted meanwhile |
| `Failed` | again after 30 s, then twice as long each time, at most 1 h (`FailureRetry`). A change does not shorten the delay |
| `Failed` with a code of `PermanentFailures` | blocked until the next rescan, a request or a new schedule |
| `Failed` with `SourceUnavailable` | as `Failed`, and the folders are watched anew. The journal shows this run as completed, because the engine removes nothing when a source is gone |
| `Busy` | another run holds the write lease: again after 15 s, at most 5 min (`BusyRetry`). Not a failure. Each attempt leaves a cancelled run in the journal |
| `Paused` | continues when the pause or the condition ends |
| `Declined` | given up, or proposed again when the answer says so |
| `Cancelled`, `Stopped` | over; a stopped run is wanted again at the next start if the schedule store is durable |

**Pausing.** `Pause` and `Resume` hold back one collection. An `IRunCondition` holds back all of them: `RunSwitch` for what the host knows
(battery, metered network), `UserActivityCondition` for an active user. The package does not ask the operating system. A condition also
stops the running runs (`StopRunsOnCondition`); they continue from their last commit. A request with `IgnoreConditions` runs anyway.

**After a restart.** `IScheduleStore` keeps the waiting run, its delay, the failures and the pause. The default is in memory: then the
journal alone tells which runs were interrupted and when the last one completed. With a `StoreSet`, use collection ids that differ between the
stores: the journal does not record the store.

**Watching folders.** `FileSystemChangeWatcher` reports only that something changed, because a run compares the whole folder anyway.

| Case | What happens |
|---|---|
| Too many changes at once, events are lost | a run, which finds every change |
| A folder with thousands of files is moved or renamed | one run |
| Network drive | watched, and also rescanned every `UnwatchedRescanInterval` (15 min), because servers do not report every change |
| The folder cannot be watched (missing, system limit), or the watch breaks | rescanned at the same interval and tried again (`WatchRetry`); listed in `CollectionStatus.UnwatchedFolders` |
| `.git`, the ignored folder names and other file extensions of the `ScanPolicy` | no run. Ignore patterns are not applied: such a change starts a run that finds nothing |

**Events and status.** `SchedulerOptions.Events` receives `RunQueued`, `RunStarted`, `RunProgressed` and `RunEnded` one at a time and in this order
for each run, and `RunConditionsChanged`, `WatchingChanged` and `SchedulerPortFailed`. `GetStatus()` shows every collection now.

**Time.** All delays use elapsed time, so changing the date or time of day has no effect. `VirtualTimeProvider` of the Testing package replaces
the clock in tests.

## Running in a generic host

`AddContextIndexEngine` (package `ContextIndex.Engine.Hosting`) registers one engine in the service container of a generic host; the README of
the package has an example. The application registers the store as a singleton: `IndexStoreBase` or `StoreSet`.

**What the container has.** `EngineHost`, `IndexEngine`, `RunScheduler`, `EngineOptions`, `SchedulerOptions` and `IRunJournal` (in memory unless the
application registers one), all singletons. `IndexEngine` and `RunScheduler` exist from the start of the host on. A service that is created
earlier, such as another hosted service, takes `EngineHost` and reads `Engine` in its `StartAsync`.

**Ports.** These are used when the application registers them as singletons: `IRunJournal`, `IWriteLease`, `IEngineEventSink`, `IRunExecutor`,
`IScheduleStore`, `IRunConsent`, every `IRunCondition`, `IChangeWatcher`, `TimeProvider`. A `StoreSet` has its own options and gets none of them.

**Starting and stopping**

| Step | What happens |
|---|---|
| before the first `StartAsync` | the store opens, then `OnOpened` sets the collections and schedules. A failure fails the start of the host |
| after the last `StartAsync` | the scheduler starts |
| `StopAsync` | the runs are cancelled; the scheduler waits for them and saves what is still wanted |
| after the last `StopAsync` | the engine cancels other work, waits for it and closes the stores |
| disposing without a stop | the same two steps, before the container disposes the engine, the store and the journal |

**Time limit.** `StopTimeout` (20 s) limits the waiting in both stopping steps together. Keep it below `HostOptions.ShutdownTimeout` (30 s). Work
that ignores its cancellation, for example on a network drive that does not answer, is left behind with a warning in the log. The store
is then disposed under it. Committed documents stay; the next start marks the run as interrupted and continues it.

**Settings.** `EngineHostingOptions.Configuration` takes a configuration section. It is read once, when the host starts. An unknown or invalid
setting fails the start. Times are written as `hours:minutes:seconds`.

| Setting | Default |
|---|---|
| `StopTimeout` | `00:00:20` |
| `Indexing:BatchSize`, `Indexing:MaxBufferedBytes`, `Indexing:JournalWriteTimeout` | 64, 1048576, `00:00:10` |
| `Scheduler:MaxConcurrentRuns`, `Scheduler:Lanes:<name>` | 2, no lanes |
| `Scheduler:AgingInterval`, `Scheduler:ChangeQuietPeriod`, `Scheduler:ChangeMaxDelay`, `Scheduler:UnwatchedRescanInterval` | `00:10:00`, `00:00:02`, `00:01:00`, `00:15:00` |
| `Scheduler:FailureRetry:Initial` and `:Maximum` | `00:00:30`, `01:00:00` |
| `Scheduler:BusyRetry:Initial` and `:Maximum` | `00:00:15`, `00:05:00` |
| `Scheduler:WatchRetry:Initial` and `:Maximum` | `00:00:30`, `00:15:00` |
| `Scheduler:StopRunsOnCondition` | `true` |

Ports of the container replace settings, and `ConfigureEngine` and `ConfigureScheduler` have the last word. Runs the scheduler wants to start
by itself still need `IRunConsent`; there is no setting for it.

**Health.** `EngineHost.GetStatus()` returns state, health, error code and counts. It contains no path, collection id or exception text.

| Health | When |
|---|---|
| `Healthy` | the engine is open |
| `Degraded` | searches work, but the scheduler has ended with an error, a store must be rebuilt, or a collection fails or is blocked |
| `Unhealthy` | the engine is not open: before and during the start, after a failed start, while and after stopping |

The package has no dependency on a health-check library; a check of the host maps these three values.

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
