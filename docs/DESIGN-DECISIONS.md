<!-- Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026-2027 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Design decisions after revision 4

The design document of the engine is kept outside this repository. This file records decisions made after its revision 4, until the next
revision includes them.

## 2026-12-19: sync pipeline and facade

| # | Design section | Decision |
|---|---|---|
| 1 | 3.1 | The facade keeps its shape: `EngineBuilder.OpenAsync` instead of `Build`, because opening a store is asynchronous, and methods directly on `IndexEngine` (`SetCollection`, `SyncAsync`, `SearchAsync`) instead of `engine.Collections`, `engine.Indexing` and `engine.Search`. |
| 2 | 3.2 | `IOrderedSourceConnector` is dropped. Every scan is ordered by key, and resuming depends only on that order. |
| 3 | 3.2, 3.8 | The store remembers the sources of a collection. The next run removes the documents of a source that is no longer listed. A run over a part of the sources sets `IndexRunOptions.KeepUnlistedSources`. |
| 4 | 3.7 | Leaving out generated files is a setting, `ScanPolicy.SkipGeneratedFiles`: on by default, off in `ScanPolicy.Documents`. It does not apply to a host's own connector, which chooses its documents itself. |
| 5 | 3.8 | When one source fails, the other sources are still processed and the run ends `Failed`. A failure of the store ends the run at once. |

## 2026-12-19: document analyzers

| # | Design section | Decision |
|---|---|---|
| 6 | 3.7, 3.11 | Office files are read with the streaming XML reader of .NET, not with the Open XML SDK. Memory and stack do not grow with the nesting of a file, every limit is checked while reading, and the package has one dependency less. |
| 7 | 3.7, 3.11 | Of AngleSharp only the tokenizer is used. Its document tree would cost memory and stack for the nesting of a page. |
| 8 | 3.11 | A document above a limit is refused with the name of the limit. It is never indexed in part, because a search would silently miss the rest. |
| 9 | 3.7 | The fingerprint is kept per document and contains the analyzer of its kind. A new analyzer version reads only the documents of its kinds again. |
| 10 | 3.7 | The content hash of an analyzed document covers its text and, unless its lines are those of the source, its title, headings and pages. A paragraph that becomes a heading is a change. |
| 11 | 3.7 | When an analyzer refuses a document or fails, its older indexed version stays and the next run tries it again. Exception: decision 13. |
| 12 | 3.11, 5.4 | (Replaced by decision 16.) PDF has no analyzer yet. PdfPig 0.1.16, the managed library ContextIndex uses, ends the process with a stack overflow on deeply nested page trees and form objects, and cannot be cancelled inside a page. It needs a process of its own or a reader with limits (section 9, question 5). |
| 13 | 3.11 | When a document gets a password, its indexed text is removed: someone has just restricted it. |
| 14 | 3.7 | The footnotes of a Word file are indexed, each after the paragraph or table that refers to it. Comments are not, because they are often internal. |
| 15 | 3.7 | RTF stays out until an application needs it. |
| 16 | 3.7, 3.11, section 9 question 5 | PDF is a package of its own and is read by PdfPig in a helper process, by default one process per document (`MaxDocumentsPerHelper` = 1), so that files cannot affect each other. A host may opt in to reuse: starting the helper costs about 450 ms, reading a short file a few milliseconds, and at 32 documents per helper a small file takes 17 ms instead of 451 ms. For a while the default was 32; the secure value is the default again. Memory, time, pages and output are limited from outside; a crash refuses only its document and ends its helper. |
| 17 | 4.1 | The helper is the assembly of the package itself, started with the .NET host of the app. The package ships no executable, no native file and no copy of PdfPig. Self-contained and single-file apps start themselves as the helper. |
| 18 | 3.7 | The code that puts right-to-left text of a PDF page into reading order comes from ContextIndex (`PROVENANCE.md`). |

## 2026-12-19: code analyzers

| # | Design section | Decision |
|---|---|---|
| C1 | 3.7, 4.1 | The indexed text is the source text. An analyzer only adds the title and the headings, so line numbers and passages stay exact. |
| C2 | 4.1 | SQL is read with an own reader of tokens, not with ScriptDom. With 100,000 levels the ScriptDom parser ended the process with a stack overflow in all 15 shapes that were tried, and its tokenizer did with nested comments. It also knows only T-SQL. |
| C3 | 3.11 | C# is parsed with Roslyn after a check of its nesting, on a thread with a stack of 64 MiB. Without the check Roslyn ended the process in 11 of 24 shapes. |
| C4 | 3.11 | TreeSitter is called directly instead of through the .NET classes of its package, because only the native function can be stopped. A line of 400,000 characters needed more than 4 GB within 3 seconds. |
| C5 | 3.11 | Code above the size limit is indexed as plain text, like Markdown. Code above another limit is refused, as in decision 8. |

## 2026-12-20: index builder, rebuild and swap

| # | Design section | Decision |
|---|---|---|
| R1 | 3.1 | `IndexBuilder` takes an unopened store instead of a store factory and an output path. `SqliteIndexStore.SealAsync` already writes the finished file in one step. |
| R2 | 3.8 | All versions of a collection are in one meta value, so every step of a rebuild, not only the swap, is one write. The builder uses the same way for a first build. |
| R3 | 3.8 | Every collection records its engine format. The format of the store alone cannot say which collections are already rebuilt. |
| R4 | 3.8 | `RebuildPolicy.Automatic` rebuilds at the next `SyncAsync`. The engine still starts no work by itself. |
| R5 | 3.5, 3.8 | `ResolvePassageAsync` replaces the event `PassageRemap`: events carry no document keys, and the host only needs the references it has stored. |
| R6 | 3.8 | A rebuild that would lose documents or vectors does not swap. The host can allow it, except when a source could not be listed completely. |
| R7 | 3.6 | Vectors of equal passages are reused only when the old version has the current engine format. |

## 2026-12-20: PostgreSQL store

| # | Design section | Decision |
|---|---|---|
| 19 | 4.1 | The package depends on Npgsql alone. Dapper is left out: plain Npgsql needs a few helper lines and the closure is one package smaller. The package Pgvector is left out too: vectors travel as `real[]` and the server casts them. Pgvector's type mapping would have to be registered in the host's data source, and again after the extension is created. |
| 20 | 4.1 | The host passes an `NpgsqlDataSource`. The store never sees a connection string or password, and many stores share one pool. |
| 21 | 3.3 | One index is one schema. Tables carry the schema version in their names, so that a newer engine creates its own tables and never waits for a reader of the old ones. |
| 22 | 3.4 | Vector search is exact by default. The approximate HNSW index is an option of the host, because it can miss hits that the contract promises. |
| 23 | 3.4 | Words are split in the store as in the SQLite store, and ranked by the same BM25. The text search configuration of a language adds stems, only when both the document and the query name that language. Languages are never guessed. |
| 24 | 3.3 | U+0000, which PostgreSQL cannot store in text, is escaped and comes back unchanged. |
| 25 | 3.4 | There are no sealed editions in this store: they are files. An index is moved between the stores by export and import. |
| 26 | 4.1 | The tokenizer rules and the BM25 formula come from ContextIndex (`PROVENANCE.md`). |

