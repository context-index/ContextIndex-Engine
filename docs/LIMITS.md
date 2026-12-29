<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Limits

The engine reads files, web pages, models and index files that somebody else made. Every reader has limits, so that one bad input costs a
bounded amount of time and memory. This page lists them with their defaults. MiB = 1,048,576 bytes.

## What happens at a limit

- A document is refused and reported, never indexed in part. The other documents of the run continue. The reasons have stable codes:
  `DocumentTooLarge`, `DocumentTooComplex` (with the name of the limit), `DocumentEncrypted`, `DocumentTimeout`, `DocumentDamaged`.
- Where a limit cuts instead of refusing, the table says so.
- Cancellation is not a failure: a cancelled call throws `OperationCanceledException`.

## Files and documents

| Option | Default | Above it |
|---|---|---|
| `ScanPolicy.MaxFileSizeBytes` | 256 MiB | the file is reported as skipped |
| `IndexPipelineOptions.MaxBufferedBytes` | 1 MiB | the document is streamed instead of held in memory |
| `SourcePage.MaxCursorLength` | 8,192 characters, fixed | the source fails (`InvalidOperationException`); the pages before it stay. The same for an empty cursor and for one the connector gave before in this run |
| headings of a document (`StoredDocument.Headings`), fixed | 20,000, titles of 300 characters | the first ones are listed; longer titles are cut |
| `IndexPipelineOptions.MaxAnalysisTime` | 2 minutes | refused, as soon as the analyzer notices |
| `DocumentAnalyzerOptions.MaxOfficeBytes` | 256 MiB | refused |
| `DocumentAnalyzerOptions.MaxUnpackedBytes` | 512 MiB | refused; counts what is really unpacked, not what the file declares |
| `DocumentAnalyzerOptions.MaxArchiveEntries` | 20,000 | refused before the list of files is read |
| `DocumentAnalyzerOptions.MaxCells` | 2,000,000 | refused |
| `DocumentAnalyzerOptions.MaxTextCharacters` | 8,000,000 | refused |
| `DocumentAnalyzerOptions.MaxHtmlBytes` | 32 MiB | refused |
| `DocumentAnalyzerOptions.MaxMarkdownBytes` | 8 MiB | read as plain text |
| `DocumentAnalyzerOptions.MaxImageBytes` | 64 MiB | refused before anything is read |
| `DocumentAnalyzerOptions.MaxImageHeaderBytes` | 4 MiB | refused; no byte of a picture past this offset is read |
| `DocumentAnalyzerOptions.MaxImageDimension` | 32,768 pixels | refused |
| `DocumentAnalyzerOptions.MaxImagePixels` | 268,435,456 (16,384 x 16,384) | refused |
| `CodeAnalyzerOptions.MaxFileBytes` | 2 MiB | read as plain text |
| `CodeAnalyzerOptions.MaxParserMemoryBytes` | 512 MiB | refused; counts the growth of the whole process |
| `CodeAnalyzerOptions.MaxParserTime` | 30 seconds | refused; counts only the native parser |
| `PdfAnalyzerOptions.MaxPdfBytes` | 256 MiB | refused |
| `PdfAnalyzerOptions.MaxPages` | 10,000 | refused |
| `PdfAnalyzerOptions.MaxTextCharacters` | 8,000,000 | refused |
| `PdfAnalyzerOptions.MaxMemoryBytes` | 1 GiB for each helper process | the helper process ends, the document is refused |
| `PdfAnalyzerOptions.MaxReadTime` | 1 minute | the helper process is ended, the document is refused |
| `PdfAnalyzerOptions.MaxHelpers` | 2 | further documents wait |
| `PdfAnalyzerOptions.MaxDocumentsPerHelper` | 1: a new helper process for every document (more is an opt-in; documents of one helper share its process) | the helper process ends; a crash, a timeout, too much memory or an answer it was not asked for ends it at once |
| `PdfAnalyzerOptions.MaxHelperLifetime` | 5 minutes | the helper process gets no new document and ends; one that waits 30 seconds without a document ends too |

