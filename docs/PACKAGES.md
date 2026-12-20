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
| `ContextIndex.Engine.Abstractions` | net10.0; net11.0 | document model (`DocumentKey`, `DocumentKind`, `ChangeToken`, `ContentHash`), `IndexStoreBase`, `DelegatingIndexStore` (decorator base), `StoreCapabilities`, `EngineMessage`, engine events and the `IEngineEventSink` port, search contracts (`SearchQuery`, `SearchResult`, `Citation`, `PassageRef`), the `IRunJournal` and `IWriteLease` ports, the source connector contract (`ISourceConnector`), the analyzer contract (`IDocumentAnalyzer`) | none |
| `ContextIndex.Engine` | net11.0 | the facade (`EngineBuilder`, `IndexEngine`), `IndexBuilder` (an index in one call), rebuild and swap (`RebuildOptions`), `EngineStoreOpener` and `EngineFormat` (rebuild and reset events), change-token/content-hash skip rules, `SourceSynchronizer`, `IndexPipeline` (one run over the sources of a collection), `InMemoryVectorIndex` (int8 ranking, float32 re-rank, incremental refresh) and `VectorIndexTrimmer` (idle and memory-pressure unloading), `HybridSearcher` (keyword and vector search fused by rank), `IndexRunner` (every run ends in a terminal state; recovery of runs left by a dead process), `InMemoryRunJournal`, text decoding and chunking (`TextChunker`, `StreamingTextChunker`), `FileSystemConnector` with `ScanPolicy` | none |
| `ContextIndex.Engine.Store.Sqlite` | net11.0 | `SqliteIndexStore`: the complete reference store, every feature native; read snapshots hold a read transaction (`proposals/READ-SNAPSHOT.md`); `SqliteRunJournal`: the run journal in an SQLite file | Microsoft.Data.Sqlite (SQLitePCLRaw bundle), Dapper |
| `ContextIndex.Engine.Analyzers.Documents` | net11.0 | `DocumentAnalyzers`: Word, PowerPoint, Excel, HTML and Markdown into text with headings and pages | AngleSharp (only its HTML tokenizer) |
| `ContextIndex.Engine.Analyzers.Pdf` | net11.0 | `PdfAnalyzers`: PDF into text with pages, read in a helper process | PdfPig (only in the helper process) |
| `ContextIndex.Engine.Models` | net11.0 | `ModelCatalog` (models with pinned files), `ModelInstaller` (downloads and local folders, verified and activated in one step, model states), `HuggingFaceClient` (file lists and downloads) | none |
| `ContextIndex.Engine.Embeddings.Onnx` | net11.0 | `OnnxEmbeddingProvider` (local embeddings), `OnnxEmbeddingModels` (the embedding models of ContextIndex), `ExecutionProviders` (devices), `FolderModelSource`, JSON stores for speeds and hardware | Microsoft.ML.OnnxRuntime.Managed (the host adds the native package) |
| `ContextIndex.Engine.Chat` | net11.0 | `ChatOrchestrator` (search, prompt, streamed answer, approved tool calls, citation check), the model contract `IChatModel`, `EngineChatRetriever`, `ChatToolRegistry` and the ports `IToolApproval`, `IToolResultFilter`, `IToolAudit`, `IConversationStore` | none |
| `ContextIndex.Engine.Scheduling` | net11.0 | `RunScheduler`: when the collections are synchronised (requests, file changes, rescans, retries, after a crash), with the ports `IRunConsent`, `IRunCondition`, `IScheduleStore` and `IChangeWatcher`; `FileSystemChangeWatcher`. The engine does not need it | none |
| `ContextIndex.Engine.Testing` | net11.0 | REQUIRED/OPTIONAL store contract tests (abstract xunit.v3 classes with a store factory), run-journal contract tests (`RunJournalContractTests`), `InMemoryIndexStore` (every optional feature on the engine defaults), capability checks, fakes (`CallCountingIndexStore`, `FaultyRunJournal`), a virtual clock (`VirtualTimeProvider`); packable | xunit.v3.extensibility.core, xunit.v3.assert (no runner) |

