<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Store.Sqlite

The complete index store of ContextIndex Engine in one SQLite file: full-text search, vectors, read snapshots that hold a read
transaction, sealed and signed read-only editions, and a run journal (`SqliteRunJournal`).

## Install

```
dotnet add package ContextIndex.Engine.Store.Sqlite --prerelease
```

```csharp
await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore("index.db"))
    .OpenAsync();
```

The file contains the text of the indexed documents and is not encrypted.

An index can be published as one signed file. `SealSignedAsync` signs it with the publisher's key, and `EditionVerifier` shows the reader who published
it and whether it was changed:

```csharp
await store.SealSignedAsync("rivers.edition", new EditionSigningOptions("Example University Press", new EcdsaEditionSigner(privateKey)));

var result = await EditionVerifier.VerifyAsync("rivers.edition", [new TrustedEditionKey(publicKey, "Example University Press")]);
```

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
All packages, their dependencies and sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md).
