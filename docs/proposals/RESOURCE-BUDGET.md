<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Resource budget: limits, background priority and pause

Status: implemented for the index pipeline, the collection embedder, `OnnxEmbeddingProvider` and, since 2026-12-24, `LlamaCppChatModel`. The limits for
single GPUs came with it; they and their decisions are in [PACKAGES.md](../PACKAGES.md), "Resource budget", and
[DESIGN-DECISIONS.md](../DESIGN-DECISIONS.md), "Share of a GPU in the resource budget". The text below is the design before that.

A downstream application asked for one port through which it can tell the engine how much of the computer each kind of work may use, that
work is background work, and that work has to stop for a while (the computer runs on battery, the user is working). This page is the
design; [PACKAGES.md](../PACKAGES.md), "Resource budget", is the user documentation.

## What the engine does today (measured before the change)

On a PC with 20 logical processors, Debug build, the in-memory store, 1,000 text documents with 5 passages of about 1,300 characters each
(5,000 passages), three runs:

| Part | Threads, at the same time | Batch | Memory |
|---|---|---|---|
| `IndexPipeline` | one document at a time: every read and every store write ran on one thread; 16 threads in the process | 16 writes: 15 of 64 documents and one of 40 (`BatchSize` 64, or 4,000,000 characters of passages) | managed heap 14 MB before, at most 64 to 74 MB during the run (the in-memory store holds the 5,000 passages); 408 MB allocated in all; 0.74 to 0.80 s |
| `CollectionEmbedder` | one call of the provider at a time | pages of `PreferredBatchSize`: 32 pages (31 of 160 and one of 40) | heap at most 60 MB |
| `OnnxEmbeddingProvider` (tiny test model, processor) | `Parallelism` = half of the logical processors, at most 16: 10 here. All 10 ran at once (memory gate peak = 10 inferences); 23 to 24 threads in the process | `PreferredBatchSize` = 16 × `Parallelism`, 16 to 256: 160 | `MemoryBudgetBytes` 1 GiB by estimate; the peak was 28,800 bytes (10 × 2,880). For `multilingual-e5-small` (384 dimensions, 512 tokens) the estimate is about 29 MB per inference, so 10 at once are about 290 MB plus the weights; not measured here |

With `Parallelism = 2`, the provider ran 2 inferences at once and the embedder asked pages of 32 (157 calls). Nothing in the engine knew of
battery, of the user or of a GPU limit, and nothing could pause a run except cancelling it.

## The port

In `ContextIndex.Engine.Abstractions`, namespace `ContextIndex.Engine.Resources`:

```csharp
public enum WorkKind { Indexing, Embedding, Chat }

public sealed record ResourceLimits
{
    public static ResourceLimits None { get; }   // nothing is limited
    public int? MaxThreads { get; init; }        // null: the component's own setting; at least 1
    public long? MaxMemoryBytes { get; init; }   // null: the component's own setting; at least 1
    public bool AllowGpu { get; init; } = true;
    public bool Background { get; init; }
}

public interface IResourceBudget
{
    ResourceLimits GetLimits(WorkKind kind);
    ValueTask WaitAsync(WorkKind kind, CancellationToken cancellationToken = default);
}
```

- `GetLimits` is asked at the start of a unit of work (a source of a run, a call of the provider), so a change counts from the next unit.
  It must be fast and must not block: it is called on the thread pool.
- `WaitAsync` is the pause signal. It completes at once when the kind may work, and otherwise when it may work again. Cancelling the token
  ends the wait with `OperationCanceledException`. A completed `ValueTask` costs nothing, so the engine asks it often.
- A CPU share is given as a thread count: a host that wants a quarter of the computer sets `MaxThreads = Environment.ProcessorCount / 4`.

Two implementations come with it:

| Type | What it does |
|---|---|
| `UnlimitedResourceBudget.Instance` | the default everywhere: `ResourceLimits.None`, never paused. With it, the engine does exactly what it did before |
| `ResourceBudget` | a budget the host sets: `SetLimits(kind, limits)`, `Pause(kind)`, `Resume(kind)`, `IsPaused(kind)`; thread-safe |