Tests: `tests/ContextIndex.Engine.Tests` (rules, entry points, in-memory store, decorators, vector ranking, architecture and
closure), `tests/ContextIndex.Engine.Store.Sqlite.Tests` (SQLite store), `tests/ContextIndex.Engine.Analyzers.Documents.Tests` and
`tests/ContextIndex.Engine.Analyzers.Pdf.Tests` (formats, damaged and hostile files), `tests/ContextIndex.Engine.Models.Tests` (installer and
downloads, with a fake server), `tests/ContextIndex.Engine.Embeddings.Onnx.Tests` (inference with a tiny generated model),
`tests/ContextIndex.Engine.Chat.Tests` (chat with a scripted model) and `tests/ContextIndex.Engine.Scheduling.Tests` (the scheduler on a
virtual clock, and with the real engine). The first two run the contract suites of
`ContextIndex.Engine.Testing`: a store's test project derives one class per suite with its `IStoreFactory`.
`benchmarks/ContextIndex.Engine.Benchmarks` measures the in-memory vector path (results in `MEASUREMENTS.md`).

Every package also contains its licence, `THIRD-PARTY-NOTICES.md`, an SPDX SBOM (`_manifest/spdx_2.3/manifest.spdx.json`) and `natives.json`,
the native files it brings to an application with platform, checksum, origin and licence (`RELEASING.md`).

## Planned (names only; no project yet)

| Package | Content |
|---|---|
| `ContextIndex.Engine.Analyzers.Code` | code analyzers |
| `ContextIndex.Engine.Models` (rest) | model runtime core: devices, placement, residency; chat models |
| `ContextIndex.Engine.Store.PostgreSql` | PostgreSQL store with native vector search |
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

## Building an index in one call

`IndexBuilder` is for a build tool, a test, or an index that ships with an application:

```csharp
await using var store = new SqliteIndexStore(workFile);
RebuildResult result = await IndexBuilder.Create("docs")
    .AddSource(FileSource.Create(sourceId, folder, ScanPolicy.Documents))
    .AddAnalyzers(DocumentAnalyzers.Default)
    .UseChunking(new ChunkerOptions { TargetCharacters = 800 })   // optional
    .UseEmbeddings(provider)                                      // optional
    .UseStore(store)
    .BuildAsync(progress, ct);
if (result.IsSwapped) await store.SealAsync("docs.edition", ct);  // optional: one read-only file
```

The store stays open and belongs to the caller. A collection appears in searches only when it is complete, also in a store that has an
older version of it: the builder uses the rebuild described below. Equal sources and settings give the same documents and passages in the
same order. The files are not equal byte by byte, because every store has its own random id.

## Rebuilding a collection

An index of another engine format is never migrated. `IndexEngine.RebuildAsync` builds a new version of the collection next to the one in use
and swaps them. By default the host decides when (`RebuildPolicy.AskHost`): opening raises `RebuildRequired`, and index runs of the
collection fail with `StoreRebuildRequired` until then. With `RebuildPolicy.Automatic` the next `SyncAsync` rebuilds.

1. **Start.** The run takes the write lease and records the new version before its first document.
2. **Build.** It reads every source and, with `RebuildOptions.Embeddings`, computes the vectors.
3. **Validate.** The new version must have every document that was read. A source that could not be listed completely always ends the rebuild
   with `RebuildSourceIncomplete`. Documents of the old version that cannot be read now, and passages without a vector, end it with
   `RebuildIncomplete`, unless `AllowMissingContent` is set.
4. **Swap.** One write in the store puts the new version in use. The engine reads it back; only then is the swap done.
5. **Clean up.** The old version is deleted. With `KeepPrevious` it stays until `ConfirmRebuildAsync`; `RevertRebuildAsync` goes back to it.

