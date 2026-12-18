<!-- Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public. -->
# Packages

All packages are named `ContextIndex.Engine.*` and share one version (lockstep, SemVer, `0.x` previews first). No package is
published yet.

## In this repository now

| Package | Target frameworks | Content | Third-party dependencies |
|---|---|---|---|
| `ContextIndex.Engine.Abstractions` | net10.0; net11.0 | document model (`DocumentKey`, `DocumentKind`, `ChangeToken`, `ContentHash`), `IndexStoreBase`, `DelegatingIndexStore` (decorator base), `StoreCapabilities`, `EngineMessage` | none |
| `ContextIndex.Engine` | net11.0 | change-token/content-hash skip rules, `SourceSynchronizer`, `InMemoryVectorIndex` | none |
| `ContextIndex.Engine.Store.Sqlite` | net11.0 | `SqliteIndexStore`: the complete reference store, every feature native | Microsoft.Data.Sqlite (SQLitePCLRaw bundle), Dapper |

Tests: `tests/ContextIndex.Engine.Tests` (rules, entry points, in-memory store, vector ranking, architecture and closure) and
`tests/ContextIndex.Engine.Store.Sqlite.Tests` (SQLite store). The store contract tests (REQUIRED and OPTIONAL) and the in-memory
store live in `tests/Shared` until the `ContextIndex.Engine.Testing` package exists.

## Planned (names only; no project yet)

| Package | Content |
|---|---|
| `ContextIndex.Engine.Analyzers.Documents` | Markdown, text, HTML, PDF (Arabic glyph extraction), Word, PowerPoint, Excel |
| `ContextIndex.Engine.Analyzers.Code` | code analyzers |
| `ContextIndex.Engine.Models` | model runtime core, catalogs, installer, downloads |
| `ContextIndex.Engine.Embeddings.Onnx` | ONNX embeddings (managed ONNX Runtime only; the host picks the native package) |
| `ContextIndex.Engine.Store.PostgreSql` | PostgreSQL store with native vector search |
| `ContextIndex.Engine.Scheduling` | work queue, lanes, watcher, interval scheduler (proposes work; the host consents) |
| `ContextIndex.Engine.Chat` | chat orchestration with host-approved tools |
| `ContextIndex.Engine.Chat.LlamaCpp` | llama.cpp backend (the host adds the native backends) |
| `ContextIndex.Engine.WebSearch` | web search provider and page fetcher |
| `ContextIndex.Engine.Hosting` | dependency-injection registration and hosted-service adapters |
| `ContextIndex.Engine.Testing` | REQUIRED/OPTIONAL store contract tests, run-journal contract tests, in-memory store, fakes |
