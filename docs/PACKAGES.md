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
| `ContextIndex.Engine` | net11.0 | the facade (`EngineBuilder`, `IndexEngine`), `EngineStoreOpener` and `EngineFormat` (rebuild and reset events), change-token/content-hash skip rules, `SourceSynchronizer`, `IndexPipeline` (one run over the sources of a collection), `InMemoryVectorIndex` (int8 ranking, float32 re-rank, incremental refresh) and `VectorIndexTrimmer` (idle and memory-pressure unloading), `HybridSearcher` (keyword and vector search fused by rank), `IndexRunner` (every run ends in a terminal state; recovery of runs left by a dead process), `InMemoryRunJournal`, text decoding and chunking (`TextChunker`, `StreamingTextChunker`), `FileSystemConnector` with `ScanPolicy` | none |
| `ContextIndex.Engine.Store.Sqlite` | net11.0 | `SqliteIndexStore`: the complete reference store, every feature native; read snapshots hold a read transaction (`proposals/READ-SNAPSHOT.md`); `SqliteRunJournal`: the run journal in an SQLite file | Microsoft.Data.Sqlite (SQLitePCLRaw bundle), Dapper |
| `ContextIndex.Engine.Analyzers.Documents` | net11.0 | `DocumentAnalyzers`: Word, PowerPoint, Excel, HTML and Markdown into text with headings and pages | AngleSharp (only its HTML tokenizer) |
| `ContextIndex.Engine.Analyzers.Code` | net11.0 | `CodeAnalyzers`: C#, TypeScript, JavaScript, Python, Java, Go, Rust, PHP, Ruby, C, C++, SQL, Dart, Mermaid and project files with their declarations as headings | Microsoft.CodeAnalysis.CSharp, TreeSitter.DotNet (native files) |
| `ContextIndex.Engine.Testing` | net11.0 | REQUIRED/OPTIONAL store contract tests (abstract xunit.v3 classes with a store factory), run-journal contract tests (`RunJournalContractTests`), `InMemoryIndexStore` (every optional feature on the engine defaults), capability checks, fakes (`CallCountingIndexStore`, `FaultyRunJournal`); packable | xunit.v3.extensibility.core, xunit.v3.assert (no runner) |

Tests: `tests/ContextIndex.Engine.Tests` (rules, entry points, in-memory store, decorators, vector ranking, architecture and
closure), `tests/ContextIndex.Engine.Store.Sqlite.Tests` (SQLite store), `tests/ContextIndex.Engine.Analyzers.Documents.Tests` and
`tests/ContextIndex.Engine.Analyzers.Code.Tests` (formats, damaged and hostile files). The first two run the contract suites of
`ContextIndex.Engine.Testing`: a store's test project derives one class per suite with its `IStoreFactory`.
`benchmarks/ContextIndex.Engine.Benchmarks` measures the in-memory vector path (results in `MEASUREMENTS.md`).

## Planned (names only; no project yet)

| Package | Content |
|---|---|
| `ContextIndex.Engine.Models` | model runtime core, catalogs, installer, downloads |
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
3. **Read and cut.** The analyzer of its kind turns a document into text with headings and pages (see below). Without one, bytes are decoded (byte order mark, UTF-8, else Windows-1252) and cut at headings, paragraphs, declarations or keys. A
   document above `MaxBufferedBytes` (1 MiB) is streamed: read once for its hash and once while the store writes it. Both ways give the same
   passages.
4. **Write.** Documents are committed in batches. Then the documents that are gone are removed.

| Case | Result |
|---|---|
| A document cannot be read, or changes while it is read | reported in `Rejected`; its indexed version stays |
| Binary, or a format without a reader (images; Office and PDF without an analyzer) | reported in `Rejected`; an older indexed text is removed |
| A file with the mark of a generator, when `ScanPolicy.SkipGeneratedFiles` is on (default; off in `ScanPolicy.Documents`) | reported in `Rejected`; an older indexed text is removed |
| An analyzer refuses a document or fails: too large, too complex, over the time limit, damaged, or protected by a password | reported in `Rejected`; its indexed version stays, and the next run tries it again |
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

**Not part of the run:** embeddings. New passages are pending in the store (`GetPendingEmbeddingsPageAsync`).

## Document analyzers

```csharp
EngineBuilder.Create().UseStore(store).AddAnalyzers(DocumentAnalyzers.Default)
```

An `IDocumentAnalyzer` turns the documents of its formats into text with headings and pages; the engine cuts that text into passages. A
passage never crosses a page. When two analyzers read the same kind, the one added last is used, so a host can replace one. Id and version
of the analyzer are part of the fingerprint of its documents: a new version reads only these again.