## 2026-12-20: the Starter package

| # | Design section | Decision |
|---|---|---|
| S1 | 4.1 | `ContextIndex.Engine.Starter` is a meta-package: no code, only dependencies. A beginner has to know 15 package names otherwise, and the useful minimum (engine, store, analyzers) is five of them. One line gives "index my files and search them", and the six packages stay separate for everyone who wants less. |
| S2 | 4.1 | Its content is the engine, the SQLite store, the analyzers for documents, code and PDF files, and hosting. Left out are the packages with large native files or an optional purpose: embeddings (ONNX Runtime comes from the host), chat, the llama.cpp adapter, models, web search, the PostgreSQL store, the test kit. Scheduling comes along because hosting needs it. The sizes behind this choice are in `PACKAGES.md`, "The Starter package". |
| S3 | 4.1 | It has the version of the other packages (lockstep) and depends on the others with the range NuGet writes for a project reference of the same version: that version or higher. `check-packages.py` compares the dependencies with the project references. |
| S4 | 4.1 | It is packed the NuGet way for a package without assemblies: `IncludeBuildOutput=false`, the empty marker `lib/net11.0/_._` (so that NuGet applies the dependency group of net11.0 and `NU5128` does not occur), no symbol package, no package validation. The marker is written at pack time, so no tracked file needs a licence header. |
| S5 | 4.1 | Every package has its own icon, `docs/brand/icons/<package id>.png`, packed in the root under its file name. A new project without the file packs the generic `docs/brand/icon-512.png`, and `check-packages.py` reports the missing file. |

## 2026-12-20: signed editions

| # | Design section | Decision |
|---|---|---|
| E1 | 4.1 | Signing and verifying are part of `Store.Sqlite`, not a package of their own. They need the schema of the store and nothing but .NET, so a package would only split the knowledge of one file format. `ContextIndex.Engine` and Abstractions know nothing of it. |
| E2 | 3.3 | ECDSA P-256 with SHA-256. .NET 11 has Ed25519 only as half of a combined ML-DSA signature, not alone, and a further dependency for it is not worth it. P-256 works on every platform and in the usual vaults and smart cards. The manifest names format and algorithm, so another algorithm can follow. |
| E3 | 3.3 | The manifest is one signed JSON document in one row, not a table with a column per value. The signature is over the stored bytes, so signer and reader never have to build the same bytes twice. |
| E4 | 3.3 | The key id is the hash of the public key, and the signer hands over the public key instead of a free id. Two keys cannot share an id, and sealing checks the signature before the file appears. |
| E5 | 3.3 | The rows are hashed in the order of their keys, not combined without an order: sums and XOR of hashes can be forged. The result does not depend on the place of a row in the file. |
| E6 | 3.4 | The hash includes the tables behind the keyword index, and the check runs `integrity_check` for the other indexes. A hash of the texts alone would not notice that somebody made a passage impossible to find. |
| E7 | 3.3 | The definitions of all tables and indexes have a hash of their own, compared before a row is read. Names outside a fixed list, views and triggers are refused before anything else. |
| E8 | 3.3 | The publisher that is shown comes from the trust list of the host. The name in the file is only a claim: the holder of any trusted key could write another name. |
| E9 | 3.3 | A revoked key invalidates all its editions, also older ones. The date in an edition comes from the holder of the key. For a normal change of keys there is `SignedUntil`. |
| E10 | 3.3 | Opening an edition checks only its schema and does not verify it. A full check reads the whole file; the host decides when, and what an unsigned file means for it. |
| E11 | 3.3 | `Unsigned` is the default value of `EditionStatus`, so a status nobody set is never `Valid`. |
| E12 | 3.3 | `VerifyAndHoldAsync` maps the one handle it opened into memory, and both the check and the store read that mapping with `sqlite3_deserialize`. SQLite cannot take a .NET file handle, and a second open by path can reach another file. On Windows the handle also forbids writing into the file while it is held; Linux and macOS have no such lock, so the folder rights protect against that. An error of the medium while a mapped page is read ends the process, so a file on a drive that can vanish should be copied first. |
| E13 | 3.3 | The order of editions is the signed `CreatedAt`, not a new number: it is in every edition that exists, and the format does not change (an older engine refuses a manifest with a field it does not know). It trusts the clock of the publisher. A publisher whose clock ran ahead makes the reader allow one downgrade. |
| E14 | 3.3 | The newest accepted date lies in the meta values of a writable store of the host, under a hash of an identity the host chooses. It is not in the edition, which is exchanged, and not in a further file. The identity does not come from the edition or the key, so neither another name nor an older key starts a new history. |

## 2026-12-23: facts of a document (`docs/proposals/FACTS.md`)

| # | Question | Decision |
|---|---|---|
| F1 | Tables on demand or a new schema version | Additional tables with a version of their own, created by the first facts. No index is built again. |
| F2 | How certainty is expressed | A number from 0 to 100; its steps are defined by the producer. |
| F3 | `GraphData` and `StoreFeature.Graph` | `[Obsolete]` with the first preview that has facts, removed before 0.1.0. |
| F4 | A rebuild when facts of the application could not be copied | The swap is allowed; the missing facts are counted in the result and stay pending. |
| F5 | Queries and walks over several stores | Later, when an application needs it. |
| F6 | Facts from the code analyzers of the engine | Not now: only the extension points. |
| F7 | Filtering facts by attributes of their document | A general attribute filter in `SearchFilter`, for searches and facts alike, as its own proposal. |
| F8 | Slices per preview | Slices 1 to 6 first, 7 and 8 in the next preview. |

## 2026-12-23: embedding runtime (`docs/proposals/EMBEDDING-RUNTIME.md`)

| # | Question | Decision |
|---|---|---|
| R-Q1 | Schedulers that come with the engine | `AllDevices` and `Only` first; a scheduler that learns from measured speeds as a slice after R3. |
| R-Q2 | Settings for the NPU providers of each vendor | The application passes them as data; tested values per vendor only after a test on its hardware. |
| R-Q3 | Which NPU first | The one the project has hardware for; the others are marked "not tested". |
| R-Q4 | Who fetches DirectML | The application, with `ExtractAsync` for the safe part. |
| R-Q5 | Graph changes for DirectML and WebGPU | Both imported as ready-made graph sources after S8 and R7, off by default. |
| R-Q6 | Is a pool ever the default | No, only with a scheduler. |
| R-Q7 | An assumed value in a model from a repository | The model is usable and the finding says `Assumed`. |
| R-Q8 | Previews | Three steps: R1 to R3 with R8; then R9 to R12; then R4 to R7. |

