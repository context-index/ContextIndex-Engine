<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex Engine

An in-process .NET library for indexing and searching documents: an opaque, connector-neutral document model, one wide index-store
contract (`IndexStoreBase`) with capability reporting, a complete SQLite reference store and in-memory vector ranking.

The engine runs inside the host application's process. It has no UI, no web server, no database server, no accounts and no licence
checks. Anything the engine must not decide alone goes to the host through a small port with a safe default.

Status: early development. The public API is not stable yet and no packages are published.

## Layout

| Path | Content |
|---|---|
| `src/ContextIndex.Engine.Abstractions` | contracts: document model, `IndexStoreBase`, `StoreCapabilities`, source connectors, messages |
| `src/ContextIndex.Engine` | engine core: skip rules, source synchronisation, in-memory vector index, text chunking, file-system connector |
| `src/ContextIndex.Engine.Store.Sqlite` | the complete reference store |
| `tests/` | unit tests, REQUIRED/OPTIONAL store contract tests (`tests/Shared`), closure tests |
| `docs/` | [packages](docs/PACKAGES.md), [provenance](docs/PROVENANCE.md), [fixes to port](docs/SYNC.md) |

## Build and test

Requires the .NET SDK named in `global.json`. All packages restore from nuget.org only.

```
dotnet build ContextIndex.Engine.slnx
dotnet test --solution ContextIndex.Engine.slnx
```

## The store contract in short

- A document is identified by (collection, source, key). Keys are opaque strings of 1 to 1024 UTF-16 code units, compared ordinal
  and never normalised; only U+0000 and unpaired surrogates are rejected. Kinds are open strings of up to 64 code units.
- Unchanged documents are skipped by change token first, then by content hash (SHA-256 of the extracted text).
- `IndexStoreBase` has non-virtual public entry points that validate input, enforce read-only mode and keep the generation counter,
  and protected `…Core` members in three tiers: required (abstract), optional with an engine-shipped default (virtual), and
  `Capabilities` (`Native`, `Emulated`, `NoOp`, `NotSupported` per feature). Construction and open never fail because of a
  capability.
- Vector search runs in memory by default; a store with native vector search overrides it and declares it.