| Case | Result |
|---|---|
| A search during the rebuild | answered from the old version; `SearchResult.State` is `Rebuilding` |
| A search during the swap | runs again when the version it used was replaced, so it does not mix two versions |
| Cancelled, failed, or the process ends before the swap | the old version stays in use; the next `RebuildAsync` goes on with what is committed, and `RevertRebuildAsync` discards it |
| The process ends after the swap | the new version is in use; the next run of the collection deletes the rest of the old one |
| The old version cannot be deleted | the run is `Completed` with `CleanupException`; the next run tries again |
| Another run or builder writes to the collection | `Cancelled` with `IndexingElsewhere`. Normal runs wait for the next time too, because a rebuild has the write lease to its end |
| Another embedding model than the collection has, or none | `VectorSpaceMismatch` before anything is read, unless `AllowSpaceChange` is set |

Progress goes to `IProgress<RebuildProgress>` and, as the same events, to the event sink; `IndexSwapped` follows the swap.

**Space.** Until the old version is deleted, the store holds both. SQLite reuses the freed space but does not make the file smaller.

**Stored references.** Passages can move in a rebuild. `IndexEngine.ResolvePassageAsync` finds the passage of a stored `PassageRef` again:
`Exact`, `Moved` (the same text at another position) or `Missing`.

**Reading the store directly.** A rebuilt collection is stored under another id. Searches, runs, `CollectionEmbedder` and `VectorSpaceGuard` take
the collection id as always; calls such as `ListDocumentsAsync` need the id of `IndexEngine.GetStoredCollectionIdAsync`.

