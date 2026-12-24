<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Getting started: index a folder and search it

About ten minutes, five steps, nothing to download but NuGet packages. At the end a small console program indexes a folder of your own
files (text, Markdown, Word, PowerPoint, Excel, HTML, PDF and source code) into one SQLite file and tells you where a search text was found:
file, line or page. Search runs on your machine; the program makes no network call.

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download) and a folder with a few files. The packages are previews, so every
`dotnet add package` below carries `--prerelease`.

## 1. Create a project

```
dotnet new console -n FindIt
cd FindIt
```

## 2. Add the Starter package

```
dotnet add package ContextIndex.Engine.Starter --prerelease
```

`ContextIndex.Engine.Starter` has no code of its own. It brings the six packages of a first setup: the engine, the SQLite store, the
analyzers for documents, source code and PDF, and the hosting package. Which is what and what each costs: [PACKAGES.md](PACKAGES.md). The
download is about 117 MiB, almost all of it the grammars of the code analyzer for every platform; an application that does not read source
code references `ContextIndex.Engine`, `ContextIndex.Engine.Store.Sqlite` and the analyzer it needs instead.

## 3. Write the program

Replace the contents of `Program.cs`:

```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Analyzers.Code;
using ContextIndex.Engine.Analyzers.Documents;
using ContextIndex.Engine.Analyzers.Pdf;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Store.Sqlite;

if (args.Length < 2)
{
    Console.WriteLine("Usage: FindIt <folder> <search text>");
    return 2;
}

if (!Directory.Exists(args[0]))
{
    Console.WriteLine($"Folder not found: {args[0]}");
    return 2;
}

// The index is one SQLite file. The analyzers teach the engine to read Word, PowerPoint, Excel, HTML, Markdown, PDF and source code.
await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore("index.db"))
    .AddAnalyzers(DocumentAnalyzers.Default)
    .AddAnalyzers(CodeAnalyzers.Default)
    .AddAnalyzers(PdfAnalyzers.Create())
    .OpenAsync();

// A collection is a named set of sources. The id of a source is yours: keep it, it identifies this folder in the index.
var sourceId = Guid.Parse("6f0c1f8e-5a53-4a36-9d0e-0d0f7a1f2b11");
var policy = ScanPolicy.Code with { Extensions = [.. ScanPolicy.Code.Extensions, ".docx", ".pptx", ".xlsx", ".pdf", ".html"] };
engine.SetCollection(new CollectionSpec("files", [FileSource.Create(sourceId, Path.GetFullPath(args[0]), policy)]));

// Reads what is new or changed since the last run.
var run = await engine.SyncAsync("files");
Console.WriteLine($"Run {run.Run.State}: {run.Sources.Sum(s => s.Documents.Extracted)} read, {run.Sources.Sum(s => s.Documents.Rejected.Count)} rejected.");

foreach (var source in run.Sources.Where(s => !s.IsComplete))
{
    Console.WriteLine($"  Part of the folder could not be listed: {source.Problems[0].Message.Code}");
}

var result = await engine.SearchAsync(new SearchQuery(args[1], ["files"]));
Console.WriteLine($"{result.Hits.Count} hit(s):");
foreach (var hit in result.Hits)
{
    var line = hit.Text.ReplaceLineEndings(" ");
    Console.WriteLine($"  {hit.Citation.Location}  {line[..Math.Min(80, line.Length)]}");
}
return 0;
```

What the program does, line by line:

| Part | What it does |
|---|---|
| `EngineBuilder.Create().UseStore(...)` | the engine and where it keeps the index: `index.db` next to the program (the file holds the text of your documents and is not encrypted) |
| `AddAnalyzers(...)` | one line per kind of file. Without an analyzer a file is read as plain text |
| `CollectionSpec` and `FileSource` | what to index: one folder. `ScanPolicy` says which files, which folders to skip (`bin`, `node_modules`, `.git`, ...) and the size limit |
| `SyncAsync` | one run: lists the folder, skips files that did not change, cuts the rest into passages and stores them |
| `SearchAsync` | keyword search (and search by meaning once you add embeddings, step 5), best passage first |
| `hit.Citation.Location` | where the passage is: `notes/plan.md:12-20` (lines), `report.pdf#page=3` (page) or the key alone |