## 2026-12-24: requests of applications for the embedding provider

| # | Question | Decision |
|---|---|---|
| Q1 | A lost GPU: fail the texts or use the next device | Both, as a choice of the application (`EmbeddingDeviceLoss`). `FailTexts` stays the default; the next device takes over only after it was compared with the vectors that are there. |
| Q2 | Probe vectors an application has kept for texts of its own | It hands them over (`ImportedProbes`). The engine does not read files of applications and does not take the vectors for its own: a device that fits them stores the engine's. |
| Q3 | A tokenizer that cannot encode the probe texts | The model loads and the provider reports it. Without any text to compare, only the processor works: wrong vectors of another device would go unnoticed. |

## 2026-12-24: a device check with texts of the application

| # | Question | Decision |
|---|---|---|
| DC1 | Who has the limits | The application. `CheckDevice` returns cosines and no verdict; `ToComparison` makes the bridge to `IDeviceVectorPolicy`, with the reference `Imported`: a new value would break a `switch` of an application. |
| DC2 | The form of texts and stored vectors | `EmbeddingProbeRecord`, which exists. The texts are passed too, and a record with other texts is refused: after a change of its texts an application would otherwise compare vectors of different texts. |
| DC3 | A text without a usable vector | It counts as 0, and there is no new record. Left out, it would make a broken device look good. An inference that fails is an error, not a number. |
| DC4 | A text that is alone in its batch | It does not count, and without any batch of two texts the result is null. Its cosine is always 1 and would say that batches are fine. |
| DC5 | Batches on a device that gets single texts from the provider | Only when the application names a size. |
| DC6 | What belongs to the identity | What changes vectors without a change of the model or the device: native ONNX Runtime, operating system, driver, `DirectML.dll` and the instruction set. Two identities are compared as a whole. |
| DC7 | The identity of the computer | Not in it: the engine keeps names of machines out of its records. The application adds its own when its data can move. |
| DC8 | An unknown driver | Null and documented, not guessed from the list of adapters: with two cards the wrong one could be named. |

## 2026-12-24: many collections in one PostgreSQL schema

| # | Question | Decision |
|---|---|---|
| PG1 | A schema for each collection, or many collections in one | One index stays one schema (decision 21), and an index holds any number of collections. A schema for each collection costs about 35 relations, its own opening and its own instance id; nothing is gained but separate deletion. |
| PG2 | The write lock | One for each collection. A write shares the lock of the index and holds that of its collections alone; a write that concerns the whole index holds the lock of the index alone. The latter is the lock older engines take, so an older engine and this one never write at the same time. |
| PG3 | Deadlocks | All locks are taken in one order: index, collections by id, removal of orphaned facts, new models by name. Tables for facts are created in a transaction of their own, before the one that writes. |
| PG4 | The totals of the ranking | One row for each collection. A single row would make all writes wait for each other again, whatever the lock. |
| PG5 | What a search counts | The searched collections together, not the whole index. Otherwise the content of one collection would change the order in another, and a search in one would rank the hits of all. The formula stays that of decision 23. The price: with several collections in an index, the scores differ from those of the SQLite store, which can only count its whole file. |
| PG6 | The order of ids | The ids of passages and facts become visible in their order within a collection, no longer across the index. Every page of a collection relies only on the first. A walk through facts of several collections in pages can miss what is written meanwhile; a read snapshot does not. |
| PG7 | Additional tables or a new schema version | A new schema version, so the index is built again. An older engine keeps one total for the whole index and would leave wrong ones. The old tables are emptied, because they hold text, and not dropped, because that would wait for their readers. The facts get new tables too: their rows name documents by number. |

## 2026-12-24: chat for applications

| # | Question | Decision |
|---|---|---|
| CH1 | Where the lasting conversation store lives | In `Store.Sqlite`. The chat package brings no third-party package and no native file, and stays so. |
| CH2 | How `Store.Sqlite` knows the port | `IConversationStore`, `ChatTurn` and `ChatSource` move to `Abstractions`; the chat package forwards them. A reference from `Store.Sqlite` to the chat package would bring chat into the Starter, which S2 leaves out, and a package of its own would hold one class. |
| CH3 | Subjects | A store object is bound to one subject when it is created. The port has no parameter that a caller could forget. |
| CH4 | Which rules of the prompt can be replaced | All, also the one about untrusted text: a host with complete rules of its own must not send some twice. What protects without the help of the model (elements with random ends, neutralised text, approval of tools) cannot be turned off. |
| CH5 | The seed | A number from 0, not the unsigned range of llama.cpp, whose highest value means "random". |
| CH6 | The fake chat model | In `Testing`, which therefore references the chat package: it is managed and has no dependency of its own. |

## 2026-12-24: chat models on a server

| # | Question | Decision |
|---|---|---|
| C1 | Name of the package | `ContextIndex.Engine.Chat.OpenAICompatible`: it follows `Chat.LlamaCpp` and names the protocol, not a company. |
| C2 | Ollama as a second package, or in this one | In this one, as a class of its own (`OllamaChatModel`). Neither needs a third-party package, and address check, key, time limits, repetitions and errors are the same code. |
| C3 | Ollama through its OpenAI-compatible interface | No, through its own: only there can a request set the context window and forbid the cutting of a prompt that does not fit. |
| C4 | Servers in the own network | Refused unless `AllowInternalAddress` is set, also `localhost`. The web search allows the address of its server by itself, but here the prompt and a key are sent. Metadata services stay refused, and a public address needs https. |
| C5 | The API key | A function, never a value in the options, so no text of a type can show it. The error text of a server is never passed on. |
| C6 | What a model can do | The application says it. The package does not ask the server and does not guess from the name. |

## 2026-12-24: keyword search for applications