| Format | Text | Structure |
|---|---|---|
| Word (`docx`, `docm`) | paragraphs, tables (a line per row), text boxes; inserted text, but not deleted text. Not read: headers, footers, footnotes, comments | headings from styles and outline levels |
| PowerPoint (`pptx`, `pptm`) | text, tables, speaker notes | a slide is a page, its title a heading |
| Excel (`xlsx`, `xlsm`) | a line per row with the values of its cells; of a formula, the last result. Numbers and dates as they are stored | a sheet is a section |
| HTML | visible text; scripts and styles are left out, nothing is loaded | `h1` to `h6` |
| Markdown | the source text, with its line numbers | headings |

Plain text, source code and configuration files need no analyzer. PDF, RTF and the old Office formats (`doc`, `ppt`, `xls`) have none yet.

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

## Code analyzers

```csharp
EngineBuilder.Create().UseStore(store).AddAnalyzers(CodeAnalyzers.Default)
```

The indexed text is the source text with its line numbers. The analyzers add headings (at most 8 levels); a declaration begins with the
comments and annotations above it. Only the outermost declaration of a line has a heading.

| Files | Headings | Read with |
|---|---|---|
| C# (`.cs`, `.csx`) | namespaces, types, members with the types of their parameters | Roslyn, syntax only |
| TypeScript with TSX, JavaScript, Python, Java, Go, Rust, PHP, Ruby, C, C++ | namespaces or packages, types, functions and members with their parameters | TreeSitter |
| SQL of any dialect | the objects of `CREATE` and `ALTER` statements | own reader of tokens |
| Dart | types and members | own reader of tokens |
| Mermaid | the diagram, subgraphs, classes, entities, sections | own reader of lines |
| JSON, also `package.json` | keys of the first level, objects and lists of the second | JSON reader of .NET |
| TOML, INI, `go.mod` | tables, sections, blocks | own reader of lines |
| MSBuild projects, solutions, `pom.xml` | the children of the root element | XML reader of .NET |

Other languages are read as plain text as before. Syntax errors are no reason to refuse a file: what can be recognised gets its headings.

| Limit | Value | Result |
|---|---|---|
| `CodeAnalyzerOptions.MaxFileBytes` | 2 MiB | the file is streamed as plain text |
| `CodeAnalyzerOptions.MaxParserMemoryBytes` (growth of the process during one native parse) | 512 MiB | `DocumentTooComplex` |
| C#: open brackets | 1000 | `DocumentTooComplex` |
| C#: open brackets and strings inside an interpolated string | 250 | `DocumentTooComplex` |
| C#: tokens since the last separator over all open brackets; `#if` directives | 10 000 each | `DocumentTooComplex` |
| `IndexPipelineOptions.MaxAnalysisTime` | 2 minutes | `DocumentTimeout` |

**Nesting.** Roslyn overflows the stack on deeply nested types, patterns, interpolated strings and directives, and a stack overflow ends the
process. Every C# file is therefore checked before it is parsed, on a thread with a stack of 64 MiB. The check may refuse an unusual file
that is harmless. The other readers do not work recursively.

**Native files.** TreeSitter.DotNet has them for Windows, Linux and macOS on x64 and ARM64. `CodeAnalyzers.Create` leaves out a language
whose native file is missing; its files are then read as plain text. They take 63 to 71 MB per platform, of which 14 to 16 MB belong to
languages that are used here. Roslyn adds 10 MB, and 7 MB of translated messages unless the app sets `SatelliteResourceLanguages`.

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
  streamed document, the first reading counts as `Chunk` and the second as `Write`.
- **Several stores.** `StoreSet` (`ContextIndex.Engine.Stores`) opens registered stores on demand, keeps a limited number open, closes idle
  ones, shares one memory limit for loaded vectors and answers one `SearchQuery` over all of them. A store that fails is listed in
  `StoreSetSearchResult.Failures`; the others still answer. Vector hits are merged by score, keyword hits by rank (scores of different
  indexes are not comparable). Call `UnregisterAsync` before renaming or deleting the folder of a store.
- **Sealed editions.** `SqliteIndexStore.SealAsync` writes a compact read-only copy of an index to one new file. It opens from a file, also
  in a folder without write access, or from a stream (read into memory, at most `MaxEditionStreamBytes`). Every write fails with
  `StoreReadOnly`, opening it for writing with `StoreSealed`, and an edition of another schema version with `StoreSchemaOutdated`.
  The seal protects against accidental changes; it is not a signature and does not prove who made the file.
