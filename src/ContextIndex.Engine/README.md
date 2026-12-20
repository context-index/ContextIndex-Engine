<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine

In-process indexing and search for .NET applications. It synchronises folders or your own sources into an index store, cuts documents into
passages and answers keyword, vector and hybrid searches with exact locations.

## Install

```
dotnet add package ContextIndex.Engine --prerelease
```

Add a store package as well, for example `ContextIndex.Engine.Store.Sqlite`.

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

Keyword search needs no model. For search by meaning add `ContextIndex.Engine.Embeddings.Onnx` or your own `IEmbeddingProvider` and call
`EngineBuilder.UseEmbeddings(provider)`: new passages are then embedded after every synchronisation. Office files, HTML, PDF and headings of
source code need an analyzer package (`ContextIndex.Engine.Analyzers.Documents`, `.Analyzers.Pdf`, `.Analyzers.Code`).

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
All packages, their dependencies and sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md).