Fixed limits: the XML of an Office file may be nested 256 levels deep; a C# file may have 1,000 open brackets; a heredoc name in a Ruby
file may have 255 characters (a longer one ended the process on Linux and macOS in the Ruby grammar of TreeSitter); the saved state of a
TreeSitter scanner may have 1,024 bytes (limit `ScannerState`: a Python string inside 511 levels of indentation, or Ruby strings and heredocs
open at the same time that need more, ended the process on Linux and macOS); the page tree of a PDF file may have 1,024 levels (limit
`PageTreeDepth`, as in PDFium); a page of a PDF file may draw form XObjects 100 levels inside each other (limit `FormDepth`; forms that draw
each other in a loop reach it too; PDFium draws 40 levels and leaves out deeper forms); and the PDF helper reads with a stack of 1.5 MiB on
every system (a file that goes deeper ends the helper and is refused with `DocumentReaderCrashed`; before, Linux and macOS read files with an
8 MiB stack that ended the helper on Windows).

A JSON Pointer of `StructuredTextChunker.TryChunkJson` has at most `JsonPassage.MaxPointerLength` (4,096) characters. An element with a longer
one is named by the closest element around it whose pointer is short enough. Without this limit, a text with very long member names would
multiply its size, because every passage names its elements.
A paged source (`IPagedSourceConnector`) has no limit for the number of pages or the documents of a page. In memory are the current page with its
`Texts`, and for the whole source the key and state of every stored document, the keys listed so far and the entries of `Skipped`,
`Problems`, `UnreadParts` and `Notices`.

`IndexEngine.ReadLinesAsync` reads at most `SourceLines.MaxLines` (10,000) lines and returns at most `SourceLines.MaxCharacters` (1,048,576)
characters; a longer range is refused before anything is read, a longer text is cut and marked `Truncated`. A large document is read only up
to the last asked line, so its memory stays within `MaxBufferedBytes` and that limit, whatever the length of a line.

## Facts

A set of facts above a limit, or with one invalid fact, is refused as a whole, and the older set of the producer stays: half a set looks like a
complete answer. Lengths are UTF-16 code units (`FactRules`).

| Limit | Value | Above it |
|---|---|---|
| `FactRules.MaxKindLength` (kind of a fact, state of a link) | 64 | `FactInvalid` |
| `FactRules.MaxKeyLength` (key, target, parent, name, key of a link) | 1,024 | `FactInvalid` |
| `FactRules.MaxAttributes` | 32 for each fact | `FactInvalid` |
| `FactRules.MaxAttributeCharacters` | 16,384 in all names and values of a fact | `FactInvalid` |
| `FactRules.MaxFactsPerSet` | 1,000,000 | `FactsTooMany` |
| `IndexPipelineOptions.MaxFactsPerDocument` | 50,000 for each producer in an index run | `FactsTooMany` |
| `IndexPipelineOptions.MaxAnalysisTime` | 2 minutes for each extractor and document | `FactsTimeout`; asked again by the next run |
| `IndexPipelineOptions.MaxBufferedBytes` | a larger document is streamed and gets no facts | `FactsTextTooLarge` |
| `SectionFactExtractor`: a number | 9 digits in each part, 16 parts | the heading counts as unnumbered |
| `SectionFactExtractor`: a title | 1,024 | the section has no name |
| `FactWalk.Start` | 1,000 things | `ArgumentException` |
| `FactWalk.MaxDepth` | 1; at most 8 | `ArgumentOutOfRangeException` |
| `FactWalk.MaxRelations` | 1,000; at most 10,000 | the walk ends with `FactGraph.IsTruncated` |

A producer id has 1 to 64 characters of `a-z 0-9 . _ -`, its version 1 to 256. No text may contain U+0000 or an unpaired surrogate. A query may
name 1,000 keys and 1,000 targets, and a page has at most `IndexStoreBase.MaxListLimit` (10,000) facts. A walk also ends with
`IsTruncated` when it has read ten times as many relations as it may return (at least 10,000), because most of them lead elsewhere.

## Web

| Option | Default | Above it |
|---|---|---|
| `WebPageFetcherOptions.Timeout`, `SearxngOptions.Timeout` | 15 seconds | `WebTimeout` |
| `WebPageFetcherOptions.MaxBytes` (decompressed) | 2 MiB | the beginning of the page is used |
| `SearxngOptions.MaxBytes` (decompressed) | 2 MiB | an error |
| `WebPageFetcherOptions.MaxTextLength` | 100,000 characters | the text is cut |
| `WebPageFetcherOptions.MaxRedirects` | 5 | an error |

