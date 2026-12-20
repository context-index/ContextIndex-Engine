<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Abstractions

The contracts of ContextIndex Engine, without third-party dependencies. Reference this package to write:

- an index store (`IndexStoreBase`, or `DelegatingIndexStore` to decorate one),
- a source connector (`ISourceConnector`) for documents that are not files,
- a host port (`IRunJournal`, `IWriteLease`, `IEngineEventSink`).

Applications that only index and search reference `ContextIndex.Engine`.

## Install

```
dotnet add package ContextIndex.Engine.Abstractions --prerelease
```

```csharp
using ContextIndex.Engine;

// Keys identify documents inside a source; the contract rejects unusable ones.
Console.WriteLine(DocumentKey.IsValid("notes/2026/plan.md"));   // True
Console.WriteLine(ContentHash.Compute("hello").Length);          // 64
```

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
All packages, their dependencies and sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md).
