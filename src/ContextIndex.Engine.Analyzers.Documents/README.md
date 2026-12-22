<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Analyzers.Documents

Document analyzers for ContextIndex Engine: Word (`docx`, `docm`), PowerPoint (`pptx`, `pptm`), Excel (`xlsx`, `xlsm`), HTML and
Markdown become text with headings and pages, so that the engine can index them.

## Install

```
dotnet add package ContextIndex.Engine.Analyzers.Documents --prerelease
```

```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Analyzers.Documents;
using ContextIndex.Engine.Store.Sqlite;

await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore("index.db"))
    .AddAnalyzers(DocumentAnalyzers.Default)
    .OpenAsync();
```

`ImageAttachmentAnalyzer` reads the headers of PNG, JPEG, GIF, WebP and BMP pictures (format, width, height, size; no pixel decoding,
no text recognition); `DocumentAnalyzerOptions.ReadImages` adds it to `DocumentAnalyzers.Create`.

Every limit is an option (`DocumentAnalyzerOptions`). A document that is damaged, protected by a password or above a limit is reported
and left out; the run goes on. The package is managed code without native files. PDF is read by the package
`ContextIndex.Engine.Analyzers.Pdf`.

## What it needs

- `ContextIndex.Engine` to use it with, and a store package.
- Nothing native, no model, no network access. Managed code only (AngleSharp for the HTML tokenizer).

## Related packages

- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): the engine that runs the analyzers
- [`ContextIndex.Engine.Analyzers.Pdf`](https://www.nuget.org/packages/ContextIndex.Engine.Analyzers.Pdf): PDF files
- [`ContextIndex.Engine.Analyzers.Code`](https://www.nuget.org/packages/ContextIndex.Engine.Analyzers.Code): source code
- [`ContextIndex.Engine.Starter`](https://www.nuget.org/packages/ContextIndex.Engine.Starter): all three analyzers, a store and the engine in one package

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
All packages, their dependencies and sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md).
