<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Managing stored conversations

Status: implemented with this page.

An application with a chat keeps conversations. Besides reading and appending turns it has to show them, count them and delete them, also by age for
its own retention rule.

## What existed before

0.1.0-preview.5 brought the lasting store. It stays as it is; this page only adds.

| Need | Before | Missing |
|---|---|---|
| Read and append | the port `IConversationStore` | nothing |
| Survive a restart | `SqliteConversationStore`, one subject per object | nothing |
| List | `SqliteConversationStore.ListAsync(limit)`: the newest ones | further pages; not on the port |
| Count, exists | none; derived from a list of everything | both |
| Delete one, delete all | `SqliteConversationStore.DeleteAsync`, `DeleteAllAsync` | not on the port |
| Delete by age | none | all |
| In memory | `InMemoryConversationStore` with `Remove` | list, count, delete all, so a test of a host's history screen needed SQLite |

## Goals

1. One port for everything a history screen and a retention job need, implemented in memory and in SQLite, with one set of contract tests.
2. Additions only: `IConversationStore` keeps its two members, the stored table does not change, existing calls keep their meaning.
3. The turns are the ones of the chat: `ChatTurn` with `ChatSource`. No second shape.

## Non-goals

- Titles, pinning, folders, search in conversations: data of the application, keyed by the conversation id.
- A scheduled clean-up inside the engine. The application decides when and how old.
- Deleting single turns, or the old turns of a conversation that is still used: the rest would refer to what is gone.
- Listing subjects, or a call that reaches several subjects. The application knows its users.
- Conversations in PostgreSQL. A server application with that need implements the port; the contract tests check it.

## API

```csharp
// ContextIndex.Engine.Abstractions, namespace ContextIndex.Engine.Chat
public sealed record ConversationSummary(string Id, int Turns, DateTimeOffset LastFinishedAt);

public interface IManagedConversationStore : IConversationStore
{
    ValueTask<IReadOnlyList<ConversationSummary>> ListPageAsync(int limit, ConversationSummary? after = null, CancellationToken cancellationToken = default);
    ValueTask<int> CountAsync(CancellationToken cancellationToken = default);
    ValueTask<bool> ExistsAsync(string conversationId, CancellationToken cancellationToken = default);
    ValueTask<bool> DeleteAsync(string conversationId, CancellationToken cancellationToken = default);
    ValueTask<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default);
    ValueTask<int> DeleteAllAsync(CancellationToken cancellationToken = default);
}
```

`SqliteConversationStore` and `InMemoryConversationStore` implement it.

| # | Question | Decision |
|---|---|---|
| CV1 | New members on the port, or a second interface | A second one: a member without a body on `IConversationStore` would break every application that implements it ([API compatibility](../API-COMPATIBILITY.md)), and a store that only feeds the prompt needs no list. |
| CV2 | Pages | The next page starts after the last entry of the one before, not at a number: a deletion or a new answer between two pages does not shift the others. A conversation that gets an answer meanwhile moves to the front and is not met again in this walk. |
| CV3 | The name `ListPageAsync` | A second `ListAsync` with optional parameters would make existing calls of the SQLite store ambiguous. |
| CV4 | What "older than" means | The newest answer of the whole conversation is before the cutoff. A conversation is deleted as a whole or not at all. |
| CV5 | A turn without `FinishedAt` | Counts as the oldest. The orchestrator always sets it; a host that appends turns itself sets it too, or the next clean-up by age removes them. |
| CV6 | What the deletes by age and of everything return | The number of deleted turns, as `DeleteAllAsync` did before. |
| CV7 | A criterion other than the age | None. A predicate cannot run inside SQLite without reading every conversation; a host walks the pages and deletes by id. |

## SQLite

The table `chat_turn_1` and its two indexes are unchanged: no new version, nothing to migrate, and a file written by preview.5 works as it is, also
together with a preview.5 process on the same file.

| Call | Statement |
|---|---|
| `ListPageAsync` | the turns of the subject grouped by conversation, ordered by the newest answer and the id, continued after the given pair |
| `CountAsync`, `ExistsAsync` | over the index of the subject |
| `DeleteOlderThanAsync` | one `DELETE`, so a turn that another process appends is either in before it (the conversation stays) or after it |

Deletes overwrite the text in the file as before (`secure_delete`, then the write-ahead log is cut).

A page is found by grouping all turns of the subject, from the index alone. A walk through every page is therefore quadratic in the worst case; with the
conversations of one user that is small. A host with very many conversations in one subject asks for larger pages.

## In memory

`InMemoryConversationStore` keeps the same order (newest answer first, then the id) and the same rules. Between stores the order of two ids with
exactly the same time can differ outside ASCII; a page walk stays complete within one store.

## Tests

`ManagedConversationStoreContractTests` in `ContextIndex.Engine.Testing` adds list, pages, count, exists and the deletes to
`ConversationStoreContractTests`, and runs on both stores. A test of the SQLite store opens a file made with the statements of preview.5.