| # | Question | Decision |
|---|---|---|
| K1 | How a query says that a term is the beginning of a word | A second list, `KeywordQuery.PrefixTerms`. A flag for each term would change the type of `Terms`, and a "*" in the text would make text syntax. |
| K2 | How beginnings are ranked and counted | As one term, whatever the number of different words: BM25 in both stores, and the rule for common words. |
| K3 | Beginnings and word stems in PostgreSQL | Beginnings find exact words only. A stem is stored as `de/haus`, so the beginnings `d` and `de` would find every German passage: for such beginnings the store reads the words without the stems. The schema stays as it is. |
| K4 | Beginnings behind `ValueProtectingIndexStore` | They find the whole word. An error would break the search of a host that encrypts, and tokens for every beginning would show more about the words. With the keyword index in memory (VP7) they work as beginnings. `IStoreFactory.FindsWordsByPrefix` tells the contract tests. |
| K5 | Smallest length of a beginning | None; `LIMITS.md` says what a short one costs. |
| K6 | Switch for common words | `LeaveOutCommonTerms` turns off everything that leaves out words and is on, as before. `IsCommonTerm` adds the words of the application, also in a keyword search. |
| K7 | Lists of stop words in the engine | None. They depend on the language and the subject, and the engine does not guess the language of a query. |
| K8 | Order of equal scores | The order the engine had is now promised: store id, document id, passage id. An order by key or title would need another read before the page is cut. |

## 2026-12-24: protection of stored values, second part

| # | Question | Decision |
|---|---|---|
| VP1 | Vectors, meta values and document keys | Options of `ValueProtectingIndexStore`, all off. A store without them is written as in 0.1.0-preview.5. |
| VP2 | A store that is opened with other options | Refused (`StoreProtectionMismatch`). The options are part of the check value of the key, so an older engine refuses the store too instead of reading cipher texts as values. No conversion in place: it would leave old plain pages behind. |
| VP3 | The context of a value | Two members of `IStoreValueCodec` with default implementations, so that an existing codec keeps working. Used for the new kinds only: with it on texts and hashes, every existing store would need a new index. |
| VP4 | How a store keeps an encrypted vector | As finite float32 numbers with three bytes each, so that any store, also PostgreSQL with pgvector, keeps them without a new column type. `VectorSearch` is reported as not supported, because a store would rank noise. |
| VP5 | Document keys | Deterministic: the store must find a document by its key. That equal keys are visible as equal is documented. |
| VP6 | Names of meta values | Plain. The store and the engine find values by the beginning of the name. |
| VP7 | Keyword index in memory: where | In `Store.Sqlite`, not in the decorator: search, filters and scores are the code of the store and stay equal. The decorator gives it the decrypted texts through the port `IMemoryKeywordIndexStore`. |
| VP8 | How a file says that its keyword index is in memory | It has no table for it. A note in meta could be ignored by an older engine, which would then write words into the file. |
| VP9 | Changing the location of an existing index | Only without passages; otherwise `StoreKeywordIndexMismatch`. A silent change would leave words in free pages. |
| VP10 | `SecureDelete` and the keyword index | Also sets the `secure-delete` setting of FTS5: `PRAGMA secure_delete` alone leaves the words of deleted passages in the index until a merge. |
| VP11 | `TrustedSchema` | True by default, which leaves the setting of SQLite as it is. |
| VP12 | `BeforeReset` | A callback under the write lock with a copy as the only operation. When it throws, nothing is discarded: losing data is worse than a failed open. |

## 2026-12-24: write lease between processes

| # | Question | Decision |
|---|---|---|
| WL1 | Where the lease lives | `FileWriteLease` in `ContextIndex.Engine`, next to `InProcessWriteLease`: it needs nothing but .NET, and every file-based store can use it. The default stays inside the process. |
| WL2 | What says that a lease is held | The lock of the operating system on an open file, nothing else. A process id or a time in the file would have to be judged after a crash, and process ids are used again. |
| WL3 | Lock files after the release | They stay, empty. Deleting one lets two processes hold the same lease on Linux and macOS: one locks the deleted file, the other a new one. |
| WL4 | A file system without locks | Refused (`WriteLeaseUnavailable`). .NET opens the file without a word there, so the lease opens it a second time, which must fail. Running without protection would be worse than an error. |
| WL5 | A folder that cannot be written | The same error, not "busy": a scheduler would try again for ever. |
| WL6 | Waiting | A method of the class, `AcquireAsync` with a time limit; the port `IWriteLease` stays without waiting. The end of the time is the answer "busy" and no exception. |
| WL7 | Names of the files | The SHA-256 of both ids, so that no id becomes part of a path. |
| WL8 | A lease that is never disposed | Held until the process ends. The garbage collector would otherwise free it at any time. |
| WL9 | Who holds the lease | Not told (`Holder` is null). It would need a second file that can be out of date, and would show process ids or computer names. |

## 2026-12-24: share of a GPU in the resource budget

Decided while it was built, each time with the safest default.

