<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Starter

The easy start for ContextIndex Engine: one package that brings everything you need to index your files and search them. It has no code of
its own, only dependencies.

## Install

```
dotnet add package ContextIndex.Engine.Starter --prerelease
```

## Index a folder and search it

This program indexes the text, Markdown, Word, PDF, HTML and source code files of a folder into an SQLite file and prints where the
search text was found. The first argument is the folder, the second the search text.

```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Analyzers.Code;
using ContextIndex.Engine.Analyzers.Documents;
using ContextIndex.Engine.Analyzers.Pdf;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Store.Sqlite;

await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore("index.db"))
    .AddAnalyzers(DocumentAnalyzers.Default).AddAnalyzers(CodeAnalyzers.Default).AddAnalyzers(PdfAnalyzers.Create())
    .OpenAsync();
var policy = ScanPolicy.Code with { Extensions = [.. ScanPolicy.Code.Extensions, ".docx", ".pdf", ".html"] };
engine.SetCollection(new CollectionSpec("files", [FileSource.Create(Guid.Parse("6f0c1f8e-5a53-4a36-9d0e-0d0f7a1f2b11"), Path.GetFullPath(args[0]), policy)]));
await engine.SyncAsync("files");
var result = await engine.SearchAsync(new SearchQuery(args[1], ["files"]));
foreach (var hit in result.Hits) Console.WriteLine($"{hit.Citation.Passage.DocumentKey} [{hit.Citation.Location}]");
```

The GUID names the folder in the index: it is yours, keep it, so that the next run finds what it indexed already. Run it again and only new
and changed files are read. The default search is by keywords (and by meaning once you add embeddings, see below).

## What is in it

| Package | What it does |
|---|---|
| `ContextIndex.Engine` (with `Abstractions`) | the engine: synchronisation, chunking, search |
| `ContextIndex.Engine.Store.Sqlite` | the index in one SQLite file |
| `ContextIndex.Engine.Analyzers.Documents` | Word, PowerPoint, Excel, HTML and Markdown |
| `ContextIndex.Engine.Analyzers.Code` | C#, TypeScript, Python, Java, Go, Rust and other languages, cut at their declarations |
| `ContextIndex.Engine.Analyzers.Pdf` | PDF files, read in a helper process |
| `ContextIndex.Engine.Hosting` (with `Scheduling`) | the engine in a .NET generic host, with the scheduler that keeps the index up to date |

`ContextIndex.Engine.Hosting` registers the engine in a generic host (`AddContextIndexEngine`); the host itself comes from
`Microsoft.Extensions.Hosting`, which your application adds when it wants one (a Worker Service has it already).

The package is a meta-package: it has the same version as the others, and your project gets each package above as a dependency, so you can
use its types directly. Sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#pack-sizes).
A self-contained or single-file application starts the PDF helper from itself (`PdfHelper.RunIfRequested(args)` first in `Main`); an
application on an installed .NET runtime needs nothing.

## What is not in it, and how to add it

They carry large native files or are optional, so each is one more line:

| For | Add |
|---|---|
| search by meaning (local embeddings) | `dotnet add package ContextIndex.Engine.Embeddings.Onnx --prerelease` |
| answers with citations over your files | `dotnet add package ContextIndex.Engine.Chat --prerelease` |
| a local chat model (llama.cpp) | `dotnet add package ContextIndex.Engine.Chat.LlamaCpp --prerelease` |
| a chat model on a server (OpenAI-compatible, Ollama) | `dotnet add package ContextIndex.Engine.Chat.OpenAICompatible --prerelease` |
| download and verify model files | `dotnet add package ContextIndex.Engine.Models --prerelease` |
| search on the web | `dotnet add package ContextIndex.Engine.WebSearch --prerelease` |
| the index in PostgreSQL instead of SQLite | `dotnet add package ContextIndex.Engine.Store.PostgreSql --prerelease` |
| tests of your own store or analyzer | `dotnet add package ContextIndex.Engine.Testing --prerelease` |

A project that needs only some of the six packages above references those instead of this package.

## What it needs

- The .NET 11 SDK or runtime. Everything else is in the package.
- About 117 MiB of download, almost all of it the code analyzer's TreeSitter grammars for every platform; see the sizes in the packages table.

## Related packages

- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): the engine
- [`ContextIndex.Engine.Embeddings.Onnx`](https://www.nuget.org/packages/ContextIndex.Engine.Embeddings.Onnx): add search by meaning
- [`ContextIndex.Engine.Chat`](https://www.nuget.org/packages/ContextIndex.Engine.Chat): add answers with citations

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