A host implements `IResourceBudget` itself when it wants to decide per call (for example from the battery state it reads), or uses
`ResourceBudget` and calls `Pause` and `Resume` from its own power and activity events. The engine does not read battery or user activity
itself: that depends on the operating system and is the host's business.

## Who calls it

| Caller | Kind | Pause | Threads | Memory | GPU | Background |
|---|---|---|---|---|---|---|
| `IndexPipeline` (and the document part of a rebuild) | `Indexing` | before every source and before every document; the documents read so far are committed first | one document at a time already: every limit is met | `MaxMemoryBytes` lowers the size at which a batch is written: its passages hold at most this many bytes (2 per character) instead of 8,000,000. Analyzers and the store are not limited by it | uses no GPU | does not change priorities |
| `CollectionEmbedder` (after a run, and in a rebuild) | `Embedding` | before every page | one call of the provider at a time already | the provider's business | the provider's business | the provider's business |
| `OnnxEmbeddingProvider` (`OnnxEmbeddingOptions.Budget`) | `Embedding` | before every inference of passages; never for queries | a call runs at most `MaxThreads` inferences at the same time, and as many threads for the tokenizer (the engine makes one call at a time) | the estimated working memory of a call stays within `MaxMemoryBytes` as well as `MemoryBudgetBytes` | `AllowGpu = false`: only the processor works (also when the devices do not name it). A loaded model with a GPU is unloaded and loaded again at the next call, and again when the GPU is allowed again | the inferences of passages run at a thread priority below normal (where the operating system allows it) |
| `LlamaCppChatModel` | `Chat` | not yet | not yet | not yet | not yet | not yet |

What stays as it is with the default budget, and is tested: the same documents, passages, vectors and counts; the same number of store
calls, provider calls and inferences; the same batch and page sizes.

**Pausing an index run.** The run stays `Running` in the journal and keeps its write lease while it waits; other runs of the collection end
`Cancelled` with `IndexingElsewhere` as before. The documents read before the pause are committed (and the checkpoint written) before the
run waits, so a pause holds no unwritten documents in memory, and cancelling it loses nothing: the next run goes on after the last committed
document. A pause in the middle of a document is not possible: an analyzer that works on a large PDF finishes it first.

**Pausing embeddings.** The embedder waits between pages; `OnnxEmbeddingProvider` also between the inferences of a page, so a pause takes
effect after the current inference. A call that waits keeps the model loaded. Queries are never paused, so search by meaning keeps working
while indexing is paused.

## What a host does

```csharp
var budget = new ResourceBudget();
var provider = new OnnxEmbeddingProvider(model, source, new OnnxEmbeddingOptions { Budget = budget });
await using var engine = await EngineBuilder.Create().UseStore(store).UseEmbeddings(provider).UseResourceBudget(budget).OpenAsync();

// On battery: indexing and embedding wait, and the GPU is left alone afterwards.
budget.Pause(WorkKind.Indexing);
budget.Pause(WorkKind.Embedding);
budget.SetLimits(WorkKind.Embedding, new ResourceLimits { MaxThreads = 2, AllowGpu = false, Background = true });

// On the charger again:
budget.SetLimits(WorkKind.Embedding, ResourceLimits.None);
budget.Resume(WorkKind.Indexing);
budget.Resume(WorkKind.Embedding);
```

The provider is the host's object, so it gets the budget through its own options; the engine passes its budget to the pipeline, the
collection embedder and the rebuild.

## Left out on purpose

- A pause reason or a pause event: the host knows why it paused. An event can be added without breaking anything.
- Process priority and processor affinity: they belong to the whole process, which is the host's.
- The model runtime: `WorkKind.Chat` exists so that a chat model can read its limits later (threads of llama.cpp, GPU layers, pause between
  tokens) without a new port. A chat answer is interactive work; whether it should ever be paused is the host's choice.
- Measured memory: the limits work with the estimates the components already have. A real limit needs the host's view of the process.