| # | Question | Decision |
|---|---|---|
| G1 | Percent of what | Of all the memory of the GPU. No runtime can limit the computing time by itself (for a chat model the engine does since [BT1](#2026-12-24-limit-of-the-computing-time-for-a-chat-model)), and a share of the free memory would change with every other program. |
| G2 | How a GPU is named | By `GpuAdapter.Id`, never by its place: the order can change, and a limit would then hit another card. |
| G3 | How `LlamaCppChatModel` keeps the limit | By the number of layers. llama.cpp has no limit for memory, and no native call is added. The sizes come from the header of the file; contexts are counted for all parallel answers with the whole context window, because layers cannot move while an answer runs. |
| G4 | The memory of the GPU or the sizes of the model are not known | The GPU is not used and the status says so. A limit that cannot be checked would only look like one. |
| G5 | The limit leaves no layer on a GPU the application chose | The processor, not another GPU: that needs `GpuFallback = NextGpu`, as after a failure. Without a choice, the next GPU that has room is used. |
| G6 | A limit changes while an answer runs | The answer goes on. The next answer that finds the model free loads it again: a second copy would take more memory than allowed. |
| G7 | 1 to 99 percent for embeddings | Limits only the working memory, and only on a GPU whose memory is known. Leaving out every other GPU would turn off CUDA for applications that set one percentage for all. 0 percent and the choice of a GPU are exact. |
| G8 | `MaxMemoryBytes` and `Background` for a chat model | No effect, and documented so. The weights cannot be made smaller, and an answer is work somebody waits for. |
| G9 | The estimate of a chat model after measuring it on a GPU | 300 MiB more for the driver and the runtime. Without them, a model took 121 to 155 MiB more than its limit with CUDA. One number for Vulkan and CUDA: Vulkan needs less, which costs a layer or two and is on the safe side. |
| G10 | The buffer to compute in, which is much smaller with flash attention | Still counted without it, although that is 0.8 to 1.0 GiB too much for models with 32 to 40 heads and 16,384 tokens. Whether the GPU can do flash attention is known only when the context is made, after the layers were placed. |
| G11 | Vulkan without flash attention takes a buffer of 1 GiB or more twice | Documented, not counted. It was seen only with flash attention turned off by hand; counting it would take another GiB from every GPU that has it. |

## 2026-12-24: token ids of 0.1.0-preview.4 for BPE files

| # | Question | Decision |
|---|---|---|
| TI1 | A value of its own for BPE, or the one there is | `EmbeddingTokenizerIds.Preview4` for both kinds: it names a version, and an application wants all ids of that version. |
| TI2 | `Preview4` for a file that version refused | The reference ids, not an error. No vectors were made with such a file, and an application can then use one value for all its models. |
| TI3 | How exact the old ids are | Exact for every file and text, also where the old result makes no sense (a token for a text of which the normalizer leaves nothing). The tests compare with the released tokenizer, kept unchanged in the test project. |
| TI4 | A model that already had `Preview4` with 0.1.0-preview.5 | Its BPE ids change, and the changelog says so. There the value had no effect, against its name; a third value for one preview would keep that mistake. |

## 2026-12-27: which tokenizer files are affected

| # | Question | Decision |
|---|---|---|
| TV1 | A token-id version in `VectorSpace.Id`, or a member that reports the difference per file | The member, `EmbeddingTokenizer.IdsDifferFromPreview4`. A new part of the id would give every stored model, also the unaffected ones, a new space, which is what the application wants to avoid. The id also could not say which choice made the stored vectors. |
| TV2 | Compare the encodings of a set of texts, or read the structure of the file | The structure: the rules that changed are known, so the answer does not depend on a set of texts and loads no vocabulary. A test compares it with the encodings of the released tokenizer for generated files. |
| TV3 | A file for which it cannot be sure | True (it can differ): a file with a normalizer and an added token with `normalized`. A wrong true embeds again for nothing; a wrong false keeps wrong vectors. |

## 2026-12-31: naming the token ids in `VectorSpace.Id` after all

| # | Question | Decision |
|---|---|---|
| TS1 | Revisit [TV1](#2026-12-27-which-tokenizer-files-are-affected) now that an application asked for the ids in the id | An opt-in member, `OnnxEmbeddingModel.DistinguishTokenizerIdsInSpace` (default false), not a new, always-on part of the id. TV1's objection still holds for an application that does not ask: a new part would give every stored model, also the unaffected ones, a new space. Opting in accepts that cost on purpose, for an application that would rather fail loudly on a mismatched choice than rely on `IdsDifferFromPreview4` and its own bookkeeping. |
| TS2 | What opting in changes for a definition that already used `Preview4` | Its `Space` changes: the stored vectors become pending under the new id, the same as any other change to the model. An application opts in once it is ready for that, not by accident. |

## 2026-12-31: Q1b, Q9, Q10 — device-loss confirmation and recovery, reviewed together

Edu Index requests Q1b, Q9 and Q10 all touch `OnnxEmbeddingProvider.CheckHealthAsync` and the one-text-at-a-time retry after a batch fails, so
they were reviewed as one design instead of three independent changes.

| # | Question | Decision |
|---|---|---|
| QD1 | Q1b: skip the short probe text for `Fail` and `UseCpuAtOnce`, so any first error alone is a loss | **Declined.** The probe is what tells a lost device from a text that genuinely needs more memory than it has (`docs/PACKAGES.md`, "A call that hangs in a driver..."). Skipping it for these two options would fail the whole call, or evacuate every GPU, for a device that was never lost. `UseNextDevice` already needs the probe for the same reason; there is no good reason to treat the other two options differently. |
| QD2 | Q1b: new sessions right after `Fail`, instead of at the next call | **Declined**, and documented more plainly why (`docs/PACKAGES.md`). `Fail` already ends the call and gives the failed passages back as pending; nothing needs the device again before the application decides what to do with the loss. Opening a session nobody asked for yet would often be wasted. The next call already opens it normally, from the first device onward. |
| QD3 | Q9: a pool (`OpenPoolAsync`) never calls `DeviceChoice.Lose` for `UseCpuAtOnce`, unlike a provider that is not a pool | **A real bug, fixed.** `CheckHealthAsync`'s pool branch now calls `Lose` and `LoseOtherDevices` for `UseCpuAtOnce` too, the same as the non-pool branch a few lines below it. Before the fix, `EmbeddingPoolDevice.Problem` stayed null for a lost device under this option, and the next pool opened kept retrying it (`LoadModelAsync`'s trim of `chosen.Lost` never saw it). |
| QD4 | Q10: after a loss, the texts of the failed batch are still tried one by one — is that N retries? | **Not a bug, confirmed by tracing the code, not just by the earlier review that said so.** The short probe runs at most once per failed batch: once a device is marked `Lost`, a later text of the same batch skips it (`failed == device.Health.Lost` in `CheckHealthAsync`). With `UseNextDevice` or `UseCpuAtOnce` the device is also marked `Removed` at that point, so the rest of the batch is given back unread, with no more inferences on it. With `Fail` the device stays attached on purpose (`QD2`), so each of the batch's own texts still gets its own real attempt and its own exact error, which is more useful than one shared `EmbeddingDeviceLost` for texts already in flight; only a *new* batch is never started after the call is told to abort. Clarified in the XML doc of `OnnxEmbeddingProvider` instead of changed in code. |

## 2026-12-31: Q2b — a sanitized message instead of none at all

| # | Question | Decision |
|---|---|---|
| QS1 | Persist the raw ONNX Runtime message after all, as literally asked, or keep refusing it | Neither. `EmbeddingDeviceStatus.SanitizedMessage`: the message with a local path, a UNC share, a reported host name and a GUID removed by `EmbeddingErrorSanitizer`, next to the untouched, stable `Error` code. More than today's flat refusal, without the raw text's paths and machine names. |
| QS2 | A regex over known path shapes, or an allowlist of ONNX Runtime's own message templates | The regex. A template allowlist would need to be kept in step with ONNX Runtime, driver and operating system messages across every version this engine supports; a regex over Windows paths, UNC shares, POSIX paths, `hostname=` and GUIDs degrades to redacting a little too much instead of going stale and leaking a path it no longer recognises. |
| QS3 | What a message the patterns do not fully clean still has | Dropped: the whole message becomes null rather than a partly-redacted one. Something is always better than a stale pattern silently leaking a path, so this case fails closed. |
| QS4 | Which message to use for a lost device: the one of the text that triggered the check, or of the probe that confirmed it | The probe's: it is unambiguous evidence of a lost device, where the original text could have merely been too large for the device's memory (`QD1`). |

## 2026-12-31: Q7b — a passages-only thread cap, reusing `ThreadGate`

| # | Question | Decision |
|---|---|---|
| QT1 | A new gate, or the one `MaxProcessThreads` already shares across models and calls | The same `ThreadGate`, a different key: `MaxProcessThreads` gates the tokenizer, `MaxPassageInferenceThreads` the inference itself, and only for passages, never a query. |
| QT2 | Where to enter the gate: around the device's own inference, or before the device is even rented | Before renting a device, the same place `call.Pauses` already waits for `Budget`: a device should not sit idle while a worker waits for a process-wide slot that has nothing to do with that device. |
| QT3 | Default | Null, not limited, the same as `MaxProcessThreads`: an application that does not ask for the cap sees no change in behaviour. |

## 2026-12-31: F3 — reading a graph before it is downloaded

| # | Question | Decision |
|---|---|---|
| FP1 | A new parser for a partial file, or the existing `OnnxGraphFile`/`ProtoReader` over a different byte source | The existing one. It already never reads a weight's own bytes, only skips over them by the length it declares, so the walking logic needed no change at all: only `ProtoReader`'s own buffer refill became a pluggable `Func<long, Span<byte>, int>` instead of always `RandomAccess.Read` of a real file. |
| FP2 | What a position between `head` and `tail` does | Throws from the fill function, caught once at the top of `OnnxGraphFile.ReadPartial`: whatever `Inputs`/`Outputs` were already collected are kept, `complete` becomes false. Never guessed at, and never confused with a truly damaged file: a tag or a number that is wrong within bytes actually given still throws `InvalidDataException`, same as reading a whole file. |
| FP3 | What a partial read reports besides inputs and outputs | Nothing. Operators, weight files and the precision depend on parts `head` and `tail` do not reliably cover (the same reasoning that kept the token-id version out of `VectorSpace.Id` by default, [TS1](#2026-12-31-naming-the-token-ids-in-vectorspaceid-after-all)): reporting them from a partial read would look more authoritative than it is. |

## 2026-12-31: F7 — Vulkan and Metal adapters without a native backend

| # | Question | Decision |
|---|---|---|
| FV1 | Where the new probes live, given that `LlamaCppGpus.ListInstalled` (Chat.LlamaCpp) is the file the request names | `src/Shared/Hardware/` (already shared with `DxgiAdapters`), as two new, self-contained, internal files (`VulkanAdapters.cs`, `MetalAdapters.cs`): zero edits to any existing file of Chat.LlamaCpp, which another branch was touching for F12 at the same time. The public surface is a new method of `ExecutionProviders` (Embeddings.Onnx), which already has the identical `DirectMlAdapters`/`ListComputeDevices` shape for DXGI. `LlamaCppGpus.ListInstalled` keeping its own shape (empty on macOS, no Vulkan check) is left as a later, independent change for whoever owns that file; it was not touched here. |
| FV2 | How Vulkan is probed without a native llama.cpp or ONNX Runtime load | A throwaway `VkInstance` (no extensions, no validation layers) through the system's own Vulkan loader (`vulkan-1.dll` / `libvulkan.so.1`), just to call `vkEnumeratePhysicalDevices`, `vkGetPhysicalDeviceProperties` and `vkGetPhysicalDeviceMemoryProperties`; no `VkDevice`, window or queue. That a card is enumerable at all **is** the proof Vulkan can use it. Verified against the real GPUs of the machine these commits were written on (an NVIDIA discrete and an AMD integrated one), not only compiled. |
| FV3 | How Metal is probed, and how sure that part is | `MTLCopyAllDevices()` plus a handful of Objective-C messages (`-count`, `-objectAtIndex:`, `-name`, `-recommendedMaxWorkingSetSize`) sent through `libobjc.A.dylib`, avoiding every selector that would need `objc_msgSend_stret`/`_fpret` instead of the plain one. **Not verified on real macOS hardware**: this environment has none. Compiled and reasoned through carefully, following the same pattern used by other cross-platform .NET libraries for Objective-C interop, but it is the one part of F7 that still needs a real run on a Mac before anyone relies on it. |
| FV4 | Why Windows reports nothing new here | `ExecutionProviders.DirectMlAdapters`/`ListComputeDevices` already list Windows GPUs without loading a library. Vulkan-probed ids would not match DXGI's (no PCI address or subsystem id from core Vulkan 1.0 without extra extensions), so adding it on Windows too would show the same card twice under two ids instead of merging into one `ComputeDevice`; not worth the extra native surface for a platform DXGI already covers. |

## 2026-12-24: live progress of a run

| # | Question | Decision |
|---|---|---|
| LP1 | Callback or snapshot | A snapshot the application asks for (`IndexRunMonitor`). A callback for every document or batch would run application code on the threads of the engine, and would have to be throttled by everybody. |
| LP2 | The existing `IndexProgress` | Unchanged: one call after every commit. A new type with another name, because changing the record would break its users. |
| LP3 | Who writes | `IndexRunReporter`, one for each run. A late report of an old run therefore cannot change the next one. It is public, because applications with an index loop of their own use the same building blocks. |
| LP4 | Two runs with one monitor | The second one throws `InvalidOperationException` and does not start. Mixing the numbers of two runs would be worse than an error. |
| LP5 | Thread safety and cost | One lock for each run; the values of a snapshot are of one moment. No allocation for each report (tested). A snapshot is an object, made only when it is asked for and something has changed. |
| LP6 | Totals nobody knows | Null, or marked as not final. No estimate: a bar that goes back is worse than none. |
| LP7 | The total of the embedding | The pending passages are counted by reading them, only with a monitor. That is little beside computing their vectors, and the stores have no count of their own. |
| LP8 | The embedding after a completed run | Shown as part of the run. The end in the monitor is the state in the journal; a failed embedding is seen at its stage. |
| LP9 | Where the monitor is given | For each run (`IndexRunOptions`, `RebuildOptions`), not for the engine: an engine can run several collections at once. |
| LP10 | Times, speed and time left | Not part of it. The application has a clock and the numbers; the measured times are in `StageMeasured`. |

## 2026-12-24: options for comparing devices

Decided while it was built, each time with the safest default.

| # | Question | Decision |
|---|---|---|
| CD1 | How the time limit begins after the warm-up | A second limit, `WarmUpTimeLimit`, and not a switch: with a switch, a device that hangs in the warm-up would never be stopped. Null keeps one limit for everything. |
| CD2 | The warm-up takes longer than its limit | As when `TimeLimit` ends the comparison: a result without rounds, and the device does not count as failed. |
| CD3 | Which failures `StopAtFirstFailure` means | All that would be in `Failures`, also in the warm-up and also an error for one text. The round in which it happens does not count. |
| CD4 | A winner after such a stop | None, also when three or more devices were compared and enough rounds were complete: the application asked for all devices or no choice. The complete rounds of the others stay in the result. |
| CD5 | Where the original exception is | In `EmbeddingCalibration.Exceptions`, by the id of the device. `EmbeddingDeviceStatus` is also used for pools and events, which must not carry a message with private values. |
| CD6 | Exceptions in a stored result | Left out by `System.Text.Json`, and so by `JsonCalibrationStore`. A message can contain paths, and an exception cannot be read back. |

## 2026-12-24: a plan that changes during an embedding run

| # | Question | Decision |
|---|---|---|
| DP1 | How a run gets another plan | `EmbeddingDispatcher.ChangePlan`, from any thread, for this run and later ones. The application knows when its devices are ready; a scheduler that is asked again and again would only guess. Without a call nothing changes. |
| DP2 | Another plan or another pool | Only another plan. A pool can already get devices during a run, and two pools in one dispatcher would need rules for ids, for the check of the vectors and for the end of the run. |
| DP3 | The devices of the earlier plan | They get no more work, but stay in reserve while the pool lists them, as every device outside the plan does. So a run goes on until the new devices are there, and after all of them have failed. They keep their batch size, because a larger one may not fit into their memory. |
| DP4 | A device that failed, named again by a new plan | It stays out until the run ends. Otherwise a run could fail for ever. |
| DP5 | A second try on the same device | `DeviceRetryDelay`, off by default: one more call after a fixed time, for devices behind a connection. A lost device does not try again, and neither does one that returns the wrong number of results. |
| DP6 | Where the rule for the last batches belongs | In the scheduler (`IEmbeddingScheduler.Repeat`, with a default). It has the speeds, and the engine already handles its mistakes. `RepeatLastBatches` stays the switch, so a scheduler alone cannot cause double work. |
| DP7 | The number of passages that are left | The dispatcher counts what it has read (`QueuedPassages`, `UnfinishedPassages`). It does not ask for a total: that can grow during a run, and the application knows it. |
| DP8 | `FastDevices` after a new plan | It keeps what it measured of a device with the same batch size and measures the others anew. |

## 2026-12-24: addresses of the web search

| # | Question | Decision |
|---|---|---|
| W1 | A rule in the engine, or a callback of the application | Both. The rule was there and stays the default: only public addresses, checked when the connection is opened and for every redirect. `ConnectionFilter` is asked after it. |
| W2 | May the callback open an address the rule refuses | No, it can only refuse. A function that forgets one range would open metadata services and the own network to every search result. Servers in the own network are opened by name and port in `InternalTargets`, as before. |
| W3 | A switch that opens the whole own network | None. A search result comes from a stranger and would reach every device there. |
| W4 | When the callback is asked | For each new connection with the checked address, so an answer of the name server cannot change afterwards. Not for each request on an open connection: host and address are the same. |
| W5 | A callback that throws | Nothing is connected, and the request fails with `WebRequestFailed`. |
| W6 | The rule for other connections of an application | `WebAddresses.IsPublic`, in the web search package. The lists of ranges stay internal, so that they can grow. |

## 2026-12-24: JSON Pointers of passages

| # | Question | Decision |
|---|---|---|
| JP1 | Where a passage says its JSON Pointer | In a result of its own, `JsonPassage` from `StructuredTextChunker.TryChunkJson`. A property of `DocumentChunk` would be lost in every store without a word, and storing it would need a new schema and a new index. The passages depend only on the text and the sizes, so the pointers can be made again at any time. |
| JP2 | A passage with several records | Three pointers: the smallest element around all records, the first and the last record. The first alone would hide the others, the common one alone would often be a whole array. |
| JP3 | Member names | Complete and with the JSON escapes resolved, as RFC 6901 needs them. `HeadingPath` keeps its shortened names, because it is part of search texts and embeddings. |
| JP4 | JSON Lines | The records count as elements of one array, as in `HeadingPath`. RFC 6901 knows only one document. |
| JP5 | Very long pointers | Above 4,096 characters the closest element around it is named. It still contains the record, and the memory stays bounded. |
| JP6 | Escapes that JSON does not know | They stay as they are written. The chunker accepts such texts, so asking for pointers must not fail. |
## 2026-12-24: sources page by page

| # | Question | Decision |
|---|---|---|
| PS1 | How a connector offers pages | A second interface, `IPagedSourceConnector`, that extends `ISourceConnector`. Existing connectors do not change, and their runs are the same. Decision 2 stays: the pages need no order. |
| PS2 | What a run after an interruption removes | Nothing. It does not see the pages before the cursor, and deleting a document that still exists is worse than keeping one that is gone. The report says `ResumedAtCursor` and is not complete; the next run sees everything. Storing the keys of all pages would make the checkpoint as large as the source. |
| PS3 | When a stored cursor counts | Only for the same collection, reading, connector id and kind of run, and only while the store has at least as many documents of the source as were committed. Otherwise a deleted collection would stay empty before the cursor. |
| PS4 | A cursor the source no longer accepts | `SourceCursorException`: the run starts again with the first page. After every other exception the cursor stays, because a server that is away for a moment must not cost the progress. |
| PS5 | How an unread part is named | By the beginning of its keys. It can be reported and compared without calling the connector again. Keys without a common beginning: `Problems`, which keeps the whole source. |
| PS6 | Whether a scan with unread parts is complete | No. A host that deletes missing documents itself after a complete scan would otherwise delete those of the part. |
| PS7 | Embedding after each page | Off by default. Each page would start an embedding, and with several devices load the model again. After a failure the pages wait for the end of the run, because each of them would try the failed passages again. |
| PS8 | Order of the steps after a page | Documents, cursor, then embedding. Passages without a vector are pending in the store, so a crash before the embedding loses nothing. |
| PS9 | Rebuilds | Without a cursor. A document that is gone, or could not be read before the interruption, would otherwise be wrong in the new version without a notice. |
| PS10 | Texts on a page | Optional, `SourcePage.Texts`: a database gives the rows with the listing. `ReadAsync` must still read every document, because `ReadLinesAsync` uses it. |

## 2026-12-24: a named native library, and facts of chat models

| # | Question | Decision |
|---|---|---|
| NL1 | Where an application names its own llama.cpp library | `LlamaCppNativeLibrary.UseLibrary`, beside `UseFolders`, not a property of `LlamaCppModelOptions`. The library is loaded once per process: with a path for each model, only the first would count. |
| NL2 | What happens when the named library cannot be loaded | The load fails. Taking another build would hide that the application runs a version it did not choose. `UseFolders` still falls back, because it says where to look, not what to take. |
| NL3 | A delegate that returns the path | None. The application can compute the path before it calls `UseLibrary`; for a choice among the builds that were found there is `ChooseGpuBuild`. |
| CF1 | A catalog of GGUF models | `ModelCatalog.BuiltInChat` stays the only one. A type of its own would repeat the checks, the installer and the records. What was missing are facts of a chat model, an optional part of the manifest. |
| CF2 | Which facts | Numbers from the header that are needed before the download: context window, layers, heads, head size. Their names are those of the [proposal](proposals/MODELS-API.md), whose other facts can be added later. Tools and reasoning come from the open model, and texts, recommendations and sampling values from the application. |

## 2026-12-24: reply language of the chat

All seventeen decisions with their reasons are in [Reply language](proposals/REPLY-LANGUAGE.md). The ones an application notices:

| # | Question | Decision |
|---|---|---|
| RL1, RL2 | How a language is fixed | With the existing `ReplyLanguage`, now also as a language tag. Null stays automatic. A second option for the same thing could contradict the first. |
| RL3, RL4 | Where a model says its languages | `ChatModelFacts` in the catalog and `ChatModelInfo` at the open model; the application passes the list on. Null means "not restricted", so existing models go on as before. |
| RL5, RL6 | Lists for the built-in models, or from the GGUF header | None. Publishers name examples, not complete lists, and a list that is too short refuses questions the model can answer. |
| RL7, RL8 | What happens with another language | The turn fails with `ChatLanguageUnsupported`, for a fixed language and for that of the question. A warning would come with an answer in the wrong language. |
| RL12 | How the language of a question is recognised | Own code in the chat package: script, frequent words, letters. No dependency, no model, no request. |
| RL14 | Whether the prompt names the recognised language | No. The default prompt stays byte for byte, and a wrong guess between close languages would spoil a right answer. |
| RL15, RL16 | A question whose language is not clear | It is answered. A refusal needs evidence. |
## 2026-12-24: projector and memory in the catalog of chat models

The reasons and what existed before are in [GGUF chat models](proposals/GGUF-CATALOG.md), GC1 to GC13. The main ones:

| # | Question | Decision |
|---|---|---|
| GC1 | Where the image projector is named | A file of the same manifest with the role `projector`. It is installed and checked with the model, never without it. |
| GC4 | Manifests without roles | Stay valid. `FileOf` returns null instead of guessing from names. |
| GC8 | An estimate when a fact is missing | None. Without the buffers to compute in it could be a gigabyte too low. |
| GC9 | A placement of models | No second one. `LlamaCppModelOptions.GpuId` and `Budget` place a model; `FitsOn` answers before the download, with the same rules and limits. |

## 2026-12-24: limit of the computing time for a chat model

All nine decisions and how it works are in [Limit of the computing time](proposals/GPU-BUSYTIME-LIMIT.md). The main ones:

| # | Question | Decision |
|---|---|---|
| BT1 | Where the limit is | `ResourceLimits.MaxGpuTimePercent` and `MaxCpuTimePercent`, beside the limits of the memory and independent of them. |
| BT3 | What is measured | The time the steps really took, not an estimate from tokens per second. |
| BT5 | Answers at the same time | They take turns on the device, token by token, and share one account. Without a limit they compute at the same time, as before. |
| BT6 | When a changed limit counts | From the next token. The model is not loaded again. |
| BT9 | A limit of the processor that is set after the native library was loaded | Documented as not exact. Threads that sleep make a model slower also without a limit, so the engine asks for them only when a limit is there at the first load. |

## 2026-12-24: size of a SQLite index

Measurements: [Size of a SQLite index](MEASUREMENTS.md#size-of-a-sqlite-index).

| # | Question | Decision |
|---|---|---|
| IS1 | A new schema version or a second layout of version 2 | A second layout. New files are compact, existing files and editions keep theirs, and no index loses its vectors. The statements of the store are the same for both. |
| IS2 | How the keyword index stops keeping a copy of the text | External content through a view, not `contentless_delete`: scores, their order and `SecureDelete` stay as they were. |
| IS3 | The table of the vectors | A table with row ids. In a `WITHOUT ROWID` table every vector of 384 numbers or more had an overflow page of its own. |
| IS4 | The search text, which repeats the text | Stays. Storing it shorter needs a new schema version: worth it when one comes for another reason. |

## 2026-12-26: text, template and log of the application for a local chat model

| # | Question | Decision |
|---|---|---|
| HC1 | How an application keeps its own control tokens | It names the ranges of its own text on the message. A switch for a whole message or request would also cover text from documents and users. A token counts only when it lies wholly inside a range. |
| HC2 | When the template of the application is used | Only when llama.cpp cannot apply the template of the file, so it cannot replace a working one by mistake. |
| HC3 | How the log of llama.cpp is passed on | One receiver for the process, as llama.cpp has one log. The engine still writes and keeps none of it. |

## A signed edition of a PostgreSQL index

| Id | Decision | Why |
|---|---|---|
| PE1 | The copy between the stores is in `ContextIndex.Engine` (`CollectionCopy`) and works for any two stores | The engine knows which meta data a search needs, and neither store package may refer to the other. Sealing and signing stay what they are. |
| PE2 | The command is in the edition tool, which is no package | One-off work of a publisher; a host that builds editions itself uses `CollectionCopy` and `SealSignedAsync`. |
| PE3 | Meta data is copied by name: what the engine records, and what the caller names | A store cannot list its meta data, and that of a host may be private. |
| PE4 | Only the version in use of a rebuilt collection is copied, under its stored id, with its record | Fact links and the engine's records stay as they are; the manifest and searches use the collection id, as for an SQLite index. |

## 2026-12-27: sampling values, texts and a rough estimate in the catalog

Applications kept their own table of models beside the catalog, only for these. This replaces the part of CF2 that left texts, recommendations
and sampling values to the application, and GC8.

| # | Question | Decision |
|---|---|---|
| CD1 | Where the sampling values are | `ChatModelFacts.Sampling` and `ThinkingSampling`, beside what else is said of a chat model. A value not said for thinking is that of the other set. |
| CD2 | Who applies them | The application. The loader and the orchestrator take them from nowhere by themselves, so every value can be replaced and nothing changes for a host that ignores them. |
| CD3 | Texts in several languages | Plain strings by language tag in the manifest, as `displayName` is a plain string. The engine has no resource files. |
| CD4 | Supported languages | A text for people. `SupportedReplyLanguages` stays empty for the built-in models (RL5, RL6): it refuses other languages. |
| CD5 | An estimate when a fact is missing | With assumed values that are rather too large, the buffers to compute in included, and `UsesAssumedValues` says so. |

## Proposals without a decision

| Proposal | State |
|---|---|
| [Models: chat models, records, adoption, removal](proposals/MODELS-API.md) | Nine open questions, each with a recommendation. Roles, facts and the memory estimate are [implemented](proposals/GGUF-CATALOG.md). The answers will be recorded here. |
