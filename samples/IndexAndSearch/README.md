<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Sample: index and search

Indexes a folder of notes into an SQLite file and searches it by keyword. No model, no download, no network.

**What it shows:** `EngineBuilder` with `SqliteIndexStore`, a collection with one `FileSource`, `SyncAsync` (a second run skips documents that did
not change), and `SearchAsync` with citations. The folder `data/` has two English and two Arabic notes.

**Run:**

```
dotnet run --project samples/IndexAndSearch
dotnet run --project samples/IndexAndSearch -- "<your folder>" "search text" "another search text"
```

**Expect:**

```
Indexed 4 documents (0 rejected), run Completed.
Second run: 4 documents unchanged.
Search "quarterly budget": 2 hits
  budget-notes.md [budget-notes.md:1-8] # Quarterly budget The quarterly budget review is on Thursday. Marketi...
  arabic-budget.md [arabic-budget.md:1-8] # ... 
Search "الميزانية": 1 hits
  arabic-budget.md [arabic-budget.md:1-8] # ...
```

The search is hybrid by default. Without vectors it is a keyword search, so no model is needed; add one as in
[SemanticSearch](../SemanticSearch/README.md). The id of the source (`SourceId`) is yours: keep it, so that the next run knows the folder.
Code: [IndexAndSearchSample.cs](IndexAndSearchSample.cs).
