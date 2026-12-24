<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Samples

Seven small console programs that show how the engine fits together. Each one is a project of its own with its own README: copy the
folder, replace the `ProjectReference` lines of the `.csproj` with `PackageReference` lines of the same packages, and it builds. They are
part of `ContextIndex.Engine.slnx`, are tested by `tests/ContextIndex.Engine.Samples.Tests` (one test per sample), and are **not** packed as
NuGet packages.

| Sample | Shows | Needs |
|---|---|---|
| [IndexAndSearch](IndexAndSearch/README.md) | scan a folder, keep the index in SQLite, search by keyword (English and Arabic notes) | nothing |
| [SignedEdition](SignedEdition/README.md) | sign an index as one file, check who published it, notice a changed copy | nothing |
| [SemanticSearch](SemanticSearch/README.md) | give passages vectors with a local ONNX model, search by meaning | a model folder you provide |
| [ChatWithApproval](ChatWithApproval/README.md) | a chat turn with a made-up model: tool approval, refusal and the audit record | nothing |
| [ScheduledReindex](ScheduledReindex/README.md) | `RunScheduler` that synchronises a folder at the start and every hour, on a virtual clock | nothing |
| [DocumentsAndCode](DocumentsAndCode/README.md) | PDF, HTML, Markdown and source code in one index, with the place of every hit | nothing |
| [Facts](Facts/README.md) | what documents state, found by an extractor of your own: queries, links and a walk between two collections | nothing |

Start with **IndexAndSearch**. Run any sample from the repository root:

```
dotnet run --project samples/IndexAndSearch
```

Every sample indexes into a temporary folder and deletes it at the end. A real application keeps its index file.

**Check them all.** `python3 scripts/run-samples.py` builds every sample, runs it and compares what it prints with the lines of its `Expect`
block (a line that ends with `...` only has to match up to there). `SemanticSearch` runs with a model folder when the environment variable
`CONTEXTINDEX_SAMPLE_MODELS` names one; without it only its usage text and exit code 2 are checked.
