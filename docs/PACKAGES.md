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
| `ContextIndex.Engine.Chat` | net11.0 | `ChatOrchestrator` (search, prompt, streamed answer, approved tool calls, citation check), the model contract `IChatModel`, `EngineChatRetriever`, `ChatToolRegistry` and the ports `IToolApproval`, `IToolResultFilter`, `IToolAudit`, `IConversationStore` | none |
| `ContextIndex.Engine.Chat.LlamaCpp` | net11.0 | `LlamaCppChatModel`: a local GGUF model as `IChatModel`, run by llama.cpp; loads on demand, unloads when idle. The application adds the native backend | LLamaSharp 0.30.0 (managed) |
| `ContextIndex.Engine.Testing` | net11.0 | REQUIRED/OPTIONAL store contract tests (abstract xunit.v3 classes with a store factory), run-journal contract tests (`RunJournalContractTests`), `InMemoryIndexStore` (every optional feature on the engine defaults), capability checks, fakes (`CallCountingIndexStore`, `FaultyRunJournal`); packable | xunit.v3.extensibility.core, xunit.v3.assert (no runner) |

Tests: `tests/ContextIndex.Engine.Tests` (rules, entry points, in-memory store, decorators, vector ranking, architecture and
closure), `tests/ContextIndex.Engine.Chat.Tests` (chat with a scripted model),
`tests/ContextIndex.Engine.Chat.LlamaCpp.Tests` (the llama.cpp adapter with a fake runtime; with a real model when
`CONTEXTINDEX_ENGINE_TEST_GGUF` names a small GGUF chat model) and `tests/ContextIndex.Engine.Store.Sqlite.Tests` (SQLite
store). The first and the last run the contract suites of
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

**Not included:** a model runtime (see "Local chat models"), the recognition of follow-up questions (the host can set `SearchText`) and of the reply language (the host
can set `ReplyLanguage`).

## Local chat models

`LlamaCppChatModel` (package `ContextIndex.Engine.Chat.LlamaCpp`) runs a GGUF file with llama.cpp through LLamaSharp.

**Native backends.** The package brings none. The application adds one or more of these packages, in exactly the version 0.30.0. Sizes are
the unpacked native files of one platform.

| Package | win-x64 | win-arm64 | linux-x64 | linux-arm64 | osx-arm64 |
|---|---|---|---|---|---|
| `LLamaSharp.Backend.Cpu` | 20 MB | 5 MB | 30 MB | 7 MB | 7 MB, with Metal |
| `LLamaSharp.Backend.Vulkan.Windows`, `.Linux` | 55 MB | none | 58 MB | none | none |
| `LLamaSharp.Backend.Cuda12.Windows`, `.Linux` | 541 MB | none | 549 MB | none | none |
| `LLamaSharp.Backend.Cuda13.Windows`, `.Linux` | 145 MB | none | 162 MB | none | none |

The CPU package is needed beside the Vulkan and CUDA packages: they take their processor part from it. By default a backend package copies the
files of all its platforms into the output folder. On ARM64 under Windows and Linux a model runs on the processor only.

**Residency.** `OpenAsync` checks the file, the runtime and the chat template and reads the vocabulary, so that tokens can be counted. The
first answer loads the weights. Answers share them; each has its own context, only as large as its prompt and longest answer need.
`IdleUnloadDelay` after the last answer, or with `UnloadAsync`, the weights are released. `Status` says whether the model is loaded.

**Graphics processor.** `GpuLayers` sets how many layers run there (`AllGpuLayers`: all). If none is available, the model runs on the processor and
`Status.Warning` carries `ChatGpuUnavailable`. The native library is chosen once per process, by the first model: if that one asks for no
graphics processor, later ones get none from Vulkan or CUDA either.

| Code | Meaning |
|---|---|
| `ChatModelNotFound` | the file does not exist |
| `ChatModelLoadFailed` | the file is damaged, not readable or of an architecture this llama.cpp does not know |
| `ChatModelOutOfMemory` | not enough memory for the weights or the context: a smaller model, a smaller `ContextTokens` or fewer `GpuLayers` can help |
| `ChatRuntimeMissing` | no backend package for this platform, or its files cannot be loaded. The process must be restarted after installing one |
| `ChatTemplateUnsupported` | the model has no chat template, or one that llama.cpp does not recognise |
| `ChatPromptTooLong` | the prompt does not fit; found out before the weights are loaded |
| `ChatModelFailed` | the generation failed |

**Limits.**

- The model is not offered tools, because the tool-call formats of the models are not read yet.
- A reasoning block is left out of the answer when it is written as `<think>...</think>` at the beginning. Other formats appear as text.
- Only chat templates llama.cpp recognises work; it does not run the template program of a model.
- The prompt is read anew for every answer.
- Cancelling interrupts the processor at once. A graphics processor finishes its current work first: with Vulkan that usually took less than
  0.1 s; two slow cases (8 s and 44 s) are not explained yet.
- `MaxParallelGenerations` lets answers take turns token by token: LLamaSharp computes one step at a time in the whole process.
- A context that does not fit into graphics memory is reported. A lack of memory during a generation could end the process inside the driver or
  llama.cpp; this is not tested.
- The native log is not shown. An application that wants it, or its own folder for the native files, configures `NativeLibraryConfig` of LLamaSharp
  and sets `ConfigureNativeLibrary = false`.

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