Of the addresses of a name, at most 8 are tried. `ConnectionFilter` is asked for each new connection, not for each request: a connection is used
again for up to 5 minutes, and closed after 30 seconds without a request.

## Chat models on a server

| Option | Default | Above it |
|---|---|---|
| `ChatServerOptions.ConnectTimeout` | 15 seconds for each attempt | `WebTimeout` |
| `ChatServerOptions.ResponseTimeout` | 5 minutes until the first data | `WebTimeout` |
| `ChatServerOptions.StallTimeout` | 2 minutes without data | `WebTimeout` |
| `ChatServerOptions.MaxRetries` | 2; at most 10 | the last failure is reported |
| `ChatServerOptions.MaxRetryDelay` | 30 seconds | a server that asks for a longer wait is not asked again |
| `ChatServerOptions.MaxResponseBytes` | 16 MiB for the whole answer, with the protocol | `WebResponseTooLarge` |

Fixed limits: of an error answer 64 KiB are looked at; the name of a model has at most 256 characters, an API key 8,192.

## Models

| Option | Default | Above it |
|---|---|---|
| `HuggingFaceOptions.ListTimeout` | 1 minute for each page of a file list | `ModelException` |
| `ModelInstallerOptions.StallTimeout` | 1 minute without a byte | the transfer has failed |
| `ModelInstallerOptions.FreeSpaceReserveBytes` | 512 MiB | the model is not installed |

Fixed limits: an installation waits at most 30 seconds for applications that use the model (`ModelInUse`); an answer of the model server has at most 8 MiB, a file list at most 50 pages, a manifest at most 1,000 files. A pool of devices looks once
a second for changed limits of the resource budget; an index run with a scheduler counts the pending passages in pages of 1,000 first. A scheduler can hold a
batch for 2 seconds; `EmbeddingSchedulers.FastDevices` holds one for up to four times as long as the faster devices need for a batch, and at least 2 seconds.
While nothing changes, `IEmbeddingScheduler.Repeat` is asked again after 10 milliseconds at the earliest and an hour at the latest. A batch runs on at most two
devices at the same time. `EmbeddingDispatcherOptions.DeviceRetryDelay` is at most a minute, and a device tries a batch at most twice.
It judges a device by its 5 latest batches, starts with batches of at most 32 texts, and gives a device that it leaves out at most 5 % of the time. An
`EmbeddingProbeRecord` has at most 64 texts, because every device computes them at a load. A comparison of devices ends after
`EmbeddingCalibrationOptions.TimeLimit` (90 seconds, at most a day; with a `WarmUpTimeLimit`, also at most a day, it begins after the warm-up) and gives a device at most 64 calls at the same time; a `JsonCalibrationStore` keeps the
`EmbeddingProbeRecord` has at most 64 texts, because every device computes them at a load; `OnnxEmbeddingSession.CheckDevice` takes as many.
`EmbeddingProbeIdentity` knows the version of the driver for DirectML devices only. For CUDA, WebGPU, other providers and devices of the application it
is null, so a new driver is not noticed there unless the application adds the version. Another computer with the same software is not noticed either. A comparison of devices ends after
`EmbeddingCalibrationOptions.TimeLimit` (90 seconds, at most a day) and gives a device at most 64 calls at the same time; a `JsonCalibrationStore` keeps the
results of at most 100 keys and drops the one that was saved longest ago. A pattern in a
`tokenizer.json` may work for 5 seconds on one text; then this text gets no vector.

## Share of a GPU

`ResourceLimits.GpuLimits` and `MaxGpuMemoryPercent` limit the memory of a GPU by what the engine puts there. Neither llama.cpp nor ONNX Runtime has a
switch for a percentage, so these are estimates and no guarantee:

| Component | How the limit is kept | Not counted |
|---|---|---|
| `LlamaCppChatModel` | by the number of layers on the GPU. Weights: the sizes in the file. Contexts: keys and values in 16 bits for the whole context window, and one buffer to compute in, for each of `MaxParallelGenerations` answers. 300 MiB for the driver and the runtime (Vulkan, CUDA). An image projector counts with the size of its file | the memory an image projector computes in; the case without flash attention below |
| `OnnxEmbeddingProvider` | by the number of inferences at the same time and the size of a batch (`MemoryGate`, an estimate). One text that is larger than the share runs alone | the weights, and what ONNX Runtime keeps for later. A GPU whose memory is not known has no limit from 1 to 99 percent |

