<!-- Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026-2027 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Store.Sqlite

The complete index store of ContextIndex Engine in one SQLite file: full-text search, vectors, read snapshots that hold a read
transaction, sealed and signed read-only editions, a run journal (`SqliteRunJournal`) and conversations of the chat (`SqliteConversationStore`).

## Install

```
dotnet add package ContextIndex.Engine.Store.Sqlite --prerelease
```

```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Store.Sqlite;

await using var engine = await EngineBuilder.Create()
    .UseStore(new SqliteIndexStore("index.db"))
    .OpenAsync();
```

The file contains the text of the indexed documents and is not encrypted. To encrypt the values it keeps, wrap the store in
`ValueProtectingIndexStore` (`docs/PACKAGES.md`, "Encrypting stored values").

`SqliteConversationStore` keeps the conversations of one subject, for example a user, for `ContextIndex.Engine.Chat`. Give it a file of its own:

```csharp
using ContextIndex.Engine.Store.Sqlite;

await using var conversations = new SqliteConversationStore("chat.db", subject: "user-17");
foreach (var conversation in await conversations.ListPageAsync(limit: 50))
{
    Console.WriteLine($"{conversation.Id}: {conversation.Turns} turns");
}
// The application's own rule about how long conversations stay.
await conversations.DeleteOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-90));
```

An index can be published as one signed file. `SealSignedAsync` signs it with the publisher's key, and `EditionVerifier` shows the reader who published
it and whether it was changed:

<!-- snippet: params SqliteIndexStore store, System.Security.Cryptography.ECDsa privateKey, EditionPublicKey publicKey -->
```csharp
using ContextIndex.Engine.Store.Sqlite;

// store: an open SqliteIndexStore; privateKey: the publisher's ECDsa key; publicKey: its public half, which the reader got separately.
await store.SealSignedAsync("rivers.edition", new EditionSigningOptions("Example University Press", new EcdsaEditionSigner(privateKey)));

using var edition = await EditionVerifier.VerifyAndHoldAsync("rivers.edition", [new TrustedEditionKey(publicKey, "Example University Press")]);
if (edition.Verification.IsValid)
{
    // records: a writable store of yours. An older edition keeps a valid signature; the history refuses it after a newer one.
    await using var records = new SqliteIndexStore("records.db");
    await records.OpenAsync();
    if ((await new EditionHistory(records).AcceptAsync("rivers", edition.Verification)).IsAccepted)
    {
        await using var reader = new SqliteIndexStore(edition);
        await reader.OpenAsync(ContextIndex.Engine.Storage.StoreOpenMode.ReadOnly);
    }
}
```

## What it needs

- The .NET 11 SDK or runtime and `ContextIndex.Engine`, which brings the engine around the store.
- A path for the database file, in a folder the application may write to. No server.
- SQLite itself comes with the package (31 native files, one set per platform, from `Microsoft.Data.Sqlite`); a published application contains only the files of its own platform.

An older index is upgraded in place automatically on open, without loss, but needs extra free disk space while it runs; measured figures
are in `docs/STORE-MIGRATION-POLICY.md` of this package (also at
[Store schema changes](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/design/STORE-MIGRATION-POLICY.md)).

## Related packages

- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): the engine that uses the store
- [`ContextIndex.Engine.Store.PostgreSql`](https://www.nuget.org/packages/ContextIndex.Engine.Store.PostgreSql): the same contract in a server database, for several processes
- [`ContextIndex.Engine.Testing`](https://www.nuget.org/packages/ContextIndex.Engine.Testing): the contract tests this store passes; use them for a store of your own

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
All packages, their dependencies and sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md).
