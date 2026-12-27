<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex Engine

[![CI](https://github.com/context-index/ContextIndex-Engine/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/context-index/ContextIndex-Engine/actions/workflows/ci.yml)
[![Licence: source-available](https://img.shields.io/badge/licence-source--available-blue)](LICENSE.md)
[![.NET 11](https://img.shields.io/badge/.NET-11-512BD4)](global.json)
[![Status: preview](https://img.shields.io/badge/status-preview-orange)](CHANGELOG.md)

An in-process .NET library that indexes documents and searches them by keyword and by meaning. Your application gives it a store (where
the index lives) and sources (folders or your own connector), then asks it to synchronise and search.

The engine has no UI, no server and no accounts, and it makes no network calls. Only three separate packages do, when your application calls
them: `ContextIndex.Engine.Models` to download a model, `ContextIndex.Engine.WebSearch` to search the web and
`ContextIndex.Engine.Chat.OpenAICompatible` to ask a chat model on a server. It comes from
[ContextIndex](https://github.com/context-index/ContextIndex) and is made for other applications.

> [!IMPORTANT]
> **Status: preview.** The packages are on nuget.org as pre-releases. The API and the index format still change between previews; an index of an
> earlier preview is upgraded in place when it is opened, and nothing is indexed again.

## Packages

| Package | Use it for |
|---|---|
| `ContextIndex.Engine.Natives.Sdk` | an MSBuild SDK, no code: chooses the native ONNX Runtime and llama.cpp files for a platform; named in the project file, not added with `dotnet add package` |
| `ContextIndex.Engine.Starter` | the easy start: the engine, the SQLite store, document, code and PDF analyzers and hosting in one package, no code of its own |
| `ContextIndex.Engine` | the engine: synchronise sources, search |
| `ContextIndex.Engine.Store.Sqlite` | the index in one SQLite file |
| `ContextIndex.Engine.Store.PostgreSql` | the index in a PostgreSQL database, shared by several processes |
| `ContextIndex.Engine.Embeddings.Onnx` | search by meaning with a local model |
| `ContextIndex.Engine.Chat` | answers with citations from your own chat model, tools with approval |
| `ContextIndex.Engine.Chat.LlamaCpp` | a local GGUF model for the chat; you add the native backend |
| `ContextIndex.Engine.Chat.OpenAICompatible` | a chat model on a server: OpenAI-compatible, or Ollama |
| `ContextIndex.Engine.Scheduling` | synchronising by itself: after file changes, periodically, with retries and pauses |
| `ContextIndex.Engine.WebSearch` | searching the web with your SearXNG instance and reading pages |
| `ContextIndex.Engine.Hosting` | running the engine and the scheduler in a .NET generic host |
| `ContextIndex.Engine.Abstractions` | writing a store, a connector or a host port |
| `ContextIndex.Engine.Models` | downloading and installing model files |
| `ContextIndex.Engine.Testing` | testing your own store against the contract |

All packages have the same version. They target .NET 11; `Abstractions` also targets .NET 10. Details: [docs/PACKAGES.md](docs/PACKAGES.md).

## Install

The easy start is one line: the engine, the SQLite store, the analyzers for documents, code and
PDF files, and hosting (what it leaves out and why: [docs/PACKAGES.md](docs/PACKAGES.md#the-starter-package)):

```
dotnet add package ContextIndex.Engine.Starter --prerelease
```

To choose the packages yourself:

```
dotnet add package ContextIndex.Engine --prerelease
dotnet add package ContextIndex.Engine.Store.Sqlite --prerelease
```

Until then, build from source (below).

## Getting started

New here? [docs/GETTING-STARTED.md](docs/GETTING-STARTED.md) takes ten minutes: a console program that indexes a folder of your files and
searches it, in five steps. To see the engine run first, run the first sample: it indexes a folder with English and Arabic notes and searches it, without a model or a network.

```
dotnet run --project samples/IndexAndSearch
```

[samples/](samples/README.md) has four more: search by meaning, chat with tool approval, scheduled reindexing, PDF and code.

## Quick start

Index a folder and search it:

```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Store.Sqlite;

await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore("notes.db"))
    .OpenAsync();

// The source id is yours: keep it, it identifies the folder in the index.
var sourceId = Guid.Parse("6f0c1f8e-5a53-4a36-9d0e-0d0f7a1f2b11");
engine.SetCollection(new CollectionSpec("notes",
    [FileSource.Create(sourceId, Path.GetFullPath("notes"), ScanPolicy.Documents)]));

await engine.SyncAsync("notes");

var result = await engine.SearchAsync(new SearchQuery("quarterly report", ["notes"]));
foreach (var hit in result.Hits)
{
    Console.WriteLine($"{hit.Citation.Passage.DocumentKey} {hit.Citation.Location}: {hit.Text}");
}
```

## What works today

| Area | State |
|---|---|
| Text, Markdown, source code and other text files | indexed |
| Source code, SQL, project files | text with namespaces, types and members as headings, with the package `ContextIndex.Engine.Analyzers.Code` |
| Word, PowerPoint, Excel, HTML | text with headings and pages, with the package `ContextIndex.Engine.Analyzers.Documents` |
| PDF | text with pages, with the package `ContextIndex.Engine.Analyzers.Pdf`; scans without a text layer have no text and are reported for text recognition |
| Keyword search | works without any model |
| Search by meaning | with `ContextIndex.Engine.Embeddings.Onnx` and a model folder you provide, or with your own `IEmbeddingProvider` |
| Chat over the index | a local GGUF model with `ContextIndex.Engine.Chat.LlamaCpp`, a model on a server with `ContextIndex.Engine.Chat.OpenAICompatible`, or your own model (`IChatModel`) |
| Web search | with your own SearXNG instance, with the package `ContextIndex.Engine.WebSearch` |
| Several stores searched together, read-only editions, resumable runs | available |
| Synchronising after file changes, periodic rescans | available with `ContextIndex.Engine.Scheduling` |

## Platforms

| Platform | State |
|---|---|
| Windows x64 | developed here; tested in CI |
| Linux x64 | tested in CI and in a container |
| Windows ARM64, Linux ARM64, macOS ARM64 | tested in CI |
| macOS x64 (Intel) | tested in CI, without `ContextIndex.Engine.Embeddings.Onnx` |

CI has no graphics processor, no PostgreSQL server and no language model: what that leaves out is in
[docs/PLATFORMS.md](docs/PLATFORMS.md), "Tested or only expected".

Details for every package: [docs/PLATFORMS.md](docs/PLATFORMS.md). What ran on Linux, with numbers: [docs/CROSS-PLATFORM.md](docs/CROSS-PLATFORM.md).

## Build and test

Requires the .NET SDK named in `global.json`. All packages restore from nuget.org.

```
dotnet build ContextIndex.Engine.slnx
dotnet test --solution ContextIndex.Engine.slnx
```

`bash scripts/test-linux.sh` runs the same tests on Linux in a container (needs Docker).

## Documentation

- [Getting started: index a folder and search it](docs/GETTING-STARTED.md)
- [Packages and how to use them](docs/PACKAGES.md), with all packages in one table
- [Platforms and native libraries](docs/PLATFORMS.md)
- [Read snapshots](docs/proposals/READ-SNAPSHOT.md)
- [Model runtime: what exists and what is missing](docs/proposals/RUNTIME-RESIDENCY-INVENTORY.md)
- [Public building blocks of Embeddings.Onnx (proposal)](docs/proposals/EMBEDDINGS-ONNX-PUBLIC-API.md)
- [Facts of a document (proposal)](docs/proposals/FACTS.md)
- [Embedding runtime: device pools, NPU, WebGPU, any model (proposal)](docs/proposals/EMBEDDING-RUNTIME.md)
- [Models: chat models, records, adoption, removal (proposal)](docs/proposals/MODELS-API.md)
- [Reply language of the chat](docs/proposals/REPLY-LANGUAGE.md)
- [Limit of the computing time for a chat model](docs/proposals/GPU-BUSYTIME-LIMIT.md)
- [Performance](docs/PERFORMANCE.md)
- [Measurements](docs/MEASUREMENTS.md)
- [Changelog](CHANGELOG.md)
- [Contributing](CONTRIBUTING.md) and [security policy](SECURITY.md)

## Writing your own store

`IndexStoreBase` is the one contract. A few members are required; everything else has a default, and the store states in `Capabilities`
what it does natively, what is emulated and what it does not support. Derive your test classes from the contract tests in
`ContextIndex.Engine.Testing` to check it.

- A document is identified by collection, source and key. Keys are opaque strings of 1 to 1024 UTF-16 code units, compared ordinal and
  never normalised; only U+0000 and unpaired surrogates are rejected.
- Unchanged documents are skipped by change token first, then by content hash.
- Vector search runs in memory by default. A store with native vector search overrides it and declares it.

## Licence

Source-available under the [ContextIndex Engine Source Available License 1.0](LICENSE.md). You may use the engine inside any
application, closed or open, free or paid, and ship it in installers. You may not sell the engine itself or offer it as a competing
library or service. This is not an OSI-approved licence. The licence text decides, not this summary.

Third-party components: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
