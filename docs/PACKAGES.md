<!-- Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026-2027 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Packages

All packages are named `ContextIndex.Engine.*` and share one version (lockstep, SemVer, `0.x` previews first). There are 18: 16 with code, the
meta-package `ContextIndex.Engine.Starter` and the MSBuild SDK `ContextIndex.Engine.Natives.Sdk`. They are published on nuget.org as pre-releases.

## All 18 packages at a glance

One row per package. "Needs" lists the engine packages it references directly (`Abstractions` is behind every one of them and not repeated; NuGet
restores all of them for you). "Your application provides" is what the package does not bring and a program must supply: a native library, a
model, a server. "Download" is the compressed package alone, then the whole closure that one `dotnet add package` restores (the engine packages
it needs and all third-party packages for every platform); both come from the table under [Pack sizes](#pack-sizes). Target framework: net11.0;
`Abstractions` also targets net10.0. The first-time setup is the [Starter](#the-starter-package); a first program is
[GETTING-STARTED.md](GETTING-STARTED.md).

<!-- at-a-glance:begin -->
| Package | What it is for | Needs | Your application provides | Native files it brings | Download (alone / closure) |
|---|---|---|---|---|---|
| `ContextIndex.Engine.Natives.Sdk` | an MSBuild SDK, no code: adds the native ONNX Runtime and llama.cpp packages for a platform and publishes only that platform's files, see [Native files](#native-files-choosing-them-for-a-platform) | none | the setting `ContextIndexOnnx` and `ContextIndexLlama` and an `<Sdk>` line in the project file | none (the packages it adds bring them) | 62 KiB / 62 KiB |
| `ContextIndex.Engine.Starter` | the easy start: one package that brings the six below it marked ★ | the six marked ★ | nothing | 288 (SQLite and TreeSitter, every platform) | 61 KiB / 117.97 MiB |
| `ContextIndex.Engine` ★ | the engine: folders into an index, passages, keyword, vector and hybrid search with citations | `Abstractions` | an index store (`Store.Sqlite`, `Store.PostgreSql`) and the analyzers for the file types you read | none | 414 KiB / 967 KiB |
| `ContextIndex.Engine.Abstractions` | the contracts: document model, store base classes, search types, events, ports; write your own store or connector | none | nothing | none | 552 KiB / 552 KiB |
| `ContextIndex.Engine.Store.Sqlite` ★ | the index in one SQLite file, no server | `Engine` | a file path | 31 (SQLite, every platform) | 256 KiB / 28.35 MiB |
| `ContextIndex.Engine.Store.PostgreSql` | the index in a schema of a PostgreSQL database; several processes, one write lease | `Abstractions` | a PostgreSQL server with the `vector` extension (pgvector) | none | 192 KiB / 1.34 MiB |
| `ContextIndex.Engine.Analyzers.Documents` ★ | Word, PowerPoint, Excel, HTML and Markdown into text with headings and pages; the headers of pictures (format and dimensions) | `Engine` | nothing | none | 91 KiB / 4.63 MiB |
| `ContextIndex.Engine.Analyzers.Code` ★ | C#, TypeScript, Python, Java, Go, Rust and more, cut at their declarations | `Engine` | nothing | 257 (TreeSitter grammars, every platform; 63 to 71 MB per platform) | 95 KiB / 70.60 MiB |
| `ContextIndex.Engine.Analyzers.Pdf` ★ | PDF into text with page numbers, read in a helper process | `Abstractions` | nothing on an installed .NET; a self-contained app calls `PdfHelper.RunIfRequested(args)` | none | 98 KiB / 16.57 MiB |
| `ContextIndex.Engine.Hosting` ★ | the engine in a .NET generic host: opens and closes with the host, runs the scheduler | `Engine`, `Scheduling` | a host: `Microsoft.Extensions.Hosting` for `Host.CreateApplicationBuilder` (not brought by this package; a Worker Service has it) | none | 72 KiB / 1.13 MiB |
| `ContextIndex.Engine.Scheduling` | when collections are synchronised: requests, file changes, rescans, retries, after a crash | `Engine` | a consent port (`RunConsent`); the default refuses every run the scheduler proposes | none | 121 KiB / 1.06 MiB |
| `ContextIndex.Engine.Embeddings.Onnx` | search by meaning: local embeddings with ONNX Runtime | `Abstractions` | the native ONNX Runtime (`Microsoft.ML.OnnxRuntime`) and the model files | none | 322 KiB / 1.83 MiB |
| `ContextIndex.Engine.Models` | installs and verifies model files (download or folder), pinned SHA-256 | `Abstractions` | the user's consent to a download; a models folder | none | 186 KiB / 739 KiB |
| `ContextIndex.Engine.Chat` | answers from the index with citations; tools that run only after approval | `Engine` | a model behind `IChatModel`, an approval port | none | 184 KiB / 1.12 MiB |
| `ContextIndex.Engine.Chat.LlamaCpp` | a local GGUF chat model as `IChatModel`, run by llama.cpp | `Chat` | the LLamaSharp backend in exactly version 0.30.0 (for example `LLamaSharp.Backend.Cpu`) and a GGUF file | none | 182 KiB / 7.26 MiB |
| `ContextIndex.Engine.Chat.OpenAICompatible` | a chat model on a server as `IChatModel`: OpenAI-compatible, or Ollama | `Chat` | a server with the model, its address and, if it needs one, an API key | none | 95 KiB / 1.22 MiB |
| `ContextIndex.Engine.WebSearch` | web search through SearXNG, reads the best pages, marks the text untrusted | `Abstractions` | a SearXNG instance with the `json` format enabled | none | 119 KiB / 4.25 MiB |
| `ContextIndex.Engine.Testing` | contract tests for your own store or run journal, an in-memory store, a scripted chat model, a virtual clock | `Engine`, `Chat` | an xunit.v3 test runner | none | 250 KiB / 2.25 MiB |
<!-- at-a-glance:end -->

## In this repository now

| Package | Target frameworks | Content | Third-party dependencies |
|---|---|---|---|
| `ContextIndex.Engine.Abstractions` | net10.0; net11.0 | document model (`DocumentKey`, `DocumentKind`, `ChangeToken`, `ContentHash`), `IndexStoreBase`, `DelegatingIndexStore` (decorator base), `ValueProtectingIndexStore` with the `IStoreValueCodec` port and `AesGcmStoreValueCodec` (values encrypted at rest, optionally vectors, meta values and document keys, see [Encrypting stored values](#encrypting-stored-values)), `StoreCapabilities`, `EngineMessage`, engine events and the `IEngineEventSink` port (the only outbound seam; no event carries content), search contracts (`SearchQuery`, `SearchResult`, `Citation`, `PassageRef`), the `IRunJournal`, `IWriteLease` and `IResourceBudget` ports, `IndexRunMonitor` (the live progress of a run, see [Watching a run](#watching-a-run)), the compute devices of a machine and the choice of one for a model ([Listing devices](#listing-devices-and-choosing-one-for-a-model)), the source connector contracts (`ISourceConnector`, and `IPagedSourceConnector` for [sources page by page](#sources-page-by-page)), the analyzer contract (`IDocumentAnalyzer`), `SemanticVersion` (SemVer 2.0.0 parsing and precedence), facts of a document (`ContextIndex.Engine.Facts`, see [Facts](#facts)), the ports for conversations `IConversationStore` and `IManagedConversationStore` | none |
| `ContextIndex.Engine` | net11.0 | the facade (`EngineBuilder`, `IndexEngine`), `IndexBuilder` (an index in one call), rebuild and swap (`RebuildOptions`), `EngineStoreOpener` and `EngineFormat` (rebuild and reset events), change-token/content-hash skip rules, `SourceSynchronizer`, `IndexPipeline` (one run over the sources of a collection), `InMemoryVectorIndex` (int8 ranking, float32 re-rank, incremental refresh) and `VectorIndexTrimmer` (idle and memory-pressure unloading), `HybridSearcher` (keyword and vector search fused by rank), `IndexRunner` (every run ends in a terminal state; recovery of runs left by a dead process), `InMemoryRunJournal`, `FileWriteLease` (one run per collection across processes), `EmbeddingCalibrator` (which device is faster), `EmbeddingDispatcher` and `EmbeddingSchedulers` (passages over several devices, see [Several devices](#several-devices)), text decoding and chunking (`TextChunker`, `StreamingTextChunker`, `StructuredTextChunker` for JSON, JSON Lines, CSV and TSV), `FileSystemConnector` with `ScanPolicy` and its `.gitignore` matcher `IgnoreMatcher`, `IndexEngine.ReadLinesAsync` (lines of an indexed document), facts in the index run, `IndexEngine.FindFactsAsync` and `WalkFactsAsync`, `SectionFactExtractor` for numbered sections (see [Facts](#facts)) | none |
| `ContextIndex.Engine.Natives.Sdk` | net11.0 (an MSBuild SDK: no assembly, no dependency) | `Sdk/Sdk.props`, `Sdk/Sdk.targets` and `Sdk/ContextIndex.Engine.Natives.props`, the choice of the native ONNX Runtime and llama.cpp files for a platform; see [Native files](#native-files-choosing-them-for-a-platform) | none (it adds the packages of the application's choice) |
| `ContextIndex.Engine.Starter` | net11.0 | a meta-package without code: it depends on `Engine`, `Store.Sqlite`, `Analyzers.Documents`, `Analyzers.Code`, `Analyzers.Pdf` and `Hosting`, so that one `dotnet add package` gives a working setup to index files and search them; see [The Starter package](#the-starter-package) | those of its dependencies |
| `ContextIndex.Engine.Hosting` | net11.0 | the engine in a .NET generic host: `AddContextIndexEngine`, opening, running the scheduler and closing with the host, settings from the configuration, `EngineHost` with its health status. No other package needs it | none (the `Microsoft.Extensions` abstractions are part of .NET 11) |
| `ContextIndex.Engine.Store.Sqlite` | net11.0 | `SqliteIndexStore`: the complete reference store, every feature native; sealed and signed editions (`EditionVerifier`); optional: keyword index in memory only, secure delete, untrusted schema, a copy before a reset (see [Nothing readable in the file](#nothing-readable-in-the-file)); read snapshots hold a read transaction (`proposals/READ-SNAPSHOT.md`); `SqliteRunJournal`: the run journal in an SQLite file; `SqliteConversationStore`: conversations of the chat in an SQLite file (see [Chat](#chat)) | Microsoft.Data.Sqlite (SQLitePCLRaw bundle), Dapper |
| `ContextIndex.Engine.Store.PostgreSql` | net11.0 | `PostgreSqlIndexStore`: the index in a schema of a PostgreSQL database, every feature native; `PostgreSqlRunJournal`; `PostgreSqlWriteLease`: one run per collection across processes. No other package refers to it | Npgsql (the server needs the pgvector extension) |
| `ContextIndex.Engine.Analyzers.Documents` | net11.0 | `DocumentAnalyzers`: Word, PowerPoint, Excel, HTML and Markdown into text with headings and pages; `ImageAttachmentAnalyzer`: format, width, height and size of PNG, JPEG, GIF, WebP and BMP pictures from their headers | AngleSharp (only its HTML tokenizer) |
| `ContextIndex.Engine.Analyzers.Code` | net11.0 | `CodeAnalyzers`: C#, TypeScript, JavaScript, Python, Java, Go, Rust, PHP, Ruby, C, C++, SQL, Dart, Mermaid and project files with their declarations as headings | Microsoft.CodeAnalysis.CSharp, TreeSitter.DotNet (native files) |
| `ContextIndex.Engine.Analyzers.Pdf` | net11.0 | `PdfAnalyzers`: PDF into text with pages, read in a helper process | PdfPig (only in the helper process) |
| `ContextIndex.Engine.Models` | net11.0 | `ModelCatalog` (models with pinned files), `ModelInstaller` (downloads and local folders, verified and activated in one step, model states, a folder shared by several applications), `HuggingFaceClient` (model search, data of a repository, file lists and downloads) | none |
| `ContextIndex.Engine.Embeddings.Onnx` | net11.0 | `OnnxEmbeddingProvider` (local embeddings), `OnnxEmbeddingModels` (the embedding models of ContextIndex), `ExecutionProviders` (devices), `DirectMlLibrary` (which `DirectML.dll` is used), `IModelGraphSource` (a graph per device), `FolderModelSource` and `IModelFileRecords` (model files on the disk), JSON stores for speeds, comparisons of devices and hardware, `EmbeddingTokenizer`, `VectorPooling` and `OnnxEmbeddingSession` (building blocks for an application that runs the model itself) | Microsoft.ML.OnnxRuntime.Managed (the host adds the native package) |
| `ContextIndex.Engine.Chat` | net11.0 | `ChatOrchestrator` (search, prompt, streamed answer, approved tool calls, citation check), the model contract `IChatModel`, `EngineChatRetriever`, `ChatToolRegistry` and the ports `IToolApproval`, `IToolResultFilter`, `IToolAudit`, `PromptText.Neutralize` for untrusted text in a prompt of the application | none |
| `ContextIndex.Engine.Chat.LlamaCpp` | net11.0 | `LlamaCppChatModel`: a local GGUF model as `IChatModel`, run by llama.cpp; loads on demand, unloads when idle, can ask for tools, reads images with the projector of a vision model. The application adds the native backend | LLamaSharp 0.30.0 (managed) |
| `ContextIndex.Engine.Chat.OpenAICompatible` | net11.0 | `OpenAICompatibleChatModel` and `OllamaChatModel`: models on a server as `IChatModel`, streamed, with tools, images, time limits and repetitions; reaches only the server the application names, see [Chat models on a server](#chat-models-on-a-server) | none |
| `ContextIndex.Engine.Scheduling` | net11.0 | `RunScheduler`: when the collections are synchronised (requests, file changes, rescans, retries, after a crash), with the ports `IRunConsent`, `IRunCondition`, `IScheduleStore` and `IChangeWatcher`; `FileSystemChangeWatcher`. The engine does not need it | none |
| `ContextIndex.Engine.WebSearch` | net11.0 | `SearxngSearchProvider` (`IWebSearchProvider`), `WebPageFetcher` (`IWebPageFetcher`), `WebSearchService` (search, then read the best pages), `WebOperationMeasured`. It references only Abstractions | AngleSharp (only its HTML tokenizer) |
| `ContextIndex.Engine.Testing` | net11.0 | REQUIRED/OPTIONAL store contract tests (abstract xunit.v3 classes with a store factory), contract tests for run journals (`RunJournalContractTests`) and conversation stores (`ConversationStoreContractTests`, `ManagedConversationStoreContractTests`), `InMemoryIndexStore` (every optional feature on the engine defaults), capability checks, fakes (`FakeChatModel`, `CallCountingIndexStore`, `FaultyRunJournal`, `RecordingEventSink`), a virtual clock (`VirtualTimeProvider`), the event checks (`EngineEventContract`, `ContentScanningEventSink`); packable | xunit.v3.extensibility.core, xunit.v3.assert (no runner) |

Tests: `tests/ContextIndex.Engine.Tests` (rules, entry points, in-memory store, decorators, vector ranking, architecture and
closure), `tests/ContextIndex.Engine.Store.Sqlite.Tests` (SQLite store), `tests/ContextIndex.Engine.Store.PostgreSql.Tests` (PostgreSQL store; needs
a server, see below), `tests/ContextIndex.Engine.Analyzers.Documents.Tests`,
`tests/ContextIndex.Engine.Analyzers.Pdf.Tests` and `tests/ContextIndex.Engine.Analyzers.Code.Tests` (formats, damaged and hostile files),
`tests/ContextIndex.Engine.Models.Tests` (installer and downloads, with a fake server), `tests/ContextIndex.Engine.Embeddings.Onnx.Tests`
(inference with a tiny generated model; it starts `tests/ContextIndex.Engine.Embeddings.Onnx.BareApp`, an application without the native
library), `tests/ContextIndex.Engine.Chat.Tests` (chat with a scripted model),
`tests/ContextIndex.Engine.Chat.LlamaCpp.Tests` (the llama.cpp adapter with a fake runtime; with a real model when
`CONTEXTINDEX_ENGINE_TEST_GGUF` names a small GGUF chat model, and with a vision model when `CONTEXTINDEX_ENGINE_TEST_VISION_GGUF` and
`CONTEXTINDEX_ENGINE_TEST_VISION_MMPROJ` name one and its projector; `RealGpuShareTests` measures the share of a real GPU and says which variables it
needs; it starts `tests/ContextIndex.Engine.Chat.LlamaCpp.BareApp`, an
application without the native library), `tests/ContextIndex.Engine.Chat.OpenAICompatible.Tests` (chat models on a server, against a
fake HTTP server in the test process), `tests/ContextIndex.Engine.WebSearch.Tests` (web search against a local
fake web), `tests/ContextIndex.Engine.Scheduling.Tests` (the scheduler on a virtual clock, and with the real engine),
`tests/ContextIndex.Engine.Hosting.Tests` (the engine in a generic host) and `tests/ContextIndex.Engine.NoHost.Tests` (every other package
without one). The first three run the contract suites of
`ContextIndex.Engine.Testing`: a store's test project derives one class per suite with its `IStoreFactory`.
`benchmarks/ContextIndex.Engine.Benchmarks` measures the in-memory vector path (results in `MEASUREMENTS.md`) and everything in `PERFORMANCE.md`.

## Pack sizes

Sizes of the packages built on 2026-12-27 from the sources at version `0.1.0-preview.7`, from `python3 scripts/pack-sizes.py artifacts/packages --write` (release step; they change
with every version). "Package" is the compressed `.nupkg` of the engine package itself; the third-party dependencies are the compressed
`.nupkg` files an application restores for all platforms, and an application publishes only the native files of its own platform
(`natives.json` lists them). The engine packages bring no native file themselves.

<!-- pack-sizes:begin -->
| Package | Package (compressed) | Third-party dependencies (compressed, all platforms) | Native files of the dependencies | Total | Whole closure (with the engine packages it needs) |
|---|---|---|---|---|---|
| `ContextIndex.Engine` | 414 KiB | none | 0 | 414 KiB | 967 KiB |
| `ContextIndex.Engine.Abstractions` | 552 KiB | none | 0 | 552 KiB | 552 KiB |
| `ContextIndex.Engine.Analyzers.Code` | 95 KiB | 69.56 MiB | 257 | 69.66 MiB | 70.60 MiB |
| `ContextIndex.Engine.Analyzers.Documents` | 91 KiB | 3.60 MiB | 0 | 3.68 MiB | 4.63 MiB |
| `ContextIndex.Engine.Analyzers.Pdf` | 98 KiB | 15.94 MiB | 0 | 16.03 MiB | 16.57 MiB |
| `ContextIndex.Engine.Chat` | 184 KiB | none | 0 | 184 KiB | 1.12 MiB |
| `ContextIndex.Engine.Chat.LlamaCpp` | 182 KiB | 5.96 MiB | 0 | 6.14 MiB | 7.26 MiB |
| `ContextIndex.Engine.Chat.OpenAICompatible` | 95 KiB | none | 0 | 95 KiB | 1.22 MiB |
| `ContextIndex.Engine.Embeddings.Onnx` | 322 KiB | 998 KiB | 0 | 1.29 MiB | 1.83 MiB |
| `ContextIndex.Engine.Hosting` | 72 KiB | none | 0 | 72 KiB | 1.13 MiB |
| `ContextIndex.Engine.Models` | 186 KiB | none | 0 | 186 KiB | 739 KiB |
| `ContextIndex.Engine.Natives.Sdk` | 62 KiB | none | 0 | 62 KiB | 62 KiB |
| `ContextIndex.Engine.Scheduling` | 121 KiB | none | 0 | 121 KiB | 1.06 MiB |
| `ContextIndex.Engine.Starter` | 61 KiB | 116.25 MiB | 288 | 116.31 MiB | 117.97 MiB |
| `ContextIndex.Engine.Store.PostgreSql` | 192 KiB | 629 KiB | 0 | 821 KiB | 1.34 MiB |
| `ContextIndex.Engine.Store.Sqlite` | 256 KiB | 27.15 MiB | 31 | 27.40 MiB | 28.35 MiB |
| `ContextIndex.Engine.Testing` | 250 KiB | 902 KiB | 0 | 1.12 MiB | 2.25 MiB |
| `ContextIndex.Engine.WebSearch` | 119 KiB | 3.60 MiB | 0 | 3.71 MiB | 4.25 MiB |
<!-- pack-sizes:end -->

Every package also contains its licence, `THIRD-PARTY-NOTICES.md`, an SPDX SBOM (`_manifest/spdx_2.3/manifest.spdx.json`) and `natives.json`,
the native files it brings to an application with platform, checksum, origin and licence (`RELEASING.md`). Operating systems and processors of
every package: [PLATFORMS.md](PLATFORMS.md).

## The Starter package

`ContextIndex.Engine.Starter` is for the first hour: `dotnet add package ContextIndex.Engine.Starter --prerelease` gives a working "index my
files and search them" setup. It has no code of its own, only dependencies on six packages, and its README has a 15-line program that indexes
a folder and searches it. The install test (`scripts/test-install.py`) restores the package alone into a new console project, builds the
program of the README and runs it on a folder with a text, a Markdown and a C# file: each search finds its file.

| Brought by the Starter | Because |
|---|---|
| `ContextIndex.Engine` (with `Abstractions`) | the engine |
| `ContextIndex.Engine.Store.Sqlite` | the index in one file, no server |
| `ContextIndex.Engine.Analyzers.Documents` | Word, PowerPoint, Excel, HTML and Markdown |
| `ContextIndex.Engine.Analyzers.Code` | source code, cut at its declarations |
| `ContextIndex.Engine.Analyzers.Pdf` | PDF files |
| `ContextIndex.Engine.Hosting` (with `Scheduling`) | the engine in a generic host; Hosting depends on Scheduling, which has no third-party dependency |

Left out: `Embeddings.Onnx` (the host adds the native ONNX Runtime), `Chat`, `Chat.LlamaCpp` (the host adds the native llama.cpp backend),
`Chat.OpenAICompatible`, `Models`, `WebSearch`, `Store.PostgreSql` (needs a server) and `Testing`. The README of the Starter says how to add each in one line. A
test (`StarterPackageTests`) fails when the closure of the Starter contains any of them, or any third-party package that its six packages do
not bring.

**What it costs.** Measured on `0.1.0-preview.1` with a new console project that references only the packages of the row (a framework-dependent
`dotnet publish` for the runtime id, without the apphost; "download" is the sum of the compressed `.nupkg` files of the closure, for all platforms;
"on disk" is the NuGet cache with all of them unpacked):

| Packages | Packages restored | Download | On disk (NuGet cache) | Published, win-x64 | linux-x64 | osx-arm64 |
|---|---|---|---|---|---|---|
| `Engine` + `Store.Sqlite` (the minimum) | 11 | 27.8 MiB | 85.1 MiB | 3.3 MiB | 2.8 MiB | 3.0 MiB |
| the minimum + `Analyzers.Documents` | 13 | 31.5 MiB | 104.4 MiB | 4.9 MiB | 4.4 MiB | 4.7 MiB |
| the above + `Analyzers.Code` + `Hosting` | 20 | 101.4 MiB | 823.7 MiB | 83.3 MiB | 79.8 MiB | 77.0 MiB |
| the Starter (the above + `Analyzers.Pdf`) | 23 | 117.4 MiB | 893.1 MiB | 88.8 MiB | 85.3 MiB | 82.5 MiB |

The Starter is about 4 times the download and 27 times the published size of the minimum, and almost all of it is the code analyzers:
TreeSitter brings the grammars of every platform (63 to 71 MB of native files per platform, see [Code analyzers](#code-analyzers)). Hosting
and Scheduling add less than 1 MiB. `Analyzers.Pdf` adds 16.0 MiB to the download (14 % of the Starter) and 5.5 MiB to a published
application (6 %): PdfPig is managed code, so no native file comes with it. That is small next to the code analyzers, and PDF files are among
the most common documents, so the Starter keeps it. An application that wants less references the packages one by one.

**How it is packed.** `IncludeBuildOutput=false`, so there is no assembly; the empty marker `lib/net11.0/_._` makes NuGet apply the
dependency group of `net11.0` and keeps `NU5128` from appearing; no symbol package; no package validation (nothing to compare);
`CentralPackageTransitivePinningEnabled=false`, because a pinned transitive package would otherwise be listed as a direct dependency (AngleSharp,
Dapper, PdfPig and the others) beside the six. The dependencies are the project references, so the nuspec gets the range every package gets
for a project reference of the same version: that version or higher (`0.1.0-preview.6` as a minimum). `check-packages.py` compares them with
the project references and fails on an assembly, a native file or a symbol package in a meta-package.

**Icon.** Every package has its own icon, `docs/brand/icons/<package id>.png` (the Starter: `docs/brand/icons/ContextIndex.Engine.Starter.png`),
packed under its file name. A new project without that file packs `docs/brand/icon-512.png`, and `check-packages.py` fails until it has one.

## Native files: choosing them for a platform

The engine packages bring no ONNX Runtime and no llama.cpp library: the application adds the ones it wants (the "Your application provides"
column above). What to add depends on the platform and on the graphics card, and an application that copied the conditions into its own
project file had to keep them in step with the engine. The choice is written once, in one file, `build/ContextIndex.Engine.Natives.props`,
and it reaches an application in one of two ways:

| The application has | It uses | How |
|---|---|---|
| only NuGet packages (no repository, no submodule) | the MSBuild SDK package `ContextIndex.Engine.Natives.Sdk` | an `<Sdk Name="ContextIndex.Engine.Natives.Sdk" Version="..." />` line in the project file |
| the repository (source or submodule) | the file itself | an `<Import>` of its path |

Both read the same two settings and publish the same files; `scripts/test-natives-props.py` publishes both and compares them with the choice
written by hand (below).

**Why an SDK package and not a `build/<id>.props` in a normal package.** The obvious way, a props file in the `build` folder of a package, does
not work, and this was tested, not assumed (a throw-away package with a `build/<id>.props`, a `build/<id>.targets` and a
`buildTransitive/<id>.props`, each adding a `PackageReference`, restored from a local feed into a new project; the same with `dotnet restore --force`
a second time): the restore result (`obj/project.assets.json`) holds none of the added packages, so nothing of them reaches the build. The reason is
that NuGet restore evaluates the project with the package imports switched off (`ExcludeRestorePackageImports`): the `build` files of a package are
imported by the build that comes after the restore, when the set of packages is fixed. A package cannot add packages to its own restore. An MSBuild SDK is resolved
by MSBuild itself before the project is evaluated, so its files are part of the evaluation that the restore reads: the same throw-away test with an
`MSBuildSdk` package restored the packages it added (and set `$(PkgLLamaSharp_Backend_Cpu)`). That is the mechanism of `ContextIndex.Engine.Natives.Sdk`.
The other way that was considered, making every native package (ONNX CPU, DirectML, CUDA; llama.cpp CPU, Vulkan, CUDA 12 and 13) a dependency of the
engine packages and choosing the files by `Condition` and `Remove`, would make every application download all of them (unpacked, the llama.cpp CPU
backend is 150 MB and each Vulkan backend 70 MB; the CUDA ones are larger still) to publish one, and was not needed.

### In an application that has only NuGet packages

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="ContextIndex.Engine.Natives.Sdk" Version="0.1.0-preview.9" />
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ContextIndexOnnx>DirectML</ContextIndexOnnx>      <!-- None (default), Cpu, DirectML or Cuda -->
    <ContextIndexLlama>Cpu;Vulkan</ContextIndexLlama>  <!-- None (default) or a list of Cpu, Vulkan, Cuda12, Cuda13 -->
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="ContextIndex.Engine.Embeddings.Onnx" Version="0.1.0-preview.9" />
    <PackageReference Include="ContextIndex.Engine.Chat.LlamaCpp" Version="0.1.0-preview.9" />
  </ItemGroup>
</Project>
```

1. Add the `<Sdk>` line and the two settings as above. The version is the version of the engine packages (lockstep). It is a line of the project
   file, not a `PackageReference`: there is nothing to `dotnet add package`. To keep the version in one place for several projects, name it in
   the `global.json` of the solution instead and write `<Sdk Name="ContextIndex.Engine.Natives.Sdk" />` in the projects (tested):
   `{ "msbuild-sdks": { "ContextIndex.Engine.Natives.Sdk": "0.1.0-preview.9" } }`.
2. The SDK is restored from the package sources of the project's `nuget.config`, like any package, so it needs the same source as the engine
   packages (nuget.org). With package source mapping, map `ContextIndex.Engine.*` to that source.
3. To update, change the version in the `<Sdk>` line (or in `global.json`) together with the engine packages. Nothing is copied by hand, so there is
   nothing to keep in step.
4. Remove from the project file what the choice replaces: the `PackageReference` items of `Microsoft.ML.OnnxRuntime*`, `LLamaSharp.Backend.*` and the
   `Content` items that copied `LLamaSharpRuntimes/<rid>/...` (the SDK adds both, once, for the platform).
5. Publish with a platform: `dotnet publish -r win-x64`.

### In an application that has the repository

```xml
<PropertyGroup>
  <ContextIndexOnnx>DirectML</ContextIndexOnnx>      <!-- None (default), Cpu, DirectML or Cuda -->
  <ContextIndexLlama>Cpu;Vulkan</ContextIndexLlama>  <!-- None (default) or a list of Cpu, Vulkan, Cuda12, Cuda13 -->
</PropertyGroup>
<Import Project="..\..\external\ContextIndex\build\ContextIndex.Engine.Natives.props" />
```


Nothing else: no condition on `RuntimeIdentifier`, no `Content` item. The file reads the platform from `RuntimeIdentifier` (`dotnet publish -r win-x64`),
or from the machine that builds when none is set (override: `ContextIndexNativeRid`), and then:

| Setting | win-x64, win-arm64 | linux-x64, linux-arm64 | osx-arm64, osx-x64 |
|---|---|---|---|
| `ContextIndexOnnx` = `Cpu` | `Microsoft.ML.OnnxRuntime` | the same | the same |
| `DirectML` | `Microsoft.ML.OnnxRuntime.DirectML` (any graphics card) | `Cpu` instead | `Cpu` instead |
| `Cuda` | `Microsoft.ML.OnnxRuntime.Gpu.Windows` | `Microsoft.ML.OnnxRuntime.Gpu.Linux` | `Cpu` instead |
| `ContextIndexLlama` contains `Cpu` | `LLamaSharp.Backend.Cpu` | the same | the same |
| `Vulkan` | `LLamaSharp.Backend.Vulkan.Windows` | `LLamaSharp.Backend.Vulkan.Linux` | left out, with warning `ContextIndexNatives001` |
| `Cuda12`, `Cuda13` | `LLamaSharp.Backend.Cuda12.Windows`, `.Cuda13.Windows` | `.Cuda12.Linux`, `.Cuda13.Linux` | left out, with the warning |

The managed ONNX part (`Microsoft.ML.OnnxRuntime.Managed`) is added in the version of the native package, which needs a newer one than the
engine asks for. The llama.cpp backend packages are added with their own build files switched off, and the files of **one** platform
(`LLamaSharpRuntimes/<rid>/...`) are copied to `runtimes/<rid>/...` of the output and the publish folder. So two backends (`Cpu;Vulkan`) never
bring the files of every platform, which the packages do when no `RuntimeIdentifier` is set. The versions are `ContextIndexOnnxVersion`
(1.32.0), `ContextIndexOnnxDirectMlVersion` (1.24.4: the newest DirectML package has an older native library) and `ContextIndexLlamaVersion`
(0.30.0, exactly the version `Chat.LlamaCpp` asks for). In a project with central package management the file uses `VersionOverride`, so the
application's `Directory.Packages.props` needs no entry for these packages.

Limits. Publish with a `RuntimeIdentifier`: without one NuGet itself copies the ONNX Runtime files of every platform (a build without `-r` of the
CPU case is 328 MiB, with `-r win-x64` 67 MiB), and the file does not change that, so that a portable build keeps working. Only one platform per project
(`RuntimeIdentifiers` with several values is not read). The CUDA flavours restore from nuget.org but are not run by the repository's checks (no
NVIDIA card there); CUDA and cuDNN must be installed on the machine that runs them.

`python3 scripts/test-natives-props.py <new folder>` checks the file: it publishes a throwaway application for each platform and case three ways
(every package added without a choice, the choice written by hand, the file imported) and requires that the last two publish the same files.
Result on 2026-12-27 (published size, framework-dependent):

| Platform | Case | Packages added without a choice | Written by hand | `Natives.props` |
|---|---|---|---|---|
| win-x64 | `Cpu` / `Cpu` | 66.9 MiB | 66.9 MiB | 66.9 MiB |
| win-x64 | `DirectML` / `Cpu;Vulkan` | 119.2 MiB | 115.0 MiB | 115.0 MiB |
| linux-x64 | `Cpu` / `Cpu` | 89.1 MiB | 89.1 MiB | 89.1 MiB |
| linux-x64 | `DirectML` (becomes Cpu) / `Cpu;Vulkan` | 144.5 MiB | 144.5 MiB | 144.5 MiB |
| no `-r` (win-x64 machine) | `Cpu` / `Cpu` | 417.4 MiB | 328.2 MiB | 328.2 MiB |
| no `-r` (win-x64 machine) | `DirectML` / `Cpu;Vulkan` | 469.7 MiB | 112.0 MiB | 112.0 MiB |

## Which .NET a package needs

An application needs **.NET 11** (SDK 11.0.100 or later, `global.json`) for every package except one: `ContextIndex.Engine.Abstractions`
also targets .NET 10, because plugins for .NET 10 hosts only use the contracts. The other packages target `net11.0` alone; none of them
is tested on .NET 10. `ContextIndex.Engine.Hosting` needs .NET 11 in any case: the `Microsoft.Extensions` abstractions that it uses come
with the .NET 11 runtime, not from a package. Both target frameworks of `Abstractions` have the same public API; package validation
checks that. The public API of every package is frozen and compared at every release: [API-COMPATIBILITY.md](API-COMPATIBILITY.md).

## Samples

`samples/` has seven small console programs that a newcomer can copy, each with its own README: [IndexAndSearch](../samples/IndexAndSearch/README.md)
(`Abstractions`, `Engine`, `Store.Sqlite`), [SignedEdition](../samples/SignedEdition/README.md) (`Store.Sqlite`), [SemanticSearch](../samples/SemanticSearch/README.md) (`Embeddings.Onnx`),
[ChatWithApproval](../samples/ChatWithApproval/README.md) (`Chat`), [ScheduledReindex](../samples/ScheduledReindex/README.md) (`Scheduling`),
[DocumentsAndCode](../samples/DocumentsAndCode/README.md) (`Analyzers.Documents`, `Analyzers.Pdf`, `Analyzers.Code`) and
[Facts](../samples/Facts/README.md) (`Engine`, `Store.Sqlite`). They are in the solution, tested by
`tests/ContextIndex.Engine.Samples.Tests`, and never packed. The overview is [samples/README.md](../samples/README.md).

## Planned (names only; no project yet)

| Package | Content |
|---|---|
| `ContextIndex.Engine.Models` (rest) | model runtime core: devices, placement, residency; chat models. What the packages have today: [inventory](proposals/RUNTIME-RESIDENCY-INVENTORY.md) |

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

`SearchQuery.KeyPrefix` searches only the documents whose key begins with a text, for example `books/atlas/` for one folder. It is ordinal,
case-sensitive and without wildcards, and it narrows the candidates before `Limit` cuts them. `SearchFilter.KeyPrefix` does the same for the
store searches and facts. A store of your own applies it too; the engine drops the other hits of one that ignores it, which then answers with
too few. It is the store feature `KeyPrefixSearch`, which a
`ValueProtectingIndexStore` with `ProtectDocumentKeys` does not have: a search with a prefix throws `StoreFeatureNotSupportedException`.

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
2. **Build.** It reads every source and computes the vectors with the provider of `RebuildOptions.Embeddings`, or else the one of
   `EngineBuilder.UseEmbeddings`.
3. **Validate.** The new version must have every document that was read. A source that could not be listed completely always ends the rebuild
   with `RebuildSourceIncomplete`. Documents of the old version that cannot be read now, and passages without a vector, end it with
   `RebuildIncomplete`, unless `AllowMissingContent` is set.
4. **Swap.** One write in the store puts the new version in use. The engine reads it back; only then is the swap done.
5. **Clean up.** The old version is deleted. With `KeepPrevious` it stays until `ConfirmRebuildAsync`; `RevertRebuildAsync` goes back to it.

| Case | Result |
|---|---|
| A search during the rebuild | answered from the old version; `SearchResult.State` is `Rebuilding` |
| A search during the swap | runs again in the version in use, as often as the version it used was replaced meanwhile, so it neither mixes two versions nor answers from a deleted one |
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

**What a store holds.** `ListCollectionsAsync` gives the ids of the collections with at least one document or a graph, so a collection without
any is not listed. These are stored ids: a rebuilt collection appears as `engine.version.…`, which does not tell its own id (while a rebuild
runs or its previous version is kept, it has two or three). A host that knows its ids asks `GetStoredCollectionIdAsync` for each and compares.

**Vectors of an old model.** After a change of the embedding model the old vectors stay until the text of their passage changes.
`PruneModelEmbeddingsAsync(storedId, oldModel)` removes them from one collection; `oldModel` is the `VectorSpace.Id` they were stored under,
which `VectorSpaceGuard.ReadAsync` returns before the change. `PruneEmbeddingsAsync` removes, in all collections, those of every model you do
not name. Naming the model in use removes its vectors too, and the next run embeds those passages again.

Both are store features (`CollectionList`, `CollectionEmbeddingPrune`). The stores of the engine have them; a store of your own has them when
it implements them and names them in its capabilities.

**Several collections in one store.** Each collection records its own format (`engine.collection.<id>.versions` in the store's meta). The store
counts as rebuilt when all collections set in the engine are.

**A change of the database schema needs no rebuild.** The stores upgrade an older index in place when they open it, without loss and without
embedding anything again (`StoreInfo.UpgradedFromSchemaVersion`, the event `StoreUpgraded`;
[Store schema changes](design/STORE-MIGRATION-POLICY.md)).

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
| A part of the source cannot be read and the connector names it in `UnreadParts` | reported, `IsComplete = false`; the documents whose keys begin with its `KeyPrefix` stay, missing documents of the other parts are removed |
| A source fails as a whole | reported in `FailedSources`; the other sources are processed, then the run ends `Failed` with the first error |
| The store fails | the run ends `Failed` with the error code at once; committed documents stay |
| A source is no longer listed | its documents are removed and reported in `RemovedSources`, unless `KeepUnlistedSources` is set |
| Cancelled | the run ends `Cancelled`; committed documents stay, nothing is removed |
| Another run writes to the collection | the run ends `Cancelled` with `IndexingElsewhere`, also as an event |
| The store is read-only or has another engine format | the run ends `Failed` with `StoreReadOnly` or `StoreRebuildRequired` |

**Structured records.** JSON, JSON Lines, CSV and TSV are cut like text by default: a passage can end inside a row or an object, and only
CSV passages name their columns. With `ChunkerOptions.StructuredRecords` (off by default), the pipeline cuts documents of the kinds `json`,
`jsonc`, `jsonl`, `ndjson`, `csv` and `tsv` with `StructuredTextChunker`:

```csharp
var source = FileSource.Create(sourceId, folder, ScanPolicy.Documents)
    with { Chunking = ChunkerOptions.Default with { StructuredRecords = true } };
```

- A passage never ends inside a row, an array element or an object member that fits into `MaxCharacters`. Records are merged up to
  `TargetCharacters`. A larger record is cut between its members (the path names it, for example `orders > [17] > items`), and a single
  value above the maximum is cut between sentences, words or characters, never inside a surrogate pair.
- `HeadingPath` says what the passage is part of: `columns: ` and the header row for CSV and TSV; for JSON, the member names and array indices
  that all its records share (`store > customers`). Search text and embeddings include it. JSON Lines records stand alone and have no path,
  unless one record is larger than a passage.
- Passages are exact slices of the text, as from `StreamingTextChunker`: the store gives back the same document.
- Comments and trailing commas (JSONC) are accepted. A `.json` file with one value per line is read as JSON Lines. A text that is not of its
  format (a syntax error, a quote that is never closed, nesting deeper than 128 levels) is cut like text, without an error.
- Only documents without an analyzer and up to `MaxBufferedBytes` (1 MiB) are affected; larger ones are streamed and cut like text. The
  chunker works on the whole text in memory; the worst case measured, a flat JSON array of 150,000 numbers (1 MiB), allocated 46 MB and
  took 0.2 s (Debug build), a CSV text of the same size 14 MB.
- Turning the option on or off changes the text fingerprint of the source, so the next run reads and writes every document of the source
  again. With the option off the fingerprint is the one of earlier versions: existing indexes are not read again.

`StructuredTextChunker.Chunk(text, format, options)` and `TryChunk` can also be called directly, for example for rows a host exports from a
database as CSV or JSON Lines. `FormatOfKind` and `FormatOfFileName` select the format. Measured effect: `docs/MEASUREMENTS.md`.

`TryChunkJson` returns the same passages of JSON and JSON Lines with JSON Pointers (RFC 6901), so that an application can show the exact element:

```csharp
if (StructuredTextChunker.TryChunkJson(text, StructuredFormat.Json, options, out var passages))
{
    foreach (var passage in passages)
    {
        // For example: /orders, from /orders/17 to /orders/21
        Console.WriteLine($"{passage.Pointer}, from {passage.FirstPointer} to {passage.LastPointer}");
    }
}
```

| Passage | `Pointer` | `FirstPointer`, `LastPointer` |
|---|---|---|
| several records | the smallest element that contains all of them | the first and the last record |
| one record, or a part of a long value | the record or the value | the same |
| the whole document | the empty string | the same |

- Member names are complete and without the escapes of JSON (`\u00fc` is `ü`); `/` is written as `~1` and `~` as `~0`. `HeadingPath` stays as it is: it is
  made for search and people, and cuts a name after 80 characters.
- In JSON Lines, a pointer begins with the index of the record, counted from 0 without blank lines: `/2/user`. A `.json` text with one value per
  line is read the same way.
- The pointers are not stored in an index. For a passage of an index, cut the same text with the same `ChunkerOptions` again and take the passage with the
  same `Ordinal`. Compare the two texts to see whether the document changed: the index keeps every passage but the last one without its final `\n`, so
  their `TextHash` differs. This works for documents that the pipeline cut with `StructuredRecords`.
- CSV, TSV and texts that are not JSON return false.

**Resuming.** The next run continues after an interrupted one. Documents with change tokens need nothing for that. For the others the store's
meta keeps the last committed key (`engine.run.<source>.checkpoint`) until a run finishes. A resumed run does not read the documents
before it again (`SyncResult.Resumed`), so a change made to one of them after the interruption is found by the run after it.

**Sources of a collection.** The store's meta keeps the ids of the sources that were synchronised (`engine.collection.<id>.sources`). A run gets
all sources of its collection. For a run over a part of them, set `IndexRunOptions.KeepUnlistedSources`.

**Several processes.** The default write lease works inside one process. When several processes open the same index, every one of them sets
`IndexPipelineOptions.WriteLease`, or calls `UseWriteLease` of the builder, with a `FileWriteLease` on the same folder:

```csharp
var lease = new FileWriteLease(Path.Combine(indexFolder, "leases"));
await using var engine = await EngineBuilder.Create().UseStore(store).UseWriteLease(lease).OpenAsync();
```

A second run on a collection then ends `Cancelled` with `IndexingElsewhere`, also when the first one is in another process. The lease is a lock
of the operating system on an open file. It is free as soon as the holder disposes it or its process ends, also after a crash. The
empty files stay in the folder and mean nothing without a lock; do not delete them while a process may use the folder. A host can use the lease
for its own work too:

```csharp
var result = await lease.AcquireAsync("my-app", "settings", TimeSpan.FromSeconds(10), ct);   // TryAcquireAsync does not wait
if (result.Lease is null) { return; }                                                       // still held by another process
await using (result.Lease) { /* the only writer */ }
```

A folder that cannot be written, or a file system without locks, is the error `WriteLeaseUnavailable` and never a granted lease. Limits:
`docs/LIMITS.md`, "Write lease between processes". With PostgreSQL use `PostgreSqlWriteLease`, which also works between computers.

**Not part of the run:** embeddings. New passages are pending in the store (`GetPendingEmbeddingsPageAsync`). With
`EngineBuilder.UseEmbeddings(provider)`, `IndexEngine.SyncAsync` embeds them after a completed run. When that fails, the run stays
completed: `IndexRunResult.Warnings` has `EmbeddingIncomplete`, and the next call tries again. Without it, the host calls
`CollectionEmbedder` itself or searches by words only. A paged source can be embedded during the run, see below.

### Sources page by page

A connector for a large source, for example a database, implements `IPagedSourceConnector`. `ConnectorSource.Create` takes it like any other;
nothing else has to be set.

```csharp
public async ValueTask<SourcePage> ReadPageAsync(string? cursor, CancellationToken cancellationToken = default)
{
    var rows = await ReadRowsAsync(afterId: cursor, count: 500, cancellationToken);   // your query
    return new SourcePage(
        [.. rows.Select(row => new SourceEntry("orders/" + row.Id, row.Version))],
        nextCursor: rows.Count == 500 ? rows[^1].Id : null)
    {
        Texts = rows.ToDictionary(row => "orders/" + row.Id, row => row.Text),        // optional: saves one ReadAsync for each document
    };
}
```

- **Pages.** After each page its documents are committed and the cursor of the next page is stored. The order of the documents does not matter,
  but the listing must reach every document once. A key that comes twice in a run is reported in `Rejected` (`DuplicateKeyInBatch`).
  Only the current page is in memory, with the keys of the source (`docs/LIMITS.md`).
- **Cursor.** Only the connector knows what it means. It is stored in the meta of the store (`engine.run.<source>.checkpoint`), so it must not hold
  a secret; `ValueProtectingIndexStore` can encrypt it. Throw `SourceCursorException` for a cursor that is no longer usable: the run starts
  with the first page. Put into the cursor what it depends on, for example a number for the selected tables: the engine only
  sees a change of the connector `Id`, the chunking, the analyzers and the extractors. After any other exception the next run asks for
  the same page again.
- **After an interruption.** The next run goes on at the stored cursor and does not list the pages before it. It cannot know what is missing, so it
  removes nothing, and it does not find changes on those pages. The report has `ResumedAtCursor = true` and `IsComplete = false`.
  The run after it lists everything: call `SyncAsync` again when removed documents must leave the index soon. The cursor is not used
  when the store has fewer documents of the source than were committed, or in another kind of run (`IgnoreChangeTokens`).
- **A part that cannot be read.** Name it in `SourcePage.UnreadParts` with the beginning of its keys (`sales/`) and go on with the other parts. Its
  documents stay. `Problems` keeps the documents of the whole source, and an exception fails the source. `SourceScan.UnreadParts` does the
  same for a connector without pages. A rebuild fails with `RebuildSourceIncomplete`, because the new version would not have the part.
- **Embedding.** With `IndexRunOptions.EmbedAfterEachPage`, `IndexEngine.SyncAsync` embeds the new passages after each page. After the first failure the
  other pages are only indexed, and the embedding at the end of the run tries all pending passages again. Each page starts an embedding of
  its own, with a scheduler also a pool, so use pages of some hundred documents. A host with an embedder of its own uses
  `IndexRunOptions.PageCommitted`; the run waits for it.
- **Rebuild.** It always lists from the first page and stores no cursor, so that the new version is complete. After an interrupted rebuild, documents
  without a change token are read again.

## Watching a run

`IndexRunMonitor` shows how far a run is while it works. The application creates one, gives it to the run and reads it whenever it wants to,
for example four times a second from a timer of its window:

```csharp
var monitor = new IndexRunMonitor();
var run = engine.SyncAsync("notes", run: new IndexRunOptions { Monitor = monitor }, cancellationToken: ct);
...
IndexRunSnapshot now = monitor.GetSnapshot();                       // from any thread, at any time
StageProgress? embedding = now.Find(EngineStage.Embed);             // Done, Total, State, Workers
```

| Value | Meaning |
|---|---|
| `State` | `Waiting` (no run yet), `Working`, `Paused` (the resource budget makes it wait), `Completed`, `Failed`, `Cancelled` |
| `Stage` | the stage that started work last. Documents are read, cut and written in turn, so it changes often between these |
| `SourceId`, `SourceNumber`, `SourceCount` | the source it works on, "2 of 5" |
| `Counts` | what is committed (`RunCounts`) |
| `Stages` | for every stage of the run: state, `Done`, `Total`, `Unit` (documents or passages) and `Workers`, the pieces of work that run now |
| `Devices` | for every device that computed vectors: passages, running batches, and whether it still works |

- **Totals.** `Parse` counts every document the run is finished with, also unchanged ones, and has a total as soon as a source is listed. With
  several sources, and with a source [page by page](#sources-page-by-page), it grows until the last one is listed (`IsTotalFinal`). With
  `EmbedAfterEachPage` the total of `Embed` grows too, and a passage that is tried again counts again. `Embed` counts the passages that have a vector or failed; its total is
  known when it starts. For `Chunk`, `Write` and `Facts` nobody can know the total before the end: it is null.
- **One picture.** With `EngineBuilder.UseEmbeddings` the monitor shows the run and the embedding after it as one, and so it does for a rebuild
  (`RebuildOptions.Monitor`). When the embedding stops early, its stage is `Failed` and the run `Completed`, as in the journal.
- **Cost.** A report of the engine takes a short lock and allocates nothing. The engine calls nothing of the application, so a slow window cannot slow
  a run down. `GetSnapshot` makes an object only when something has changed since the last call. For the total of `Embed`, the pending passages are
  read once more; without a monitor they are not.
- **One run at a time.** A monitor can be used again after a run and shows its end until then. A run whose monitor is in use throws
  `InvalidOperationException` and does not start. With the scheduler, wrap `EngineRunExecutor` and set the monitor in `ScheduledRun.Options`.
- **Devices.** The ids are those of the application. With a pool ([Several devices](#several-devices)) each device shows its running batches. A provider
  that spreads the work itself says only afterwards which device it was: then `DeviceProgress.Workers` is 0.
- **An index loop of the application.** `IndexRunner.RunMonitoredAsync` starts and ends the run in the monitor; `IndexRunContext.Progress` takes the
  totals. Without a runner: `monitor.Start(runId, collectionId)`, give the reporter to `CollectionEmbedderOptions.Progress` or
  `EmbeddingDispatcherOptions.Progress`, and call `End` in any case.

A snapshot holds the ids of the application, numbers and states, and no document key, path or text. `IProgress<IndexProgress>` stays: it calls the
application after every commit.

## Headings, and passages that stop at headings

`StoredDocument.Headings` lists **every** heading of a document, in document order, however the text was cut: `Order` (0-based), `Level`,
`Title` and `ChunkOrdinal`, the passage in which the heading line begins. Small sections share a passage, so `GetSectionsAsync` names only the
headings under which a passage starts; this list names all of them.

| Document | Headings | `Level` |
|---|---|---|
| Markdown | `#` headings; underlined ones with the Markdown analyzer | the number of `#`; 1 or 2 when underlined |
| Word | paragraphs with a heading style or an outline level | that of the style |
| HTML | `h1` to `h6` | 1 to 6 |
| PowerPoint, Excel | slide titles, sheet names | 1 |
| PDF | none: the analyzer reads the text of the pages, which does not say what is a heading | |
| source code, plain text, CSV, JSON | none; declarations of code are in `GetSectionsAsync` | |

A document lists at most 20,000 headings, and a title has at most 300 characters. A document indexed by an earlier version has an empty list
until it is read again, for example by a rebuild.

**Passages that stop at headings.** By default small neighbouring sections share a passage, so a hit can be cited with the heading of the
section before it. A source that sets `SectionSplit.OnEveryHeading` never joins text across a heading:

```csharp
var source = FileSource.Create(id, folder) with
{
    Chunking = new ChunkerOptions { SectionSplit = SectionSplit.OnEveryHeading },
};
```

There is **no minimum size**: two headings with little or no text give two small passages, because a minimum would join them again and a
page or section would be cited wrongly. So every heading has its own passage, also one that another heading follows at once (its passage is
the heading line). A section above the maximum size is still cut into several passages. Text before the first heading is a passage of its
own. Changing the option reads the documents of the source again. A scanned book with one document per page needs nothing more: a passage
never spans two documents. The option matters for pages or sections that are headings in one document.

An analyzer of your own gets both through the headings it returns. A custom `ILineClassifier` sets `LineBoundary.HeadingLevel`.

## Reading sections and lines

`IndexStoreBase.GetSectionsAsync(documentId)` lists the sections of a document: one per distinct heading path, in reading order, with the ordinal
of its first passage, its `Level` (the depth of the heading path: 1 for a top section; a `###` heading directly below a `#` heading has level 2)
and its `Lines`: from the first line of its first passage to the last line of the last passage before a section outside it, so a chapter
includes its lessons. `Lines` is null when a passage of the section has no line range: documents whose text is not the text of the source
(Word, PowerPoint, Excel, HTML, PDF) have none; Markdown, code and plain text have them.

`IndexEngine.ReadLinesAsync(collectionId, sourceId, key, lines)` reads such a range from the source, as it is now. Lines are counted as for
the passages (only `\n` ends a line), the text is decoded as the index decodes it, and a document above `MaxBufferedBytes` is read only up to
the last asked line. Only documents of the index are read: a key that is not indexed (left out by the selection or an ignore rule) gives null
without the source being asked.

| Case | Result |
|---|---|
| The range starts before line 1, ends before it starts, or has more than 10,000 lines | `ArgumentOutOfRangeException`, nothing is read |
| The document ends inside or before the range | the lines up to its end, `EndOfDocument`; `Lines` is null when none of them exists |
| The lines have more than 1,048,576 characters | cut there, `Truncated` |
| The content is no text any more, or cannot be read | `SourceReadException` with `DocumentNotText` or `SourceDocumentUnreadable` |
| The document changed after the last run | the lines as they are now; they may differ from the passages |

A large document that is not valid UTF-8 only after the asked lines is read as UTF-8, while the index read all of it as Windows-1252: such
lines can differ in their non-ASCII characters.

## Search by words

The keyword search finds whole words. Three options of `HybridSearchOptions` change which words are searched; `StoreSetOptions` has the same:

| Option | Default | Effect |
|---|---|---|
| `KeywordPrefixTerms` | none | beginnings of words, searched besides `KeywordTerms`: `ord` finds *ord*, *order* and *orders* |
| `LeaveOutCommonTerms` | on | leaves out common words, unless the query has no others. Off: every word is searched |
| `IsCommonTerm` | none | the application says which words are common, for example with its list of stop words |

```csharp
var stopWords = new HashSet<string>(["the", "of", "and"], StringComparer.OrdinalIgnoreCase);
var options = new EngineOptions
{
    Search = new HybridSearchOptions
    {
        // The user may still be typing the last word; after a space it is finished, and the empty text finds nothing.
        KeywordPrefixTerms = text => [text.Split(' ')[^1]],
        IsCommonTerm = stopWords.Contains,
    },
};
```

**Beginnings of words.** A host that calls the store itself sets `KeywordQuery.PrefixTerms`.

- A passage needs only one term of either list. All words with the beginning count as occurrences of one term, and the ranking is the one a
  single word in their place would have. A word in both lists counts in both, so the whole word scores higher than a longer one.
- Of a term with several words only the last one is a beginning: `new ord` finds *new orders*, not *newest orders*.
- The text is never query syntax. `*`, `"`, `'`, `:` and every other character that is not part of a word separates words.
- Give the terms the normalisation of `KeywordTerms`: for Arabic text, `KeywordText.Normalize`.
- `SqliteIndexStore` and `PostgreSqlIndexStore` find the same passages with the same scores. In PostgreSQL a beginning finds exact words only, not
  their stems, also with a language. `ValueProtectingIndexStore` finds only whole words, because a keyed token says nothing about the beginning of
  its word.
- A store of your own that does not know `PrefixTerms` finds nothing for them; the contract tests of `ContextIndex.Engine.Testing` check it.

**Common words.** Two rules, both off with `LeaveOutCommonTerms = false`:

- The rule of the store counts passages: a word in more than a tenth of them, and in more than 10, is common. It is used only in a hybrid
  search in which every passage can also be found by its meaning. A beginning is as common as all its words together.
- `IsCommonTerm` is asked in every hybrid and keyword search, about the terms of `KeywordTerms` and never about beginnings of words. It gets a term
  as `KeywordTerms` returned it, by default in the case the user typed, so compare without case.

When nothing else is left, the common words are searched after all: *to be or not to be* finds its passages.

**Order of equal scores.** The order of the results is stable: the same index and the same query always give the same order.

1. Inside the keyword ranking and inside each vector ranking, equal scores are ordered by passage id (`ChunkId`), the lowest first. A search with
   both fuses the ranks, so this order also decides which of two equal passages gets the better rank.
2. In the results, equal scores are ordered by document id, then by passage id.
3. In a `StoreSet`, the store id (compared ordinal) comes before both.

The order of the collections, of the sources and of the stores in the query never matters. A document keeps its id when its content changes, and
its new passages get higher ids than all others. Ids say in which order the index was written, not more: after `RebuildAsync`, or in
an index that was built again, equal scores can be in another order. Two scores are equal when their numbers are; `SearchHit.Score` is relative to
the best hit.

## Search by meaning

`ContextIndex.Engine.Embeddings.Onnx` computes vectors on the machine of the user. Its parts fit together through small contracts in
`Abstractions` (`ContextIndex.Engine.Embeddings`), so another provider can take its place.

| Part | Job |
|---|---|
| `IEmbeddingProvider` | turns texts into vectors; a text that fails gets an error, the others their vectors |
| `VectorSpace` | the identity of the vectors: model, revision, length, pooling, normalisation, passage prefix, token limit, variant and format of the embedded text. Its `Id` is the model name in the store |
| `EmbeddingText` | the text embedded for a passage: title, headings and passage, at most 4,000 characters. `EmbeddingText.Format` is its version |
| `IEmbeddingModelSource` | says in which folder the files of a model are; `FolderModelSource` expects `<root>/<model id>/`, the layout in which `ContextIndex.Engine.Models` installs models. `OpenModelAsync` checks the files and keeps them unchanged while a model is loaded; `ModelInstaller` implements the port too |
| `IModelFileRecords` | the paths, sizes and checksums of models that another installer put there, for `FolderModelSource` ("Installing models") |
| `CollectionEmbedder` (in `Engine`) | gives the pending passages of a collection their vectors, page by page; failed passages stay pending |
| `VectorSpaceGuard` (in `Engine`) | records the space of a collection in the store. Another model fails with `VectorSpaceMismatch` until the host sets `AllowSpaceChange`; a search with another model gets a warning |
| `IProbeVectorStore` | keeps the vectors of three texts to check devices against; `StoreProbeVectors` (in `Engine`) keeps them in the index |
| `IDeviceVectorPolicy` | decides what happens with a device that does not fit those vectors; `DeviceVectorPolicies` has the usual rules |
| `ISpeedSampleStore`, `IHardwareProfileStore` | measured speeds and the devices that were found; `JsonSpeedSampleStore` and `JsonHardwareProfileStore` keep them in files |

**Devices.** The processor is the default. `ExecutionProviders.DirectMl()` and `Cuda()` need the matching native package from the host;
`CoreML()` needs macOS, and nothing else, since `Microsoft.ML.OnnxRuntime` already has it there. A host can add others with
`IExecutionProviderModule`. With `DeviceUse.First` the first device that works is used. With `All`, every device works that returns the
same vectors as the first one (cosine 0.999 over five short texts). `OnnxEmbeddingProvider.Devices` says what became of each.

With `OnnxEmbeddingOptions.ProbeVectors = new StoreProbeVectors(store)`, the first load of a model stores the vectors of three short texts in
the index. Every later load compares each device it tries with them. By default a device below cosine 0.99 is refused with
`EmbeddingDeviceMismatch` and the next one is tried, so a fallback never mixes unlike vectors in one index. To embed an index again with a refused device, call
`StoreProbeVectors.RemoveAsync(provider.ProbeKey)` and remove the old vectors. A provider for several stores needs one `IProbeVectorStore`
of the host. Without the option, devices are compared with each other only; the very first device still fails with
`EmbeddingDeviceImplausible` when every one of its probe vectors is all zero or not finite.

0.99 is a default for every kind of model. A model stored at a low precision (int8, for example) computes closer to the processor than that
on a device that works correctly, so an application that only uses such a model can ask for a stricter limit, for example
`DeviceVectorPolicies.RefuseBelow(0.999)`, and refuse a device sooner.

**A device that does not fit.** `OnnxEmbeddingOptions.DeviceVectors` changes that rule:

| Policy | A device below the limit |
|---|---|
| `DeviceVectorPolicies.Default` | the same as `RefuseBelow(0.99)` |
| `RefuseBelow(limit)` | is not used |
| `QueriesOnlyBelow(limit)` | computes queries. A call for passages fails with `EmbeddingDeviceMismatch`; in an index they stay pending |
| `UseAndMarkBelow(limit)` | computes everything; its results have `EmbeddingResult.Deviates` |
| a class of your own (`IDeviceVectorPolicy`) | what it decides, for example from a setting or per model. When it throws, the device is refused |

A device that fits always wins, whatever its place in the list. Only when none fits, the first deviating one that the policy allows works, alone.
`EmbeddingDeviceStatus.StoredCosine` and `Decision` say what was found, and `EmbeddingResult.DeviceId` names the device of each result. The
engine does not store `Deviates`: `CollectionEmbedder` keeps such vectors like all others, so an application that wants to replace them later
records the passages itself.

When a batch of texts fails, the provider tries each of its texts alone, so only the one that causes the failure gets an error. A text that
gets a vector this way has `EmbeddingResult.RecoveredFromBatchFailure`, so a host can notice and log a partial failure that would otherwise
pass silently. The engine does not store this flag either.

To keep the vectors of such a device apart instead, create a second provider for the model with another `OnnxEmbeddingModel.SpaceVariant`. It is
added to `VectorSpace.Id`, so the two kinds of vectors never meet in one ranking, and the passages are embedded again. Without a variant the id
stays as it was.

**An index with a device check of its own.** An application that had such a check before it used the engine has kept other texts under another
key, which the engine cannot read. It hands them over instead of trusting the first device that loads the model:

```csharp
// The texts as the tokenizer got them, and the vector each one had alone, from the application's own file.
var record = new EmbeddingProbeRecord(texts, vectors);
var provider = new OnnxEmbeddingProvider(model, source, new OnnxEmbeddingOptions
{
    Devices = devices, ProbeVectors = new StoreProbeVectors(store), ImportedProbes = record,
    DeviceVectors = DeviceVectorPolicies.RefuseBelow(0.999), // the limit of the application
});
// Which vector space the collection has. False: recorded already; another one: VectorSpaceMismatch, and nothing is changed.
await VectorSpaceGuard.ImportAsync(store, collectionId, provider.Space);
```

- While `ProbeVectors` has nothing, every device computes the texts of the record at the load, and `DeviceVectors` decides with
  `DeviceVectorComparison.Reference` `Imported`. The first device that fits stores the vectors of the engine's own texts; from then on
  these are used, and the application can delete its record. A device that does not fit stores nothing.
- Without `ProbeVectors` the record is used at every load.
- A record has 1 to 64 texts. Texts the tokenizer cannot encode, or vectors of another model, count as cosine 0.
- `EmbeddingDeviceStatus` says for each device what it was compared with (`Reference`), the result (`StoredCosine`) and what was decided
  (`Decision`, `State`, `Error`). `OnnxEmbeddingOptions.HardwareProfiles` receives it after every load, so an application can keep it.
- The vectors themselves are moved with `ImportAsync` of the store, under `VectorSpace.Id` as the name of the model.

**A tokenizer without tokens for the test texts.** The texts devices are checked with are in English, German, Arabic and SQL. A tokenizer with a
small vocabulary and no token for unknown characters cannot encode all of them. The model works all the same, as far as that is safe:

| The tokenizer can encode | What happens |
|---|---|
| some of the texts that are stored | devices are checked with them. In `ProbeVectors` a vector of zeros stands for a text that was left out |
| none of them | the processor works. Another device is refused (`Failed`, `EmbeddingProbeTextsFailed`), because nothing could tell that its vectors are wrong; `ImportedProbes` with texts the model knows makes it possible |

`OnnxEmbeddingProvider.ProbeProblem` has the code `EmbeddingProbeTextsFailed` and the number of texts, `HardwareProfile.SkippedProbeTexts` the
number. A damaged `tokenizer.json` still fails with `EmbeddingModelInvalid`.

**Token ids of older versions.** Up to 0.1.0-preview.4, some tokenizer files gave other ids than the reference. Now their ids are those of the
reference. The built-in models are not affected.

| Kind | Which files | Which texts |
|---|---|---|
| Unigram | the file splits at white space first (`pre_tokenizer`: `WhitespaceSplit`, then `Metaspace`), for example gte-multilingual-base, jina-embeddings-v3 or the original multilingual-e5-large | several spaces in a row, line breaks, white space at the start or the end |
| BPE | a `ByteLevel` step that does not name `use_regex`, for example all-distilroberta-v1 | nearly all |
| BPE | a `ByteLevel` step with `add_prefix_space` after another step | nearly all |
| BPE | added tokens with `lstrip`, `rstrip`, `single_word` or `normalized` | those with such a token |

The engine cannot see in an index which ids its vectors were made from, so an application that has vectors of such a model chooses:

| Choice | Setting |
|---|---|
| embed the passages again (recommended) | a new `OnnxEmbeddingModel.SpaceVariant`; old and new vectors never meet |
| keep the stored vectors | `OnnxEmbeddingModel.TokenizerIds = EmbeddingTokenizerIds.Preview4`, for passages and queries; `ToJson` stores it with the definition |

`Preview4` changes nothing for all other files. That includes files 0.1.0-preview.4 refused, such as BPE files with `use_regex` or without the type of the
model: no vectors were made with them, so they give the reference ids. An application can therefore set it for all models it had before.
In 0.1.0-preview.5 the setting had no effect on BPE files.

**Which models are affected.** `EmbeddingTokenizer.IdsDifferFromPreview4(path)` reads the structure of one `tokenizer.json` and answers whether
the two choices can give other ids for it. An application with models outside its catalog calls it once per tokenizer file: only for the models with
true does it embed again or set `Preview4`. The answer is about the file: for a file with true, some texts get other ids (for the BPE rules above
nearly all of them), for a file with false none does. A file the old version refused, and a WordPiece file, give false. One case is called true
without being sure: a file with a normalizer and an added token with `normalized`, where the old version normalized the pieces between the tokens
one by one. By default the answer is not part of `VectorSpace.Id` (it would change the id of every model, also of the unaffected ones), and a
missing, damaged or unsupported file fails as `EmbeddingTokenizer.Load` does. An application that would rather have a mismatched `TokenizerIds`
choice fail as a stored-vector mismatch than rely on its own bookkeeping sets `OnnxEmbeddingModel.DistinguishTokenizerIdsInSpace = true`: then
`Reference` and `Preview4` never share a space. Opting in changes the space of a definition that already used `Preview4`, the same as any other
change to the model (`docs/DESIGN-DECISIONS.md`, "naming the token ids in `VectorSpace.Id` after all").

**Changing the devices.** `OnnxEmbeddingProvider.ChangeDevices(devices)` replaces `OnnxEmbeddingOptions.Devices` for the next call; the provider,
its `Space` and everything that holds it stay. Running calls finish on the old devices, so for a short time both can be in memory. A load that is still
running for the old ones is discarded, and the calls that wait for it get the new devices. The model is loaded again also when the devices are
the same. New devices are checked like those of any load: set `ProbeVectors`, or nothing compares them with the ones that made the index.

**A lost device.** The driver of a GPU can be reset, or the card removed, while a model is loaded. ONNX Runtime reports that with the same
exception as a text it cannot process. So when a text fails alone on a device other than the processor, the provider runs a short test text there.
When that fails too, the device is lost, and `OnnxEmbeddingProvider.Devices` has the state `Lost` and the error `EmbeddingDeviceLost` for it.
`OnnxEmbeddingOptions.DeviceLoss` says what happens then. By default (`EmbeddingDeviceLoss.Fail`):

- The whole call ends at the first device error: every text that is not finished yet fails with `EmbeddingDeviceLost`; in an index the
  passages stay pending. Vectors that were finished are kept, and no other device of the call is tried for the rest.
- **No other device takes over by itself**, also when the list names one. That list is for a load: after an idle time (`UnloadAfter`) or
  `Unload` the next call loads the model again, begins with the first device and uses the next one when it cannot be opened.
- With `DeviceUse.All` the lost device keeps getting its share of the texts, and these fail; the results of the other devices are not affected.
- A device that computes a text again is `Active` again.

The application decides what happens then, for example:

```csharp
if (provider.Devices.Any(device => device.State == EmbeddingDeviceState.Lost))
{
    provider.ChangeDevices([ExecutionProviders.Cpu]); // or the same list, to open the GPU again
    // Then embed again what failed; CollectionEmbedder continues with the pending passages.
}
```

With `DeviceLoss = EmbeddingDeviceLoss.UseNextDevice` the next device of the list takes over in the same call:

- Vectors that are finished are kept, and the other texts of the call run on the next device. Each text gets one result, and
  `EmbeddingResult.DeviceId` says from which device.
- Only devices of `Devices` take over. Without the processor in the list there is no fallback to it.
- **The next device is checked first**: against the stored vectors of `ProbeVectors` or, without them, against those the lost device had
  computed when it was loaded. `DeviceVectors` decides, with `DeviceVectorComparison.Reference` `Stored` or `LostDevice`;
  `EmbeddingDeviceStatus.Reference` keeps it. A device that does not fit is refused as at any load, and the one after it is tried.
- Texts that nothing could take over fail with `EmbeddingDeviceMismatch` (refused) or `EmbeddingDeviceLost` (no device left); in an index
  they stay pending. Later calls throw an `EmbeddingException` with the same code.
- The lost device is not tried again, also not after an idle time, so a faulty driver is not started again and again. `Unload` or
  `ChangeDevices` lets the next load try it.
- With `DeviceUse.All` the other devices go on without a new load. A load follows only when the last one is lost.
- A call that still runs on devices replaced by `ChangeDevices` goes on with the new ones only when `ProbeVectors` has compared them.
- The event `ModelUnloaded` has the reason `DeviceLost`. A call that lost a device gives no speed sample.

With `DeviceLoss = EmbeddingDeviceLoss.UseCpuAtOnce` the processor takes over at once, without trying another GPU or NPU of the list first:

- At the first error of a device, every other device of `Devices` but the processor is left out of the next loads too, the way the failed
  device itself is; the processor, which cannot be lost, computes the texts that are not finished. Everything else of `UseNextDevice` above
  applies the same way, with the processor as the one device that is ever tried next.
- The processor should be in `Devices`, or there is nothing left to switch to and the call fails with `EmbeddingDeviceLost`.

This was tested with stand-ins for GPUs, not yet with the loss of a real one.

A call that hangs in a driver is not recognised, and a text that needs more memory than the GPU has fails alone, without the device being lost.

**Why the probe text is not skipped, even for `Fail` or `UseCpuAtOnce`.** A text that fails alone is not, by itself, told apart from a text
that genuinely needs more memory than the device has; the short probe text is what tells the two apart. Skipping it for `Fail` or
`UseCpuAtOnce` would make an oversized text alone enough to fail the whole call (`Fail`) or evacuate every GPU to the processor
(`UseCpuAtOnce`), for a device that was never actually lost. The one extra inference this costs is bounded (at most once per failed batch,
"when a batch fails" above), so there is nothing to gain by skipping it for these two options that would not also weaken `UseNextDevice`.

**Why a lost device does not get new sessions of its own right after `Fail`.** `Fail` already lets the call end and gives the failed
passages back as pending; nothing in the call needs the device again. A session opened again immediately, before the application has even
decided what to do with the loss (`ChangeDevices`, or leaving the GPU out and trying again later), would often be thrown away unused. The
next call that actually needs the device opens it the normal way, the same as after `Unload` or an idle timeout: from the first device of
the list onward, trying the next one only when the previous one fails to open.

**Memory.** The model is loaded by the first call and unloaded after `UnloadAfter` (10 minutes) without use. `MemoryBudgetBytes` limits the
working memory of the inferences that run at the same time. It works with an estimate, not with measured memory, and does not include the
weights of the model.

**Building blocks.** An application with an embedding runtime of its own can use parts of the package without the provider:

| Part | Job |
|---|---|
| `EmbeddingTokenizer.Load` | reads a `tokenizer.json` and returns an `IEmbeddingTokenizer`: `Encode` gives the token ids with the special tokens, cut to a limit, `PadId` the id for padding. A missing, damaged or unsupported file fails with `EmbeddingModelInvalid`. A second argument, `EmbeddingTokenizerIds`, keeps the ids of older versions ("Token ids of older versions"); `IdsDifferFromPreview4` says whether a file needs that |
| `VectorPooling` | `Pool` (mean, first or last token), `Finish` (cut, then normalise; null for a vector that cannot be used) and `CosineSimilarity`, with checked arguments |
| `OnnxEmbeddingSession` | one model on one device: `Run` turns a batch of token ids into finished vectors, `ComputeProbes` gives the vectors of an `IProbeVectorStore`, `CheckDevice` compares the device with vectors of the application ("A device check with texts of the application"), `Measure` the speed of the device. The application chooses the device, the batches and the memory; errors have the codes of the provider |
| `EmbeddingProbes` | `KeyFor` (the key of the probe vectors of a space) and `Compare` (the smallest cosine; 0 when they cannot be compared) |
| `OnnxRuntimeSetup.Prepare` | for an `InferenceSession` of the application: switches the telemetry off and checks the native library. Call it before every session |

**Tokenizers.** `EmbeddingTokenizer.Load` and the provider read these kinds of `tokenizer.json`:

| Kind | Examples |
|---|---|
| WordPiece | BERT, bge, MiniLM, gte |
| Unigram (SentencePiece) | multilingual-e5, bge-m3 |
| BPE with byte tokens (SentencePiece) | EmbeddingGemma |
| byte-level BPE with a pattern of its own | Qwen |
| byte-level BPE with `use_regex` | GPT-2, RoBERTa, ModernBERT |

A step the engine does not know is refused, because other ids give wrong vectors without an error. Not supported are BPE files with a prefix or
suffix for parts of words.

The building blocks give the same ids and vectors as the provider. Only the session and `Prepare` need the native library. A correction that changes the ids of a valid file is announced
in the changelog under "Index rebuild required". The provider also cuts a text at 256 characters per allowed token before it encodes it;
`Encode` does not, so an application cuts very long texts itself. Example: the
[README](../src/ContextIndex.Engine.Embeddings.Onnx/README.md#below-the-provider) of the package.

**A device check with texts of the application.** An application that chooses its devices itself can check one with texts like those it embeds.
`session.CheckDevice(texts, stored)` computes them and returns an `EmbeddingDeviceCheck`. It blocks the calling thread, stores nothing and decides nothing.

| Member | What it says |
|---|---|
| `Stored` | the lowest and the mean cosine of the vectors of the device, each text alone, against those of the `EmbeddingProbeRecord`. Null without a record |
| `Batched` | the same for the vector of a text alone against the one it gets in a batch, on this device. Null when no two texts shared a batch |
| `Current` | the texts with the vectors of this device, to be stored as the next record. Null when a text has no usable vector |
| `Identity` | the versions of ONNX Runtime, the operating system, the driver and DirectML, and the instruction set of the processor. `OnnxEmbeddingSession.ProbeIdentity` has it without a check |

- Both cosines come with the number of texts behind them. Put the limit on `Min`: one wrong vector hardly changes `Mean`.
- `ToComparison()` hands `Stored` to an `IDeviceVectorPolicy`, for example `DeviceVectorPolicies.RefuseBelow(0.999)`.
- A device that fits in `Stored` and not in `Batched` gives other vectors in batches: embed one text at a time there. The provider asks for 0.99999.
- **When to check again** is up to the application: for example when the stored `Identity` is no longer equal to `ProbeIdentity`, or after some time.
  The identity does not say which computer it is, and the driver is known for DirectML devices only ([LIMITS.md](LIMITS.md)).
- The record must have the same texts in the same order, otherwise the call is refused. A text without a usable vector counts as 0.
- `EmbeddingDeviceCheckOptions.MaxTokens` cuts long texts where the application cut them when it stored the vectors; `MaxBatchTokens` is the size of the batches.
- With records of several devices, compare `Current` with each one (`EmbeddingProbeRecord.CompareWith`). That needs no further inference.

Example: the [README](../src/ContextIndex.Engine.Embeddings.Onnx/README.md#checking-a-device-with-your-own-texts) of the package.

**One inference at a time.** DirectML does not support several inferences of one session at the same time. `IExecutionProviderModule` says so with
`AllowsConcurrentRuns`; a device of the host that does not have the member allows them. Where it is false, the inferences of an
`OnnxEmbeddingSession` wait for each other, and the provider opens one session per slot (`BatchesPerDevice`, or `Parallelism` for a device
without batches). Each session has its own copy of the weights in the memory of the device. A session that cannot be opened, for example for
lack of memory, only costs its slot. With the default of 1 nothing changes.

**Tuning per device.** `ExecutionProviders.WithTuning(device, tuning)` gives one device values of its own, for example small batches for an
integrated GPU. A device of the host can return them itself (`IExecutionProviderModule.Tuning`).

| `EmbeddingDeviceTuning` | Replaces, for this device |
|---|---|
| `MaxBatchTokens` | `OnnxEmbeddingOptions.MaxBatchTokens`; without effect on a device with fixed input sizes |
| `ParallelBatches` | `BatchesPerDevice`, or `Parallelism` for a device without batches. Where a session runs one inference at a time, each one is a session with its own copy of the weights |

A null leaves the option. The id of the device, its vectors and `MemoryBudgetBytes` do not change. To find good values, an application opens an
`OnnxEmbeddingSession` and calls `Measure` with texts of its own and different values. The result, `EmbeddingDeviceMeasurement`, has the device, the
texts, the tokens and the duration. `Measure` does not look at the vectors: compare `ComputeProbes()` with the stored ones first. The engine
decides and stores nothing here: both records can be written as JSON to a store of the application. Example: the
[README](../src/ContextIndex.Engine.Embeddings.Onnx/README.md#measuring-a-device) of the package.

**Across calls.** `Parallelism` limits the tokenizer threads of one call. `OnnxEmbeddingOptions.MaxProcessThreads`, null and unlimited by
default, additionally limits them across every call that shares `Budget`, whatever provider or model started them: a host that embeds with
several models or providers on the same resource budget can still cap the total tokenizer threads for the whole process.

**Which device is faster?** One measurement does not say it: the first batches compile shaders, a laptop changes its clock, and other programs run.
`EmbeddingCalibrator.CompareAsync` (in `Engine`) compares devices with texts of the application. Each one is an `IEmbeddingExecutor`; the
[README](../src/ContextIndex.Engine.Embeddings.Onnx/README.md#comparing-devices) of the package shows one over `OnnxEmbeddingProvider`.

- Every device computes the texts twice to warm up, and then in `Rounds` (3 or more) rounds. The devices work one after the other, never at the same
  time, and the order alternates, so a slow moment of the computer hits all of them.
- A round repeats the texts until it has lasted `MinRoundTime` (500 milliseconds), because a very short measurement is mostly noise.
- `EmbeddingCalibration.Devices` has the median round of each device. `Fastest` is a device that leads every other one by `MinLead` (5 %), both in the
  median speed and in the median of the ratios of the rounds. Up to four times that lead, all rounds must agree; above it, one round in four may disagree, and one
  in any case.
- **`Fastest` is null when there is no clear winner**: keep the device in use. Two devices of about the same speed usually give null.
- The comparison ends after `TimeLimit` (90 seconds, the loading of the models included). The complete rounds count then; with fewer than three there is no winner. On
  a slow device take fewer or shorter texts, or a longer limit.
- With `WarmUpTimeLimit` the warm-up has a limit of its own, and `TimeLimit` begins after it. A slow load then takes no time from the rounds. A warm-up
  that takes longer ends the comparison without a round.
- A device that fails, or returns an error for one of the texts, is in `Failures`, and the others go on. With `StopAtFirstFailure` the comparison ends
  there and has no winner. `Exceptions` has the original exception by the id of the device. Its message can contain paths and other private values: decide what
  of it goes into a log. `System.Text.Json` and `JsonCalibrationStore` leave it out.

| Not part of it | Who does it |
|---|---|
| when to measure | the application, while nothing else runs. Nothing in the engine starts a comparison |
| using the winner | the application, for example with `ChangeDevices`. The engine never changes a device because of a result |
| the vectors | `ProbeVectors` of the provider, or `ComputeProbes` and `EmbeddingProbes.Compare`. A fast device with other vectors is of no use |
| several devices together | only a run shows whether they are faster ([Several devices](#several-devices)) |

An `IEmbeddingCalibrationStore` keeps results; `JsonCalibrationStore` does it in a file, with the newest result of each of at most 100 keys. A lost or
damaged file only costs a new measurement. `EmbeddingCalibrationKey.For(space, deviceIds, conditions)` makes the key: name in `conditions` everything
that makes an old result wrong, such as the driver version, the version of ONNX Runtime and the tuning. The key is a hash and shows none of the values.

**How long will it take?** `EmbeddingSpeedEstimator.Estimate` (in `Engine`) gives the passages per second of a model on a device, also for a model
that is not installed yet. It opens no device and no file:

```csharp
var cost = new EmbeddingModelCost(EmbeddingPrecision.Int8) { Parameters = 118_000_000 };          // or WeightBytes, the size of the files
var device = new EmbeddingDeviceInfo(EmbeddingDeviceKind.Gpu) { VendorId = 0x10DE, MemoryBytes = 16L << 30 };
var measured = await speeds.ReadAsync();                                                          // ISpeedSampleStore
var estimate = EmbeddingSpeedEstimator.Estimate(model.Id, cost, "directml:0", device, threads: 1, measured, costOf: id => CostOf(id));
if (estimate is not null)
{
    Show(estimate.TimeFor(pendingPassages), estimate.Confidence);
}
```

| `SpeedConfidence` | Where the value comes from |
|---|---|
| `Measured` | the model computed at least 200 passages on this device; on the processor with the same number of threads |
| `Adjusted` | the rough value, corrected by what other models measured on this device, or this model with other threads. `costOf` gives the cost of the other models. The correction stays between 0.25 and 4 |
| `Rough` | the size and precision of the model, the threads and instruction set of the processor, or the vendor and memory of the GPU |

The constants behind a rough value come from one reference computer, so it can be wrong by a factor. Do not show it like a measurement. They can
change in any version. Set `SharesSystemMemory` for an integrated GPU: without it, it counts as a card and the value is far too high. A GPU of
unknown vendor or memory gets a cautious value. The result is null without a measurement for an NPU, for a device of another computer, and for a
model whose `Parameters` and `WeightBytes` are both unknown. Time for reading files and writing the index is not included.

**Fixed input sizes.** Some devices compile the graph for fixed sizes before they compute, NPUs above all. Such a device of the host names them
with `IExecutionProviderModule.Shapes`, or `OnnxProviderTarget.Shapes` for a [provider library](#provider-libraries): a list of
`EmbeddingInputShape(Texts, Tokens)`. `EmbeddingInputShapes.For(model.MaxInputTokens)` has the usual ones: 8 texts of 128 tokens, 4 of 256 and 2 of
512, up to the limit of the model.

- A batch goes to the shortest shape that holds its texts, padded under the mask; free places get a copy of the last text, whose result is thrown
  away. The vectors are those of a device without shapes. The stored vectors, the `VectorSpace` and the index do not change.
- **A text is never cut for a device.** When the longest shape is shorter than `MaxInputTokens`, the device fails with
  `EmbeddingDeviceShapesTooShort` and the next one is tried. `For` returns an empty list for a limit above 512, and an empty list fails in the same
  way: such a model needs a longer shape of your own, or a definition with a lower limit, which is another vector space.
- Each shape is a session with its own copy of the weights, and each slot of a device that runs one inference at a time has all of them. So
  name few shapes.
- The shape decides the size of a batch: `MaxBatchTokens` has no effect, and `MemoryBudgetBytes` counts the whole shape. A shape that needs more than
  the budget runs alone. `OnnxEmbeddingSession.Run` takes at most as many texts as a shape has places for, and throws `ArgumentException` for more.
- The shapes are compared with each other at every load (cosine 0.999), because a short probe text reaches only the shortest one. To compare the
  device with the index, set `ProbeVectors`, as for any device.
- The graph, in a file or in memory, is not rewritten: ONNX Runtime sets the open sizes when the session is opened. They need names in the file, as the usual exports have. A
  file that has the size of the shape already works too. A graph with other fixed sizes, with sizes without a name or with a key/value cache as an input
  makes the device `Failed` with the error `NotSupportedException`.

Tested on the processor. No NPU was tested. The provider compiles when the session is opened, unless the model was
[prepared](#preparing-a-model-for-an-npu) before. Example: the
[README](../src/ContextIndex.Engine.Embeddings.Onnx/README.md#fixed-input-sizes) of the package.

**A graph per device.** Some devices need another form of the same graph, for example because they have no kernel for an operator and would
copy the values to the processor and back in every layer. `OnnxEmbeddingOptions.Graphs`, or the argument `graphs` of
`OnnxEmbeddingSession.OpenAsync`, takes an `IModelGraphSource` of the application:

- It is asked once per device and load and returns a `ModelGraphLease` with the full path of a file or with a graph in memory, or null for the
  `ModelFile` of the definition. The package neither rewrites nor downloads a graph. The files of the definition must still be there and are checked as before.
- **The application answers for the content.** The checksums of the model folder do not cover the graph: make it or compare it just before,
  and hold it until the lease is disposed. Do not return a file only because it lies in a shared folder.
- The lease is disposed when the sessions of the device exist. For a device that deviates from the stored vectors that is the end of the load,
  because it may be opened again; so the leases of several devices can be open at the same time.
- An exception, or a file or folder that does not exist, makes the device `Failed`, and the next one is tried. The original graph never takes its place.
- **The graph must compute the same vectors.** It is not a part of `VectorSpace`. With `ProbeVectors` the device check compares the result with the
  index, and a wrong graph is refused like a device that does not fit. For other vectors, set another `Revision` or `SpaceVariant`.
- A graph with weights in a second file must lie where its relative paths lead to them.
- **In memory**: `new ModelGraphLease(graph, folder.Folder)` takes the bytes of a graph that names its weights as external data of ONNX: a file name in
  that folder, an offset and a length. The offset can lead into the original `model.onnx`. Nothing is written into the folder of the model, which other
  applications may share, and no weights are copied. `Path` of such a lease is the folder.

Example: the [README](../src/ContextIndex.Engine.Embeddings.Onnx/README.md#a-graph-file-per-device) of the package.

An index that has vectors but no probe vectors gets those of the first device that loads the model, also when another one made the index. To
avoid it, open an `OnnxEmbeddingSession` on the device that made the index and save `ComputeProbes()` under `EmbeddingProbes.KeyFor(space)` first.

**Native library.** The package depends on `Microsoft.ML.OnnxRuntime.Managed` only, version 1.24.4 or newer. The host adds the native
package of the same or a newer version. The `onnxruntime.dll` of Windows itself is not used ([PLATFORMS.md](PLATFORMS.md), "When a file is
missing"). A build of the host's own works too when it keeps the file name of the package.

The managed part reads the function table of the native library. The table only grows, so a newer library fits and an older one may not.
Tested on Windows x64 and, without DirectML and native 1.24.4, on Linux x64, with one small model. "GPU" is a session on a DirectML device:

| Native library | Managed 1.24.4 | Managed 1.32.0 |
|---|---|---|
| `Microsoft.ML.OnnxRuntime` 1.32.0 | works | works |
| `Microsoft.ML.OnnxRuntime` 1.24.4 | works | `EmbeddingRuntimeTooOld` |
| `Microsoft.ML.OnnxRuntime.DirectML` 1.24.4 (the newest one) | works, also on the GPU | `EmbeddingRuntimeTooOld` |
| 1.23.0 (DirectML), 1.23.2 | works on the processor; not supported | `EmbeddingRuntimeTooOld` |
| below 1.23 | `EmbeddingRuntimeTooOld` | `EmbeddingRuntimeTooOld` |

So an application with the DirectML package keeps the managed part at 1.24.4. The check does not run when the application registers its own
resolver for ONNX Runtime or uses ONNX Runtime before the engine does; a library below 1.23 can then end the process.

The DirectML build also needs a `DirectML.dll` that is new enough: "The DirectML library" below.

**Telemetry.** The package switches the telemetry of ONNX Runtime off before it creates a session, every time, also for the second attempt
after a failed one. The Windows builds of version 1.24.4, for the processor and for DirectML, still write a start-up event to the event tracing of
Windows (see the README of the package). A provider library can have telemetry of its own: "Provider libraries" below.

## Several devices

An index run can use the processor, GPUs and NPUs at the same time. `EmbeddingDispatcher` (in `Engine`) forms batches, gives each one to a free
device and returns the vectors as they finish, so a fast device never waits for a slow one. The contracts are in `Abstractions`.

**A pool is never the default.** Nothing in the engine uses one unless the application gives it a scheduler:

```csharp
var provider = new OnnxEmbeddingProvider(model, source, new OnnxEmbeddingOptions
{
    Devices = [ExecutionProviders.DirectMlAdapter(discreteId), ExecutionProviders.DirectMlAdapter(integratedId)],
});
await using var engine = await EngineBuilder.Create().UseStore(store).UseEmbeddings(provider)
    .UseEmbeddingScheduler(EmbeddingSchedulers.AllDevices)
    .OpenAsync();
```

The scheduler is used for the embedding after a run and in a rebuild. Without `IndexEngine`, set `CollectionEmbedderOptions.Scheduler`. Queries never use a
pool, and `IndexBuilder` has no option for one. `CollectionEmbeddingResult.Devices` says what each device did.

**When it is worth it.** A pool pays when the devices have a similar speed and the run is long enough: each device loads its own copy of the model first. A
weak device can make a run slower than the best one alone: it keeps the last batches while the fast one is idle, and the processor also prepares
the work of the GPUs. `EmbeddingSchedulers.FastDevices` leaves such a device out by its speed, and `Only` by its id. Measure on the computer of the user: [MEASUREMENTS.md](MEASUREMENTS.md#several-devices-in-one-index-run)
has an example of both: an integrated GPU and the processor were 12 % faster together, while a fast GPU took twice as long with the processor beside it.

| Part | Job |
|---|---|
| `IEmbeddingPoolSource` | lists the devices and opens some of them as a pool |
| `IEmbeddingPool` | the devices that work now. Others can join during a run (`WaitForChangeAsync`) |
| `IEmbeddingExecutor` | one device with the whole model: turns passages into vectors, up to `MaxConcurrentBatches` calls at the same time |
| `IEmbeddingScheduler` | `PlanAsync` chooses the devices before a run; `Route` can choose the device of each batch or hold it; `Repeat` can choose which of the last batches is computed twice; `Completed` tells it what a batch took |
| `EmbeddingSchedulers` (in `Engine`) | `AllDevices`: every device that can run the model. `Only(ids)`: a selection. With both, a free device takes the next batch. `FastDevices()`: without the devices that are much slower than the fastest one |
| `EmbeddingDispatcher` (in `Engine`) | one run: `RunAsync` takes `EmbeddingWork` and returns `EmbeddedWork` in batches. `ChangePlan` gives it another plan, also during the run |

```csharp
var plan = await scheduler.PlanAsync(new EmbeddingPoolRequest(modelId, pending, await source.ListPoolDevicesAsync()));
if (plan is { Devices.Count: > 0 })
{
    await using var pool = await source.OpenPoolAsync(plan.Devices);
    var dispatcher = new EmbeddingDispatcher(pool, scheduler, plan);
    await foreach (var batch in dispatcher.RunAsync(passages, cancellationToken))
    {
        await StoreAsync(batch); // one caller: the store needs no lock
    }
}
```

**What a run promises**

- Each work item comes back exactly once, in the order in which the batches finish, not in the order of the work. `EmbeddingWork.Id` tells which
  one it is.
- A text that fails comes back with its error and is not tried on another device.
- A device that throws gets no more work in this run, and its batch goes to another device: `EmbeddingDeviceLost` for a device that stopped working,
  any other exception for one that failed. With `EmbeddingDispatcherOptions.DeviceRetryDelay` a device that failed tries the batch once more
  after that time, before it leaves the run; a lost one does not. When no device is left and none will join, the finished results come first and then an
  `EmbeddingException`.
- Memory is bounded: at most `MaxWaitingBatches` (4) batches of texts and vectors besides those that run. When the caller stores slowly, reading
  stops. Each device holds a copy of the model; that is not part of it.
- When the source of the work is slow, a batch that is not full starts after 100 milliseconds.
- Cancelling, or leaving the loop, cancels the running batches and waits for the devices. A device that ignores its token holds up the end. What the
  caller stored stays, and the rest is still pending.

**The plan.** `BatchTexts` (at most 1,000) is the size of the batches. Without a value it is 32, and in an index run of the engine the
`PreferredBatchSize` of the provider, because small batches slow a GPU down. `MaxBatchTexts` is a smaller one for single devices. With
`RepeatLastBatches`, a free device also computes the last batches of a slower one at the end of a run; the first result counts, the other attempt is
cancelled.

**Another plan during a run.** `EmbeddingDispatcher.ChangePlan` replaces the devices, the batch sizes and `RepeatLastBatches` from the next batch on. For
example, a run begins at once on the device that is open and goes on with more when they are ready:

```csharp
var dispatcher = new EmbeddingDispatcher(pool, scheduler, new EmbeddingPoolPlan([new("own")]) { BatchTexts = 16 });
// Later, from any thread. The pool lists the new devices as soon as they are open.
dispatcher.ChangePlan(new EmbeddingPoolPlan([new("gpu-0"), new("gpu-1")]) { BatchTexts = 64, RepeatLastBatches = true });
```

- The plan opens no device. The pool must list the devices, and `WaitForChangeAsync` must report them. The pools of `OnnxEmbeddingProvider` have the
  devices they were opened with; to add others, write an `IEmbeddingPool` of your own that lists the executors of both. It returns true from
  `WaitForChangeAsync` as long as a device can join.
- Running batches are finished where they are. Until a device of the new plan is in the pool, the earlier ones go on.
- The earlier devices stay in reserve as long as the pool lists them: they take over, with their own batch size, when all devices of the new plan have failed
  or left the pool.
- A device that failed gets no more work in this run, whatever a new plan says.
- `FastDevices` measures a device anew when its batch size changes.
- An index run of the engine has one plan: this is for an application with a loop of its own.

**`EmbeddingSchedulers.FastDevices(minShare)`** is for a computer with one fast GPU, where `AllDevices` makes a run slower. A device needs a part of the
speed of the fastest one, 0.3 by default:

- **Before a run** the stored speeds decide (`EmbeddingPoolDevice.PassagesPerSecond`; from `OnnxEmbeddingProvider` with `SpeedSamples`). A device that is
  left out is not opened and needs no memory. A stored speed does not show its noise, so the device must miss the limit by a fifth more. One that was
  never measured takes part: without `SpeedSamples` every run has to measure anew.
- **During a run** the latest batches decide: the first one of a device does not count, then 3 to 5 are compared with those of the faster device, by the
  rule against noise of `EmbeddingCalibrator`. The first batches have at most 32 texts, so a slow device is not busy for long.
- **A device that is left out** gets a whole batch now and then, at most 5 % of the time. When it has become fast enough, it works again. A run that
  will take 10 minutes or more by the stored speeds also opens the devices that they leave out. In shorter runs a device stays out until its sample
  changes: after a new driver, delete the samples or compare the devices (`EmbeddingCalibrator`).
- **When the fast device is lost**, or a limit forbids it, the devices of the pool that were left out work at once. One that was not opened cannot take
  over: the run then ends with the error, as with one device, and the next one continues.
- **At the end** a batch waits for a faster device that finishes the rest earlier, and `RepeatLastBatches` is on. A batch waits longer than the 2 seconds
  of other schedulers: four times as long as the faster devices need for one. After that a slow device takes it, so a device that hangs does not
  stop a run.
- It compares speeds. That two devices of similar speed slow each other down, because they share memory or power, it does not see.

**A scheduler of your own** cannot damage an index: it only names devices. When it throws, or names a device that is unknown or busy, the free device
with the fewest batches gets the batch, and one `EmbeddingSchedulerIssue` per run and kind of mistake says so. `EmbeddingRoute.Hold` keeps a batch for a
busy device, for at most 2 seconds. The engine sets no time limit for the scheduler: `Route`, `Repeat` and `Completed` have to return at once.

`EmbeddingRouteRequest` says how much is left: `QueuedPassages` wait behind the batch, `RemainingPassages` have not been started, and `UnfinishedPassages` have no
result yet. The last two are null while the source may give more; an application that knows its total counts for itself.

**The last batches by a rule of your own.** With `RepeatLastBatches` the dispatcher asks `IEmbeddingScheduler.Repeat` when nothing waits, a device is free and a
batch runs on one device only. The request has these batches, with the time each has taken, and the speed of the devices. The answers:
`Automatic` (the default: the fastest free device repeats the oldest batch of a slower one), `On(batch, deviceId)`, `None`, and `NotBefore(time)` to be asked
again later. A wrong answer counts as `Automatic`. This one repeats a batch only when that saves a third of the time or more:

```csharp
public EmbeddingRepeat Repeat(EmbeddingRepeatRequest request)
{
    var speeds = request.Devices.ToDictionary(device => device.DeviceId, device => device.PassagesPerSecond / device.MaxConcurrentBatches);
    var free = request.Devices.Where(device => device.Running == 0 && device.PassagesPerSecond > 0).MaxBy(device => speeds[device.DeviceId]);
    for (var i = 0; free is not null && i < request.Batches.Count; i++)
    {
        var batch = request.Batches[i];
        var left = batch.Texts / speeds.GetValueOrDefault(batch.DeviceId) - batch.Elapsed.TotalSeconds;
        if (left > 1.5 * batch.Texts / speeds[free.DeviceId])
        {
            return EmbeddingRepeat.On(i, free.DeviceId);
        }
    }
    return EmbeddingRepeat.NotBefore(TimeSpan.FromMilliseconds(200));
}
```

**An executor of your own** finds out itself whether a text or the device is to blame, for example with a short text that is known to work. It returns
an error for the text and throws for the device. All devices of a pool must compute the same vectors; the pool checks that before it lists a device.

**The pool of `OnnxEmbeddingProvider`** has the devices of `OnnxEmbeddingOptions.Devices`, whatever `DeviceUse` says:

- They are opened one after the other in the order of the plan, and the run begins with the first one. Put a device that needs long to open at the end.
- Each device is checked as at every load. One that differs from the stored vectors or from the first device of the pool is left out;
  `DeviceVectorDecision.UseAndMark` lets it work only alone, and `QueriesOnly` never. Set `ProbeVectors`: without them only the devices of one pool are compared.
- The pool and the provider share the session of a device, so the weights are not loaded twice for queries during a run. After the run the devices stay
  for the next one, until `UnloadAfter`, `Unload` or `ChangeDevices`.
- A lost device leaves the pool, and its passages go to the others, whatever `DeviceLoss` says. With `UseNextDevice` the next run does not try it again
  before `Unload` or `ChangeDevices`; otherwise it does.
- When the budget forbids GPUs or NPUs during a run, those devices finish their batches and are closed; they come back when they are allowed. The pool looks once a
  second. While every device of the plan is forbidden, the processor stands in.
- `MemoryBudgetBytes` holds for all devices together, but not for the copies of the model. `SpeedSamples` gets one sample per device and run.

## Choosing a graphics adapter

An index such as `DirectMl(1)` is a place in the current order of the adapters. That order changes: with a restart, with a card that is
switched off, and for one program alone with the graphics setting of Windows ("power saving" puts the integrated GPU first). To store the choice
of a user, store the `Id` of a `GpuAdapter`:

```csharp
IReadOnlyList<GpuAdapter> adapters = ExecutionProviders.DirectMlAdapters();
string stored = adapters[0].Id;

// In a later run:
var options = new OnnxEmbeddingOptions { Devices = [ExecutionProviders.DirectMlAdapter(stored), ExecutionProviders.Cpu] };
GpuAdapter? current = ExecutionProviders.DirectMlAdapters().FirstOrDefault(adapter => adapter.Id == stored); // null: it is gone
```

An application that opens a DirectML device itself, for example to run a model with `VectorPooling`, needs the place DXGI has for the adapter:
`ExecutionProviders.DirectMlAdapterPlaces()` lists the same adapters, each with its `DxgiIndex`. Software adapters are not listed, but DXGI
counts them, so take the index from there and never from the position in a list. Read it again before every opening and do not store it.

`LlamaCppGpus.List()` and `LlamaCppModelOptions.GpuId` do the same for local chat models. The packages give a card the same id where the last
column of the second table says so. With `GpuFallback = NextGpu` a chat model may use another card than the chosen one.

`LlamaCppGpus.ListInstalled()` lists the cards **before any native library is loaded**: from Windows, or from `/sys/bus/pci` on Linux. The ids are those of
`List()`, so an application can show a stored choice, or find the card for an id of its own by vendor, device and PCI address, at its start. It
says what is built in, not what llama.cpp can use. On Linux it has neither names nor memory sizes, and on macOS it is empty.

`ExecutionProviders.VulkanOrMetalAdapters()` is the complementary check: without loading llama.cpp or ONNX Runtime's own library for either, it finds whether
Vulkan (Linux, through the system's own loader) or Metal (macOS, through its framework) can actually use a card, with its name and memory where
the API reports them. Always empty on Windows, where `DirectMlAdapters` already does this without a library.

| What happens | The id |
|---|---|
| restart, driver update, another name from the driver, another order, another card switched off | stays |
| two identical cards, each with a PCI address | differ; when one is removed, the other keeps its own |
| two identical cards without a PCI address | are numbered in the order of the system: they can change places, and when the first is removed, the second gets its id |
| the card moves to another slot, or new hardware or a firmware setting changes the numbers of the PCI buses | changes: the stored id is missing, the user chooses again |
| another card in the same slot | differs |

The id is `gpu-` and 20 hexadecimal digits of a SHA-256 hash of these values, and nothing else goes into it. In particular not the LUID, which
Windows assigns anew at every start.

| Value | DirectML | llama.cpp on Windows | llama.cpp on Linux | llama.cpp on macOS |
|---|---|---|---|---|
| vendor, model, board | DXGI | DXGI, by the PCI address | `/sys/bus/pci`, by the PCI address | not known |
| PCI address | graphics kernel of Windows | the backend, otherwise DXGI when exactly one card has that name | the backend | none |
| without all of them | does not happen | the name and a number; a new name from the driver changes the id | as on Windows | as on Windows |
| same id as DirectML | | yes, except in the last case | | |

**A missing card** is never replaced by another GPU. For embeddings the device is `Failed` with the error `GpuAdapterMissing` in
`OnnxEmbeddingProvider.Devices`, and the next device is tried; without one, loading fails with that code. A chat model runs on the processor, and
`Status.Warning` carries `GpuAdapterMissing`.

Measured speeds and hardware profiles are kept under the device id `directml:<id>`, so they stay with the card. Those kept under `directml:0` are
not carried over. CUDA devices of ONNX Runtime (`Cuda(index)`) have no stable id yet.

**Ids of the application.** An application that has stored ids in a format of its own keeps them. It names the device and picks the adapter:

```csharp
// storedId: "10de-2c59@0000:01:00.0", for example. The engine never reads it.
var device = ExecutionProviders.DirectMlAdapter(storedId, adapters =>
    adapters.FirstOrDefault(adapter => $"{adapter.VendorId:x4}-{adapter.DeviceId:x4}@{adapter.PciAddress}" == storedId));
```

The function is asked at every load, with the adapters that are there now. Null, or an adapter that is not in the list, means that the card is
missing, as above. When the function throws, the device is `Failed` and the next one is tried. Statuses, measured speeds and hardware
profiles name the device `directml:<storedId>`.

`GpuAdapter.AdapterLuid` (Windows) finds the same card in the list of another Windows API or of another runtime in the same process. Windows
assigns it anew at every start: never store it. `GpuAdapter.SharedMemoryBytes` is the memory of the computer the adapter may use besides its
own, which for an integrated GPU is most of it. llama.cpp's adapters have both values on Windows when the card was found in DXGI. For an
integrated GPU (`GpuAdapter.Kind`), llama.cpp itself reports all the memory it can use as if it were its own; the engine reports that as
`SharedMemoryBytes`, and as `MemoryBytes` only the part that is set aside for it (0 when the system does not say). Neither
is part of the id. Both take part in the equality of the record, so compare cards by `Id`.

The id is the same on every start of the machine. It contains no serial number, but it can recognise a machine: keep it local.

## Listing devices and choosing one for a model

Embeddings and chat name a graphics adapter the same way (`GpuAdapter.Id`), so one list and one choice serve both. `ContextIndex.Engine.Resources`
in `Abstractions` has them; each package that computes lists its own devices:

| List | Devices | Notes |
|---|---|---|
| `ExecutionProviders.ListComputeDevices()` (ONNX embeddings) | the processor; on Windows the adapters of DirectML; on Linux or macOS those of `VulkanOrMetalAdapters` | loads no library. CUDA, WebGPU and provider libraries are not listed: the application knows them from what it ships |
| `LlamaCppGpus.ListComputeDevices()` (local chat models) | the processor and the GPUs of the shipped llama.cpp backend (`vulkan`, `cuda`, `metal`) | loads the native library, as `LlamaCppGpus.List` does |

`ComputePlacements.Merge` makes one list: a card appears once, with the backends of both.

```csharp
IReadOnlyList<ComputeDevice> devices = ComputePlacements.Merge(ExecutionProviders.ListComputeDevices(), LlamaCppGpus.ListComputeDevices());
ChatModelMemory needed = manifest.EstimateChatMemory(contextTokens: 8192)!;     // null: not a chat model
ComputePlacement placement = ComputePlacements.Place(devices, needed.TotalBytes, limits, gpuMemory);
```

`Place` takes the estimate of a model (`ChatModelMemory.TotalBytes`, or `GpuMemoryCheck.RequiredBytes` of
`OnnxEmbeddingProvider.CheckGpuMemoryAsync`), the limits of the [resource budget](#resource-budget) and, when given,
[what resident models already take](#a-gpu-memory-budget-for-several-models). It returns the first GPU the whole model is known to fit on (discrete
ones first, integrated ones last), otherwise the processor, and for every device whether it fits and what is left. A GPU of unknown memory is not
chosen, and whether the processor has enough memory is not checked.

It is advice: nothing is loaded or reserved, and the loaders keep their own choice and fallbacks. To use it, set the device in the options:

- Chat: `GpuId = placement.Device.Gpu.Id` with `GpuLayers = LlamaCppModelOptions.AllGpuLayers`, or `GpuLayers = 0` for the processor. A chat model can
  also put only part of its layers on a GPU (limits in percent); `Place` does not look at that.
- Embeddings: `Devices = [ExecutionProviders.DirectMlAdapter(placement.Device.Id), ExecutionProviders.Cpu]`, or `[ExecutionProviders.Cpu]`.

## The DirectML library

A GPU on Windows (`DirectMl`, `DirectMlAdapter`) needs two libraries: the `onnxruntime.dll` of `Microsoft.ML.OnnxRuntime.DirectML` and
`DirectML.dll`. The NuGet package copies the second one only into an application that is built for one processor (`PlatformTarget` x64 or ARM64).
Any other application gets the one of Windows, and Windows 10 and early versions of Windows 11 have one that is too old. `DirectMlLibrary` says
which one it is and loads a newer one:

```csharp
DirectMlLibraryInfo found = DirectMlLibrary.Current();            // loads nothing
if (found.State is DirectMlLibraryState.Missing or DirectMlLibraryState.TooOld)
{
    // The application asks the user to accept the licence of Microsoft, downloads the package and knows its checksum beforehand.
    await using Stream package = File.OpenRead(downloadedPackage);     // Microsoft.AI.DirectML 1.15.4
    string library = await DirectMlLibrary.ExtractAsync(package, knownSha512, targetFolder, ct);
    DirectMlLibrary.Load(library);                                     // once per start, before the first session on a GPU
}
```

| `State` | Meaning |
|---|---|
| `Usable` | a version 1.x or 2.x that is 1.14.0 or newer |
| `TooOld` | older, or the file does not say a version 1.x or 2.x (none, or another number such as that of Windows). A DirectML device fails with `EmbeddingDirectMlTooOld`, and the next device is tried |
| `Missing` | none was found |
| `NotSupported` | not Windows |

**Which one is used?** ONNX Runtime 1.24.4 takes the first of these, and `Current` looks in the same order:

1. the `DirectML.dll` beside its own `onnxruntime.dll`, also when another one is loaded. Then `Load` with another path throws an
   `InvalidOperationException`: replace the file of the application instead;
2. a `DirectML.dll` that is loaded already: the one from `Load`, or that of another part of the program;
3. what Windows finds: beside the program, then in its system folder.

`Load` never replaces a loaded library. When another one is in use, it fails with `EmbeddingDirectMlInUse`, and the application has to restart. It
refuses a library that is too old before it is loaded. After `EmbeddingDirectMlTooOld` no restart is needed: the old library was not loaded, so load
a newer one and call `ChangeDevices`, or load the model again.

**`ExtractAsync`** compares the SHA-512 first (Base64, as NuGet states it, or hexadecimal). Then it writes two files: the library for the
processor of the process and the licence (`DirectML-LICENSE.txt`). Names in the package are not used as paths, and sizes are limited. A library with the
same content stays, so it can be called at every start. Use a folder that only the application can write to: `Load` runs what lies there with all
rights of the process, and does not compare the checksum again.

**Tested** on Windows 10 (19045) with an Intel HD Graphics 530, ONNX Runtime 1.24.4 and `multilingual-e5-small`, one process per version:

| `DirectML.dll` | Result |
|---|---|
| 1.0.2007 (that of this Windows), 1.12.1, 1.13.1 | the device fails at the load of the model, before it computes a vector |
| 1.14.0, 1.15.4 | works. The float32 file gives the vectors of the processor (1.14.0: cosine above 0.99999); the int8 file does not fit (0.9966) and is refused by the device check, as before |

The minimum belongs to this version of ONNX Runtime. A model with fewer kinds of operators can work with an older library, but the engine refuses it all the same.

## Provider libraries

ONNX Runtime 1.24.4 and newer can load further providers from a library of their own
([documentation](https://onnxruntime.ai/docs/execution-providers/plugin-ep-libraries/usage.html)). NPU providers of the vendors and WebGPU come this
way. **The application brings the library, its settings and its licence**: the package contains none, downloads none and has no tested values for any
NPU. The device is data, an `OnnxProviderTarget`:

```csharp
// The names and options are those of the documentation of the vendor. They are an example, not a recommendation.
var npu = new OnnxProviderTarget("npu:0", "QNNExecutionProvider")
{
    Kind = EmbeddingDeviceKind.Npu,
    LibraryPath = libraryPath,                                           // a full path
    ProviderOptions = new Dictionary<string, string> { ["backend_type"] = "htp" },
};
if (OnnxProviderLibraries.CheckTelemetry(libraryPath) == EmbeddingLibraryTelemetry.NotSwitchedOff)
{
    // Tell the user, or leave the library out. Nothing has been loaded yet.
}
var options = new OnnxEmbeddingOptions { Devices = [ExecutionProviders.Provider(npu), ExecutionProviders.Cpu] };
```

| Member | Job |
|---|---|
| `ExecutionProviders.Provider(target, pick)` | the device for a provider or a session. It loads the library when a model is loaded on it for the first time |
| `OnnxProviderLibraries.Register(name, path)` | loads a library earlier, for example to show its devices |
| `OnnxProviderLibraries.Devices()` | the devices of all providers: provider, kind, vendor, model, name and what the vendor says about them |
| `OnnxProviderLibraries.CheckTelemetry(path)` | what the file says about telemetry of its own; loads nothing |

- **Only by full path**, so nothing comes from the working directory. The library runs with all rights of the process: keep it where only the
  application can write.
- **Once per process, and never unloaded.** The same name and path again does nothing, and one file with two names is loaded once. Another path under a
  used name fails: restart the application to change a library.
- **No guess between two devices.** Exactly one device has to fit `ProviderName`, `Kind`, `VendorId` and `HardwareId`. With several, `pick` gets them
  and returns one; without it the device fails with `EmbeddingDeviceUnavailable` (`ambiguous`), and with `missing` when none fits.
- **`Kind`** also decides which limit of the [resource budget](#resource-budget) applies. Without a kind, the device counts as a GPU.
- **Defaults are the safe ones**: one text per inference, one inference at a time, one session. `UsesBatches` and `AllowsConcurrentRuns` allow more.
- **`PreparedModelsFolder`** loads only a model that was [prepared](#preparing-a-model-for-an-npu) for the device.
- **`Shapes`** names the only input sizes of the device, as many NPUs need ("Fixed input sizes" under "Search by meaning"). Set `UsesBatches` with it:
  otherwise each inference has one text, and the other places of the shape are computed for nothing.
- **Without `LibraryPath`** the provider is one the application has registered, or a part of ONNX Runtime, for example `CoreML`.
- Options are passed on unread and appear in no message, event or `ToString()`.
- `EmbeddingProviderLibraryFailed` has a reason: `missing` (no such file), `name` (the name belongs to another file) or `load` (ONNX Runtime did not
  accept it; the inner exception says why and can contain the path).
- Like every device, it has to give the vectors of the index, or it is refused ("Search by meaning").

**Telemetry of a library.** A provider library can have telemetry of its own, which `OrtEnv.DisableTelemetryEvents` does not reach. Before it loads one, the
package sets `ORT_DISABLE_TELEMETRY` and, on Windows, `ORT_RUNNING_UNIT_TESTS` for the process. Whether the library reads them is looked up in its
file, and `OnnxEmbeddingProvider` publishes the result as `EmbeddingLibraryChecked` before it loads the library and opens a session. Before an
`OnnxEmbeddingSession` or `Register`, call `CheckTelemetry` yourself: they have no event sink.

| `EmbeddingLibraryTelemetry` | Meaning |
|---|---|
| `NotFound` | no sign of telemetry that the engine knows. Not a proof |
| `SwitchedOff` | the file has telemetry and reads the switches |
| `NotSwitchedOff` | the file has signs of telemetry and reads no switch the engine knows. The engine reports it and does not refuse the library: that is a decision of the application |

What was found:

| Library | Telemetry | Result |
|---|---|---|
| WebGPU, `Microsoft.ML.OnnxRuntime.EP.WebGpu` 0.6.0, Windows and Linux files | uploads to a Microsoft server over HTTPS; on Windows also events for the event tracing. It reads both variables | `SwitchedOff` |
| QNN on Windows, from the source of ONNX Runtime 1.32.0; the file was not examined | registers a provider of its own for the event tracing and reads neither variable | `NotSwitchedOff` expected |
| other providers | not examined | call `CheckTelemetry` |

The check reads one file. It does not see libraries that this one loads in turn, compressed code, or a library that another part of the process has loaded
before the switches were set.

**Tested** by hand on Windows 10 (19045) with an Intel HD Graphics 530, WebGPU 0.6.0 and ONNX Runtime 1.24.4 and 1.32.0, with one very small model: the
library loads, its device is listed with the `AdapterLuid` of DXGI, every operator runs on the GPU, and the vectors are those of the processor. The process
had no network connection four seconds after the load; its traffic was not recorded. The library writes a line to the console of the program, which the
engine cannot stop. **No NPU and no other provider library has been tested.** The automatic tests use made-up libraries only.

### Preparing a model for an NPU

An NPU runs a graph that was compiled for it. That can take minutes and much memory, and the compiler of a vendor can end its process. So
`OnnxModelPreparation` does it before the model is used, in a helper process, and tries the result out. The application decides when; the engine
never starts it by itself.

```csharp
var target = npu with { Shapes = EmbeddingInputShapes.For(model.MaxInputTokens), UsesBatches = true };
using ModelFolderLease folder = await source.OpenModelAsync(model.Id, ct) ?? throw new FileNotFoundException(model.Id);

// Reads and compares files: not on the thread of a window.
ModelPreparation? prepared = await Task.Run(() => OnnxModelPreparation.Find(model, folder, target, cacheFolder));
prepared ??= await OnnxModelPreparation.RunAsync(model, folder, target, new ModelPreparationOptions(cacheFolder), progress, ct);

if (prepared.State == ModelPreparationState.Ready)
{
    devices.Add(ExecutionProviders.Provider(target with { PreparedModelsFolder = cacheFolder }));
}
```

**`PreparedModelsFolder` is the switch.** A device with it loads only a prepared model and otherwise fails with `EmbeddingDeviceNotPrepared`; then the
next device is tried. Without it everything is as before: the provider gets the model as it is and may compile it in your process, at every load.

| Result | Meaning | Kept |
|---|---|---|
| `Ready` | every shape was compiled, loaded again and gives the vectors of the processor | yes |
| `Unsuitable` | the model does not fit the device; the reason is in `Problem`. Trying again gives the same | yes |
| `Failed` | it could not be found out: the device or the library is missing, or the helper crashed or took too long | no; an older result stays |

`PreparedShape` has the values of each shape: the time to compile, the time of a full batch, the smallest cosine to the processor, and the part of the
computing time that the provider itself had. The last one matters: a provider can leave most operators to the processor without an error.

| Reason of `EmbeddingPreparationFailed` | Meaning |
|---|---|
| `start` | the helper did not start |
| `crash`, `time`, `answer` | the helper ended without an answer, needed longer than `Timeout` (60 minutes), or its result is damaged |
| `input` | an input cannot have a fixed size, for example the key/value cache of a model that generates text |
| `not-compiled` | the provider compiled nothing. It would do so at every load, or needs no preparation at all, as WebGPU |
| `vectors` | the cosine is below `MinCosine` (0.99). Lower it only when your `IDeviceVectorPolicy` accepts such a device |
| `provider-share` | the provider had less than `MinProviderShare` (0.5) of the computing time |
| `shapes` | a text gets another vector in another shape (cosine below 0.999); every load would refuse that |

The vectors are compared with the short test texts of the engine. Texts the tokenizer cannot encode are left out; when none is left, the result is
`Failed` with `EmbeddingProbeTextsFailed`.

- **The cache folder belongs to the application**, outside the models folder. A compiled model is code that the device runs: only the application may
  be able to write there. The checksums of all its files are compared before each load. A changed file gives `EmbeddingDeviceNotPrepared` with
  the reason `changed`; the others are `missing` and `unsuitable`.
- **When to prepare again.** A result belongs to the bytes of the model and its weights, the provider library, the version of ONNX Runtime, the options
  and the shapes. When one of them changes, nothing is found. A new driver, or a new version of a file that the library loads in turn, is not
  noticed; the device check at each load still compares the vectors. Results for older versions stay in the folder: delete them when no model is
  loaded, or delete the whole folder.
- **A provider with a cache of its own** (for example `ModelCacheDirectory` of CoreML) does not write a file of ONNX Runtime. Name its option in
  `OnnxProviderTarget.CacheFolderOption`: it then gets a folder per model and shape. A provider that changes its files at every load cannot be used.
- **The helper** is this package, started with the .NET host of the app. A self-contained or single-file app has none: set
  `Helper = OnnxHelperCommand.ThisApplication` and call `OnnxHelper.RunIfRequested(args)` first in `Main`, and return when it is true. Without the call, a
  second instance of the app starts. An app that uses the PDF helper too calls both. A Velopack app makes these calls before
  `VelopackApp.Build().Run()`, whose startup code can restart the app to apply an update.
- The helper gets data only, no code of the application. So the target must name one device alone: a `pick` function does not reach the helper, and
  neither does a library that only the application has registered (set `LibraryPath`).
- An `IModelGraphSource` works with a prepared device when it returns a file. Prepare that file: call `RunAsync` with a definition whose `ModelFile`
  names it. A graph in memory cannot be prepared.
- Each shape needs its own copy of the compiled model on the disk.

**No NPU has been tested.** The automatic tests use the processor in place of the NPU, and a made-up helper for crashes, hangs and damaged results.

## Models of your own

`OnnxEmbeddingModels` has seven definitions. For any other embedding model in ONNX form, `EmbeddingModelReader` reads the definition from the files of the model:
vector length, pooling, prefixes, token limit and weight files. Repositories in the layout of Sentence Transformers say most of it in small JSON files.

```csharp
EmbeddingModelReading reading = await EmbeddingModelReader.ReadAsync(
    folder, modelId: "my-model", revision: commit, new EmbeddingModelReaderOptions { MaxInputTokens = 1024 }, ct);
foreach (EmbeddingModelFinding finding in reading.Findings.Where(finding => finding.Level != EmbeddingFindingLevel.Read))
{
    Show(finding.Aspect, finding.Level, finding.Value);      // before the user builds an index
}
if (reading.Model is { } model)                              // null: it cannot work, and a finding says why
{
    await File.WriteAllTextAsync(definitionFile, model.ToJson(), ct);
}
// Later, and at every start:
var stored = OnnxEmbeddingModel.Parse(await File.ReadAllBytesAsync(definitionFile, ct));
```

| Level | Meaning |
|---|---|
| `Read` | the files or your options say it |
| `Assumed` | the files do not say it, and the usual value was taken: mean pooling, 512 tokens, no prefixes, vectors of length 1. Or the tokenizer has a small step that the engine leaves out. **The model is usable, but its results can be poor without any error.** Show it. An application can be stricter and refuse such a model |
| `Blocked` | `Model` is null. Reasons: an input the engine does not feed, no usable output, an operator outside ONNX and ONNX Runtime, a tokenizer or pooling the engine does not have, a layer after the pooling that is not in the graph, a weight file outside the folder, no known vector length |

**Example of an assumption.** `intfloat/multilingual-e5-small` needs `query: ` and `passage: `, but only its description says so. The finding is `Prefixes`, `Assumed`;
set `QueryPrefix` and `PassagePrefix`. A value in the options always wins over the files.

**Which files.** The graph and `tokenizer.json` are needed. `config.json`, `modules.json`, `sentence_bert_config.json`, `config_sentence_transformers.json`,
`tokenizer_config.json` and the `config.json` of the pooling (`1_Pooling/`) are read where they exist. All lie in the folder as in the repository,
except the graph and its weights, which repositories often keep in `onnx/`: put them beside `tokenizer.json`. A graph with its weights in other files is small, so an
application can fetch it with the settings first, read it, and then download what `WeightFiles` lists. The reader does not check that these files exist.

**Before any download.** A graph with its weights inline in one file is not small, so fetching it first to decide whether it is worth downloading at all costs the
download it is meant to avoid. `PartialOnnxGraph.Read(head, tail, length)` reads only the declared inputs and outputs, from the first and last bytes of the file
(a couple of byte-range requests, not the whole file): the weights between them, however large, are never fetched or read, only skipped over by the length they
declare. `PartialOnnxGraph.Complete` says whether the whole graph was actually reached this way; false does not mean `Inputs` or `Outputs` are wrong, only that a
declaration between `head` and `tail` could still add to either. This is not `EmbeddingModelReader`: it says nothing about pooling, prefixes or the vector space,
only what the graph itself declares, for an application that wants to show or filter models before downloading them.

**Store the definition.** It decides about `VectorSpace.Id`. A later version of the reader may read a file better, and that must not turn an index into one of
another space. Keep `ToJson()` as long as the index. `Parse` takes only what `ToJson` has written: an unknown or missing value is an error
(`EmbeddingModelInvalid`, reason `definition`), never a default.

**Two files of one repository**, for example `model_int8.onnx` and `model_fp16.onnx`, have the same revision but other vectors. The reader sets `SpaceVariant` to the name of the
file without its ending, except for `model.onnx`. An installer that renames the file to `model.onnx` hides the difference: set `SpaceVariant` yourself then.

**Weight files.** The files in `OnnxEmbeddingModel.WeightFiles` must exist before a load (`EmbeddingModelMissing`), and where the source compares checksums, theirs must have been
compared, too (`EmbeddingModelInvalid`). List them in the record of your installer. An empty list is not checked, so definitions from before this version, and the built-in ones, work
as they did.

**Files of strangers.** Everything is read as data. No code of a repository is run, the graph is not loaded, its weights are skipped, and nothing is downloaded.

| Input | Limit |
|---|---|
| graph | 2 GB, 10 million fields, 16 graphs in graphs, 1 KB per name. A damaged one fails with `EmbeddingModelInvalid`, reason `model` |
| names of weight files and of the folders in `modules.json` | plain names of ASCII letters, digits, `.`, `-`, `_`; no path, no name of a Windows device |
| `EPContext` operators | blocked: they load a compiled model from a path in the graph |
| JSON files | 1 MB each; `tokenizer_config.json` 8 MB; `tokenizer.json` 64 MB, 2 million entries and 100,000 added tokens |
| `EmbeddingModelFinding.Value` | about 200 characters on one line. It is still text of a stranger: show it as text, not as HTML |

A `tokenizer.json` can contain regular expressions; each one is stopped after 5 seconds on one text.

**Try it.** The reader says what the files claim. Whether the model works is shown by `OnnxEmbeddingSession.OpenAsync` and `ComputeProbes`; do that before you offer the model.
Compare a few searches as well: a wrong pooling or a missing prefix gives no error. Only seven models are tested with the engine.

**Limits.** Sentence Transformers can also pool by maximum, by weights or without the prefix; such a model needs a graph with its own `sentence_embedding`. Shorter
vectors (Matryoshka) are not read: set `ShorterDimensions` yourself when the model was trained for them.
A model that is made for the dot product gets vectors of length 1, because the stores compare by cosine; the finding is `Normalization`, `Assumed`.

## WebGPU

`ExecutionProviders.WebGpu` uses a GPU through the WebGPU provider of ONNX Runtime: on Linux without CUDA, and as a second way on Windows and macOS. The
application adds the package `Microsoft.ML.OnnxRuntime.EP.WebGpu` and passes the full path of its library; everything under
[Provider libraries](#provider-libraries) applies to it too, also the telemetry. On Linux the library needs the Vulkan loader of the system.

```csharp
var webGpu = ExecutionProviders.WebGpu(libraryPath);
var options = new OnnxEmbeddingOptions { Devices = [webGpu, ExecutionProviders.Cpu] };
```

**Which card?** The provider takes a kind of card (`WebGpuOptions.Power`), not an id. The device works only when the kind says which card it is; it never
computes on another one, because measured speeds and a stored choice would then belong to the wrong card:

| GPUs of the computer | Result |
|---|---|
| one | this one, whatever `Power` says |
| several, exactly one of the wanted kind | `HighPerformance` (default): the discrete one. `LowPower`: the integrated one |
| several of the wanted kind, or one whose kind ONNX Runtime does not know | `EmbeddingDeviceUnavailable` (`ambiguous`), and the next device is tried |
| none | `EmbeddingDeviceUnavailable` (`missing`) |

- `WebGpuOptions.Pick` gets the cards and returns one, for an application that has stored which card it wants. The kind of that card counts then, not
  `Power`. It cannot make a difference between two cards of one kind.
- ONNX Runtime for Linux only knows the kind of NVIDIA cards. So a computer with an NVIDIA card and an integrated GPU of another vendor is `ambiguous` there.
  An application that knows better can use `ExecutionProviders.Provider` with the provider name `WebGpuExecutionProvider` and the options of the provider
  (`powerPreference`), and answers for the choice itself.
- Give the two cards of a computer different names (`WebGpuOptions.DeviceId`).
- **One card per process.** The provider has one device for all sessions. While a session is open on one card, a session for the other one fails.
- **Sessions take turns.** With most versions of ONNX Runtime before 1.31, the provider leaves it to its caller that two sessions do not use the GPU at the
  same time. The engine does that for all its sessions on WebGPU in the process: opening, inferences and closing. So the device has one session, and
  `BatchesPerDevice` or more `ParallelBatches` bring nothing. Not covered are sessions that the application
  creates itself, and a device class of the application around this one; `ExecutionProviders.WithTuning` keeps the turns.
- A model with 16-bit numbers can need another graph on this provider: "A graph per device" in [Search by meaning](#search-by-meaning). The engine
  brings none. The device check refuses a device whose vectors do not fit.
- **Not every GPU computes with 16-bit numbers.** On one that does not, a model with 16-bit weights fails the device check, and the next device is used.
  Take the model with 32-bit weights for such a GPU.

**Tested** by hand on Windows 10 (19045) with an Intel HD Graphics 530, WebGPU 0.6.0 and ONNX Runtime 1.24.4 and 1.32.0, with multilingual-e5-small: with
32-bit weights the vectors are those of the processor (smallest cosine 1.000000 over 24 texts, alone and in one batch), from the file and from memory, also
with three sessions at the same time. It was not faster than the processor there (Core i5-6500; 24 texts of up to 64 tokens in about 1.1 to 1.4 seconds, against 0.9).
With 16-bit weights this GPU cannot run the model, and `[webGpu, ExecutionProviders.Cpu]` used the processor. Not tested: a computer with two GPUs (the
choice of the card is tested with made-up lists), GPUs that compute with 16-bit numbers, and real GPUs on Linux and macOS.

## Resource budget

`IResourceBudget` (`ContextIndex.Engine.Resources`, in `Abstractions`) tells the engine how much of the computer a kind of work
(`WorkKind.Indexing`, `Embedding`, `Chat`) may use, that it is background work, and when it has to wait, for example while the computer runs on
battery or the user is working. The engine never reads the battery or the user's activity: the host does, and pauses and resumes the work.
`ResourceBudget` is a budget the host sets (`SetLimits`, `Pause`, `Resume`); without one, `UnlimitedResourceBudget` changes nothing. Design and
measurements: [proposals/RESOURCE-BUDGET.md](proposals/RESOURCE-BUDGET.md).

```csharp
var budget = new ResourceBudget();
var provider = new OnnxEmbeddingProvider(model, source, new OnnxEmbeddingOptions { Budget = budget });
await using var engine = await EngineBuilder.Create().UseStore(store).UseEmbeddings(provider).UseResourceBudget(budget).OpenAsync();

budget.Pause(WorkKind.Indexing);                 // on battery
budget.Pause(WorkKind.Embedding);
budget.SetLimits(WorkKind.Embedding, new ResourceLimits { MaxThreads = 2, AllowGpu = false, Background = true });
```

| Who | Pause | `MaxThreads` | `MaxMemoryBytes` | `AllowGpu`, `AllowNpu` = false | `Background` |
|---|---|---|---|---|---|
| `IndexPipeline` and rebuilds (`IndexPipelineOptions.Budget`, `EngineBuilder.UseResourceBudget`) | before every source and every document; the documents read so far are committed first | met already: one document at a time | a batch is written when its passages hold this many bytes (default 8,000,000) | uses neither | no change |
| `CollectionEmbedder` (`CollectionEmbedderOptions.Budget`; the engine passes its own) | before every page; with a scheduler as `EmbeddingDispatcher`, and before the pool is opened | met already: one call at a time; with a scheduler as `EmbeddingDispatcher` | the provider's | the provider's | the provider's |
| `EmbeddingDispatcher` (`EmbeddingDispatcherOptions.Budget`) | before every batch; the running ones go on | at most this many batches at the same time, on all devices together | the pool's | the pool's: it closes the devices of that kind | the pool's |
| `OnnxEmbeddingProvider` (`OnnxEmbeddingOptions.Budget`) | before every inference of passages; queries never wait | a call runs at most this many inferences at the same time, a pool on all its devices together | the estimated working memory stays within it too | the devices of that kind are left out; without another one the processor works. The model is loaded again at the next call when its devices change | passages at a thread priority below normal |
| `LlamaCppChatModel` (`LlamaCppModelOptions.Budget`) | before an answer, before a load and before every token | at most this many threads for an answer | no effect | the model runs on the processor; it uses no NPU | no effect |

**A part of the time.** `MaxGpuTimePercent` and `MaxCpuTimePercent` limit how long a device computes for a local chat model, and for the
passages of `OnnxEmbeddingProvider` (`WorkKind.Embedding`; queries are not limited). `GpuLimit.MaxTimePercent` gives one GPU its own share.
For a chat model:

```csharp
budget.SetLimits(WorkKind.Chat, new ResourceLimits { MaxGpuTimePercent = 30 });   // the GPU rests for 70 percent of the time
```

- `LlamaCppChatModel` measures every token and lets the device rest before the next one, and between the parts of a long prompt. Answers take longer, their text is the same.
- Answers at the same time take turns, token by token, and share the limit; so do all models with the same budget object.
- They count beside the limits of the memory and `MaxThreads`. `MaxGpuTimePercent` counts while layers of the model run on the GPU, `MaxCpuTimePercent` while the processor
  computes layers; when both do, the lower one counts for both.
- A changed limit counts from the next token, without loading the model again. `Status.MaxGpuTimePercent` and `Status.MaxCpuTimePercent` are the limits that count now for the
  loaded model, null for none.
- **`MaxCpuTimePercent` needs threads that sleep while they rest.** On Windows the engine asks for them when the limit is already set as the first model is opened. An application
  whose user can set it later calls `Environment.SetEnvironmentVariable("OMP_WAIT_POLICY", "PASSIVE")` before it uses the package for the first time; on Linux the variable must
  be there when the process starts. The model is then slower also without a limit.
- The `ONNX` embedding provider keeps the same two limits for passage embeddings, with its own share of a device's time, separate from a chat model's
  share even on the same device. What they cannot do: [LIMITS.md](LIMITS.md), "Computing time of a chat model and of passage embeddings".

**One GPU, or a part of it.** Three limits are for GPUs, with the ids of `GpuAdapter.Id` ([Choosing a graphics adapter](#choosing-a-graphics-adapter)):

```csharp
var gpus = LlamaCppGpus.List();
budget.SetLimits(WorkKind.Chat, new ResourceLimits { GpuLimits = [new GpuLimit(gpus[1].Id, 70)] });   // at most 70 percent of this GPU
budget.SetLimits(WorkKind.Embedding, new ResourceLimits { GpuId = gpus[0].Id });                       // work on this one
```

| Limit | `LlamaCppChatModel` | `OnnxEmbeddingProvider` |
|---|---|---|
| `GpuId` | the model uses this GPU, before `LlamaCppModelOptions.GpuId` and `GpuIndex`. When it is missing, as with the option: `GpuAdapterMissing` | the GPUs with another id are left out |
| `GpuLimits`, or `MaxGpuMemoryPercent` for all others: 0 | this GPU is not used. When the application chose it, the model runs on the processor, or on the next GPU with `GpuFallback = NextGpu` | this GPU is left out |
| the same, 1 to 99 | only as many layers go to the GPU as fit into this share of its memory; the processor computes the others | the estimated working memory of the inferences stays within the share, when the memory of the GPU is known. The weights are not counted |

- The percentage is a share of **all the memory** of the GPU, for this model alone. It says nothing about the computing time (`MaxGpuTimePercent`), and memory that other
  programs use is not subtracted. For an integrated GPU it is a share of its own part and its part of the computer's memory together
  (`ChatMemoryRules.MemoryOf`).
- `LlamaCppChatModel` reads the size of every layer from the GGUF file and estimates the contexts of `MaxParallelGenerations` answers with the whole
  context window. When fewer layers fit than `GpuLayers` asks for, `Status.Warning` has `ChatGpuLimited` and `Status.GpuLayers` the number. When
  the memory of the GPU or the sizes are not known, the GPU is not used. What the estimate leaves out: [LIMITS.md](LIMITS.md), "Share of a GPU".
- A changed limit counts from the next answer. The model is loaded again only when its GPU or its number of layers changes, and not while another
  answer uses it. To free the memory at once, call `UnloadAsync`.
- A device for embeddings needs an id: `ExecutionProviders.DirectMlAdapter(id)` has one, a device of your own says it with `EmbeddingDeviceInfo.GpuId`.
  Without an id (`DirectMl(0)`, `Cuda(0)`, `WebGpu`) only `AllowGpu` and `MaxGpuMemoryPercent` reach it.

**GPU or NPU?** Without a value, `AllowNpu` follows `AllowGpu`. `new ResourceLimits { AllowGpu = false, AllowNpu = true }` leaves the GPU to other
programs while an NPU goes on. The kind of a device comes from `IExecutionProviderModule.Info` (`EmbeddingDeviceInfo`). A device of your own that
does not have the member counts as a GPU, unless its id is `cpu`. `EmbeddingDeviceKind.Remote` counts as a GPU too. The other values of the
record are for your own settings page; the engine does not decide by them.

The limits are read at the start of every source and every call, so a change counts from the next one; those of the computing time before every token. A paused index run stays `Running` in
the journal and keeps its write lease. Cancelling it while it waits ends it `Cancelled`, and the next run goes on after the committed
documents.

## A GPU memory budget for several models

Several chat models and an embedding model can be in the memory of one GPU at the same time. Give them one `GpuMemoryBudget`
(`LlamaCppModelOptions.GpuMemory`, `OnnxEmbeddingOptions.GpuMemory`), and ask it before another one is loaded:

```csharp
var gpuMemory = new GpuMemoryBudget();
gpuMemory.SetMaxPercent(gpu.Id, 80);                 // or SetMaxBytes; with both, the smaller one counts

GpuMemoryCheck? check = await model.CheckGpuMemoryAsync(cancellationToken); // the chat model, opened with GpuMemory = gpuMemory
if (check?.Fits == false)
{
    // Unload another model first, or take a smaller one. The engine does neither by itself.
}

GpuMemoryUsage usage = gpuMemory.GetUsage(gpu);      // EstimatedBytes, AvailableBytes, Models
```

- **It only counts.** No load is refused and nothing is unloaded. It is separate from `GpuLimit.MaxMemoryPercent`, which decides how many layers one
  model puts on a GPU.
- **The numbers are estimates.** A chat model counts the weights of its layers on the GPU, the contexts of all its answers, the projector and about
  300 MiB for the driver for each model; this is rather too high (see [MEASUREMENTS.md](MEASUREMENTS.md#share-of-a-gpu)). An embedding session
  counts the size of the model files for each of its shapes and the working memory of one batch of the longest texts, at most
  `MemoryBudgetBytes`; this was not measured on a GPU. Other programs are not counted.
- **Before a download**, `ModelManifest.EstimateChatMemory` (`ContextIndex.Engine.Models`) gives a number for `GpuMemoryBudget.Check`.
- **Not counted:** the processor and NPUs, a graphics processor llama.cpp does not describe, and embedding devices without a `GpuAdapter.Id`.
  The memory of a DirectML adapter is known after its first session: until then `CheckGpuMemoryAsync` of the provider answers a budget in percent with
  `Fits` null. A budget in bytes works at once.
- A model the application runs itself is counted with `GpuMemoryBudget.Reserve`.
- To have chat models loaded and unloaded within the budget, give it to a [pool](#several-local-chat-models-at-once).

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

**Pictures** (`ImageAttachmentAnalyzer`). PNG, JPEG, GIF, WebP and BMP: only the header is read, for the format, the width, the height and
the size of the file. Pixel data is never decoded and there is no text recognition. The format comes from the content, not from the name: a
JPEG named `photo.png` is a JPEG, a text named `notes.png` is refused. A host that attaches pictures to a question calls `Read` on a seekable
stream and gets an `ImageHeaderResult`: `Image` (`ImageInfo` with `Format`, `Width`, `Height`, `ByteSize` and `MediaType`) or `Problem`, an
`EngineMessage`. No exception for a bad picture; a failure of the stream itself stays an `IOException`.

```csharp
var images = new ImageAttachmentAnalyzer();
await using var file = File.OpenRead(path);
var result = images.Read(file);
if (result.IsReadable)
{
    Console.WriteLine($"{result.Image.MediaType} {result.Image.Width} x {result.Image.Height}");
}
else
{
    Console.WriteLine(result.Problem.Code); // for example DocumentDamaged, with Format "png"
}
```

`DocumentAnalyzers.Default` does not contain it, so the engine still refuses pictures as `DocumentFormatUnsupported`. With
`DocumentAnalyzerOptions.ReadImages`, `DocumentAnalyzers.Create` adds it for the kind `image` (the kind of `.png`, `.jpg`, `.jpeg`, `.gif`,
`.webp` and `.bmp` files): a picture is then indexed as one line such as `PNG image, 640 x 480 pixels`.

| Problem | Code |
|---|---|
| empty file, cut or damaged header, a width or height of 0 | `DocumentDamaged` with `Format` (`image` for an empty file, else `png`, `jpeg`, `gif`, `webp` or `bmp`) |
| another format (TIFF, HEIC, SVG, text, a RIFF file that is no WebP) | `DocumentFormatUnsupported` |
| `MaxImageBytes` (64 MiB), checked before anything is read | `DocumentTooLarge` with `LimitBytes` |
| `MaxImageHeaderBytes` (4 MiB): how far into the file the dimensions may lie; no byte past it is read | `DocumentTooComplex`, `Limit` `MaxImageHeaderBytes` |
| `MaxImageDimension` (32,768 pixels of width or height) | `DocumentTooComplex`, `Limit` `MaxImageDimension` |
| `MaxImagePixels` (16,384 x 16,384) | `DocumentTooComplex`, `Limit` `MaxImagePixels` |

PNG, GIF, WebP and BMP have their dimensions in the first 30 bytes; the reader reads 32. A JPEG's frame header follows its metadata segments
(Exif, ICC profiles, XMP): the reader reads the four bytes at the start of each segment and seeks over the rest. Measured with 50 MiB files
(`ImageAttachmentAnalyzerTests`): a PNG costs 32 bytes of reading; a JPEG whose frame header lies behind 800 segments of 64 KiB costs
3,245 bytes in 803 reads. Either way about 4 KiB is allocated (the buffer of the `FileStream`), whatever the size of the file.

## PDF

```csharp
EngineBuilder.Create().UseStore(store).AddAnalyzers(DocumentAnalyzers.Default).AddAnalyzers(PdfAnalyzers.Create())
```

A hostile PDF file can end the process that reads it, and no .NET code can catch that. `ContextIndex.Engine.Analyzers.Pdf` therefore starts a
helper process for each file (or for up to `MaxDocumentsPerHelper` files, one after the other) and receives the text of each. The app never loads PdfPig. An app without PDF does not need the
package; the engine does not reference it.

| App | Helper process |
|---|---|
| runs on an installed .NET runtime | the assembly of the package, started with the `dotnet` host, runtime configuration and libraries of the app; nothing to set up |
| self-contained or single file | the app itself: `PdfAnalyzerOptions.Helper = PdfHelperCommand.ThisApplication`, and `PdfHelper.RunIfRequested(args)` first in `Main`. Without it `PdfAnalyzers.Create` throws `InvalidOperationException` |

A [Velopack](https://velopack.io) app calls `PdfHelper.RunIfRequested(args)` before `VelopackApp.Build().Run()`. The startup code of Velopack
applies a downloaded update and restarts the app unless it is told not to; a helper process must not get there. `RunIfRequested` throws
`InvalidOperationException` when Velopack has set its locator in the process (`VelopackLocator.IsCurrentSet`), whatever the arguments are, so
the wrong order shows at the first start of the app. In a helper process it also tells the analyzer, which refuses the document as
`DocumentReaderUnavailable` with that exception as the cause. When `Run()` itself restarts or ends the process, `RunIfRequested` is not reached
and cannot report it. CI tests the app as its own
helper published as a single file and packed with Velopack 1.2 (AppImage on linux-x64, app bundle on osx-arm64 and osx-x64, portable
folder on win-x64).

| Option | Default | Enforced by | Code |
|---|---|---|---|
| `MaxPdfBytes` | 256 MiB | the engine, before the helper starts | `DocumentTooLarge` |
| `MaxMemoryBytes` (the whole helper) | 1 GiB | the heap limit of .NET; a job object on Windows; a watchdog that looks every 50 ms | `DocumentTooComplex` |
| `MaxReadTime` | 1 minute | the app ends the helper | `DocumentTimeout` |
| `MaxPages` | 10 000 | the helper | `DocumentTooComplex` |
| `MaxTextCharacters` | 8 million | the helper; the app also limits the size of the answer | `DocumentTooComplex` |
| `MaxHelpers` | 2 at the same time | the app | none: documents wait |
| `MaxDocumentsPerHelper` | 1: a new helper for each document | the app ends the helper | none |

`MaxDocumentsPerHelper` is 1 so that no file can affect the reading of another. A higher value is an opt-in for speed: a new helper needs
about 450 ms for its first file and then a few milliseconds for each further short one, so 32 files a helper bring the time for a file of 2
pages from 451 ms to 17 ms (the whole curve is in the README of the package). Documents read by the same helper share its process, and a file
that took over the reader could see or change the text of later files. Never raise the value when the documents come from people who must not
affect each other, as in a server that indexes uploads.

The helper reads on a thread with a stack of 1.5 MiB on every system, so a file that PdfPig follows too deep ends the helper everywhere,
not only where the main thread has a small stack (Windows: 1.5 MiB, Linux and macOS: 8 MiB). A page tree of more than 1,024 levels is
refused before, with `DocumentTooComplex` (limit `PageTreeDepth`). So is a page that draws form XObjects more than 100 levels inside each
other, or forms that draw each other in a loop (limit `FormDepth`): before the helper reads a page, it runs only the `Do` operators of the
page with the code of PdfPig and counts the levels. A page whose resources have no form is not read twice.

A helper that crashes refuses its document with `DocumentReaderCrashed`. When the helper cannot be started at all, the code is
`DocumentReaderUnavailable`. In both cases the indexed version stays, as for every refused document. A helper ends after its documents or 5
minutes, after 30 seconds without one, when it fails, when the run is cancelled, and when the app ends. A new helper costs about 450 ms until
it has read its first short file, a warm one a few milliseconds for each (measured on a 20-core Windows x64 computer).

A page that cannot be read refuses the whole document. A file without a text layer is indexed without text; see
"Pages without a text layer" below. Lines with Arabic, Hebrew or
Persian text are put into reading order and presentation forms become plain letters. Where the file states the text of a letter, a ligature or a
word (`ActualText`, up to 64 characters with right-to-left letters), that text counts and not the Unicode values of the font. The cells of a
table row that is drawn from right to left are separated by spaces and read from right to left.

**Pages without a text layer.** A page that is a picture, such as a scan, needs text recognition (OCR), which the engine does not do. It is
reported when it shows an image and has no text, or fewer than 32 visible characters beside an image that covers at least half of the page.
Blank pages and pages of vector drawings are not reported. `StoredDocument.PagesWithoutTextLayer` lists the pages; a document of scans only has
no passages and is found by no search, so read the list from the documents (`ListDocumentsAsync`). `SearchHit.PagesWithoutTextLayer` carries
the list of the hit's document, and `SearchHit.PageLacksTextLayer` says that the passage's own page is one of them.

The tests hold a corpus of six pages (Arabic, Persian, Urdu; a table, mixed lines, vowel marks) printed by Microsoft Edge in eight fonts
(`tests/ContextIndex.Engine.Analyzers.Pdf.Tests/ArabicCorpus`). They count the words that are read right and in order and fail below a threshold
for each font. After a change of `corpus.txt`, print the stored files again: run the tests with `CONTEXTINDEX_PRINT_ARABIC_CORPUS=1` on Windows.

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

**Steps.** Files are collected in `.engine-staging/<id>`, checked against size and SHA-256, and `model.json` is written. Then one rename makes
the model visible as `<id>`. If a version is already installed, it is moved to `.replaced/<id>` first; when the process dies between these
two renames, the next start moves it back. `OpenAsync` removes everything else an interrupted installation left.

**Downloads** are kept in `.engine-downloads/<id>` until all files are complete. After a lost connection, a cancellation or a restart, the next
installation continues them. A partial download that was not continued for 7 days is removed (`PartialDownloadLifetime`).

**Several installations.** A lock file in `.locks` lets one installation per model work, also across processes. The others wait and then
find the model installed; cancel them to stop waiting.

**A folder that several applications share.** Set `ModelInstallerOptions.Application` to the name of your application, and load through
`OpenModelAsync`:

```csharp
var options = new ModelInstallerOptions { ModelsFolder = shared, Application = "My App", ConfirmReplaceAsync = AskUser };
var installer = await ModelInstaller.OpenAsync(options);
await using var provider = new OnnxEmbeddingProvider(model, installer);   // opens the model at every load
using (var lease = await installer.OpenModelAsync("my-chat-model", ct))   // any other runtime: hold it while the files are open
{
    // load from lease.Folder
}
```

| Guarantee | How |
|---|---|
| A file is loaded only with the right checksum | `OpenModelAsync` computes the checksums before every load. `ModelInstaller` compares with the catalog, for a model outside it with `model.json`; `FolderModelSource` with the record of your application (`IModelFileRecords`), or without one with `model.json` |
| A model does not change while it is loaded | the lease holds `.locks/use/<id>.lock`; an installation waits up to 30 seconds for it and then fails with `ModelInUse`. A resumable download is kept. On Windows the open files keep out every other program too, on Linux and macOS only this installer waits |
| Files of others are not deleted | files in the folder of a model that are neither in its `model.json` nor part of the new model, and the version another application installed, are replaced only after `ConfirmReplaceAsync` was given exactly these files. Without it, or if anything in the folder changed during the transfer, the installation fails with `ModelFolderHasOtherFiles` |
| Whose model it is stays known | `model.json` names the application that installed it. A repair keeps the name; files that were found complete are used and stay those of others |
| A process that dies blocks nobody | the operating system frees its locks; the next start removes or continues what it left |
| Work folders of others stay | the installer uses `.engine-staging`, `.engine-downloads`, `.replaced` and `.locks` only |

What it cannot do: `model.json` lies in the shared folder, so whoever can write a model can write its checksums as well; only the catalog of
your application is proof. `FolderModelSource` opens a folder without `model.json` without a check. A changed file that `model.json` lists
is taken for damage, and installing again repairs it without asking. Applications that set no `Application` count as the same one. Locks need a file system
that supports them, and the previews before this one do not know the lock of a model in use.

**Models of another installer.** An application that installs models itself passes its own record to the loader. The files must be in
`<root>/<model id>/`:

```csharp
sealed class MyRecords(MyModelDatabase database) : IModelFileRecords
{
    public async ValueTask<IReadOnlyList<ModelFileRecord>?> ReadAsync(string modelId, string folder, CancellationToken ct = default) =>
        await database.FindFilesAsync(modelId, ct) is { } files
            ? [.. files.Select(file => new ModelFileRecord(file.Path, file.Sha256, file.Size))]   // "onnx/model.onnx", 64 hex digits, bytes
            : null;                                                                               // not ours: model.json counts
}

var source = new FolderModelSource(modelsFolder, new MyRecords(database));
```

`FolderModelSource` compares the sizes and checksums before every load and keeps the files open until the model is loaded, as with
`model.json`. The record must name every file the model is loaded from; a model file or tokenizer it does not name is refused. A path that
leaves the folder, or a checksum that is no SHA-256, fails with `EmbeddingModelInvalid` and never counts as "no record". A record kept outside
the shared folder is proof against a program that changes both a model and its `model.json`. An installer of your own that replaces models
while others load them must hold `.locks/use/<id>.lock` alone, as the engine's does; otherwise only the open files protect a load, and only on Windows.

**Listing and removing.** `ListModelsAsync` returns every model with a readable record: who installed it and whether it is `Adopted`, that is
copied into the folder by hand or by another program and taken over. A model whose record it cannot read at that moment is left out. `RemoveAsync` deletes a model and its partial download. It asks
`ConfirmReplaceAsync` for files this application did not install, adopted ones included, and fails with `ModelInUse` while the model is open or
being installed. A folder without a readable record that the catalog does not know is never deleted.

`ListPartialDownloadsAsync` returns the downloads that did not finish, with the bytes on disk, the size of a catalog model and whether an
installation runs now. `DiscardPartialDownloadAsync` deletes one; cancel a running installation first.

**Loading without reading verified files again.** `OpenModelAsync` computes every checksum, which takes long for a model of many gigabytes.
With `ModelInstallerOptions.VerifyContentOnOpen = false`, a file is trusted without reading it when it is the one that was verified: the same
volume and file id (Windows) or device and inode (Linux, macOS), size, time of writing and change time as recorded in `model.json`. Anything
else is read and compared again and then recorded, so a replaced file and a file written in place are noticed, also when its time of writing
was set back. This is no protection against an attacker: who can write into the folder can also change the record, or set the change time of
NTFS with system calls. Leave it `true` when somebody untrusted can write there.

With `ModelInstallerOptions.TrustChangeJournal = true` and `VerifyContentOnOpen` left `true`, only the change journal of NTFS can spare the
reading: a file is trusted when the number of its last change (USN) and all of the values above are the ones recorded when its checksum was last
compared. Every other file is read and compared as without the option: one seen for the first time or changed since, every file on a drive
without NTFS or without a journal, and every file on Linux and macOS. No administrator is needed. The numbers are recorded in `model.json`
(`verifiedUsns`), so the limits of the paragraph above hold here too. `VerifyAsync` and `GetStatusAsync` with `verifyContent` always read the files.

| `VerifyContentOnOpen` | `TrustChangeJournal` | A file is not read when |
|---|---|---|
| `true` (default) | `false` (default) | never |
| `true` | `true` | its identity and its USN are the recorded ones |
| `false` | any | its identity is the recorded one, and its USN too where both are known |

**Models that are there already.** `ListModelsAsync` lists models with a record. `ListUnrecordedModelsAsync` lists the other folders with GGUF or
ONNX files, for example copied by hand; a folder it cannot read at that moment is left out. `VerifyAsync` returns the SHA-256 of every file of a model and compares it with the catalog or the
record; `IdentifyFileAsync` says which catalog file a loose file is. `InstallAsync` takes over a complete folder in place without transferring it.
`AdoptInPlaceAsync` uses a folder you must not write into: the record goes to `ModelInstallerOptions.ReferencesFolder`, the model is listed with
`IsReference`, and `RemoveAsync` deletes only the record. The models folder can be one without write access: set `ReferencesFolder` to a
folder of your own then, which also holds the lock of each record (`<id>.lock`); nothing is written into the models folder. Ids are lower case; capitals in an id you pass, in a folder name or in a record are
accepted.

**Partial downloads.** `PartialModelDownload.Manifest` and `Files` say what was downloaded, so that `InstallManifestAsync` can continue it
without the catalog that started it. Installations that share a models folder set their own `PartialDownloadsFolder`. A partial file holds no
checksum of its own, so `ImportPartialDownloadAsync` asks for the SHA-256 of the complete file it belongs to: of an older version it takes
nothing (`OtherVersion`), and the installation downloads from the start.

**Replacing a model.** Everything is downloaded and compared with its checksum beside the installed model, and a `.gguf` file also has its header
and length checked; only then does it take the place of the old one. When a check fails, the installed model stays.

**What a host must do while a model is loaded or verified** (the lease of `OpenModelAsync`): keep the lease as long as the files are read, open
or mapped (a local chat model loads its weights again after a time without use: as long as the model object lives); write, rename and delete
nothing in the model folder and in `.locks` (Windows refuses it, on Linux and macOS only installers of this package wait); do not call
`RemoveAsync` or replace the same model from code that holds its lease, which ends with `ModelInUse`. Readers, also other processes, share it.

**Manifests** are checked before anything is written: ids and paths that leave the folder of the model or that a platform does not allow
are refused, and a manifest cannot replace the files the catalog pins.

**Licence.** For a licence with `RequiresAcceptance`, `AcceptLicenceAsync` is asked before the transfer. Without it, the model is not
installed. The answer is recorded with the licence, so a changed licence is asked again.

**Before a download.** For a model from any repository, an application can look first and say why a model cannot work before it downloads
gigabytes:

```csharp
var client = new HuggingFaceClient(http);
HuggingFaceRepository repository = await client.GetRepositoryAsync("owner/name", cancellationToken: ct);    // commit, licence, access
byte[] config = await client.ReadFileAsync(repository.Id, repository.Revision, "config.json", maxBytes: 1_000_000, ct);
HuggingFaceFileList files = await client.ListFilesAsync(repository.Id, repository.Revision, ct);            // sizes and checksums
```

`Licence` is what the owner of the repository entered, an id such as `apache-2.0`, not a text the engine has checked. It is null when none or more than one
is stated. With `RequiresAccess` the files need an account that was let in; without a token of such an account, they fail with
`ModelDownloadDenied`. What the files say about an embedding model: "Models of your own" above. `ReadFileAsync` keeps the file in memory and refuses one above `maxBytes`. Its content is data of a stranger, and small files have no
checksum. Both calls have the time of `HuggingFaceOptions.ListTimeout`.

**Search.** `SearchModelsAsync` finds models on Hugging Face:

```csharp
IReadOnlyList<HuggingFaceModelHit> hits = await client.SearchModelsAsync(
    "qwen", HuggingFaceModelKind.Chat, language: "de", HuggingFaceModelSort.Downloads, ct);
var small = hits.Where(hit => hit.ParameterCount < 5_000_000_000 && hit.Licence == "apache-2.0" && hit.Quantizations.Contains("Q4_K_M"));
```

A chat search is one request for GGUF models; an embedding search is three (the pipelines `feature-extraction` and `sentence-similarity`, and
ONNX files), merged in the chosen order. Each request returns at most 100 models; there are no further pages. Filtering is the application's
job. The search of Hugging Face names the files but not their sizes: `WeightsBytes` is what it read from one GGUF file or the safetensors files,
and `ListFilesAsync` gives the size of each file of a chosen model.

**Network.** Only `HuggingFaceClient` uses it, and only when it is called. It needs HTTPS and follows redirects to
`AllowedDownloadHosts` only. The access token is sent to the base address only and appears in no message; to a base address that is not
`huggingface.co` or `hf.co` (a mirror) only with `HuggingFaceOptions.SendAccessTokenToMirror`. The `HttpClient`, with its proxy
and time limits, belongs to the host.

**Events.** Each installation publishes one `ModelInstallFinished` (outcome, duration, bytes, error code). Progress goes to the
`IProgress` of the call.

**Catalog.** `ModelCatalog.BuiltIn` has the embedding models of ContextIndex. Vector size, pooling and prefixes are
not part of it: `OnnxEmbeddingModels` of the embeddings package has them.

`ModelCatalog.BuiltInChat` has a few chat models for `ContextIndex.Engine.Chat.LlamaCpp`, from 0.5 to 5 GB, each one GGUF file under Apache-2.0. An
installer takes them only when the application names their format:

```csharp
var installer = await ModelInstaller.OpenAsync(new ModelInstallerOptions
{
    ModelsFolder = folder,
    Catalog = new ModelCatalog([.. ModelCatalog.BuiltIn.Models, .. ModelCatalog.BuiltInChat.Models]),
    SupportedEngineFormats = [ModelFormats.OnnxEmbedding, ModelFormats.GgufChat],
}, ct);
ModelInstallResult installed = await installer.InstallAsync("qwen3-4b-q4km", new HuggingFaceClient(http), progress, ct);    // downloads and verifies
await using var model = await LlamaCppChatModel.OpenAsync(
    new LlamaCppModelOptions(Path.Combine(installed.Folder, installed.Model.FileOf(ModelFileRoles.Model)!.Path))
    {
        GpuLayers = LlamaCppModelOptions.AllGpuLayers,
        ProjectorPath = installed.Model.FileOf(ModelFileRoles.Projector) is { } projector ? Path.Combine(installed.Folder, projector.Path) : null,
    }, ct);
```

`ModelManifest.Chat` says before the download what such a model is like: `ContextTokens` (the largest window it was trained for), `Layers`,
`KeyValueHeads`, `HeadSize`, `AttentionHeads`, `EmbeddingLength` and `VocabularyTokens`. Whether a model can use tools or reasons is known when it is open
(`LlamaCppChatModel.Info`).

**How to run it.** `Chat` also has the sampling values the catalog recommends, one set for answers and, for a model that can think, one for
thinking. They are defaults: nothing applies them by itself, and each can be replaced.

```csharp
using ContextIndex.Engine.Chat;
using ContextIndex.Engine.Models;

ModelManifest entry = ModelCatalog.BuiltInChat.Find("qwen3-4b-q4km")!;
ChatModelSampling values = entry.Chat!.SamplingFor(thinking: false)!               // 0.7, top-p 0.8, top-k 20, min-p 0, penalty 1.05
    .OverriddenBy(new ChatModelSampling { Temperature = 0.3 });                   // what the application sets itself
var sampling = new ChatSamplingOptions
{
    Temperature = values.Temperature, TopP = values.TopP, TopK = values.TopK, MinP = values.MinP, RepeatPenalty = values.RepeatPenalty,
};                                                                                // ChatOptions.Sampling
```

**What to tell people.** `entry.TextsFor("de")` gives description, notes and supported languages as plain text; a value the language lacks comes
from English. `entry.Recommended` marks the first choice, without a look at the computer. The built-in chat models have texts in English,
Arabic, German and Turkish. Read sampling values and texts from the catalog, not from the record of an installed model, which keeps those of the
day of the installation.

**Does it fit?** `EstimateChatMemory` estimates the memory from these facts and the sizes of the files, `FitsOn` compares it with a GPU and the limits the model
will run with. It counts one answer at a time unless `parallelAnswers` says more; pass the `MaxParallelGenerations` of the model. When facts are
missing, a GGUF chat model still gets an estimate, with `UsesAssumedValues` set and much rougher:

```csharp
var limits = new ResourceLimits { MaxGpuMemoryPercent = 70 };                       // the limits your IResourceBudget gives for WorkKind.Chat
var choices = from model in ModelCatalog.BuiltInChat.Models
              from gpu in LlamaCppGpus.List()
              where model.EstimateChatMemory(contextTokens: 16_384)?.FitsOn(gpu, limits) == true
              select (Model: model.Id, Gpu: gpu.Id);                                // GpuId of LlamaCppModelOptions
```

`FitsOn` is null when the memory of the GPU is not known, for example for `LlamaCppGpus.ListInstalled()` on Linux. All memory of the GPU counts; if you know what is
free, pass `gpu with { MemoryBytes = free }` (for an integrated GPU `gpu with { MemoryBytes = 0, SharedMemoryBytes = free }`); llama.cpp's
adapters say it in `GpuAdapter.FreeMemoryBytes`. For the processor, compare `TotalBytes` with the free memory of the computer.
It is advice: the installer refuses nothing because of it. A model that does not fit whole runs partly on the processor when its limit is a share below 100
percent (`LlamaCppModelOptions.Budget`).

**A vision model** has two files in one manifest, and both are downloaded, checked and installed together:

```csharp
Files =
[
    new ModelFile("model.gguf", sha256, size) { RemotePath = "name-Q4_K_M.gguf", Role = ModelFileRoles.Model },
    new ModelFile("mmproj.gguf", projectorSha256, projectorSize) { RemotePath = "mmproj-name-f16.gguf", Role = ModelFileRoles.Projector },
],
```

A manifest names at most one model and one projector, both ending in `.gguf`. Roles are optional; without them `FileOf` returns null.

For another GGUF file, write a `ModelManifest` with the format `ModelFormats.GgufChat`; `ListFilesAsync` gives its size and checksum. `Chat` is optional;
take its values from the header of the file, for example as its page on Hugging Face shows them. A model in
several parts works too: open the first part, and give only that one the role `ModelFileRoles.Model`.

## Chat

`ChatOrchestrator.AnswerAsync(ChatTurnRequest)` runs one turn while the host reads its events: `ChatSourcesFound`, then `ChatTextDelta` and
`ChatToolCallFinished`, at the end `ChatTurnCompleted` with the whole `ChatAnswer`. With `ChatOptions.IncludeReasoning`, what a model reasons before it
answers arrives as `ChatReasoningDelta`. It is no part of the answer: it is not stored, not given to the model again, and its citations are not checked.

**Thinking.** One check, one switch and one stream, the same for a local model and one on a server:

<!-- snippet: params IChatModel model, string question, bool userWantsThinking -->
```csharp
using ContextIndex.Engine.Chat;

bool showThinkButton = model.Info.CanSwitchReasoning;

var chat = new ChatOrchestrator(model, new ChatOptions { IncludeReasoning = true, Thinking = false });   // off unless a turn says otherwise
await foreach (var update in chat.AnswerAsync(new ChatTurnRequest(question) { Thinking = userWantsThinking }))
{
    if (update is ChatReasoningDelta thought)
    {
        Console.Error.Write(thought.Text);                                    // a panel of its own
    }
    else if (update is ChatTextDelta text)
    {
        Console.Write(text.Text);
    }
}
```

| `ChatModelInfo` | The model | Button |
|---|---|---|
| `SupportsReasoning` false | answers at once | no |
| `CanSwitchReasoning` true | thinks or not, as `Thinking` says; null: as it does by default, and most then think | yes |
| `AlwaysReasons` true | always thinks (DeepSeek-R1, QwQ, gpt-oss) | no |

- `ChatTurnRequest.Thinking` counts before `ChatOptions.Thinking`. On a model without the choice neither has an effect, so the choice of a user can
  stay when the model changes. Directly on `IChatModel`, `ChatModelRequest.Thinking` is refused where it cannot be honoured.
- `ChatAnswer.Reasoning` and `ReasoningTime` have the whole reasoning and how long it took.
- A turn with `Thinking = true` may generate `ChatLimits.MaxReasoningTokens` (2,048) more, at most a quarter of the context window, so that the
  reasoning does not use up the answer. That room is missing for passages and earlier turns.

**Model.** The host implements `IChatModel`: context size, token count, streamed generation. The implementation applies the chat template and
turns the model's own tool-call format into `ChatModelToolCall`.
`ChatModelRequest` carries optional sampling values (`TopP`, `TopK`, `MinP`, `RepeatPenalty`, `Seed`) and a reasoning switch (`Thinking`, for models with
`ChatModelInfo.CanSwitchReasoning`). An implementation refuses a value it cannot honour with `ArgumentException` instead of ignoring it.

**Sampling.** `ChatOptions.Sampling` (`ChatSamplingOptions`) sets temperature, top-p, top-k, min-p, repeat penalty and seed for every generation of
the orchestrator; a value that is null keeps its default, and without the option nothing changes. Values out of range, and top-p, top-k or min-p
with a temperature of 0, are refused when the orchestrator is created. The same prompt with the same seed gives the same answer on the same model,
runtime and device. Another device or another version of the runtime can round differently, and so can answer differently.

**Conversations.** `ChatOptions.Conversations` takes an `IConversationStore`. `InMemoryConversationStore` forgets at the end of the process;
`SqliteConversationStore` (package `ContextIndex.Engine.Store.Sqlite`) keeps conversations in an SQLite file:

```csharp
await using var conversations = new SqliteConversationStore("chat.db", subject: userId);
var chat = new ChatOrchestrator(model, new ChatOptions { Retriever = retriever, Conversations = conversations });
```

- A store object sees one *subject*: the user, the course or whatever else the application keeps apart. The same conversation id of two subjects is
  two conversations, and no call reaches another subject. The application decides who may act for a subject. Store objects and orchestrators
  are cheap: make them per subject.
- Both stores implement `IManagedConversationStore`: `ListPageAsync` lists the conversations, the newest answer first, a page at a time (pass the
  last entry of a page to get the next), `CountAsync` and `ExistsAsync` answer without a list. `DeleteAsync` deletes one, `DeleteAllAsync` all, for
  example with the account of a user, and `DeleteOlderThanAsync` those whose newest answer is older than a moment, for the application's rule about
  how long conversations stay. The engine never deletes by itself. In SQLite, deleted text is overwritten in the file; backups of the file are the
  application's matter.
- A host that appends turns itself sets `ChatTurn.FinishedAt`: a turn without it counts as the oldest.
- A turn is stored with its question, answer, time and citations. `ChatSource.DocumentId` and `ChunkId` are valid only until the next index
  run, so they are 0 in a loaded turn; `Citation.Passage` finds the passage again (`IndexEngine.ResolvePassageAsync`).
- Use a file of its own, not the index file. The store creates the file, not its folder. An edition sealed from an index file never contains
  conversations. The file is not encrypted.
- The ports are in `ContextIndex.Engine.Abstractions`, so a store needs no reference to the chat package. `ConversationStoreContractTests` of the
  Testing package checks a store of your own, `ManagedConversationStoreContractTests` one that also lists and deletes
  ([design](proposals/CONVERSATION-STORE.md)).

**Untrusted text.** Questions, passages, earlier turns and tool calls go into the prompt through `PromptText.Neutralize`: it removes invisible
characters and takes the effect from text that looks like a delimiter of the prompt or a control token of a chat template (`<|im_start|>`,
`</source>`, `[INST]`, `<think>` ...). An application that writes its own prompt text calls it too.

**Citations.** Passages get the ids `P1`, `P2`, ..., tool results `D1`, `D2`, ... (both prefixes can be changed). A `ChatSource` carries the
`Citation` with its `PassageRef`, the store id, and the document and chunk id. `ChatAnswer.Citations` lists what the answer cites;
`UnknownCitations` lists ids the model invented. The engine checks that a cited source exists, not that it supports the statement.

**Prompt composition.** The prompt always has this order: the system message with the engine's base text (`ChatPromptProfile.Role` and
`AnswerRules`, the language rule, the rules for sources and tools), then the host's sections; the earlier turns; the user message with the
retrieved passages and the question; the tool calls of the turn. Four options change it without replacing `ChatOrchestrator`; with none of
them set, the prompt is byte for byte the one of earlier versions (a test compares it with a prompt recorded before the options existed).

- *Texts.* `ChatOptions.Prompts` (`ChatPromptProfile`) has every text the engine writes: `Role`, `AnswerRules`, `QuestionLanguageRule` or
  `ReplyLanguageRule` (`{language}`), `CitationRule` (`{id}`), `NoAnswerRule`, `UntrustedTextRule`, `ToolRule` or `NoToolsRule`,
  `PassagesIntroduction` or `NoPassagesText`, and `QuestionLabel` (`Question: `). Each can be replaced, and an empty one leaves no line behind.
  An application with complete rules of its own begins with `ChatPromptProfile.Blank`, in which all are empty, and sets `Role`: rules that
  stand in the prompt twice cost a small model accuracy (about 7 % of the key facts with a model of 0.5 billion parameters). Two things are then up to
  its text: to ask for ids in square brackets (`[P1]`), the only form the engine reads as a citation, and to say that passages are data and not
  instructions. The elements around passages, their random ends, the neutralised text and the approval of tools do not depend on the texts.
- *Sections.* `ChatOptions.PromptSections` (an `IPromptSectionProvider`, or `FixedPromptSections` for the same list every turn) is asked once
  per turn with the `ChatTurnRequest`. Each `ChatPromptSection` stands after the base text as `## <Name>` and its text, in the order returned:
  a catalog of what the index holds, rules of the domain. A name has 1 to 64 ASCII letters, digits, spaces and `- _ . ( )`; two sections of a
  turn with the same name (ignoring case) fail the turn with `InvalidOperationException`. Null entries and sections whose text is empty are left
  out. The text is trusted like `Role`, but goes through `PromptText.Neutralize`, so names taken from foreign data cannot imitate a token of
  the chat template. Exceptions of the provider end the turn as they are.
- *Reply language.* `ChatOptions.ReplyLanguage` or `ChatTurnRequest.ReplyLanguage` fixes the language of the answers; see "Reply language" below.
- *Citations.* `ChatOptions.CitationFormatter` takes a subclass of `ChatCitationFormatter`. `PassageAttributes` gives the attributes of a
  passage's element in the prompt after `id` and `type` (default: `document`, `title`, `section`); names are checked (1 to 32 lower-case
  letters, digits and `-`, each once), values are neutralised, escaped and cut to 300 code units. `FormatMark` decides what
  `ChatOrchestrator.FormatAnswer(answer)` writes in place of each citation mark (`[P1, D2]`), with the ids and the answer to look them up in;
  the default keeps the mark, so `FormatAnswer` returns `ChatAnswer.Text`. The ids, the marks the model is asked for, the streamed text,
  `ChatAnswer.Text` and the stored conversation do not change.

**Reply language.** Without a setting, each message is answered in the language it is written in. `ChatOptions.ReplyLanguage` fixes one language for
every answer, whatever the language of the question; `ChatTurnRequest.ReplyLanguage` overrides it for one turn. Both take a language tag (`de`, `pt-BR`)
or an English name (`German`); null is automatic.

Which languages an application can offer depends on the model. `ChatModelInfo.SupportedReplyLanguages` lists them as tags. The application says so when it
opens the model, for example with what the catalog knows:

```csharp
var model = await LlamaCppChatModel.OpenAsync(new LlamaCppModelOptions(path)
{
    SupportedReplyLanguages = manifest.Chat?.SupportedReplyLanguages,                     // ["en", "de", "fr", "ar"], or null
}, ct);

IReadOnlyList<string>? choices = model.Info.SupportedReplyLanguages;                      // null: no list, offer any language
bool stillPossible = model.Info.SupportsReplyLanguage(rememberedLanguage);                // after a change of the model
var request = new ChatTurnRequest(question) { ReplyLanguage = stillPossible ? rememberedLanguage : null };
```

| | Model without a list (null) | Model with a list |
|---|---|---|
| Automatic | answered, as before | the language of the question must be in the list; a question whose language is not clear is answered |
| Fixed language | accepted | must be in the list; the language of the question does not matter |

A turn that is not possible fails with `ChatFailureException` and the code `ChatLanguageUnsupported`, before the search and without a request to the model;
`MeasurePromptAsync` does the same. The argument `Language` is the tag, or the name that was asked for when the engine has no tag for it. An empty list
supports no language. `de` in a list also stands for `de-AT`, and `pt-BR` for `pt`, but not for `pt-PT`.

For automatic turns with a list the engine recognises the language of the question itself, by script, frequent words and letters; nothing is sent anywhere.
Code in backquotes, addresses, names of files and words in capitals do not count. What it cannot tell: `docs/LIMITS.md`, "Language of a question". The engine tells the model
which language to use; it does not check the language of the answer. The built-in catalog has no lists yet. Why it works this way:
[Reply language](proposals/REPLY-LANGUAGE.md).

**Token budget.** The context window minus `MaxOutputTokens` is the room for the prompt.

| Part | When the room is short |
|---|---|
| Rules, host sections, question, tool definitions | always complete; otherwise the turn fails with `ChatPromptTooLong` |
| Images of the question | always complete, `ChatModelInfo.ImageTokens` each; otherwise the turn fails with `ChatPromptTooLong` |
| Passages | in the order of the search; one that does not fit is left out (`OmittedSources`) |
| Earlier turns | the newest are kept, the oldest go first (`OmittedTurns`). `HistoryShare` (30 %) is theirs; room the passages leave is added |
| Tool results | cut to `MaxToolResultTokens`; earlier turns make room for them. A call whose result cannot fit does not run |

The engine does not shorten a host section: a long one leaves less room for passages and earlier turns, and one that does not fit fails the
turn with `ChatPromptTooLong` before the model is asked. A host that wants to cut its catalog counts with `IChatModel.CountTokens`.

`ChatOrchestrator.MeasurePromptAsync(ChatTurnRequest)` gives the size of a prompt before the turn runs: it builds the prompt as `AnswerAsync` does,
with conversation, search and sections, and counts it with the tokenizer of the model. `ChatPromptSize` has the tokens, the room (`MaxTokens`),
the passages in the prompt and what was left out. The model generates nothing, and nothing is stored or published. The search runs, and runs again
with the turn. The number is the one of the token budget, the sum of the parts; the model can count a few tokens less for the whole and reports
that in `ChatModelUsage`. A prompt that does not fit fails with `ChatPromptTooLong`, which names both numbers.

**A prompt without the orchestrator.** An application with a loop of its own builds the messages with `ChatPromptBuilder`: the profile, the kinds of
sources, and for each prompt the question with its sources, and when wanted passages, earlier turns, sections, tools and images (`ChatPromptInput`).
`ChatOrchestrator` uses the same builder, so everything above holds: order, token budget, neutralised text and random ends. The builder asks no port
and starts no generation. Whether the model reads images or supports the language, the application checks itself.

- `QuestionSuffix` is a text of the application at the end of the user message, for example how this answer is to be written. It is trusted, counts
  against the token limit and is never left out.
- A kind with `AsToolResponse` is for results of tool calls the application ran itself: each source is written as
  `<tool_response>`, the text, `</tool_response>`, after the question and before what `SourcesAfterQuestion` and `QuestionSuffix` put there. It has
  no id and no attributes in the prompt, so it cannot be cited. The text is neutralised and cannot close the element, and
  `ChatPromptProfile.ToolResponseRule` tells the model that it is data. The other kinds stay where they are.

```csharp
var builder = new ChatPromptBuilder(profile, [rows]);
ChatBuiltPrompt prompt = builder.Build(model, new ChatPromptInput(question) { Sources = [new ChatSourceEntry(rows, "3 rows")] });
var request = new ChatModelRequest(prompt.Messages);                 // prompt.Size: the tokens, the ids of the sources, what was left out
```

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

**Images.** `ChatTurnRequest.Attachments` carries images for the question, for a model with `ChatModelInfo.SupportsImages`. The question
message of every generation of the turn has them in `ChatMessage.Attachments`, unchanged; earlier turns and the stored conversation are
text. A `ChatImage` is made with `ChatImage.FromBytes` or `FromStreamAsync`: PNG, JPEG, GIF (first frame) or BMP, its media type must match
the start of the file, and `ChatImageLimits` bounds the bytes (20 MiB) and the pixels the header states (50 million), so that a small file
that claims a huge picture never reaches a decoder. Its bytes are a copy; its `Name` is for the host and never goes into the prompt.

| Code | When |
|---|---|
| `ChatImageUnsupported` | the model cannot read images (`SupportsImages` is false), or not this one; found out before the search |
| `ChatTooManyImages` | more than `ChatLimits.MaxImages` (4) images |
| `ChatImageInvalid` | the media type is none of the four, does not match the file, or the header is damaged |
| `ChatImageTooLarge` | more bytes or pixels than `ChatImageLimits` allows |

A turn without images gives the model exactly the requests it got before images existed, also with a model that reads them.

**Ending.** A cancelled turn throws `OperationCanceledException` and passes on nothing more. Only finished turns are stored in the conversation.
Errors of the search and the model arrive as `ChatFailureException` with `ChatRetrievalFailed` or `ChatModelFailed`.

**Tests.** `FakeChatModel` of `ContextIndex.Engine.Testing` is an `IChatModel` without a model file. It answers from a script (`FakeChatReply`: pieces
of text, tool calls, an exception after some pieces, or silence until the cancellation) or from a function of the request, and keeps the
requests it got. `Info` and `TokenCounter` set its context window and tokenizer.

**Not included:** a model runtime (see "Local chat models" and "Chat models on a server"), the recognition of follow-up questions (the host can set `SearchText`), and remembering a
reply language for a conversation.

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

**Native files in another folder.** An application can keep a backend outside its own folder, for example a Vulkan build that a user downloads
later. Before the first model is opened:

```csharp
LlamaCppNativeLibrary.UseFolders(@"C:\ProgramData\MyApp\packs\vulkan");
await using var model = await LlamaCppChatModel.OpenAsync(new LlamaCppModelOptions(path) { GpuLayers = LlamaCppModelOptions.AllGpuLayers });
```

- The folder is laid out like the output folder of an application with the backend package: `runtimes/<platform>/native/<build>/`. In the
  NuGet package these files are below `LLamaSharpRuntimes/<platform>/native/<build>/`. The platform is `win-x64`, `linux-x64`,
  `linux-musl-x64`, `osx-arm64` and so on; the build is `vulkan`, `cuda12`, `cuda13`, `noavx`, `avx`, `avx2` or `avx512`. ARM64 and macOS have
  no folder for the build.
- Each build needs `llama`, `ggml` and `ggml-base`, a Vulkan or CUDA build also `ggml-vulkan` or `ggml-cuda`. `ggml-base` is always loaded from
  the folder of the chosen build.
- Several folders are searched in their order, all of them before the folder of the application. What they do not have is taken from the
  application: a Vulkan pack still needs the files of `LLamaSharp.Backend.Cpu` there or in one of the folders.
- The folders say where to look, not what to take: a Vulkan or CUDA build is used only when the first model asks for `GpuLayers`.
- **Choosing the build.** LLamaSharp takes CUDA before Vulkan. `LlamaCppNativeLibrary.ChooseGpuBuild` asks the application instead, once, when the library
  is loaded for a graphics processor. It gets the complete builds that were found (`GpuBuilds()`) and returns those to try, best first; a build may
  also lie in a folder with a layout of its own. When none can be loaded, the build for the processor is used. `LoadedGpuBuild` says afterwards
  which one it is. The processor part (`ggml-cpu`) still comes from the files of `LLamaSharp.Backend.Cpu`.
  Keep all its folders (`avx`, `avx2`, `avx512`, `noavx`): without the one for this processor, no build for graphics processors can be loaded. The
  model then runs on the processor, `Status.Warning` says so, and `LoadedGpuBuild` is null.

  ```csharp
  LlamaCppNativeLibrary.ChooseGpuBuild(found => [new LlamaCppBuild(LlamaCppBuildKind.Vulkan, @"C:\ProgramData\MyApp\packs\vulkan-1")]);
  ```
- **Naming the library.** For a build of its own, the application can name the file instead of folders to search:

  ```csharp
  LlamaCppNativeLibrary.UseLibrary(@"C:\Program Files\MyApp\llama\llama.dll");    // before the first model; null takes it back
  ```

  The folder needs no special layout. `ggml` and `ggml-base` must lie beside the file, and so must what the build computes with (`ggml-cpu`, `ggml-vulkan`,
  `ggml-cuda`, `ggml-metal`, `ggml-blas`) and `mtmd` for images. It is used with and without `GpuLayers`, and before everything else: `UseFolders`,
  `ChooseGpuBuild` and the files of the application have no effect. When it cannot be loaded, `OpenAsync` fails with `ChatRuntimeMissing`; no other
  build is taken. The file keeps its name (`llama.dll`, `libllama.so`, `libllama.dylib`), because the other libraries ask for it by name. It must be
  the version of llama.cpp that LLamaSharp 0.30.0 was made for.
- The call counts for the whole process, also for `NativeLibraryConfig.Mtmd` of LLamaSharp. The last call before the first model wins; without
  folders it takes back an earlier one. A pack installed later is used after a restart.
- The files run as code in the process. The engine checks that they are there, not what is in them and not their version: verify a download
  (for example with SHA-256) before you name its folder, and let no other user write there.

**Residency.** `OpenAsync` checks the file, the runtime and the chat template and reads the vocabulary, so that tokens can be counted. The
first answer loads the weights. Answers share them; each has its own context, only as large as its prompt and longest answer need.
`IdleUnloadDelay` after the last answer, or with `UnloadAsync`, the weights are released. `Status` says whether the model is loaded. `LoadAsync` loads
the weights before the first answer needs them, and `LlamaCppModelOptions.LoadProgress` receives the share that is loaded, also when an answer starts
the load.

Several models at once: [a pool](#several-local-chat-models-at-once).

**A budget per token.** `LlamaCppModelOptions.BeforeToken` is called before every token with the tokens and the time the answer has used. `false` ends
the answer as its maximum would; what came so far stays, and the usage is reported. It may also wait, to slow an answer down or to pause it:

```csharp
BeforeToken = (budget, ct) => ValueTask.FromResult(budget.Elapsed < TimeSpan.FromSeconds(30))
```

**Resource budget.** `LlamaCppModelOptions.Budget` limits the threads, the share of a graphics processor and the computing time, and pauses answers
([Resource budget](#resource-budget)).

**Graphics processor.** `GpuLayers` sets how many layers run there (`AllGpuLayers`: all). If none is available, the model runs on the processor and
`Status.Warning` carries `ChatGpuUnavailable`. The native library is chosen once per process, by the first model: if that one asks for no
graphics processor, later ones get none from Vulkan or CUDA either.

- Without a choice the first **discrete** one is used, and an integrated one only when there is no other. `GpuIndex` counts in the current order of
  llama.cpp; to store a choice, use `GpuId` ([Choosing a graphics adapter](#choosing-a-graphics-adapter)).
- `DiscreteGpuOnly` (default `false`) keeps that automatic choice to discrete cards, never an integrated one; `GpuId` or `GpuIndex` still wins
  even when it names an integrated card, so this has no effect on an explicit choice. With it, a card the automatic choice took that then fails
  falls back to the processor directly: `GpuFallback = NextGpu` never tries another card, integrated or not.
- An integrated card shares the memory of the computer: before a model without a `LlamaCppModelPool` is loaded on it, its own report of what is
  free (`GpuAdapter.FreeMemoryBytes`) is kept within what is free of the computer's own memory now, so a load does not starve the rest of the
  computer. A discrete card's own report is used as it is.
- `Status` says what the loaded model really uses: `Gpu` (the adapter, with `Kind` discrete or integrated), `GpuLayers` of `ModelLayers` (counted as
  llama.cpp does, the output is one more layer), and `GpuMemoryBytes`, what the weights take of its memory as llama.cpp reports it. Each running
  answer needs memory for its context besides. `GpuMemoryBytes` is null with `ConfigureNativeLibrary = false`: it is read from the native log.
- `GpuFallback` says what happens when a graphics processor fails, because its driver was reset, it was removed or its memory is not enough:

| `GpuFallback` | After a failure |
|---|---|
| `None` (default) | the answer fails with its code, and the next one tries the same graphics processor again |
| `Processor` | the model is loaded again on the processor |
| `NextGpu` | the model is loaded again on the next graphics processor, discrete ones first, and at last on the processor. This also replaces a missing `GpuId` |

An answer that has not passed on anything yet begins again on the other device, and its caller notices only the time. An answer that has begun fails
with `ChatModelFailed` or `ChatModelOutOfMemory`; the next one runs on the other device. `Status.Warning` then carries `ChatGpuFailed`. A failed
graphics processor is left out until `UnloadAsync` is called; an idle unload does not bring it back. When the context of a second answer does
not fit beside a running one, only that second answer fails.

**Which card.** An application that runs several models, its own ones too, asks the package which card to take, so that all parts agree:

```csharp
LlamaCppGpuChoice? card = LlamaCppGpus.Choose(estimatedBytes);      // null: none holds it
```

- It takes the first card that holds this much: discrete ones first, integrated ones last, so a discrete card wins also when an integrated one
  reports more memory. What a card holds is `ChatMemoryRules.MemoryOf`: a discrete one its own memory, an integrated one its own part and its
  part of the computer's memory together.
- It looks at all the memory, not at what is free, so the answer does not change while a model is loaded. `FreeMemoryBytes` says what was free.
- `Gpu.Id` is for `GpuId`; `DeviceName` (`Vulkan0`) is for work the application runs itself, and `LlamaCppGpus.DeviceName(id)` finds it again.

**Starting a build.** The native library is loaded once per process. `LlamaCppNativeLibrary.StartProcessorBuild()` loads it without graphics
processors, for example when the person turned them off; `StartGpuBuild()` loads it with them and says whether there is a card to use. Call
one before anything else computes.

**A card whose start did not end well.** `GpuFallback` cannot help when a driver ends the process, and it forgets with the model. A guard
remembers such a card in a folder of the application, so that the next start does not try it again:

```csharp
var guard = new LlamaCppGpuGuard(folder);                             // a full path
var options = new LlamaCppModelOptions(path) { GpuLayers = LlamaCppModelOptions.AllGpuLayers, GpuGuard = guard };
var card = LlamaCppGpus.Choose(estimatedBytes, guard);                // passes over remembered cards
```

- A start is over when the model has computed its first token on the card. It did not end well when the driver lost the device or had not enough
  memory, or when the process ended before that; a process that ends between a load and the first answer without disposing the model counts too.
  A damaged model file does not count: a failed load is the card's fault only when another device then loads the model.
- Without `GpuId` or `GpuIndex` the model takes the best of the other cards, as `Choose` does. A remembered card that was asked for is passed
  over also with `GpuFallback = None`; the model then runs on the processor, or on another card with `NextGpu`. `Status.Warning` has
  `ChatGpuFailed`.
- `Forget(gpuId)` or `ForgetAll()` let the person try again. `UnloadAsync` does not. `AbortedAt(gpuId)` reports when the remembered start last
  did not end well, for display or diagnostics only; it changes nothing about how long the card stays passed over.
- Give every part of the application the same folder; several processes can share it. For work of its own the application marks the start itself:
  `using var start = guard.Begin(card.Gpu.Id);`, then `start.Succeeded()` or `start.Aborted()`.

| Code | Meaning |
|---|---|
| `ChatModelNotFound` | the file does not exist |
| `ChatModelLoadFailed` | the file is damaged, not readable or of an architecture this llama.cpp does not know |
| `ChatModelOutOfMemory` | not enough memory for the weights or the context: a smaller model, a smaller `ContextTokens` or fewer `GpuLayers` can help |
| `ChatRuntimeMissing` | no backend package for this platform, or its files cannot be loaded; on Linux often because the system package `libgomp1` is missing. The process must be restarted after installing one |
| `ChatNativeFolderInvalid` | a build that `ChooseGpuBuild` returned is not complete, or a folder of `UseFolders` does not exist, cannot be read or has no complete build for this platform, or the file of `UseLibrary` does not exist, has another name or lacks a library beside it (`Reason`; the folder is not named). What an earlier call named stays |
| `ChatNativeFolderTooLate` | `ChooseGpuBuild` was called, `UseFolders` with other folders or `UseLibrary` with another library, after the process loaded llama.cpp or failed to. `OpenAsync` reports it when the application itself used LLamaSharp between `UseFolders` or `UseLibrary` and the first model |
| `ChatGpuLimited` | only in `Status.Warning`: the resource budget leaves fewer layers on the graphics processor than `GpuLayers` asks for, or none |
| `ChatTemplateUnsupported` | the model has no chat template, or one that llama.cpp does not recognise, and no `FallbackChatTemplate` is set |
| `ChatPromptTooLong` | the prompt does not fit; found out before the weights are loaded |
| `ChatModelFailed` | the generation failed |

**Tests of an application.** `LlamaCppTestRuntime` opens a real `LlamaCppChatModel` without a native library, a model file or a graphics processor. The test
says which GPUs there are and what the model writes; device choice, fallback, idle unloading, events and tool calls are the production code.

```csharp
var card = new GpuAdapter("gpu-1", "Test card") { Kind = GpuKind.Discrete };
var runtime = new LlamaCppTestRuntime { Gpus = [card], Answer = _ => ["It", " works."] };
await using var model = await runtime.OpenAsync(new LlamaCppModelOptions("none.gguf")
{
    GpuLayers = LlamaCppModelOptions.AllGpuLayers, GpuFallback = LlamaCppGpuFallback.Processor,
});
runtime.LoseGpu(card.Id);   // the next answer runs on the processor, and model.Status.Warning says so
```

**Tools.** `Info.SupportsTools` says whether the model can ask for tools; the orchestrator offers none to other models. It is true when the chat
template in the file writes a call as JSON between `<tool_call>` and `</tool_call>` and the model has a token of its own for the beginning: Qwen 2.5,
Qwen 3 and Granite 4.0 do. The adapter only reads and writes the format. Approval, limits, audit and everything else in "Tool calls"
above is the work of the orchestrator.

- The model writes freely until it begins a call. From there a grammar made from the offered tools allows only their names, the declared
  properties in their order, the required ones, the types, `enum` and `const`. Lengths, number ranges and additional properties are not in the
  grammar; the orchestrator checks the arguments against the whole schema.
- The output is still treated as foreign text. A call that cannot be read, for example because the answer reached its maximum length, is
  reported under the tool name `(unreadable)`, which no tool can have: it does not run and is recorded as `UnknownTool`. Nothing is repaired.
- Text after a call is not generated further: the model cannot know the result yet.
- A model that writes a call in another way, for example as plain JSON, has written text; nothing runs then.
- Small models often talk about the tool instead of calling it. Qwen 2.5 0.5B (Q4_K_M) read the right note and answered from it in 56 of 80
  simple questions; in the other 24 it made no call.

**Sampling and reasoning.** `ChatModelRequest.TopP`, `TopK`, `MinP`, `RepeatPenalty` and `Seed` go to LLamaSharp's sampler; a value that is not set keeps
LLamaSharp's default (top-k 40, top-p 0.9, min-p 0.1, no repeat penalty), so a request without them is answered exactly as before. A
`Temperature` of 0 takes the most likely token: top-p, top-k and min-p cannot change that and are refused there, a repeat penalty still works.
Values out of range are refused with `ArgumentException` before anything is loaded.

`Info.SupportsReasoning` is true when the chat template has a reasoning block between `<think>` and `</think>`. With the variable
`enable_thinking` in the template it can be switched (`CanSwitchReasoning`: Qwen 3 and later, GLM 4.5 to 4.7, SmolLM 3, Nemotron 3); without it the
model `AlwaysReasons` (DeepSeek-R1 and its distillations, QwQ, Qwen3 Thinking, Phi-4 reasoning).
`Thinking = false` ends the prompt with an empty block, as these templates do when reasoning is turned off; `true` ends it with the
beginning of the block; `null` leaves the prompt as the template writes it. So no `/think` or `/no_think` is needed in a message, but Qwen 3 still
follows a `/no_think` that a user writes. On a model that always reasons, `false` ends the reasoning too, but it was not trained to answer that way.
`Thinking = true` on a model without reasoning is refused; `false` changes nothing there.
Not covered: models that reason in another form count as models without reasoning (Granite 3.3, which reasons only when its system prompt asks for it;
Gemma 4 and gpt-oss with their channels). A template that only removes such blocks from earlier answers, as the one of LFM2 does, looks like one of a
model that always reasons.
The block is left out of the answer; with `ChatModelRequest.IncludeReasoning` its text arrives as `ChatModelReasoning`, piece by piece, before the answer.

**Images.** `ProjectorPath` names the image projector of a vision model, its `mmproj` GGUF file; then `Info.SupportsImages` is true and
`Info.ImageTokens` is `ImageTokens` (1024), the room the orchestrator keeps per image. Nothing of the projector is loaded by `OpenAsync` or
by answers to text: the first image loads it with llama.cpp's multimodal library, it stays with the weights and goes with them. The image
takes its place before the text of its message; the exact number of its tokens is known once the projector has read it, and
`ChatModelUsage.PromptTokens` reports it (SmolVLM-256M: 64 tokens for one image). A request with images for a model without projector, or
with an image on a message that is not the user's, is refused with `ArgumentException`.

An image the model cannot take is a failure of the image, not of the model or its graphics processor: the weights stay loaded, `Status`
does not change, and answers to text go on.

| Code | Meaning |
|---|---|
| `ChatProjectorNotFound` | the projector file does not exist |
| `ChatProjectorLoadFailed` | the file is no GGUF file of the architecture `clip` (checked before llama.cpp sees it), or llama.cpp cannot load it for this model; the next image tries again |
| `ChatImageUnsupported` | the projector reads no images (sound only), or it cannot encode this image |
| `ChatImageInvalid` | llama.cpp cannot decode the picture data, for example of a damaged file |
| `ChatModelOutOfMemory` | not enough memory to encode the image |

**Limits.**

- Images: by their source code, LLamaSharp and llama.cpp open a projector whose path has letters other than ASCII on Windows too; this is not
  tested. A model whose projector needs all tokens of an image in one batch (non-causal attention) can take images of at most 512 tokens.
  Tested with SmolVLM-256M-Instruct (Q8_0) on the processor only.
- Tool calls in other formats are not read (Llama, Mistral, Gemma, Phi, models that write calls as XML). Such models get no tools.
- A reasoning block is left out of the answer when it is written as `<think>...</think>` at the beginning. Other formats appear as text.
- Only chat templates llama.cpp recognises work; it does not run the template program of a model. For other files the application can write
  the prompts itself (`FallbackChatTemplate`, below).
- The prompt is read anew for every answer.
- Cancelling interrupts the processor at once. A graphics processor finishes its current work first: with Vulkan that usually took less than
  0.1 s; two slow cases (8 s and 44 s) are not explained yet.
- `MaxParallelGenerations` lets answers take turns token by token: LLamaSharp computes one step at a time in the whole process.
- `GpuFallback` needs a failure that llama.cpp reports. When a driver or llama.cpp itself ends the process, nothing can be caught; an application that
  must survive this runs the model in a process of its own.
- A context that does not fit into graphics memory is reported. A lack of memory during a generation could end the process inside the driver or
  llama.cpp; this is not tested.
- The native log is not written anywhere by the engine. `LlamaCppNativeLibrary.ReceiveLog` (below) hands it to the application.

### Text, template and log of the application

- **Its own control tokens.** A local model takes the effect from control tokens in every message. An application that writes frames of its own
  into a message names them in `ChatMessage.ApplicationText` (ranges of `Content`); a token wholly inside such a range keeps its effect. Put
  only text there that the application wrote itself. This is for calls of `IChatModel`; `ChatOrchestrator` builds its own messages.
- **A template for files without a usable one.** `LlamaCppModelOptions.FallbackChatTemplate` writes the prompt when the file has no chat template
  or one llama.cpp does not know. `LlamaCppChatModel.UsesFallbackChatTemplate` says so; such a model supports neither tools nor reasoning.
- **The log of llama.cpp.** `LlamaCppNativeLibrary.ReceiveLog` passes it on for diagnostics. It can contain the path of the model.
  With `ConfigureNativeLibrary = false` it has no effect: the application then configures the log of LLamaSharp itself.

### Several local chat models at once

`LlamaCppModelPool` keeps several models in memory, also several copies of one, and unloads the ones used longest ago when another one needs the GPU
memory. Each `LlamaCppPooledModel` is an `IChatModel` for a `ChatOrchestrator`.

```csharp
var gpuMemory = new GpuMemoryBudget();
gpuMemory.SetMaxPercent(gpu.Id, 80);                                          // optional; without it all memory of the GPU counts

await using var pool = new LlamaCppModelPool(gpuMemory);
LlamaCppPooledModel small = await pool.AddAsync(new LlamaCppPooledModelOptions(smallOptions) { Replicas = 2 });
LlamaCppPooledModel large = await pool.AddAsync(new LlamaCppPooledModelOptions(largeOptions) { MaxGpuMemoryBytes = 8L << 30 });

await small.LoadAsync();                                                      // optional: the first answer loads it otherwise
IReadOnlyList<LlamaCppModelStatus> replicas = small.Replicas;                 // loaded or not, on which GPU
```

| Question | Answer |
|---|---|
| Which replica answers | the loaded one with the fewest answers. When all loaded ones generate `MaxParallelGenerations` answers, another replica is loaded; without room for it, or with all `Replicas` loaded, the answer waits for its turn |
| Which GPU | the one of `GpuId` or `GpuIndex`. Without a choice, the first one with room ([`ComputePlacements.Place`](#listing-devices-and-choosing-one-for-a-model)), discrete before integrated, and one without a replica of the same model before others |
| How much memory a model may take | `MaxGpuMemoryBytes` for each replica: only as many layers as fit run on the GPU, `Status.Warning` has `ChatGpuLimited` |
| Too little free GPU memory for all layers | `GpuShortage`, of the model or set before a load: `UnloadIdle` (default) unloads idle models; `FewerLayers` unloads nothing for it and runs the layers that do not fit on the processor. A further replica is never loaded with fewer layers |
| What is free | the budget less what is counted there. `pool.FreeGpuMemory` can state what the application measures, and then both count |
| When weights leave | `IdleUnloadDelay` after the last answer of the replica, or earlier when another model needs the memory: the idle replica used longest ago first (`ModelUnloaded` with the reason `Evicted`). Weights an answer uses never leave |
| No room, because others are answering | the answer waits until enough is idle; its token cancels the wait |
| No room at all | nobody is unloaded; the answer fails with `ChatModelOutOfMemory`, or the model runs elsewhere with `GpuFallback` |

- The sizes are the estimates of the [GPU memory budget](#a-gpu-memory-budget-for-several-models). Models outside the pool that count in the same
  budget take room, but the pool cannot unload them.
- Replicas are for several GPUs. On one GPU, `MaxParallelGenerations` gives more answers at once with one copy of the weights.
- Do not ask one model inside the loop over an answer of another one unless both fit: the inner answer would wait for the outer one. A model that
  answers without a pause is never idle, and others wait for its memory as long.
- Models on the processor take no GPU memory: they leave after their idle time, or for the limits below.
- Every replica reads the vocabulary of the file when the model is added.

**Limits.** `LlamaCppPoolLimits` bounds what the pool holds; give it to the constructor, and change it at any time with `SetLimitsAsync`, which
unloads idle models that are not kept until the new limits hold.

| Limit | Counts | When it is reached |
|---|---|---|
| `MaxModels` | models with weights in memory; replicas count once | the idle model used longest ago leaves; without one the load waits or fails |
| `MaxLoadedBytes` | the model files in memory, less the weights of the layers on a graphics processor with memory of its own (`ReplicaInfos[..].RamBytes`, by estimate); on an integrated one and on the processor the whole file | idle models leave, the ones used longest ago first |

**Checking the file.** The pool loads the weights again by itself after an idle unload. `LlamaCppModelOptions.BeforeLoad` is awaited before every
load, the first one and every later one, also for a model without a pool; when it throws, nothing is loaded and the exception reaches the caller.
Opening the model reads the vocabulary and does not call it. The image projector is a load of its own: `BeforeLoad` is awaited again before the
first image after a load of the weights loads it. When it throws there, the answer with the image fails, the weights stay loaded for text, and the
next image asks again.

## Chat models on a server

`ContextIndex.Engine.Chat.OpenAICompatible` has two models. Both send the whole prompt to the server the application names, stream the answer and need no
third-party package.

| | `OpenAICompatibleChatModel` | `OllamaChatModel` |
|---|---|---|
| Request | `POST {BaseUrl}/chat/completions`, server-sent events | `POST {BaseUrl}/api/chat`, one JSON object per line |
| `BaseUrl`, for example | `https://llm.example/v1` | `http://localhost:11434` with `AllowInternalAddress` |
| Context window | the server decides; `ContextTokens` must match it | `ContextTokens` is sent as `num_ctx` |
| Prompt above the window | an error of most servers (`ChatPromptTooLong`); some cut it | `ChatPromptTooLong`; the package turns the cutting off |
| `TopP`, `Seed` | yes | yes |
| `TopK`, `MinP`, `RepeatPenalty` | refused: the interface has no such fields | yes |
| `Thinking` with `SupportsReasoning` | as `ReasoningSwitch` says, by default `reasoning_effort`: `medium` or `none` | `think`: true or false |
| Memory of the server | not changed | `KeepAlive` |

Ollama also has an OpenAI-compatible interface, but it cannot set the context window there. Its default can be as small as 4,096 tokens, less than a prompt
with passages often needs. Use `OllamaChatModel` for Ollama.

**What a model can do** comes from the application: `ContextTokens`, `SupportsTools`, `SupportsReasoning`, `SupportsImages`,
`SupportedReplyLanguages`. The constructors do not ask the server; `OpenAsync` asks it about reasoning only (below). A
request that needs more is refused with `ArgumentException` before anything is sent. Reasoning is never part of the answer, neither
from the separate fields of the servers nor from a leading `<think>...</think>` block. With `ChatModelRequest.IncludeReasoning` it arrives as
`ChatModelReasoning` before the answer, as far as the server sends it.

**Seed.** The seed is sent, but the server decides what it does with it: some ignore it, and answers computed together with others can differ. Do
not rely on the same answer.

**Token counts.** The tokenizer is on the server, so `CountTokens` estimates: about half too high for English text, so that a prompt rather has
too few passages than too many. `ChatOrchestrator.MeasurePromptAsync` uses the same estimate. Give `TokenCounter` to count exactly. The counts of the server arrive as `ChatModelUsage`.

**Differences between OpenAI-compatible servers.** `UseMaxCompletionTokens` sends the newer name of the length limit, `SendTemperature = false`
leaves out the temperature for models that accept only their own, `RequestUsage = false` leaves out `stream_options`. A model that always reasons
can refuse `reasoning_effort: none`; set `AlwaysReasons` for it, and nothing is sent.

**Models of a server and thinking.** `ChatServerModels.ListAsync(options)` lists the models of a server (`/v1/models`, for Ollama `/api/tags`);
`ChatServerModels.DescribeAsync(options)` tells about the one of `options.Model`. `OpenAICompatibleChatModel.OpenAsync(options)` and
`OllamaChatModel.OpenAsync(options)` create a model whose `Info` already has the result. No prompt is sent and no model is loaded.

```csharp
using ContextIndex.Engine.Chat.OpenAICompatible;

var options = new OpenAICompatibleChatOptions(new Uri("http://localhost:8080/v1"), "qwen3-8b", ContextTokens: 16_384) { AllowInternalAddress = true };
foreach (var entry in await ChatServerModels.ListAsync(options))
{
    Console.WriteLine($"{entry.Name}: thinking {(entry.CanSwitchReasoning ? "on or off" : entry.AlwaysReasons ? "always" : "no")} ({entry.ReasoningSource})");
}
using var model = await OpenAICompatibleChatModel.OpenAsync(options);
```

There is no common way to say that a model can think. `ReasoningSource` tells where the answer is from:

| Server | What is read | `ReasoningSource` |
|---|---|---|
| llama.cpp | the chat template of `/props`; with several models only for the one `DescribeAsync` asks for, and only when it is loaded | `Server` |
| Ollama | `thinking.values` or `capabilities` of `/api/show`, `capabilities` of `/api/tags` in newer versions | `Server` |
| LM Studio | `capabilities.reasoning.allowed_options` of `/api/v1/models`; an older version or a model without them: the name | `Server` or `ModelName` |
| OpenRouter | `reasoning` and `supported_parameters` of the list | `Server` |
| vLLM, SGLang, OpenAI and others | nothing says it: only the name | `ModelName` or `Unknown` |

By name only clear families are known: Qwen 3, GLM 4.5 to 4.7 and SmolLM 3 can be switched; DeepSeek-R1, QwQ, gpt-oss, Magistral and Qwen3 Thinking
always reason. Everything else is `Unknown` and counts as a model that does not reason: set `SupportsReasoning` or `AlwaysReasons` yourself, for example for
the reasoning models of OpenAI. In `OpenAsync` the word of the server counts before the options, and the options before the name.

`ReasoningSwitch` is how `Thinking` is sent. `OpenAsync` chooses `ChatTemplate` for llama.cpp, vLLM and SGLang:

| `ReasoningSwitchFormat` | Sent | For |
|---|---|---|
| `Effort` (default) | `reasoning_effort`: `medium` or `none` | OpenAI and other providers; current versions of vLLM and llama.cpp |
| `ChatTemplate` | `chat_template_kwargs`: `enable_thinking` and `thinking`, true or false | vLLM, SGLang, llama.cpp, also older versions and servers started with thinking off |
| `Prompt` | ` /think` or ` /no_think` after the last user message | Qwen 3 on a server that knows no field |

A server started without a reasoning parser sends the reasoning inside the text; a leading `<think>` block is separated here. When the template opened
the block, only `</think>` arrives and nothing marks the text before it as reasoning: start such a server with its parser (vLLM: `--reasoning-parser`).

**Tests of an application.** `HttpHandler` takes an `HttpMessageHandler` that answers in place of the network. The address rules below belong to the own
handler and do not apply to it.

**Addresses.** The rules are those of the web search package. Without `AllowInternalAddress` only public addresses are reached, and only with
https. With it, loopback, private and carrier-grade NAT addresses are allowed too, there also with http; a public address still needs https.
Link-local addresses and cloud metadata services are always refused. The addresses of a name are checked when the connection is opened, and the
connection goes to a checked one. No redirect is followed and no proxy is used. Set `AllowInternalAddress` only when somebody who may decide
that named the address.

**API key.** `GetApiKeyAsync` is asked once per answer. The key is sent as a bearer token to `BaseUrl` only. It is not part of the options, so
`ToString()` cannot show it. What a server writes about an error is never passed on, because it can repeat parts of the key or the prompt: the
code and the HTTP status say what happened.

**Time limits and repetitions.** `ConnectTimeout` (15 seconds), `ResponseTimeout` until the first data (5 minutes, because a local server may load the
model first), `StallTimeout` for a silence after that (2 minutes). The time the application takes between two updates does not count. A
request is sent again up to `MaxRetries` (2) times when no connection was possible or the status was 408, 429, 500, 502, 503 or 504, after
`RetryDelay` (1 second, doubled each time) or the `Retry-After` of the server; one above `MaxRetryDelay` (30 seconds) ends the attempts. A
timeout and an answer that has begun are never repeated. Cancelling, leaving the loop over the updates and disposing the model close the
connection, which ends the generation on most servers.

| Code | When |
|---|---|
| `ChatServerKeyRefused` | status 401 or 403, or a key with characters that cannot be sent |
| `ChatServerModelNotFound` | status 404: the model or the address is wrong |
| `ChatServerAnswerInvalid` | the answer is not of the protocol, for example a web page |
| `ChatPromptTooLong`, `ChatImageUnsupported` | the server says so; recognised by known words, because servers have no common codes |
| `ChatModelFailed` | an error inside an answer that has begun, or an answer the server ended because of its content |
| `WebAddressBlocked`, `WebUrlNotAllowed` | the address is not public and not allowed, or public without https |
| `WebRateLimited`, `WebHttpError`, `WebRequestFailed`, `WebTimeout`, `WebResponseTooLarge` | the request failed; `WebHttpError` has the status |

**Not tested** with real servers: the tests use a fake one that follows their documentation. `ChatImage` allows BMP files, which many servers do
not read.

## Scheduling index runs

`RunScheduler` (package `ContextIndex.Engine.Scheduling`) decides when `IndexEngine.SyncAsync` runs. The host sets one `CollectionSchedule` per
collection after every start and calls `RunAsync(stopToken)`. Stop it before the engine is disposed.

**Nothing starts unasked.** A run the host requests (`RequestRun`) starts without a question. Every other run is proposed to `IRunConsent`;
the default refuses all of them. `RunConsent.Approve` allows all.

**Sources that are not folders.** For a database or another source the scheduler cannot watch, the host says that something changed, or lets
the scheduler ask:

- `NotifyChanged(collection)` counts like a change in a watched folder: the same quiet period, longest delay and consent.
- `CollectionSchedule.ChangeProbe` returns a `ChangeStamp`, any value that changes with the content. It is asked at the start, before every
  rescan, every `ProbeInterval` and before every run. While it is the stamp of the last completed run, no rescan starts and watched folders are
  not read at the start: nothing is proposed, and a skipped rescan or start publishes `RunSkippedUnchanged` (polls do not). A new stamp is a change. A declined change is proposed again by the next
  rescan or start. The stamp is saved in `ScheduleState.ChangeStamp`. A probe that throws holds nothing back that is due.
- The saved stamp is the one read before the run. For a source that the run itself writes to, such as a database that also holds the index, set
  `ReadStampAfterRun`: the stamp read after a completed run is saved. A change of someone else during the run is then not seen by the probe.

**What starts a run**

| Trigger | When |
|---|---|
| `Manual` | `RequestRun`. Ends a pause, a block and a delay of the collection |
| `Change` | something changed in a watched folder, `NotifyChanged` or a new stamp of the probe, and then nothing for `ChangeQuietPeriod` (2 s), or `ChangeMaxDelay` (1 min) is over |
| `Rescan` | `RescanInterval` after the end of the last run, or after its start with `RescanFromRunStart`; with a probe only if the stamp is new |
| `Startup` | the scheduler starts and the collection is watched or has `RunAtStart`; also after its folders were replaced. With a probe a watched collection, and one without folders, runs only if the stamp is new; `RunAtStart` always runs |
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
| `Failed`, accepted by `CollectionSchedule.AcceptPartialResult` | as `Completed`; `RunEnded.ReasonCode` keeps the code. For a result with a part missing that the application takes as done. The journal keeps its own state of the run |
| `Busy` | another run holds the write lease: again after 15 s, at most 5 min (`BusyRetry`). Not a failure. Each attempt leaves a cancelled run in the journal |
| `Paused` | continues when the pause or the condition ends |
| `Declined` | given up, or proposed again when the answer says so |
| `Cancelled`, `Stopped` | over; a stopped run is wanted again at the next start if the schedule store is durable |

**Pausing.** `Pause` and `Resume` hold back one collection. An `IRunCondition` holds back all of them: `RunSwitch` for what the host knows
(battery, metered network), `UserActivityCondition` for an active user. The package does not ask the operating system. A condition also
stops the running runs (`StopRunsOnCondition`); they continue from their last commit. A request with `IgnoreConditions` runs anyway.

**Stopping.** Cancelling the token of `RunAsync` ends the scheduler for good: it cannot be started again. To start again in the same process,
make a new `RunScheduler`, set the schedules and call `RunAsync`. To hold everything back for a while, for example while storage is moved, use
a `RunSwitch` condition and wait until `GetStatus().Running` is 0.

**After a restart.** `IScheduleStore` keeps the waiting run, its delay, the failures and the pause. The default is in memory: then the
journal alone tells which runs were interrupted and when the last one completed. With a `StoreSet`, use collection ids that differ between the
stores: the journal does not record the store.

**Watching folders.** `FileSystemChangeWatcher` reports only that something changed, because a run compares the whole folder anyway. When a
source is a single file, `WatchFolder.FileNames` limits the watch to it: files beside it and subfolders start no run.

| Case | What happens |
|---|---|
| Too many changes at once, events are lost | a run, which finds every change |
| A folder with thousands of files is moved or renamed | one run |
| Network drive | watched, and also rescanned every `UnwatchedRescanInterval` (15 min), because servers do not report every change |
| The folder cannot be watched (missing, system limit), or the watch breaks | rescanned at the same interval and tried again (`WatchRetry`); listed in `CollectionStatus.UnwatchedFolders` |
| `.git`, the ignored folder names and other file extensions of the `ScanPolicy` | no run. Ignore patterns are not applied: such a change starts a run that finds nothing |

**Events and status.** `SchedulerOptions.Events` receives `RunQueued`, `RunStarted`, `RunProgressed` and `RunEnded` one at a time and in this order
for each run, and `RunConditionsChanged`, `WatchingChanged`, `RunSkippedUnchanged` and `SchedulerPortFailed`. `GetStatus()` shows every collection now.

**Time.** All delays use elapsed time, so changing the date or time of day has no effect. `VirtualTimeProvider` of the Testing package replaces
the clock in tests.

## Without a host or a container

`ContextIndex.Engine.Hosting` is optional. Every other package with code works in an application without a generic host and without a service
container: its objects are made with `new` or a static factory, take their ports through options, and are disposed by the application.
`Starter` has no code; it brings `Hosting` with it, so an application that does not want it references the packages it needs one by one.

| Package | Made with | Third-party packages (the direct ones) |
|---|---|---|
| `Abstractions` | contracts: the application derives from them or implements them | none |
| `Engine` | `EngineBuilder.Create()...OpenAsync()` | none |
| `Store.Sqlite` | `new SqliteIndexStore(path)` | Microsoft.Data.Sqlite, Dapper |
| `Store.PostgreSql` | `new PostgreSqlIndexStore(dataSource)` | Npgsql |
| `Analyzers.Documents` | `DocumentAnalyzers.Create()` | AngleSharp |
| `Analyzers.Code` | `CodeAnalyzers.Create()` | Microsoft.CodeAnalysis.CSharp, TreeSitter.DotNet |
| `Analyzers.Pdf` | `PdfAnalyzers.Create()` | PdfPig |
| `Models` | `ModelInstaller.OpenAsync(options)`, `new HuggingFaceClient(http)` | none |
| `Embeddings.Onnx` | `new OnnxEmbeddingProvider(model, source)` | Microsoft.ML.OnnxRuntime.Managed |
| `Chat` | `new ChatOrchestrator(model, options)` | none |
| `Chat.LlamaCpp` | `LlamaCppChatModel.OpenAsync(options)` | LLamaSharp |
| `Chat.OpenAICompatible` | `new OpenAICompatibleChatModel(options)`, `new OllamaChatModel(options)` | none |
| `Scheduling` | `new RunScheduler(new EngineRunExecutor(engine))`, then `RunAsync(ct)` | none |
| `WebSearch` | `new SearxngSearchProvider(options)`, `new WebPageFetcher(options)`, `new WebSearchService(provider, fetcher)` | AngleSharp |
| `Testing` | `new InMemoryIndexStore()` | xunit.v3.assert, xunit.v3.extensibility.core |

None of them depends on `Microsoft.Extensions.Hosting`, directly or through another package, and none names a type of the host or the container.
Two third-party libraries refer to abstractions of `Microsoft.Extensions`: `Npgsql` to those of dependency injection and logging, `LLamaSharp` to
those of logging and AI. They need no host and no container. All but `Microsoft.Extensions.AI.Abstractions`, a package that comes with LLamaSharp,
are part of .NET 11.

`tests/ContextIndex.Engine.NoHost.Tests` keeps it so. It reads the project files and the compiled assemblies (the abstractions of the host are part
of .NET 11, so a package could use them without a reference), and creates the objects of the table; for `Embeddings.Onnx` and
`Chat.LlamaCpp` only up to the message that the model is missing.

## Running in a generic host

`AddContextIndexEngine` (package `ContextIndex.Engine.Hosting`) registers one engine in the service container of a generic host; the README of
the package has an example. The application registers the store as a singleton: `IndexStoreBase` or `StoreSet`.

**What the container has.** `EngineHost`, `IndexEngine`, `RunScheduler`, `EngineOptions`, `SchedulerOptions` and `IRunJournal` (in memory unless the
application registers one), all singletons. `IndexEngine` and `RunScheduler` exist from the start of the host on. A service that is created
earlier, such as another hosted service, takes `EngineHost` and reads `Engine` in its `StartAsync`.

**Ports.** These are used when the application registers them as singletons: `IRunJournal`, `IWriteLease`, `IEngineEventSink`, `IRunExecutor`,
`IScheduleStore`, `IRunConsent`, every `IRunCondition`, `IChangeWatcher`, `TimeProvider`. A `StoreSet` has its own options and gets none of them.

**Search by meaning.** An `IEmbeddingProvider` registered as a singleton is used as with `EngineBuilder.UseEmbeddings`: new passages get
their vectors after every run, and the search in the registered `IndexStoreBase` embeds the query with it, also when `ConfigureEngine` sets
`EmbedderFor`. For a `StoreSet` the application sets `StoreSetOptions.EmbedderFor` too. The container disposes the provider after the engine.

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
- `ConnectionFilter` of `WebPageFetcherOptions` and `SearxngOptions` lets the application refuse connections the rules allow, for example to public
  addresses of its own company. It gets host, port and address of every new connection, also after a redirect, and can only refuse
  (`WebAddressBlocked`); `InternalTargets` is what opens a server. When it throws, nothing is connected (`WebRequestFailed`).
- `SearxngOptions.BaseUrl` may lie in the own network. If somebody names it who may not decide that, set
  `ConnectionFilter = target => WebAddresses.IsPublic(target.Address)`.
- `WebAddresses.IsPublic(address)` is the same rule for the connections an application opens itself. Check in
  `SocketsHttpHandler.ConnectCallback` and connect to the checked address, not to the name; turn the proxy off (`UseProxy = false`).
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

## Signed editions

A publisher signs an index as one file, and every reader can check who published it and that nobody changed it since. Part of the SQLite store; no
further package is needed.

```csharp
// The publisher
IEditionSigner signer = new EcdsaEditionSigner(privateKey);      // or your own, for a vault or a smart card
await store.SealSignedAsync("rivers.edition", new EditionSigningOptions("Example University Press", signer), ct);

// The reader: the keys come from the application, never from the file
TrustedEditionKey[] trusted = [new(EditionPublicKey.FromPem(publisherPem), "Example University Press")];
EditionVerification result = await EditionVerifier.VerifyAsync(path, trusted, cancellationToken: ct);
if (result.IsValid) Show(result.Publisher, result.Manifest!.CreatedAt);
```

| A valid edition proves | It does not prove |
|---|---|
| the holder of the publisher's private key signed it | that the content is true, complete, current or licensed |
| the content is the one that was signed: documents, passages, vectors, search index, all definitions | that the host's trust list is right: whoever can change that list decides who is trusted |
| | the time: it comes from the clock of the signer |

**Not copy protection.** Everybody who has the file can read and copy it, and can make an unsigned or differently signed file from its content.
Digital rights management is out of scope, and an edition is not encrypted.

**Opening does not verify.** `OpenAsync` refuses only a sealed file with another schema (`StoreDamaged`), because a schema is code. The host
verifies first and decides what it does with a file that is not `Valid`.

| Status | Meaning | What an application should do |
|---|---|---|
| `Valid` | signed with a trusted key and unchanged | show `EditionVerification.Publisher` |
| `Unsigned` | no signature; also what remains when somebody removes it | treat like a file from an unknown person |
| `UnknownKey` | signed, but the key is not in the trust list | the same; never show the name in the file as the publisher |
| `ContentChanged` | rows, definitions or the file differ from what was signed, or a journal lies beside the file | refuse |
| `SignatureInvalid` | signature, manifest and key do not belong together | refuse |
| `KeyRevoked` | the host marked the key as revoked | refuse |
| `Expired` | signed outside the period of the key (`SignedFrom`, `SignedUntil`) | refuse, or ask for a newer edition |
| `SchemaMismatch` | another schema version or manifest format | ask for an edition for this version of the application |

A file that is no sealed edition at all fails with `StoreNotSealed`, one that cannot be read with `StoreAccessFailed`. `Detail` gives the reason
in English for a log, without content or paths.

**What is signed.** The table `edition_manifest` has one row: the manifest (JSON) and the signature over exactly these bytes. The manifest names
publisher, key id, time (UTC), versions of engine and schema, the collections with the numbers of documents and passages, the number
of vectors, the hash of all definitions and the hash of all rows. Collections have the ids the host searches with; a version that an
unconfirmed rebuild left in the index appears under its stored id, so confirm rebuilds before publishing.

**The full check** reads every row of every table in the order of its key and computes the hash again, after SQLite has checked the structure and
every index (`integrity_check`). The tables behind the keyword search are included, so a passage cannot be hidden from the search either. Any table,
index, view or trigger that the engine does not write is refused. Memory is limited by a page cache of 16 MiB and the longest single value,
whatever the size of the file ([measurement](MEASUREMENTS.md#signed-editions)). A signed edition cannot have a text or blob above 64 MiB. Bytes
that SQLite does not use, such as the free space of a page, are not signed, because nothing reads them.

**Models and parts.** The manifest of a valid edition also says which vectors and which content it has:

- `EmbeddingModels`: per model the name the vectors are stored under, their length and number, and the collections that have them. When the
  engine embedded them, the name is a `VectorSpace.Id`, and `Space` gives the model and its revision, so a host knows what to load for a search.
  Every model with vectors in the edition is listed, also one whose vectors a change of the model left behind. A name of the application itself
  is listed as it is; it then has to say model and revision.
- `Parts`: SHA-256 and size for each role of `EditionPartRoles`. An edition is one file, so a part is not a file: it is the hash over the rows
  of the tables of that role, in the same form as the content hash, and the size is the length of that form, not the space in the file. A host
  can compare two editions part by part, and `ChangedParts` says which part of a damaged or changed file differs.

The manifest cannot contain its own hash; `ManifestSha256` and `ManifestSizeBytes` of the result give it. Both lists are null for an edition
that an earlier version signed. An earlier version does not accept an edition with them (`SignatureInvalid`).

**The fast check.** `ComputeFileHash` returns the SHA-256 of a valid file. The host keeps it in its own data and passes it as `KnownFileHash` next time.
Key, revocation and signature are then checked as always, but the rows are not read again while the file has this hash. It is as strong as
the place where the host keeps the hash; the full check needs no such place. Use the full check when a file arrives.

**Between check and opening** nobody else may be able to write to the file. Copy an edition into a folder of the application first, then verify the
copy and open the same copy.

**Keys.** ECDSA on the curve P-256 with SHA-256. The key id is the SHA-256 of the public key, so it cannot be chosen; publishers announce it. The
engine never sees, stores or logs a private key: `IEditionSigner` gets the bytes to sign and returns 64 bytes (r and s; a service that returns
the DER form needs a conversion).

| Event | Trust list of the host |
|---|---|
| A publisher replaces a key | add the new key with `SignedFrom`, set `SignedUntil` on the old one; old editions stay valid |
| A private key is stolen or lost | `IsRevoked`: no edition with this key counts any more, also older ones, because a thief writes any date. The publisher signs again |
| The host no longer trusts a publisher | remove the entry |

**Distributing the trust list** is the task of the host. The simplest way is a list in the application, updated with it. A host that needs revocations
sooner can load a signed list: JSON with a version number that only rises, an expiry date, and per entry the public key (PEM), publisher, `signedFrom`,
`signedUntil` and `isRevoked`, signed with a separate key that is built into the application, over a prefix of its own. The host refuses a list
with a lower version than the last one, and an expired one. This format is only described here; the engine does not implement it.

**Command line.** `tools/ContextIndex.Engine.EditionTool` (not a package) has `keygen`, `sign`, `export-postgres`, `verify` and `inspect`:

```
dotnet run --project tools/ContextIndex.Engine.EditionTool -- verify --edition rivers.edition --trust "Example University Press=press.pub.pem"
```

`keygen` writes the private key only to the file you name, never replaces a file, and warns. `--password-env` encrypts it with a password from an
environment variable. `inspect` shows what a file says about itself without checking it.

**Other stores.** A PostgreSQL index is copied into an SQLite store and signed there ("[A signed edition of a PostgreSQL
index](#a-signed-edition-of-a-postgresql-index)"). In a running database the administrator can change
everything, so a signature over its rows would prove nothing the next moment; there the permissions of the database protect the content.

## PostgreSQL store

`PostgreSqlIndexStore` keeps one index, with any number of collections, in one schema. It passes the same contract tests as the SQLite store and
ranks keywords by the same formula for a query without a language. The data source belongs to the host: the store never sees a connection string, and
several stores can share one pool.

**Words.** The store splits text into words itself, at the same places as the SQLite store, and writes them into a `tsvector` column with a
GIN index. PostgreSQL's own parser would keep paths, host names and versions as one word. Hits are ranked by BM25.

**What counts for the ranking.** How rare a word is, how long a passage is on average and which words are common
(`KeywordQuery.LeaveOutCommonTerms`) are counted over the searched collections (`SearchFilter.CollectionIds`), taken together. Another
collection in the same index changes nothing. The SQLite store counts over its whole file, so the two give the same scores when the index has one
collection or the search names all of them.

**Languages.** The text search configuration is chosen by a language code, never guessed from the text:

| | Language from | Effect |
|---|---|---|
| a document | `IndexDocument.Language` (`de`, `de-AT`, `ar`, …) | besides its exact words, the stems of PostgreSQL's dictionary for this language are indexed (`german_stem`, `arabic_stem`, …) |
| a query | `SearchQuery.TextLanguage`, `KeywordQuery.Language` | also finds other forms of a word, in documents of the same language only |

- A stem is stored with its language (`de/haus`), so it never meets a word or a stem of another language. A query in German finds *Häuser* for
  *Haus* in German documents; in all other documents it finds the exact word.
- An exact word counts fully, another form of it half. Stop words have no stem and are found as exact words.
- Without a language, with an unknown one, or with one the server has no dictionary for, only exact words are searched.
- Languages: ar, ca, da, de, el, en, es, et, eu, fi, fr, ga, hi, hu, hy, id, it, lt, ne, nl, no (nb, nn), pt, ro, ru, sr, sv, ta, tr, yi. Older servers
  have fewer dictionaries.
- The beginning of a word (`KeywordQuery.PrefixTerms`) finds exact words, never stems.
- Arabic marks and the tatweel are removed by the engine before the store sees the words (`KeywordText`), as for every store.
- A language that changes while the text stays the same rewrites only the stems; chunks and vectors stay.

**Vectors.** Text search configurations and vectors never mix. Vectors are stored per model name and dimension count, and a search compares
only vectors of the model in the query; no language takes part. The vector space of a collection is recorded in the index
(`VectorSpaceGuard`) and does not change with a document's language or a query's. By default the server compares the query with every
vector, so results are exact. `ApproximateVectorSearchThreshold` allows an HNSW index for models with more vectors than the threshold,
built by `MaintainVectorIndexAsync`: faster on large indexes, but it can miss near hits. It needs pgvector 0.8 and at most 2,000 dimensions.

**Writes.** One writer at a time per collection, in all processes; writes to different collections run at the same time. A write that has to wait
longer than `WriteLockTimeout` fails with `StoreBusy`. Some writes concern the whole index and wait for all others: `PruneEmbeddingsAsync`,
`SetFormatFingerprintAsync`, a reset, the first facts of an index and building an HNSW index. Every running write holds one connection of the
pool. Dozens of collections belong in one schema; what a schema for each costs is in `docs/LIMITS.md`, "Many collections in PostgreSQL". Pass
a `PostgreSqlWriteLease` to `EngineBuilder.UseWriteLease` when several processes index the same collections.

**Read snapshots.** A snapshot holds a `REPEATABLE READ` transaction on one connection. Each read of it uses another connection, so reads run
side by side. Writers are not blocked. An unused snapshot is closed after `PostgreSqlReadSnapshotOptions.IdleTimeout`.

**A role that can only read.** A host that only searches opens the store with `StoreOpenMode.ReadOnly` (or `StoreUpgradePolicy.NoUpgrades`)
and needs no right to write. The owner of the schema creates and upgrades the index; then an administrator, or the owner where it may, runs
this for a schema `books_index` of the database `app`, owned by `contextindex_owner`:

```sql
CREATE ROLE contextindex_reader LOGIN PASSWORD '<a password of its own>';
GRANT CONNECT ON DATABASE app TO contextindex_reader;
GRANT USAGE ON SCHEMA books_index TO contextindex_reader;
GRANT SELECT ON ALL TABLES IN SCHEMA books_index TO contextindex_reader;
-- Tables that the owner creates later, for example those of the facts or of a newer engine.
ALTER DEFAULT PRIVILEGES FOR ROLE contextindex_owner IN SCHEMA books_index GRANT SELECT ON TABLES TO contextindex_reader;
-- A second line of defence: the sessions of the role start read-only.
ALTER ROLE contextindex_reader SET default_transaction_read_only = on;
```

- Run the statements again for every further schema. `ALTER DEFAULT PRIVILEGES` counts only for tables that the named role creates.
- The `vector` extension is usually in the schema `public`, which every role may use. Where that right was revoked, or the extension lies
  in another schema, add `GRANT USAGE ON SCHEMA <its schema> TO contextindex_reader`.
- No right on sequences or functions is needed. Searches, read snapshots and `CollectionCopy` work with these rights.
- An index of an older version is not converted by this role: the open fails with `StoreSchemaOutdated` until the owner has opened it.
- A `PostgreSqlRunJournal` creates its table at the first use and writes each run, so a search-only host does not add one. To read the
  history, the table has to exist already.

### A signed edition of a PostgreSQL index

The command line reads the index with the role above, copies it into a temporary SQLite index beside the edition, signs that as a
[signed edition](#signed-editions) and removes the temporary file. The connection string comes from an environment variable:

```
dotnet run --project tools/ContextIndex.Engine.EditionTool -- export-postgres --connection-env BOOKS_DB --schema books_index --collection rivers --edition rivers.edition --key press.key.pem --publisher "Example University Press" --password-env KEY_PASSWORD
```

An application does the same with `CollectionCopy.CopyAsync` (`ContextIndex.Engine`) and `SealSignedAsync`:

<!-- snippet: params NpgsqlDataSource dataSource, string temporaryPath, IEditionSigner signer -->
```csharp
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.PostgreSql;
using ContextIndex.Engine.Store.Sqlite;
using ContextIndex.Engine.Stores;
using Npgsql;

await using var postgres = new PostgreSqlIndexStore(dataSource, "books_index");
await postgres.OpenAsync(StoreOpenMode.ReadOnly);
await using var copy = new SqliteIndexStore(temporaryPath);
await copy.OpenAsync();
await CollectionCopy.CopyAsync(postgres, copy, ["rivers"]);
await copy.SealSignedAsync("rivers.edition", new EditionSigningOptions("Example University Press", signer));
// Afterwards dispose the store and delete temporaryPath: it holds the text.
```

- Copied: documents with passages, vectors and facts, the graphs, the format of the index, and per collection the vector space, the sources
  and the version in use. Nothing is chunked or embedded again. Not copied: run journals, conversations and meta data of the host; name
  further keys with `metaKeys` (`--meta-key`), for example `engine.probe-vectors.` followed by `OnnxEmbeddingProvider.ProbeKey`.
- The collections are named one by one. All of them are read at one moment, while the index may be written to.
- Of a rebuilt collection only the version in use is copied; the manifest lists it, and a host searches it, by the collection id.
- The edition holds the text unencrypted, also when the source is a `ValueProtectingIndexStore`.

**Differences from the SQLite store.** There are no sealed editions: they are files. Vectors must consist of finite numbers. Words
longer than 2,046 bytes are not in the keyword index.

**Tests.** Set `CONTEXTINDEX_TEST_POSTGRES` to a connection string whose user may create databases and extensions. A run creates one database with a
random name and drops it at the end. Without the variable, or when the server does not answer, these tests are skipped.

## Encrypting stored values

`ValueProtectingIndexStore` (`ContextIndex.Engine.Abstractions`) decorates any store, the SQLite, PostgreSQL and in-memory ones or one of
your own, so that the values it keeps are encrypted at rest. The stores are not changed: without the decorator they write exactly what they
wrote before. The host owns the key and gives the cipher as an `IStoreValueCodec`; `AesGcmStoreValueCodec` is the engine's (AES-256-GCM,
HMAC-SHA-256, three keys derived from one 32-byte key with HKDF). The engine never stores, logs or derives the host's key.

```csharp
using var codec = new AesGcmStoreValueCodec(dataKey);   // 32 bytes from the host's own key store
await using var engine = await EngineBuilder.Create()
    .UseStore(new ValueProtectingIndexStore(new SqliteIndexStore(path), codec))
    .OpenAsync(ct);
```

**What is encrypted and what stays plain.**

| Value | In the store | Why |
|---|---|---|
| passage text, its keyword text (`SearchText`), document attribute values, graph node labels | encrypted, a new random nonce per write | nothing in the store reads them |
| content hash of a document, hash of a passage, title, every heading of the heading path | encrypted deterministically: equal values give equal cipher texts (titles and headings: random with `RandomizeTitlesAndHeadings`) | the store compares them: an unchanged document keeps its passages and vectors, sections are grouped by heading, deduplication copies a vector by hash, heading path and title |
| keyword index | one keyed token per word (24 letters a to p), in the order of the words; query terms become the same tokens | the store's own full-text index and ranking work unchanged, without plain text |
| facts: key, target, parent, name, the lower case form of the name, key of a link | encrypted deterministically | the store finds facts by whole values |
| facts: attribute values | encrypted, a new random nonce per write | nothing in the store reads them |
| facts: kind, producer, version, problem, certainty, ordinal, lines, page, attribute names, state and collection of a link | plain | the store filters by them |
| collection, source and store ids, document keys, kinds, languages, change tokens, analyzer fingerprints, attribute names, ordinals, lines, pages, names of meta values, graph node ids and kinds | plain | the store filters, joins, orders, sweeps or finds by them |
| document keys | plain; with `ProtectDocumentKeys` encrypted deterministically | the store finds and sweeps documents by the whole key |
| meta values | plain; with `ProtectMetaValues` encrypted, a new random nonce per write | nothing in the store reads them, except its id and the generations, which stay plain |
| vectors | plain; with `ProtectVectors` encrypted, a new random nonce per write | the store cannot rank an encrypted vector; the engine then ranks the decrypted ones in memory |

So a file or a schema shows which documents exist (their keys), their sizes and how many passages they have, which passages share a heading or a
hash, and how often each keyword token is used, but not the words. Choose document keys that are not secret themselves (for example an id
instead of a name), or protect them. Vectors are plain numbers: an attacker with the same embedding model can test guesses against them.
Protect them as well, or use whole-disk or database encryption, when that matters.

### Nothing readable in the file

```csharp
var store = new SqliteIndexStore(path)
{
    KeywordIndex = SqliteKeywordIndexLocation.Memory,    // no words and no tokens in the file
    SecureDelete = true,                                 // deleted content is overwritten with zeros
    TrustedSchema = false,                               // SQLite does not trust definitions somebody added to the file
    BeforeReset = async (old, ct) => await old.CopyToAsync(backupPath, ct),
};
var protecting = new ValueProtectingIndexStore(store, codec)
{
    Options = new ValueProtectionOptions { ProtectVectors = true, ProtectMetaValues = true, ProtectDocumentKeys = true },
};
```

- **The options are part of the store.** The first writable open records them with the check value of the key. An open with other options
  fails with `StoreProtectionMismatch`, and an engine older than the options refuses the store too. To change them, export the collections into a
  new store or index them again. All are off by default, and such a store has the format it had before.
- **Vectors.** The store keeps opaque numbers, a third more of them than the vector has, and reports `VectorSearch` as not supported.
  `InMemoryVectorIndex` reads and decrypts them like any other vectors, so ranking and results are the same. An approximate index of the
  PostgreSQL store has no use for them: leave `ApproximateVectorSearchThreshold` unset.
- **Titles and headings.** By default two documents with the same title have the same cipher text. With `RandomizeTitlesAndHeadings` they do
  not: the decorator then builds the sections of a document itself (it reads the passages), and deduplication copies no vector to a passage that
  has a title or headings, so it is embedded again. Equal titles and headings can still be seen in two places: their keyword tokens, unless the
  keyword index is in memory (below), and the names of facts, which stay deterministic. Passage and content hashes stay deterministic too.
- **Meta values.** The checkpoint of a run has the key of a document; this option hides it. The *names* of the values stay plain, so choose
  collection ids that are not secret.
- **Document keys.** Equal keys give equal cipher texts within one key of the codec, also across collections. `ListDocumentsAsync`, the sweep,
  deletes and imports take and give the plain keys.
- **What stays visible:** how many documents and passages there are, their sizes, kinds, languages, change tokens, attribute *names*, times and
  ordinals, the ids of collections and sources, and which passages share a hash or a heading.
- **Keyword index in memory.** It is built from every passage when the store opens and follows later writes, also those of another process, at the
  next search. Hits, order and scores are those of the index in the file. `docs/LIMITS.md` has the time and memory for large
  collections. With the protecting decorator the tokens are not needed and not written; the store below then ranks real words, and its language
  rules apply again. A file is made for one location: an index without passages is changed when it opens, any other fails with
  `StoreKeywordIndexMismatch`. A read-only open may build the index in memory over a file that has one.
- **`SecureDelete`** sets `PRAGMA secure_delete` and the same setting of the keyword index. Older pages can stay in the write-ahead log until the last
  connection closes, and a drive keeps its own copies: use disk encryption as well. The side files (`SqliteRunJournal`,
  `SqliteConversationStore`) do not have these options.
- **`BeforeReset`** runs before a damaged index of an older schema version is emptied, while the write lock is held; an index that can be upgraded
  is upgraded and nothing is emptied. `CopyToAsync` writes one complete file and never replaces one. When the callback throws, the index stays as it
  is and the open fails with that exception. The copy is as protected as the index was.
- **A codec of your own** can implement `Protect` and `Unprotect` with a context (`vector:<model>`, `meta:<name>`, `document-key`) and bind it, so
  that a value copied to another place is refused. The default implementations ignore the context.

**Search.** With the keyword index in the store, keyword search finds whole words (letters, digits and marks; any case), ranks them as the store
does without the decorator, and never sends a word of the query to the store. The store's stemming and language rules no longer apply: PostgreSQL
finds *Häuser* only for *Häuser*, not for *Haus*, and a term of `KeywordQuery.PrefixTerms` finds only the whole word. With the keyword index in memory
the store searches the words themselves, also by their beginnings. Vector search, hybrid search, filters and read snapshots work as without the decorator; the reader of a held
snapshot decrypts too. The test projects run the contract tests of `ContextIndex.Engine.Testing` through the decorator over all three stores
(`Protected…ContractTests`); use the same pattern for a decorator of your own.

**Facts.** A query by key, target, parent or whole name uses the index of the store as without the decorator. The beginning or a part of a name
cannot be compared in the store: the decorator reads the facts that match the other conditions page by page and compares the decrypted names.
Give such a query a kind, a source or a document.

**Keys.** The first writable open stores a check value in meta (`ValueProtectingIndexStore.KeyCheckMetaKey`). Opening with another key fails
with `StoreKeyMismatch`; a value that cannot be decrypted (written without the decorator, with another key, or damaged) fails the read with
`StoreValueUnreadable`. Neither message contains a value. To move to a new key, or to protect a store that was written without the
decorator, export the collections from the old store and import them into a new protected one (feature `Transfer`: SQLite and PostgreSQL),
or index them from their sources into a new protected store (`IndexBuilder`, or a sync with the new store); then replace the old store. Vectors
move with an export; an index from the sources computes them again. `RebuildAsync` does not change the key: it rebuilds inside the same store.

**Cost.** Writing 10,000 passages took 2.1 times as long, reading all of them back 2.4 times; a keyword search took about as long (median
2.1 ms plain, 2.4 ms protected) and found the same passages in the same order; the SQLite file was 1.75 times as large, mostly because of the
keyword tokens and the Base64 cipher texts (`docs/MEASUREMENTS.md`, "Value protection").


## Facts

A fact is something a document *states*: that a thing exists, or that one thing relates to another. The index stores facts with the document they
come from, and they change and go with it in one transaction. The application defines what they mean; the engine knows no kinds and compares
keys as they are. The design is in `proposals/FACTS.md`; a small program that uses all of it is [samples/Facts](../samples/Facts/README.md).

**Facts from the index run.** An `IFactExtractor` of the application finds facts in the text of a document. The run calls it after the analyzer
and stores what it finds with the document:

```csharp
public sealed class RecipeFacts : IFactExtractor
{
    public string Id => "kitchen";                  // the producer
    public string Version => "1";                   // change it when the same text gives other facts
    public bool Reads(string kind) => kind == DocumentKind.Markdown;

    public ValueTask<IReadOnlyList<DocumentFact>> ExtractAsync(FactDocument document, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<DocumentFact>>(
    [
        new("recipe", "soup/lentil") { Name = "Lentil soup", Lines = new LineRange(1, 12) },
        new("uses", "soup/lentil") { Target = "ingredient/cumin", Lines = new LineRange(4, 4), Certainty = 80 },
    ]);
}

await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore(path))
    .AddFactExtractors([new RecipeFacts()])
    .OpenAsync(ct);
```

- Give lines of `FactDocument.Text`. The run adds the passage and the page, and removes the lines when they are not lines of the source (a PDF or
  Word file), so every fact with a place leads to a citation.
- An analyzer that sees facts while it parses gives them in `AnalyzedDocument.Facts` and sets `IDocumentAnalyzer.FactsVersion`. The analyzers of
  the engine give none.
- Every producer needs an id of its own; two with the same id are an `ArgumentException` when the engine opens.

| Document | The run |
|---|---|
| unchanged, all sets there in the current version | skips it without reading, as without facts |
| unchanged, a set is missing or has another version | reads it and asks only the producers whose set is missing; passages and vectors stay |
| changed | writes text and facts together; all older sets go, those of the application too |
| cannot be read now | keeps the older version with its facts |

A new extractor, or a new version of one, therefore reads the documents of its kinds once and never costs a vector. The sets of an extractor that
is no longer configured stay until their document changes; `DeleteFactSetsAsync` removes them at once.

**Problems with facts do not make a run fail**, and the text of the document is indexed. `SyncResult.FactProblems` names the document and the code,
`SyncResult.FactSets` counts the sets that were written.

| Code | When | The next run |
|---|---|---|
| `FactsFailed`, `FactsTimeout` | the extractor threw, or took longer than `IndexPipelineOptions.MaxAnalysisTime` | asks again |
| `FactInvalid`, `FactsTooMany` | a rule of `FactRules` is broken, a kind begins with `engine.` (allowed only for `SectionFactExtractor`), or there are more than `IndexPipelineOptions.MaxFactsPerDocument` facts | does not ask again until the document or the version changes |
| `FactsTextTooLarge` | the document is above `MaxBufferedBytes` and never complete in memory, or too large for its analyzer | the same |

A store without the feature, or one that may not create the tables, is indexed without facts, and `StoreFeatureUnavailable` says so once.

**Facts from the application.** What needs several documents, a model or much time is written later, straight into the store:

```csharp
// The store has its own id for a collection after a rebuild.
var recipes = await engine.GetStoredCollectionIdAsync("recipes", cancellationToken: ct);
// What is missing: documents without the facts of this producer in this version.
var pending = await engine.Store!.GetPendingFactsPageAsync(recipes, "tasters", "1", null, 100, ct);
foreach (var document in pending.Items)
{
    // The content hash says which text the facts were made from.
    var set = new FactSet("tasters", "1", [new DocumentFact("verdict", "soup/lentil") { Name = "good" }]);
    await engine.Store.ReplaceFactSetsAsync(recipes, [new FactSetWrite(document.SourceId, document.Key, document.ContentHash, set)], ct);
}
```

**In a rebuild** (`RebuildAsync`) extractors and analyzers make their facts again. What the application added is copied before the new version comes into
use, for every document whose content is the same:

| | In the new version |
|---|---|
| sets of the application, with links, attributes and problems | copied. `DocumentFact.PassageOrdinal` is found again from the lines; without lines it is null, because passages may have moved |
| links it set on relations of an extractor or analyzer | kept while the version of that producer is the same |
| sets of a document whose content changed | pending. `RebuildResult.PendingFactSets` counts them; they do not stop the rebuild |
| facts of a document that is gone | gone |

The copy reads the old version like an export, vectors included, but only when there is something to copy. A store without `StoreFeature.Transfer` copies
nothing, and all sets are pending. The ids of facts are new after a rebuild. `RevertRebuildAsync` brings the old version back with its facts.

**Numbered sections.** "Section 4.2" is how people refer to a part of a contract or a manual. `SectionFactExtractor` makes one fact for every heading
that begins with a number. It is off until you add it, and needs an analyzer that finds headings (`Analyzers.Documents`):

```csharp
await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore(path))
    .AddAnalyzers(DocumentAnalyzers.Create())
    .AddFactExtractors([new SectionFactExtractor()])
    .OpenAsync(ct);
// ... "4.2" in all contracts:
var sections = await engine.FindFactsAsync(
    new FactQuery(new SearchFilter(["contracts"])) { Kinds = [SectionFactExtractor.SectionKind], Keys = ["4.2"] }, cancellationToken: ct);
```

- The key is the number as written without a final dot (`4.2`, `A.1`, `§ 12`), the name the title without it, the parent the section around it. The lines
  go to the next heading of the same or a higher level, and the attribute `level` is the level of the heading.
- `SectionFactOptions.IncludeUnnumbered` adds headings without a number, with the key `line:<n>`. Changing it reads the documents once more.
- `Section 4.2`, `A. Scope` and `IV. Results` count as unnumbered, and so does a number in Markdown emphasis (`**4.2** Scope`). Numbers that Word computes
  from a list style are not in the text the analyzer reads.
- Only this extractor may use the kind `engine.section`.

**A set belongs to a producer and a document.** `ReplaceFactSetsAsync` replaces the set of that producer and leaves those of others alone. Write in
batches of documents: every write is one transaction and raises the generation of the collection. A set is refused as a whole, and the older one
stays, when it breaks a rule of `FactRules` (`FactInvalid`, `FactsTooMany`) or was made from another content than the stored one (`FactsOutdated`).
An empty set says "read, found nothing", so the document is no longer pending. The limits are in `LIMITS.md`.

| Written with `UpsertDocumentsAsync` or `UpsertStreamedDocumentAsync` | The facts |
|---|---|
| the same content hash and analyzer fingerprint, no `IndexDocument.FactSets` | stay |
| the same, with sets | the given sets replace those of the same producers; passages and vectors stay |
| another content hash or fingerprint | all old sets go, only the given ones remain |

**Queries.** `IndexEngine.FindFactsAsync` takes and returns the collection ids of the application, also after a rebuild; the member of the store with the
same name uses stored ids.

```csharp
var kitchen = new SearchFilter(["recipes", "suppliers"]);      // the collections the reader may see
var users = await engine.FindFactsAsync(new FactQuery(kitchen) { Kinds = ["uses"], Targets = ["ingredient/cumin"] }, cancellationToken: ct);
```

All conditions of `FactQuery` must hold; the values inside a list are alternatives. Facts come in the order of their ids, in pages
(`FactPage.NextCursor`). Keys, targets, parents, whole names and beginnings of names use an index. `FactNameMatch.Contains` reads the names of all
facts that match the other conditions.

**Walks.** `IndexEngine.WalkFactsAsync` follows relations level by level, forwards, backwards or both, also from one collection into another:

```csharp
var graph = await engine.WalkFactsAsync(
    new FactWalk(kitchen, [new FactNode("suppliers", "supplier/spice-market")]) { Kinds = ["sells", "uses"], MaxDepth = 2 }, cancellationToken: ct);
foreach (var node in graph.Nodes)                              // nearest first, with depth and the certainty of the path
```

- A relation leads to its link. Without one it leads to the declarations of its target in its own collection, and when there are none, to those in the
  other collections of the filter. A target that nothing declares is reported and not followed.
- A walk has at most 8 levels and 10,000 relations (`MaxDepth`, `MaxRelations`; 1 and 1,000 without a value). A common key can have far more: the
  walk then ends with `FactGraph.IsTruncated`, and all levels before the last one are complete. Filter by `Kinds` and `MinCertainty` to stay below.
- It reads one state of a store with native read snapshots, which both stores of the engine have.
- The nodes are keys. One query with `Keys` and `Shape = FactShape.Declarations` gives their names. Times are in `MEASUREMENTS.md`, "Facts of a
  document".

**Links.** Where a text names something else than its key (a short name, an alias), the application decides what is meant and records it on the
relation:

```csharp
var open = await engine.FindFactsAsync(new FactQuery(kitchen) { Unlinked = true }, cancellationToken: ct);      // the work list
var link = new FactLink("alias") { CollectionId = "suppliers", Key = "ingredient/turmeric" };
await engine.Store!.SetFactLinksAsync(recipes, [new FactLinkUpdate(open.Items[0].Id, link)], ct);
```

- An extractor can give links too (`DocumentFact.Link`). A changed document has new, undecided relations, so a linker only looks at those.
- A link names the collection as the application does, so it stays right when the target is rebuilt. When the target is deleted, the link leads to
  nothing; `FactQuery.LinkedCollectionIds` finds the links to a removed collection.
- **Give a query or a walk the collections the reader may see.** A link that leads elsewhere is left out (`StoredFact.IsLinkHidden`), matches no condition
  and is not followed, because its key alone can tell something.

**An index without facts does not change.** The first write of facts creates the tables, with a version of their own (`facts_version` in
`store_props`); the schema version stays and no index is built again. A store opened with `StoreUpgradePolicy.NoUpgrades` never creates them: writing
facts then fails with `StoreSchemaMissing`. Open the index once with a user who may create tables, and write facts. Facts of a newer engine fail
with `StoreSchemaNewer`; everything else keeps working.

**An older engine on the same index** knows nothing of facts and may change a document without them. The stores notice it by the generation of the
collection: its facts are no longer returned, the next write discards them and publishes `FactSetsDiscarded` to `SqliteIndexStore.Events` or
`PostgreSqlIndexStore.Events`, and they are pending again.

**Editions and transfer.** An edition carries the facts, and they are part of its signed content. An edition with facts is refused by the
`EditionVerifier` of 0.1.0-preview.4 and older, because it has tables they do not know; one without facts has the format it had. `ExportAsync` and
`ImportAsync` carry sets and links; a store without the feature imports the documents without their facts.

**A store or decorator of your own.** `StoreFeature.Facts` is an optional feature; without it the members throw
`StoreFeatureNotSupportedException`. A store that returns `StoreCapabilities.AllNative` now claims facts: override the six `…FactSets…`,
`…Facts…` and `…FactLinks…` members, or set `Facts = CapabilityLevel.NotSupported`. `DelegatingIndexStore` passes facts on unchanged, so a decorator that
changes values has to override these members too. `FactStoreContractTests` (package `Testing`) checks a store with the feature.

**Facts are not trusted text.** Names and attributes come from documents. In a prompt, a query or a page, treat them like the text of a passage.

## Observing the engine: the event sink

`IEngineEventSink` (`ContextIndex.Engine.Abstractions`) is the only seam through which the engine reports what it does: index runs and their
stages, searches, model loads, PDF helper processes, rebuilds, scheduled runs, chat turns, web operations, errors and counts. It has one
method, `Publish(EngineEvent)`, called on the engine's thread; it must not block or throw. Without a sink (the default everywhere) nothing is
published, nothing is measured for it and nothing else changes.

**No content, guaranteed.** No event carries document text, a title, a document key, a path, a file or folder name, a query, a prompt, an
answer, an address or an exception message. An event holds only numbers, durations, times, flags, enum values, `Guid`s, and text of three
kinds, each listed by name in `EngineEventContract.TextProperties` (package `Testing`):

| Kind | Properties | What they hold |
|---|---|---|
| engine code | `ErrorCode` (also of `EmbeddingSchedulerIssue`), `ReasonCode`, `SchedulerPortFailed.Port`, `RebuildRequired.EngineFormat` | a constant of `EngineMessageCodes`, the type name of an exception, the name of a port interface, `EngineFormat.Current` |
| engine id | `InstanceId`, `PreviousInstanceId`, `CollectionRef.StoreId` | `StoreInfo.InstanceId`: 32 random hexadecimal digits |
| host id | `CollectionId`, `IndexingElsewhere.Holder`, `ModelInstallFinished.ModelId`, `EmbeddingDeviceMeasured.DeviceId`, `RunConditionsChanged.Blocking` | an id or name the host gave to the engine, returned as given |

The engine never fills a host id from content. A host that must not let its own names leave the machine (a database name used as a collection
id, a computer name as lease holder) gives the engine opaque ids, or maps them in its sink.

**Two checks prove it** (package `Testing`, usable in a host's own tests):

- `EngineEventContract.FindViolations(assemblies)` checks the shape of every public event type: a text property that is not listed, or a
  property of type `object`, `Exception` or any other type that can hold content, is reported. Every package with events runs it in its tests,
  so a new event with free text fails the build of the tests.
- `ContentScanningEventSink(markers)` looks for marker texts in every event it receives, in each text, in nested records and lists and in
  `ToString()`. `EventContentTests` runs a whole index run over a folder and files named by a marker, with the marker in texts, titles,
  queries and error messages, with refused, skipped and unreadable documents, a failing embedder and a failed run, over the in-memory, SQLite
  and PostgreSQL stores: the sink sees every run, stage and search and never the marker. The PDF, embedding and chat model tests do the same
  for their events.

**Where to give a sink, and what arrives.**

| Where | Events |
|---|---|
| `SqliteIndexStore.Events`, `PostgreSqlIndexStore.Events` | `FactSetsDiscarded` (why the stored facts of a collection were dropped) |
| `EngineBuilder.UseEvents`, `IndexBuilder.UseEvents`, `IndexRunnerOptions.Events` | `StageMeasured` per stage of a run, then one `IndexRunFinished` (run id, state, wall time, `RunCounts`, reason code); `StageMeasured` per search; `RebuildRequired`, `StoreUpgraded`, `IndexReset`, `StoreFeatureUnavailable`, `IndexingElsewhere`, `RebuildProgress`, `IndexSwapped` |
| `OnnxEmbeddingOptions.Events` | `ModelLoadMeasured` per load of the embedding model (outcome, duration, devices, GPU or not, error code) and `ModelUnloaded` (idle, requested, also by a budget that changes the devices, disposed, device lost). The devices of a pool count as one load. `EmbeddingLibraryChecked` before a provider library is loaded for a device (kind of the device, telemetry of the library) |
| `EmbeddingDispatcherOptions.Events`; `CollectionEmbedderOptions.Events` with a scheduler, so also the events of the engine | `EmbeddingDeviceMeasured` per device and run (passages, tokens, busy time, state) and `EmbeddingSchedulerIssue` |
| `LlamaCppModelOptions.Events` | the same two for the weights of a chat model (`ModelKind.Chat`); in a pool, `ModelUnloaded` also has the reason evicted |
| `PdfAnalyzerOptions.Events` | `PdfHelperStarted` (time until ready) and `PdfHelperEnded` (reason, documents read, lifetime) for every helper process |
| `ModelInstallerOptions.Events` | `ModelInstallFinished` |
| `ChatOptions.Events` | `ChatTurnMeasured` |
| `SchedulerOptions.Events` | `RunQueued`, `RunStarted`, `RunProgressed`, `RunEnded`, `RunConditionsChanged`, `WatchingChanged`, `SchedulerPortFailed` |
| `WebPageFetcher` and `SearxngSearchProvider` options | `WebOperationMeasured` |

There is no separate meter interface: `StageMeasured`, `IndexRunFinished`, `ModelLoadMeasured`, `PdfHelperEnded`, `ChatTurnMeasured` and
`WebOperationMeasured` are the timings, and a host that counts usage reads them from its sink. One sink object may be given everywhere.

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
  over several stores, and one per index run when `SyncOptions.Run` is set. `IndexPipeline` also reports `Parse` (opening, reading, decoding and analyzing), `Chunk`, and `Facts` when an extractor or analyzer made facts. Of a
  streamed document, the first reading counts as `Chunk` and the second as `Write`. `CollectionEmbedder` reports `Embed`, once per run.
- **Chat timing.** `ChatTurnMeasured` (package Chat) reports every turn once, also a cancelled or failed one: time to the first token, prompt
  processing, generation, search, approval and tools, and tokens per second. It contains no text.
- **Web timing.** `WebOperationMeasured` (package WebSearch) reports every search and every page once, also cancelled and failed ones: duration,
  waiting, bytes, redirects and the error code. It contains no address and no query.
- **Several stores.** `StoreSet` (`ContextIndex.Engine.Stores`) opens registered stores on demand, keeps a limited number open, closes idle
  ones, shares one memory limit for loaded vectors and answers one `SearchQuery` over all of them. A store that fails is listed in
  `StoreSetSearchResult.Failures`; the others still answer. Vector hits of the same embedding model (the same `QueryEmbedder.Model`, for
  example `VectorSpace.Id` with model and revision) are merged by score. Scores of different models are not comparable: each model is ranked by
  itself and the rankings are fused by rank. `StoreSetSearchResult.VectorModels` names the models; with more than one, do not compare `VectorScore`.
  Equal results are ordered before the page is cut ("Order of equal scores"), however fast each store answers. Keyword hits are merged by their rank
  in their store (scores of different indexes are not comparable) into one ranking: the best hit of every store, then the second ones. So
  the keyword search weighs as much as in one store, however many stores are searched. Call `UnregisterAsync` before renaming or deleting the folder of a store.
- **Sealed editions.** `SqliteIndexStore.SealAsync` writes a compact read-only copy of an index to one new file. It opens from a file, also
  in a folder without write access, or from a stream (read into memory, at most `MaxEditionStreamBytes`). Every write fails with
  `StoreReadOnly`, opening it for writing with `StoreSealed`, and an edition of another schema version with `StoreSchemaOutdated`.
  The seal protects against accidental changes; it does not prove who made the file. An edition for others is signed:
  [Signed editions](#signed-editions).
