<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Analyzers.Code

Code analyzers for ContextIndex Engine. The engine indexes the source text with its line numbers; these analyzers add the namespaces, types
and members as headings, so that a hit shows where it stands and passages end between declarations.

## Install

```
dotnet add package ContextIndex.Engine.Analyzers.Code --prerelease
```

| Files | Read with |
|---|---|
| C# | Roslyn, syntax only: nothing is compiled |
| TypeScript, JavaScript, Python, Java, Go, Rust, PHP, Ruby, C, C++ | TreeSitter |
| SQL, Dart, Mermaid, JSON, TOML, INI, `go.mod`, MSBuild projects, solutions, `pom.xml` | own readers |

```csharp
await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore("index.db"))
    .AddAnalyzers(CodeAnalyzers.Default)
    .OpenAsync();
```

Files with syntax errors are read as far as possible. A file above `MaxFileBytes` (2 MiB) is indexed as plain text. A file nested so deeply
that a parser could end the process is reported and left out.

**Size.** The package brings Roslyn (10 MB, and 7 MB of translated messages) and the native files of TreeSitter (63 to 71 MB for each
platform). Only 14 to 16 MB of the native files belong to languages that are used here; an application may leave out the others when it is
published.

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
All packages, their dependencies and sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md).