**Several collections in one store.** Each collection records its own format (`engine.collection.<id>.versions` in the store's meta). The store
counts as rebuilt when all collections set in the engine are.

**Not covered:** a change of the database schema. `SqliteIndexStore` still empties an index with an older schema when it opens it
(`IndexReset`), so there is no old version to search during that rebuild.

## Indexing a collection

`IndexPipeline.RunAsync(collectionId, sources)` brings one collection up to date in one journaled run. A source is a folder
(`FileSource`) or the host's own connector (`ConnectorSource`).

1. **List.** The connector lists its documents. When a part cannot be listed, the report has `IsComplete = false` and nothing is removed.
2. **Skip.** A document with the stored change token is not opened. Without a token, or in a repair run (`IgnoreChangeTokens`), it is read
   and compared by content hash; equal content keeps its passages and vectors.
3. **Read and cut.** The analyzer of its kind turns a document into text with headings and pages (see below). Without one, bytes are decoded (byte order mark, UTF-8, else Windows-1252) and cut at headings, paragraphs, declarations or keys. A
   document above `MaxBufferedBytes` (1 MiB) is streamed: read once for its hash and once while the store writes it. Both ways give the same
   passages.
4. **Write.** Documents are committed in batches. Then the documents that are gone are removed.

| Case | Result |
|---|---|
| A document cannot be read, or changes while it is read | reported in `Rejected`; its indexed version stays |
| Binary, or a format without a reader (images; Office and PDF without an analyzer) | reported in `Rejected`; an older indexed text is removed |
| A file with the mark of a generator, when `ScanPolicy.SkipGeneratedFiles` is on (default; off in `ScanPolicy.Documents`) | reported in `Rejected`; an older indexed text is removed |
| An analyzer refuses a document or fails: too large, too complex, over the time limit, or damaged | reported in `Rejected`; its indexed version stays, and the next run tries it again |
| A document is protected by a password | reported in `Rejected`; an older indexed text is removed |
| Larger than the limit of the source, or only in the cloud | reported in `Skipped`; its indexed version stays |
| A source fails as a whole | reported in `FailedSources`; the other sources are processed, then the run ends `Failed` with the first error |
| The store fails | the run ends `Failed` with the error code at once; committed documents stay |
| A source is no longer listed | its documents are removed and reported in `RemovedSources`, unless `KeepUnlistedSources` is set |
| Cancelled | the run ends `Cancelled`; committed documents stay, nothing is removed |
| Another run writes to the collection | the run ends `Cancelled` with `IndexingElsewhere`, also as an event |
| The store is read-only or has another engine format | the run ends `Failed` with `StoreReadOnly` or `StoreRebuildRequired` |

**Resuming.** The next run continues after an interrupted one. Documents with change tokens need nothing for that. For the others the store's
meta keeps the last committed key (`engine.run.<source>.checkpoint`) until a run finishes. A resumed run does not read the documents
before it again (`SyncResult.Resumed`), so a change made to one of them after the interruption is found by the run after it.

**Sources of a collection.** The store's meta keeps the ids of the sources that were synchronised (`engine.collection.<id>.sources`). A run gets
all sources of its collection. For a run over a part of them, set `IndexRunOptions.KeepUnlistedSources`.

**Several processes.** The default write lease works inside one process. When several processes open the same index, the host sets
`IndexPipelineOptions.WriteLease`.

**Not part of the run:** embeddings. New passages are pending in the store (`GetPendingEmbeddingsPageAsync`); `CollectionEmbedder`
gives them vectors.

## Search by meaning

`ContextIndex.Engine.Embeddings.Onnx` computes vectors on the machine of the user. Its parts fit together through small contracts in
`Abstractions` (`ContextIndex.Engine.Embeddings`), so another provider can take its place.

| Part | Job |
|---|---|
| `IEmbeddingProvider` | turns texts into vectors; a text that fails gets an error, the others their vectors |
| `VectorSpace` | the identity of the vectors: model, revision, length, pooling, normalisation, passage prefix and token limit. Its `Id` is the model name in the store |
| `IEmbeddingModelSource` | says in which folder the files of a model are; `FolderModelSource` expects `<root>/<model id>/` |
| `CollectionEmbedder` (in `Engine`) | gives the pending passages of a collection their vectors, page by page; failed passages stay pending |
| `VectorSpaceGuard` (in `Engine`) | records the space of a collection in the store. Another model fails with `VectorSpaceMismatch` until the host sets `AllowSpaceChange`; a search with another model gets a warning |
| `ISpeedSampleStore`, `IHardwareProfileStore` | measured speeds and the devices that were found; `JsonSpeedSampleStore` and `JsonHardwareProfileStore` keep them in files |

**Devices.** The processor is the default. `ExecutionProviders.DirectMl()` and `Cuda()` need the matching native package from the host; a
host can add others with `IExecutionProviderModule`. With `DeviceUse.First` the first device that works is used. With `All`, every device
works that returns the same vectors as the first one (cosine 0.999 over five short texts). `OnnxEmbeddingProvider.Devices` says what
became of each. Vectors already in the store are not compared with those of the current device.

**Memory.** The model is loaded by the first call and unloaded after `UnloadAfter` (10 minutes) without use. `MemoryBudgetBytes` limits the
working memory of the inferences that run at the same time. It works with an estimate, not with measured memory, and does not include the
weights of the model.

**Native library.** The package depends on `Microsoft.ML.OnnxRuntime.Managed` only, version 1.24.4 or newer. The host adds the native
package of the same version.

## Document analyzers

```csharp
EngineBuilder.Create().UseStore(store).AddAnalyzers(DocumentAnalyzers.Default)
```

An `IDocumentAnalyzer` turns the documents of its formats into text with headings and pages; the engine cuts that text into passages. A
passage never crosses a page. When two analyzers read the same kind, the one added last is used, so a host can replace one. Id and version
of the analyzer are part of the fingerprint of its documents: a new version reads only these again.

| Format | Text | Structure |
|---|---|---|
| Word (`docx`, `docm`) | paragraphs, tables (a line per row), text boxes; inserted text, but not deleted text; a footnote after the paragraph or table that refers to it. Not read: headers, footers, endnotes, comments | headings from styles and outline levels |
| PowerPoint (`pptx`, `pptm`) | text, tables, speaker notes | a slide is a page, its title a heading |
| Excel (`xlsx`, `xlsm`) | a line per row with the values of its cells; of a formula, the last result. Numbers and dates as they are stored | a sheet is a section |
| HTML | visible text; scripts and styles are left out, nothing is loaded | `h1` to `h6` |
| Markdown | the source text, with its line numbers | headings |

Plain text, source code and configuration files need no analyzer. PDF has its own package, see below. RTF and the old Office formats (`doc`, `ppt`, `xls`) have none.

**Limits** (`DocumentAnalyzerOptions`). A document above a limit is refused, never indexed in part.

| Option | Default | Code |
|---|---|---|
| `MaxOfficeBytes` | 256 MiB | `DocumentTooLarge` |
| `MaxHtmlBytes` | 32 MiB | `DocumentTooLarge` |
| `MaxMarkdownBytes` | 8 MiB | none: a larger file is streamed as text |
| `MaxTextCharacters` | 8 million | `DocumentTooComplex` |
| `MaxUnpackedBytes` (parts of an Office file that are read) | 512 MiB | `DocumentTooComplex` |
| `MaxArchiveEntries` | 20 000 | `DocumentTooComplex` |
| `MaxCells` | 2 million | `DocumentTooComplex` |
| `IndexPipelineOptions.MaxAnalysisTime` | 2 minutes | `DocumentTimeout` |

Office files are read as a stream of XML without DTDs; HTML as a stream of tokens. No tree is built, so deep nesting costs no stack. Of the
documents above 16 MiB, one is analyzed at a time in the process. The analyzers run in the host's process: the time limit ends an analyzer
that checks its cancellation token, as those of this package do, but cannot stop foreign code that does not.

## PDF

```csharp
EngineBuilder.Create().UseStore(store).AddAnalyzers(DocumentAnalyzers.Default).AddAnalyzers(PdfAnalyzers.Create())
```

A hostile PDF file can end the process that reads it, and no .NET code can catch that. `ContextIndex.Engine.Analyzers.Pdf` therefore starts a
helper process for every document, sends it the file and receives the text. The app never loads PdfPig. An app without PDF does not need the
package; the engine does not reference it.

| App | Helper process |
|---|---|
| runs on an installed .NET runtime | the assembly of the package, started with the `dotnet` host, runtime configuration and libraries of the app; nothing to set up |
| self-contained or single file | the app itself: `PdfAnalyzerOptions.Helper = PdfHelperCommand.ThisApplication`, and `PdfHelper.RunIfRequested(args)` first in `Main`. Without it `PdfAnalyzers.Create` throws `InvalidOperationException` |

| Option | Default | Enforced by | Code |
|---|---|---|---|
| `MaxPdfBytes` | 256 MiB | the engine, before the helper starts | `DocumentTooLarge` |
| `MaxMemoryBytes` (the whole helper) | 1 GiB | the heap limit of .NET; a job object on Windows; a watchdog that looks every 50 ms | `DocumentTooComplex` |
| `MaxReadTime` | 1 minute | the app ends the helper | `DocumentTimeout` |
| `MaxPages` | 10 000 | the helper | `DocumentTooComplex` |
| `MaxTextCharacters` | 8 million | the helper; the app also limits the size of the answer | `DocumentTooComplex` |
| `MaxHelpers` | 2 at the same time | the app | none: documents wait |

A helper that crashes refuses its document with `DocumentReaderCrashed`. When the helper cannot be started at all, the code is
`DocumentReaderUnavailable`. In both cases the indexed version stays, as for every refused document. A helper ends with its document, when the
run is cancelled, and when the app ends. It costs about 0.6 seconds per document (measured on one Windows x64 PC, small files).

A page that cannot be read refuses the whole document. A file without a text layer is indexed without text. Lines with Arabic, Hebrew or
Persian text are put into reading order and presentation forms become plain letters.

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

**Catalog.** `ModelCatalog.BuiltIn` has the embedding models of ContextIndex. Vector size, pooling and prefixes are
not part of it: `OnnxEmbeddingModels` of the embeddings package has them.

## Chat

`ChatOrchestrator.AnswerAsync(ChatTurnRequest)` runs one turn while the host reads its events: `ChatSourcesFound`, then `ChatTextDelta` and
`ChatToolCallFinished`, at the end `ChatTurnCompleted` with the whole `ChatAnswer`.

**Model.** The host implements `IChatModel`: context size, token count, streamed generation. The implementation applies the chat template and
turns the model's own tool-call format into `ChatModelToolCall`.

**Citations.** Passages get the ids `P1`, `P2`, ..., tool results `D1`, `D2`, ... (both prefixes can be changed). A `ChatSource` carries the
`Citation` with its `PassageRef`, the store id, and the document and chunk id. `ChatAnswer.Citations` lists what the answer cites;
`UnknownCitations` lists ids the model invented. The engine checks that a cited source exists, not that it supports the statement.

**Token budget.** The context window minus `MaxOutputTokens` is the room for the prompt.

| Part | When the room is short |
|---|---|
| Rules, question, tool definitions | always complete; otherwise the turn fails with `ChatPromptTooLong` |
| Passages | in the order of the search; one that does not fit is left out (`OmittedSources`) |
| Earlier turns | the newest are kept, the oldest go first (`OmittedTurns`). `HistoryShare` (30 %) is theirs; room the passages leave is added |
| Tool results | cut to `MaxToolResultTokens`; earlier turns make room for them. A call whose result cannot fit does not run |

**Tool calls.** One call goes through these steps; whatever fails, the model gets a short note instead of a result.

1. The tool must be registered and the arguments must match its JSON schema. A schema with a keyword the engine cannot check is refused when
   the tool is added.
2. `IToolApproval` decides about every call, also about tools that only read. It may change the arguments, which are checked again. A
   refusal, an exception, a null answer or a timeout (`ApprovalTimeout`) means that the tool does not run.
3. The tool runs, then `IToolResultFilter` masks the result.
4. `IToolAudit` records the call, also a refused one. When recording a call that ran fails, its result is dropped.

**Untrusted text.** Passages and tool results stand in elements whose end is random for every prompt. Chat-template tokens, imitated
delimiters and invisible characters in them lose their effect, as in earlier turns and in the question. The rules tell the model to
treat the elements as data. None of this guarantees that a model ignores an instruction in a document: the approval is the protection, and
`ToolCallProposal.AfterUntrustedText` tells the host when the model had read foreign text. The engine does not look for secrets in passages;
a host that needs it wraps `IChatRetriever`.

**Ending.** A cancelled turn throws `OperationCanceledException` and passes on nothing more. Only finished turns are stored in the conversation.
Errors of the search and the model arrive as `ChatFailureException` with `ChatRetrievalFailed` or `ChatModelFailed`.

**Not included:** a model runtime, the recognition of follow-up questions (the host can set `SearchText`) and of the reply language (the host
can set `ReplyLanguage`).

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
| `Failed` with `SourceUnavailable` | as `Failed`, and the folders are watched anew. The journal shows this run as completed, because the engine removes nothing when a source is gone. The folders are also watched anew when another source failed first and the run has its code |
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
  over several stores, and one per index run when `SyncOptions.Run` is set. `IndexPipeline` also reports `Parse` (opening, reading, decoding and analyzing) and `Chunk`. Of a
  streamed document, the first reading counts as `Chunk` and the second as `Write`. `CollectionEmbedder` reports `Embed`, once per run.
- **Chat timing.** `ChatTurnMeasured` (package Chat) reports every turn once, also a cancelled or failed one: time to the first token, prompt
  processing, generation, search, approval and tools, and tokens per second. It contains no text.
- **Several stores.** `StoreSet` (`ContextIndex.Engine.Stores`) opens registered stores on demand, keeps a limited number open, closes idle
  ones, shares one memory limit for loaded vectors and answers one `SearchQuery` over all of them. A store that fails is listed in
  `StoreSetSearchResult.Failures`; the others still answer. Vector hits are merged by score, keyword hits by rank (scores of different
  indexes are not comparable). Call `UnregisterAsync` before renaming or deleting the folder of a store.
- **Sealed editions.** `SqliteIndexStore.SealAsync` writes a compact read-only copy of an index to one new file. It opens from a file, also
  in a folder without write access, or from a stream (read into memory, at most `MaxEditionStreamBytes`). Every write fails with
  `StoreReadOnly`, opening it for writing with `StoreSealed`, and an edition of another schema version with `StoreSchemaOutdated`.
  The seal protects against accidental changes; it is not a signature and does not prove who made the file.