- It does not limit the **computing time**: a model with 70 percent of the memory can use the whole GPU while it computes. There is
  `MaxGpuTimePercent` for that, see below.
- Memory that other programs or other models of the application use is not subtracted: two models with 70 percent each do not fit together. Measured: two
  models with 50 percent each took 67 percent of the GPU together.
- The estimate for a chat model is rather too high, above all with a large context window. A smaller `ContextTokens` leaves room for more layers.
  Measured on one GPU with 16 GB, two models in memory at the same time, 16,384 tokens for each (`docs/MEASUREMENTS.md`, "Share of a GPU"):

  | Limit | Larger model: layers on the GPU | Estimate (MiB) | Measured with Vulkan / CUDA (MiB) | Share really used |
  |---:|---:|---:|---:|---:|
  | 30 % | 13 of 33 | 4,679 | 3,537 / 3,715 | 22 / 23 % |
  | 50 % | 27 of 33 | 7,964 | 6,820 / 6,996 | 43 / 43 % |
  | 70 % (a larger model) | 41 / 42 of 49 | 11,138 / 11,350 | 9,785 / 10,159 | 61 / 62 % |

- The difference is mostly the buffer to compute in. With flash attention, which llama.cpp turns on by itself where the GPU can do it, it does not grow with
  the context window. The engine cannot know that before the load, so it counts the buffer without it.
- **Without flash attention the limit can be exceeded with Vulkan** when that buffer (2 KiB x context window x attention heads) reaches 1 GiB, for example with
  16,384 tokens and 32 heads: it then took twice the memory, 0.8 GiB more than the estimate. Choose a smaller context window for such a GPU.
- Leave room: with 90 percent or more, the parts that are not counted can exceed the memory of the GPU.

## Computing time of a chat model and of passage embeddings

`ResourceLimits.MaxGpuTimePercent` and `MaxCpuTimePercent` are kept by rests between the tokens of `LlamaCppChatModel`, and, with the `ONNX`
embedding provider, between inferences of passages (queries have none):

- The share is an average. While a step is computed, the device is busy with it; in any period it computes for at most its share of the period and
  of 250 ms, and one step more per inference that may run at the same time. A step is a token, or at most 512 tokens of the prompt, for a chat model;
  a prompt with images is one step. For embeddings a step is one inference, which may be a batch of several passages.
- **The real share is below the limit, more so for small models**: the time counts from the call until the result is there, with what the driver needs. Measured on one GPU,
  50 percent were 46 percent with a model of 8 billion parameters and 32 with one of 3 billion (`docs/MEASUREMENTS.md`, "Computing time of a chat model").
- Not counted: loading the model, reserving a context, preparing images on the processor, other programs, and models with another budget object.
- **Chat and passage embeddings keep their own, separate share of a device's time**, even when both run on the same GPU: they are not held to one
  combined limit. `OnnxEmbeddingOptions.BatchesPerDevice` (and the slots a device opens from it) may let more than one inference of passages run on
  the device at once; the device still computes for at most its configured share of wall-clock time in total across those inferences, not per
  inference.
