<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Changelog

All packages share one version. A change of the index format is listed under "Index rebuild required": the store reports
`RebuildRequired` and the host indexes again; nothing is migrated.

## 0.1.0-preview.1 (not released yet)

First preview.

- `ContextIndex.Engine.Abstractions`: document model, index-store contract with capability reporting, source connectors, run journal,
  events, stable error codes.
- `ContextIndex.Engine`: `EngineBuilder` and `IndexEngine`, source synchronisation, text decoding and chunking, file-system connector,
  in-memory vector ranking, hybrid search, search over several stores, journaled runs that can be resumed.
- `ContextIndex.Engine.Store.Sqlite`: the complete reference store, read snapshots, sealed read-only editions, run journal.
- `ContextIndex.Engine.Scheduling`: runs after file changes, periodic rescans, priorities and limits, pausing on conditions of the host, retries,
  continuing after a crash.
- `ContextIndex.Engine.Hosting`: the engine and the scheduler in a .NET generic host, stopping within a time limit, settings from the
  configuration, health status.
- `ContextIndex.Engine.Testing`: contract tests for your own stores and run journals, an in-memory store, test fakes, a virtual clock.
