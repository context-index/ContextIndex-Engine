<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Analyzers.Pdf

PDF analyzer for ContextIndex Engine: PDF files become text with page numbers, so that the engine can index them.

## Install

```
dotnet add package ContextIndex.Engine.Analyzers.Pdf --prerelease
```

```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Analyzers.Pdf;
using ContextIndex.Engine.Store.Sqlite;

await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore("index.db"))
    .AddAnalyzers(PdfAnalyzers.Create())
    .OpenAsync();
```

## The helper process

A damaged or hostile PDF file can end the process that reads it. Every file is therefore read in a helper process (by default one for each file) with
limits for memory, time, pages and text (`PdfAnalyzerOptions`). When a file exceeds a limit or crashes the helper, only this file is
reported; the app and the rest of the run go on.

| App | What to do |
|---|---|
| runs on an installed .NET runtime | nothing: the helper is this package's own assembly, started with the same `dotnet` host |
| self-contained or single file | the app starts itself as the helper, see below |

```csharp
using ContextIndex.Engine.Analyzers.Pdf;

// The first lines of Main:
if (PdfHelper.RunIfRequested(args))
{
    return;
}
// Later:
PdfAnalyzers.Create(new PdfAnalyzerOptions { Helper = PdfHelperCommand.ThisApplication });
```

### Many short files

Starting a helper costs much more than reading a short file: on a 4-core test machine about 100 ms to start the process and .NET, about
375 ms for the first file (loading and compiling the reader), then about 25 ms for each further file of 5 pages. With
`MaxDocumentsPerHelper` a helper reads several files one after the other:

```csharp
using ContextIndex.Engine.Analyzers.Pdf;

var analyzers = PdfAnalyzers.Create(new PdfAnalyzerOptions { MaxDocumentsPerHelper = 100, MaxHelpers = 4 });
```

Every limit still holds for each file. A helper that crashes, takes too long, uses too much memory or writes anything but the answer it was
asked for ends, and only that file is refused; the next file gets a new helper. A helper also ends after `MaxHelperLifetime` (5 minutes)
and after 30 seconds without work. Files read by the same helper share its process: keep the default of 1 when a file that could take over
the reader must not see or change the text of later files.

## Limits of the format

Scanned pages without a text layer have no text; text recognition is not included. Headings are not recognised. Arabic, Hebrew and Persian
text is put into reading order. Some fonts draw the dots of Arabic letters as glyphs of their own (Noto Naskh Arabic, Noto Kufi Arabic). Their
words are complete when the file states the text of such letters (`ActualText`), as files printed by Edge do; without it many words are
incomplete. The package is managed code without native files.

## What it needs

- `ContextIndex.Engine` to use it with, and a store package.
- No native file, no model, no network access. It starts helper processes; on an installed .NET runtime that needs nothing, a self-contained or single-file application calls `PdfHelper.RunIfRequested(args)` first (see above).

## Related packages

- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): the engine that runs the analyzers
- [`ContextIndex.Engine.Analyzers.Documents`](https://www.nuget.org/packages/ContextIndex.Engine.Analyzers.Documents): Word, PowerPoint, Excel, HTML, Markdown
- [`ContextIndex.Engine.Analyzers.Code`](https://www.nuget.org/packages/ContextIndex.Engine.Analyzers.Code): source code
- [`ContextIndex.Engine.Starter`](https://www.nuget.org/packages/ContextIndex.Engine.Starter): all three analyzers, a store and the engine in one package

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
All packages, their dependencies and sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md).