- **`MaxCpuTimePercent` that is set after the first model was opened is not kept** when the threads of OpenMP do not sleep: measured 164 percent instead of 50, more than without
  a limit. Set
  `OMP_WAIT_POLICY=PASSIVE` before ([PACKAGES.md](PACKAGES.md#resource-budget)). Also with `ConfigureNativeLibrary = false` the application has to set it. Measured on Windows only.
- An answer with a limit takes longer in proportion. The time limit of a turn and `LlamaCppTokenBudget.Elapsed` go on while the device rests.

## Preparing a model for an NPU

| Limit | Default | Above it |
|---|---|---|
| `ModelPreparationOptions.Timeout` | 60 minutes for all shapes; at most 7 days | the helper process and what it has started are ended; `EmbeddingPreparationFailed` (`time`) |
| start of the helper process | 30 seconds | `EmbeddingPreparationFailed` (`start`) |
| answer of the helper, record of a prepared model | 1,000,000 bytes | refused (`answer`), or it counts as not prepared |
| files of a prepared model | 10,000, without links | refused (`answer`) |

**The memory of the helper is not limited**: how much a compiler needs is not known in advance. The code of the vendor runs there with the rights of the
application; the process protects the application from a crash, not from a hostile library.

## Stores

| Option | Default | Above it |
|---|---|---|
| `SqliteIndexStore.MaxEditionStreamBytes` | 256 MiB | `EditionTooLarge`; open a larger edition as a file |

A subject and a conversation id of the `SqliteConversationStore` have 1 to 256 (`MaxIdLength`) UTF-16 code units, without U+0000 and without half of a
surrogate pair; others are refused with `ArgumentException`. The number of conversations and the length of a turn have no limit: delete what is no
longer needed.

### Many collections in PostgreSQL

| Option | Default | Above it |
|---|---|---|
| `PostgreSqlIndexStore.WriteLockTimeout` | 30 seconds | `StoreBusy` |

A schema of `PostgreSqlIndexStore` holds one index with any number of collections; there is no limit for their number. One write at a time runs
in a collection, and writes to different collections run at the same time. Put dozens of collections into one schema. Measured with 24 collections
(`docs/MEASUREMENTS.md`, "Many collections in PostgreSQL"):

- 24 writers at once needed half the time of one writer. They still share the word index of the tables, so a single write takes longer than alone
  (0.26 s instead of 0.04 s, the longest 1.8 s).
- A schema for each collection wrote three times as fast again, but costs 840 tables, indexes and sequences instead of 35, about 90 ms for
  creating each schema, and a store object with its own opening, instance id and format for each. A search over several collections is then
  several searches. Choose it only when collections must have separate rights or are dropped as a whole.
- **Connections.** Every running write holds one connection, also while it waits; so does every open read snapshot and every `PostgreSqlWriteLease`. The pool
  needs as many as run at the same time, in both layouts, and `max_connections` of the server (100 by default) must allow them.
- `PruneEmbeddingsAsync`, `SetFormatFingerprintAsync`, a reset, the first facts of an index and building an HNSW index wait for all running
  writes, and new writes wait for them. A long streamed document in one collection can therefore make them fail with `StoreBusy`.

### Write lease between processes

`FileWriteLease` has no limit for the number of leases. Each held one keeps one file open, and each pair of store and collection leaves one empty
file in the folder. What it cannot do:

- **Several computers.** Use a local folder. Whether locks in a network folder work between computers depends on its server and how it is
  mounted. The lease notices when a folder has no locks at all, not when they count on one computer only.
- **Other programs.** Only processes that use the same folder keep each other out; the lease does not lock the index itself. On Windows a program
  that has a lock file open, such as a backup, makes the lease look held for that time.
- **The moment a process ends.** Windows gives a process its exit code a little before it closes its files. A program that sees another one end
  through `Process.HasExited` or `WaitForExitAsync` can find the lease still held, measured up to 0.1 s; after `WaitForExit()` it was always
  free. Use `AcquireAsync` with a short time there.
- **Order.** `AcquireAsync` tries again every 100 ms. Who waits longest is not first.
- **Deleted files.** On Linux and macOS a lock file can be deleted while it is held, and the next process then gets the same lease. Do not
  use a folder for temporary files.

### Other limits of the stores

Of a search term, SQLite searches the first 64 words; the engine itself sends single words. A longer term of `KeywordQuery.PrefixTerms` ends with
its 64th word as a whole word. The beginning of a word has no smallest length: one letter is allowed, but the store then reads the entries of
every word with it, in PostgreSQL for one or two letters also the words of every such passage. Ask from two or three letters on when the
index is large. Behind `ValueProtectingIndexStore` a beginning finds only the whole word, unless the keyword index is in memory. A value in an index that the engine did not
write that way fails with the code `StoreDamaged`.

**Keyword index in memory** (`SqliteIndexStore.KeywordIndex`). There is no limit, but every open reads, and with `ValueProtectingIndexStore`
decrypts, every passage. Measured with passages of about 1,300 characters (`docs/MEASUREMENTS.md`, "Keyword index in memory"):

| Passages | Open | Memory as long as the store is open |
|---:|---:|---:|
| 10,000 | 1 s | 34 MiB |
| 100,000 | 11 to 12 s | 304 MiB |

So count about 0.1 s and 3 MiB for every 1,000 passages; both grow with the length of the texts. Every open store has an index of its own: keep a
store open instead of opening it for each search, and use the index in the file for collections of several hundred thousand passages. A search after
a write adds the new passages first. A read snapshot uses the index of its store until that has to follow a later write; then its own searches
build one more, with the same time and memory, until the snapshot ends. Searches of one store run one after the other.

**Protected document keys and vectors** (`ValueProtectionOptions`). A protected key has up to about 4,200 characters. A protected vector has about
1.4 times as many numbers; PostgreSQL (pgvector) keeps at most 16,000 numbers in one vector.

## Progress of a run

`IndexRunMonitor` shows one run at a time; use one for each run that works at the same time. It has no history: what happened between two
snapshots is only in their numbers, and the times are in `StageMeasured`. These things it cannot know:

- the total of `Chunk`, `Write` and `Facts` before the end, and that of `Parse` before the last source is listed;
- the total of `Embed` without reading the pending passages once more, which it does (only with a monitor);
- how far a single large document is: a document counts when it is done;
- the work of other processes on the same index.

## Facts of a chat model

`ModelManifest.Chat` takes a context window of at most 100,000,000 tokens and at most 10,000 for each other number, but 1,000,000 for
`EmbeddingLength` and 100,000,000 for `VocabularyTokens`. The installer does not compare the
facts with the GGUF file: for a model of your own they are as right as its manifest. `CacheBytes` is an estimate of the keys and values alone. It is too
high for a model with a sliding window or with layers that keep no such cache, and it does not count the buffers to compute in.
`EstimateChatMemory` counts them, and has the same limits otherwise. It assumes that no flash attention is used, so with a long context window it can be more than a
gigabyte too high, and it does not count what a projector needs beside its file. `FitsOn` does not know what other programs use.

For a chat model in a GGUF file whose facts are incomplete the estimate uses assumed values (`ChatModelMemory.UsesAssumedValues`): 160 KiB
of keys and values for each token, or a 65,536th of the weights when that is more, 262,144 tokens of vocabulary, 40 attention heads and an
embedding length of 8,192. It is above the exact estimate for the four built-in models, not for every possible one: a model with many layers or
heads for its size can need more.

The sampling values of the built-in chat models are those of the model cards for Qwen3, and adjusted ones for the two smallest models. The
texts restrict nothing: the built-in models have no `SupportedReplyLanguages`.

A list of reply languages (`SupportedReplyLanguages`) has at most 500 language tags, each once.

## Language of a question

Only for a model with `ChatModelInfo.SupportedReplyLanguages`, and only without a fixed reply language. At most 2,000 characters are read, and the first and the last line on their
own, so that a question about a pasted text counts by its own language.

- A question of one or two words, or of words several languages share, is often not recognised (`Última factura de Acme`). It is answered with the rule "answer in the
  language of the question", also when the model does not support its language.
- About 80 languages are known. Another one that is written in Latin letters, for example Zulu, is not recognised, or rarely taken for a language it shares words with.
- Close languages are not told apart: a model that supports one of Croatian, Bosnian and Serbian, or of Indonesian and Malay, gets the questions in the others too, and often so
  with Danish and Norwegian, or Czech and Slovak.
- Arabic, Hindi or Russian in Latin letters is not recognised. SQL outside backquotes in lower case, or without any other text, counts as English.

An application that must be sure fixes the language with `ReplyLanguage`: then nothing is recognised.

## What the limits do not cover

Only PDF files are read in a process of their own. TreeSitter, SQLite, ONNX Runtime and llama.cpp are native code inside the host process:
no limit and no `catch` stops a crash there, and `LlamaCppModelOptions.GpuFallback` helps only against failures that llama.cpp reports. The header of a GGUF file is checked before llama.cpp reads it, because llama.cpp ends the
process for some damaged headers; this is no protection against a file made to attack it. A native library
named with `LlamaCppNativeLibrary` runs as code: neither its content nor its version is checked, and a build for another version of llama.cpp can end
the process. Load model files only from a source you trust and
check them against the SHA-256 of their manifest; the installer does that. A host that indexes code of strangers and must not stop runs the
indexing in a process of its own.