## 4. Run it

```
dotnet run -- "C:\Users\you\Documents\notes" "quarterly budget"
```

On Linux or macOS give a path like `~/notes`. The output looks like this (your files and hits differ):

```
Run Completed: 214 read, 0 rejected.
3 hit(s):
  budget/2026-q3.md:1-14  # Quarterly budget The quarterly budget review is on Thursday. Marketing asks for...
  slides/review.pptx  Quarterly budget review - Marketing Sales Engineering
  src/Budget.cs:20-31  /// Calculates the quarterly budget of a department.
```

Run it again with another search text: `Run Completed: 0 read` — the unchanged files are skipped by their change token, so only new and changed
files cost time. Delete `index.db` to start from nothing. A file that cannot be read (damaged, protected by a password, too large) is counted
as rejected and the run goes on.

If a search finds nothing you expected: the run may have said that part of the folder could not be listed (a run is `Completed` even then, and
nothing is removed from the index); the file type may not be in the scan policy (add its extension to `Extensions`), the folder may be
listed in `IgnoredFolderNames`, or a `.gitignore` in the folder excludes it (`RespectGitIgnore`).

## 5. Where to go next

Each addition is one more package and a few lines. None of them is needed for what you just built.

**Search by meaning.** "A pet that likes sleeping in the sun" finds the text about the cat. It needs a local model (files you provide or
download with `ContextIndex.Engine.Models`) and the native ONNX Runtime, which your application adds:

```
dotnet add package ContextIndex.Engine.Embeddings.Onnx --prerelease
dotnet add package Microsoft.ML.OnnxRuntime
```

<!-- snippet: params string modelsFolder -->
```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Embeddings.Onnx;
using ContextIndex.Engine.Store.Sqlite;

// modelsFolder/multilingual-e5-small/ holds model.onnx and tokenizer.json.
await using var provider = new OnnxEmbeddingProvider(
    OnnxEmbeddingModels.Find("multilingual-e5-small")!, new FolderModelSource(modelsFolder));
await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore("index.db"))
    .UseEmbeddings(provider)
    .OpenAsync();
// SyncAsync now gives new passages vectors; SearchAsync (default mode Hybrid) uses keywords and vectors together.
```

The sample [SemanticSearch](../samples/SemanticSearch/README.md) is this, complete, with a folder of texts.

| You want | Read |
|---|---|
| to see more complete programs | [samples/](../samples/README.md): index and search, search by meaning, chat with tool approval, a scheduled reindex, documents and code |
| answers with citations from a language model | `ContextIndex.Engine.Chat` (the orchestrator, you bring the model) and `ContextIndex.Engine.Chat.LlamaCpp` (a local GGUF model) or `ContextIndex.Engine.Chat.OpenAICompatible` (a model on a server); [PACKAGES.md#chat](PACKAGES.md#chat) |
| the index kept up to date while the app runs | `ContextIndex.Engine.Scheduling` (file watching, rescans, retries) and `ContextIndex.Engine.Hosting` (the engine in a .NET generic host) |
| a shared index in a server database | `ContextIndex.Engine.Store.PostgreSql` (needs pgvector) |
| to download and check model files | `ContextIndex.Engine.Models` |
| every package, what it needs and what it weighs | [PACKAGES.md](PACKAGES.md) |
| the operating systems and processors that work | [PLATFORMS.md](PLATFORMS.md) |

Notes for later:

- **Self-contained or single-file apps.** PDF files are read by a short-lived helper process. On an installed .NET runtime that needs
  nothing; in a self-contained or single-file app call `PdfHelper.RunIfRequested(args)` first in `Main`
  ([PACKAGES.md#pdf](PACKAGES.md#pdf)).
- **The source id is yours.** Keep the GUID of a folder; another GUID means another folder, and the documents of the old one are removed in
  the next run.
- **The format is a preview.** The API and the index format still change before 1.0. After an update that changes the format, runs fail with
  `StoreRebuildRequired` until you call `RebuildAsync` (or set `RebuildPolicy.Automatic`); an index is cheap to build again
  ([PACKAGES.md#rebuilding-a-collection](PACKAGES.md#rebuilding-a-collection)).
