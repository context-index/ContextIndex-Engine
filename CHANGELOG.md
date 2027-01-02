<!-- Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026-2027 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Changelog

All packages share one version. An index of an earlier version of a store is upgraded in place when it is opened: nothing is lost and nothing is
indexed again (`docs/design/STORE-MIGRATION-POLICY.md`). A change of the engine format is listed under "Index rebuild required": the store reports
`RebuildRequired`.

## Unreleased

## 0.1.0-preview.11 (2027-01-02)

- Embeddings.Onnx: `OnnxEmbeddingOptions.AllowZeroVectors` (default `false`) lets a deliberate test or stub device return all-zero vectors
  without `EngineMessageCodes.EmbeddingDeviceImplausible` at the load and without `EmbeddingTextFailed` for every text afterwards; a real
  device's all-zero vectors are still refused by default, and a value that is not finite is always refused, whatever this says (Query
  Studio T1 follow-up).
- Store.Sqlite: the per-file gate that serializes a file's version check and shrink recovery (R11e, PR#106) now resolves the path before
  using it as its key, instead of the raw string a caller passed: two `SqliteIndexStore`s opening the same file under different spellings
  (a relative path, a path with a `.` segment, a different letter case on Windows or macOS) used to get a semaphore each and could both
  report the same shrink as `UpgradedFromSchemaVersion`, the exact race R11e closed for two opens of the one path string (Query Studio T2
  follow-up).
- Chat.LlamaCpp: `LlamaCppGpus.Choose`'s `LlamaCppGpuChoice.FreeMemoryBytes` is now also kept within what is free of the computer's own
  memory when the card is integrated, the same cap `LlamaCppChatModel`'s own load already applied: a host that calls `Choose` itself to
  decide what to show before a load now sees the same capped number, not the card's raw, uncapped report. `GpuAdapter.FreeMemoryBytes`
  itself is unaffected: it already reflects the driver's live value, read again at every listing (Edu Index request B3).
- Models: `HuggingFaceClient.CreateManifestAsync` has an overload that builds the manifest of an embedding model from an ONNX weight file
  of a Hugging Face repository (`ModelFormats.OnnxEmbedding`), pinning it the same way as the existing overload pins a chat model's GGUF
  file; the small files beside the weights that the model also needs, such as `tokenizer.json`, have no checksum from Hugging Face
  (it does not store small files with Git LFS), so they are read whole and hashed by the engine itself (Edu Index request B8).
- Models: `ModelInstaller.ListModelsAsync(reportUnreadable: true, cancellationToken)` also returns `ModelListing.UnreadableIds`: the id of
  a model whose record could not be read just now, for example while another program has it open or is writing it, instead of silently
  leaving it out as the existing overload still does. Neither overload lists a folder with model files and no readable record at all, for
  example one copied there by hand: `ListUnrecordedModelsAsync` already covers those, since nothing here pins their content (Edu Index
  request B10).
- Models: `HuggingFaceClient.CreateManifestAsync`'s id now also includes 16 hexadecimal digits of a hash of the whole repository, commit
  and path, never cut to fit the 100-character limit: two different files of the same repository and commit whose unsafe characters
  sanitize to the same text (for example `a!b.gguf` and `a-b.gguf`) used to collide into the same id, and so could a sanitized name long
  enough to be cut (Edu Index request B13).
- Models: `ModelInstallerOptions.TrustChangeJournal` (default `false`): on Windows, `OpenModelAsync` does not read a file again whose last change in
  the change journal of NTFS (USN) is still the one recorded when its checksum was last compared. Without such a number (first time seen, no NTFS,
  no journal, Linux, macOS) the content is compared as before. With `VerifyContentOnOpen = false`, a file whose USN changed is now read again even
  when its times were set back. `model.json` has a new optional value `verifiedUsns`; earlier versions ignore it.
- Chat.LlamaCpp: `LlamaCppModelOptions.BeforeLoad` is now also awaited before the image projector is loaded, by the first image after a load
  of the weights; until now the projector was loaded without asking. An application that counts the calls sees one more for such a load. When it
  throws there, only the answer with the image fails: the weights stay loaded for text, and the next image asks again.
- Models: `ModelInstaller.VerifyAsync` reports `ModelVerification.State` (`Valid`, `Invalid` or `Unknown`): a projector file in the folder
  that nothing pins with a checksum (no manifest, no record) now gives `Unknown` instead of `Valid`, and lists the file in
  `ModelVerification.UnpinnedFiles`. A catalog model's files are always compared with the catalog's own manifest, never with a record (of
  another application sharing the folder, or an earlier catalog revision).
- Chat.LlamaCpp: `LlamaCppChatModel.SelfTestAsync` compares a graphics processor with the processor on a short, fixed prompt at temperature 0:
  the processor answers it freely, the card is given its exact tokens back and scored by teacher forcing (its own prediction at each
  position, never sampled onward), and `LlamaCppSelfTestResult` carries the measured match rate and both tokens-per-second rates, with
  `IsWrong` and `IsSlower` as a self-evident reading of them; the host decides what to do with the numbers.
- Chat.LlamaCpp: `LlamaCppNativeLibrary.StartProcessorBuild()` now reports the build for the processor as started on macOS too, where the only
  build has Metal compiled in and so always says it can offload to a graphics processor. It previously answered `false` there even when it was
  the one that decided the build of the process.
- Chat.LlamaCpp: `LlamaCppModelOptions.MaxGpuMemoryBytes` is public, so a model opened directly (without `LlamaCppModelPool`) can also be limited
  to a share of the GPU's memory and have `LlamaCppModelStatus.Warning` say `ChatGpuLimited` when fewer layers than asked for fit.
- Embeddings.Onnx: the very first device tried, when there is nothing stored, imported or lost to compare it with, is still refused with the
  new `EngineMessageCodes.EmbeddingDeviceImplausible` when every one of its probe vectors is all zero or not finite, instead of silently
  becoming the reference every later device is measured against. Documented: `DeviceVectorPolicies.RefuseBelow(0.999)` for a model stored at
  a low precision such as int8.
- Models: six more built-in chat models (`qwen3-1.7b-q8`, `gemma-3-4b-it-q4km` with a projector, `phi-4-mini-instruct-q4km`,
  `granite-3.3-2b-instruct-q4km`, `qwen3-vl-2b-instruct-q4km` and `qwen3-vl-8b-instruct-q4km` with a projector), each with sampling
  defaults, facts and texts. Every built-in chat model now also has French and Italian texts, next to English, Arabic, German and
  Turkish.
- Chat.LlamaCpp: `LlamaModelMemory` (its `Layers`, `LayersWithin(bytes)`, `BytesFor`, `FileBytesOnGpu` and static `Read(options,
  contextTokens)`) is public, so an application can ask how many layers of a file (catalog model or not) fit on a card without opening it
  (Edu Index request 15b).
- Chat.LlamaCpp: without a `LlamaCppModelPool`, a card whose own free memory (read again at every load) plainly does not hold the
  estimate now fails with `ChatModelOutOfMemory` before the native context is created, instead of only after a failed allocation; with
  `LlamaCppGpuFallback.NextGpu` the next device is tried as before. A target without a graphics processor (running every layer on the
  computer's own processor, whatever led to it: no card, `GpuLayers = 0`, or a fallback from one that did not fit) is now checked the
  same way, against the computer's own free memory, for the whole model and its context window at `ContextTokens`: falling back to
  the processor no longer silently assumes it always has room (Edu Index request 14).
- Chat: `ChatLimits.MaxReasoningTokens` now also widens `ChatOptions.Limits.MaxOutputTokens` for a model with `ChatModelInfo.AlwaysReasons`;
  until now only a turn that explicitly turned reasoning on got the extra tokens, so a model with no choice never did.
- Models: `ModelInstaller.IdentifyFileAsync` can report its progress (`IProgress<double>`), and the new `AdoptFileAsync(modelFile,
  projectorFile)` installs a model from loose files found outside the models folder (for example downloaded by the host itself), once
  the two together are every file the model has (Edu Index request B12).
- Models: `HuggingFaceClient.CreateManifestAsync` builds the manifest of a chat model from one file of a Hugging Face repository (its id
  made from the repository, the file and the commit, so a later commit of the same file gets its own id and can be installed while the
  old one is still there), handling a repository with no stated licence instead of failing (Edu Index request 3).
- Chat.LlamaCpp: `LlamaCppNativeLibrary.DisableVulkanF16()` sets the same native variable as `LlamaCppModelOptions.DisableVulkanF16`, for
  an application that starts llama.cpp itself instead of through this package (Edu Index request 9b).
- Chat.LlamaCpp: `LlamaCppGpuGuard.AbortCode` is public, and a start whose process ended before it said whether it succeeded now records
  the new `EngineMessageCodes.ChatGpuProcessEnded`, distinct from `ChatModelLoadFailed`, which still covers a damaged or unreadable file
  (Edu Index request 8b).
- Chat.LlamaCpp: `LlamaCppGpuGuard.AbortedAt` reports when a remembered start last did not end well, for display or diagnostics; it changes
  nothing about how long the card stays passed over, which is still only `Forget`, `ForgetAll` or a later start that ends well
  (Edu Index request 8d).
- Chat.LlamaCpp: the new `LlamaCppModelOptions.DiscreteGpuOnly` (default `false`) keeps automatic selection (neither `GpuId` nor
  `GpuIndex` set) to discrete graphics processors, never an integrated one; an explicit choice is unaffected and still wins even when it
  names an integrated card. With it, an automatically chosen card that fails falls back to the processor directly: `GpuFallback.NextGpu`
  never tries another card, integrated or not (Edu Index request 8c).
- Chat.LlamaCpp: a candidate graphics processor's free memory is now kept within what is free of the computer's own memory now when the
  card is integrated, before a model without a `LlamaCppModelPool` is loaded on it: an integrated card shares the computer's memory, and a
  driver that reports its whole shared memory as free does not know what the rest of the computer is using. A discrete card's own report is
  unaffected (Edu Index request 15c).
- Analyzers.Pdf: `PdfAnalyzerOptions.MinTextLettersPerPage` (default 32, as before) is now a setting instead of a fixed number;
  `AnalyzedDocument.PageCount` is the true number of pages, also counting a blank one the text leaves out; a PDF's own outline (its
  bookmarks) is now read into `AnalyzedDocument.Headings` too, each with the exact page of `TextHeading.Page` from the outline itself,
  even when it points to a page with no text of its own nearby.
- Chat: `ChatPromptBuilder.Build` no longer refuses an empty question when a source stands for a tool's response, so a host can build a
  prompt of tool results alone to continue a turn after its own tool calls; the question label is left out of the message when there is
  no question to label (Edu Index request F11).
- Chat.LlamaCpp: `BusyTimeDevice` (the GPU and processor time-share gate shared by every model on one budget and device) now widens its
  limit of turns at once for a later model that asks for more of them on the same device, instead of staying at whatever the first
  caller asked for; it never narrows again for a caller that asks for fewer (Edu Index request Q6b).
- Models: `HuggingFaceModelHit.HasVision` is true when `config.json` names a vision configuration, so a vision model is recognised even
  when its repository has no projector (`mmproj`) file of its own (Edu Index request F2).
- Chat.LlamaCpp: `GgufModelShape.Read(path)` reads a GGUF file's architecture, layers, attention heads and trained context window from its
  header alone, without opening it as a model (Edu Index request F8).
- `RunCounts.PassagesWritten` counts the passages written for the documents of `Reindexed`, so a host no longer needs its own wrapper of
  the store to count them; a renewal that only writes facts and the token (the passages and their vectors stay) writes none (Edu Index
  request R3).
- Embeddings.Onnx: `OnnxEmbeddingModel.DistinguishTokenizerIdsInSpace` (default false) opts in to naming `TokenizerIds` in `Space`, so
  `EmbeddingTokenizerIds.Reference` and `.Preview4` never share a space; an application that does not opt in keeps today's space for
  either choice, so no stored index changes space under it (Edu Index request F6).
- Fixed (`ContextIndex.Engine.Embeddings.Onnx`): a pool (`OpenPoolAsync`) that lost a device under `EmbeddingDeviceLoss.UseCpuAtOnce` kept
  retrying it on the next pool opened, and `EmbeddingPoolDevice.Problem` said nothing about it; both now match a provider that is not a pool
  (Edu Index request Q9).
- `EmbeddingDeviceStatus.SanitizedMessage` is the message of a device failure with a local path, a UNC share, a reported host name and an id
  removed, for more to go on than `Error` alone; it flows into `HardwareProfile.Devices` and `OnnxEmbeddingProvider.Devices` too, since both
  hold `EmbeddingDeviceStatus`. Still never a path (Edu Index request Q2b).
- `OnnxEmbeddingOptions.MaxPassageInferenceThreads` caps inference threads across every call and model that shares `Budget`, for passages
  only: a query is never limited by it, however many run at once. Null, the default: not limited, the same as `MaxProcessThreads` already is
  for the tokenizer (Edu Index request Q7b).
- `PartialOnnxGraph.Read(head, tail, length)` reads a graph's declared inputs and outputs from its first and last bytes alone, before the
  file (which can be gigabytes) is downloaded: weights between them, however large, are never fetched or read, only skipped over by their
  declared length. `PartialOnnxGraph.Complete` says whether the whole graph was actually reached, not just guessed at from what was given
  (Edu Index request F3).
- `ExecutionProviders.VulkanOrMetalAdapters()` lists the GPUs usable with Vulkan (Linux) or Metal (macOS), found with the loader or
  framework of the system itself, without loading llama.cpp or ONNX Runtime's own native library for either; `ListComputeDevices()` now
  includes them too. Windows already has this without a library through `DirectMlAdapters`, so both are always empty there
  (Edu Index request F7).
- `IndexEngine.RemoveCollectionAsync` takes a new `purgeVersions` parameter (default `false`, so every existing call keeps its old
  behaviour), with the write lease held for the whole removal so a rebuild step can never race it. The write counter a collection keeps
  for its rebuilds normally survives a delete, so a collection set again under the same id never reuses a stored id of the one just
  removed; `purgeVersions: true` deletes that counter too, together with any version it still names (a rebuild in progress, a kept
  previous version, anything a confirm or revert did not yet clean up), for a collection id being retired for good. A store cannot do
  this safely on its own, so `IndexStoreBase.DeleteCollectionAsync` has no such option.
- Fixed (`ContextIndex.Engine.Store.Sqlite`): a process killed, or cancelled, between the commit of a shrink (the layout compaction of
  `SqliteSchema.TryCompactAsync`, and the schema upgrade of `ConvertVersion1Async`) and the separate `VACUUM` that reclaims its freed pages
  left the file converted but still bloated, with `StoreInfo.UpgradedFromSchemaVersion` staying null on the next open and no `VACUUM` ever
  running again: the freed pages stayed unreclaimed forever. The conversion now marks, inside the same transaction it commits, that a
  `VACUUM` is still owed; the next writable open finds that marker, finishes the `VACUUM` and still reports the upgrade, instead of
  silently giving up (Edu Index request R11e).
- `ContextIndex.Engine.Natives.Sdk`'s own README, packed into the NuGet package, now fills in its example's version at pack time instead
  of a literal text that is forgotten at every release (Edu Index request R11g).
- `ExecutionProviders.ListComputeDevices()` tags a macOS graphics processor found through Metal with `ComputeBackends.CoreMl` too, since
  the CoreML execution provider ships inside `Microsoft.ML.OnnxRuntime` itself and needs no library or native load of its own to know
  about. WebGPU stays out of the list, as documented: it is always given by the application itself, by a library path this engine never
  guesses (Edu Index request R15f).
- Models: `ChatModelFacts.SupportsReasoning` and `.AlwaysReasons` say whether a model reasons before it answers and whether that can be
  turned off, filled in for every built-in catalog model from its known chat template; `ChatModelInfo.AlwaysReasons` already said this of
  an opened model, but not before. Chat.LlamaCpp: `LlamaCppReasoningFacts.Read(path)` answers the same for a GGUF file on disk, from its
  chat template alone, without loading the native runtime or the vocabulary (Edu Index request R5).
- Chat.LlamaCpp: `PartialGgufFacts.Read(head, length)` reads a GGUF file's architecture, context window, layers, attention heads, head
  size, embedding length and vocabulary from its first bytes alone, such as a byte-range request before the file is downloaded; the
  tensors, which can lie anywhere after the header, are never read. `LlamaCppArchitectures.KnownSupported` and
  `.IsKnownSupported(architecture)` name the GGUF architectures known to load with the pinned llama.cpp build, to warn before a long
  download of one that is not (Edu Index request R7, R3).
- Models: `HuggingFaceClient.ReadFileHeadAsync(repository, revision, path, maxBytes)` reads the first bytes of a file with a byte-range
  request, and the whole file's length with it; an application that also depends on `ContextIndex.Engine.Chat.LlamaCpp` passes its
  `Head` and `Length` straight to `PartialGgufFacts.Read` for a GGUF chat model's architecture, before the file is downloaded. A server
  that ignores the range still gives the real length, from what it sent (Edu Index request R7).
- Models: a model manifest can now be signed and checked, the same way as a sealed index edition: `IModelSigner`/`EcdsaModelSigner`/
  `ModelPublicKey` (a private key the engine never sees, ECDSA P-256 over SHA-256, exactly as `ContextIndex.Engine.Store.Sqlite`'s
  edition signing), `ModelManifestSigner.SignAsync` makes the signed bytes, `ModelManifestVerifier.Verify` checks them against a trust
  list the host keeps itself (`TrustedModelKey`, never read from the file) and reports `ModelManifestStatus` (`Valid`, `UnknownKey`,
  `KeyRevoked`, `Expired`, `SignatureInvalid`, `ContentChanged`, `FormatMismatch`, `Unsigned`). `SignedModelManifest.Format` is the
  version of the signed structure itself, so it can change later without breaking an older reader's check of an older file (Edu Index
  request R12a).
- Embeddings.Onnx: `EmbeddingModelReader` now also recognizes the prompt names `search_query` and `search_document` (nomic's own
  convention) of a model's `config_sentence_transformers.json`, next to the Sentence Transformers names it already read; a model from that
  family installed without an explicit `QueryPrefix`/`PassagePrefix` now gets its real prefixes instead of none (Edu Index request R11m).
- Store.Sqlite, Store.PostgreSql: `SqliteFailuresTests` and `PostgreSqlFailuresTests` exercise `SqliteFailures.Translate` and
  `PostgreSqlFailures.Translate` directly against a constructed `SqliteException`/`PostgresException` of a given error code, so the
  mapping to `StoreFull` (a full disk), `StoreBusy`, `StoreDamaged` and `StoreAccessFailed` is now checked without a real full disk or a
  real server (Edu Index request R11h).
- `SearchQuery.KeyPrefix` and `SearchFilter.KeyPrefix` have a new `KeyPrefixRecursive` (default `true`, unchanged behaviour): `false`
  matches only a key whose remainder after the prefix has no further `/` (a direct child of the prefix, not a grandchild), across
  every store that implements prefix matching (SQLite, in its file and its in-memory keyword index, PostgreSQL, the in-memory test
  store and the base class's own fallback); `IndexStoreBase.FindDocumentIdsAsync`, which the in-memory vector index uses to narrow a
  search, takes the same flag. `DocumentKey.MatchesPrefix(key, prefix, recursive)` is the shared check (Edu Index request R11a).
- `ContextIndex.Engine.Testing`: `FailureInjectingIndexStore` wraps a real, open store; its next write throws a given exception
  (for example a `Microsoft.Data.Sqlite.SqliteException`/`Npgsql.PostgresException` with the driver's own "disk full" error code)
  before it reaches the inner store, which still turns it into the same `StoreFailureException` a real failure would, through its own
  `TranslateFailure`. An application can now exercise its own handling of a full disk, or any other translated failure, against a
  real `SqliteIndexStore` or `PostgreSqlIndexStore` in its own tests, without filling a real disk (Edu Index request R11h).
- Embeddings.Onnx: `EmbeddingModelReader` now also recognizes the prompt names `s2p_query` (Stella, for example
  `dunzhang/stella_en_1.5B_v5`: a sentence-to-passage retrieval query, with no passage prompt of its own) and `retrieval.query`/
  `retrieval.passage` (Jina Embeddings v3, one of several task prompts it keeps) of a model's `config_sentence_transformers.json`,
  next to the names already read. Checked against the real files of several other common families (BGE/`bge-*`, `bge-m3`, GTE,
  `multilingual-e5-large(-instruct)`, `mxbai-embed-large-v1`, `jina-embeddings-v2/v4`): none of them needed a further change, either
  because they already use a recognized name, need no prefix, or document theirs only as plain text with no machine-readable
  convention to read (Edu Index request R11m).
- Disk-space cost of an automatic store schema upgrade (`docs/design/STORE-MIGRATION-POLICY.md`, already linked from
  `docs/PACKAGES.md`) is now also packed into the `ContextIndex.Engine.Store.Sqlite` and `ContextIndex.Engine.Store.PostgreSql`
  NuGet packages themselves, at `docs/STORE-MIGRATION-POLICY.md`, and mentioned in each package's own README, so an application can
  read it from an installed package, not only from the repository (Edu Index request R11f).

## 0.1.0-preview.9 (2026-12-28)

New public API, no change of existing signatures. No index is built again.

### Changes

- New package `ContextIndex.Engine.Natives.Sdk`: an MSBuild SDK that delivers the choice of native files (ONNX Runtime, llama.cpp)
  through NuGet, so a pure-NuGet consumer can add the `PackageReference`s it needs without a separate props-file step.
- Chat.LlamaCpp: `LlamaCppModelPool` keeps several models and replicas within the GPU memory budget, can mark models, fail instead
  of wait, show its replicas and evictions, and has limits and a test seam. A check runs before every load; limits can change while
  the pool runs; a request can ask for fewer layers. Disposing a model now ends its answers at their very next step, even while a
  callback is holding up the cancellation (a real race: a step already queued when disposal starts could otherwise still complete).
- Chat: `ChatPromptBuilder` builds the messages of a prompt without the orchestrator, takes SQL questions, a trusted text after the
  question written as a tool response, its own source ids, and no token limit on request. Thinking is now a capability of every
  chat model, local or on a server.
- Models: vision model entries (a model and a projector file), sampling values, texts and a recommendation in the chat catalog, a
  rough memory estimate, and adopting from a read-only models folder (an unreadable folder is skipped instead of failing the list).
- Stores: `IndexStoreBase.ListCollectionsAsync` lists the collections that have documents or a graph, and
  `IndexStoreBase.PruneModelEmbeddingsAsync` removes the vectors of one model from one collection, both also behind
  `ValueProtectingIndexStore`; no schema change. New store features `CollectionList` and `CollectionEmbeddingPrune`, NotSupported by
  default.
- PostgreSQL: signed editions of an index, and a role that can only read one.
- SQLite: signed editions verify and open the same bytes, and refuse a rollback; store upgrades document their cost, and cancelling
  or killing one is proven safe.
- Devices: one list of compute devices for embeddings and chat, with a placement for a model.
- A timing flake fixed: the reader thread must be `LongRunning` too, like the writers, or a constrained runner can starve it of any
  time slice.

## 0.1.0-preview.8 (2026-12-26)

New public API, no change of existing signatures. No index is built again.

### Changes

- Stores: `IndexStoreBase.ListCollectionsAsync` lists the collections that have documents or a graph, and
  `IndexStoreBase.PruneModelEmbeddingsAsync` removes the vectors of one model from one collection. The SQLite and PostgreSQL stores have both,
  also behind `ValueProtectingIndexStore`; no schema change. New store features `CollectionList` and `CollectionEmbeddingPrune`, NotSupported
  by default: a store of your own adds them by overriding `ListCollectionsCoreAsync` and `PruneModelEmbeddingsCoreAsync`. A switch over
  `StoreFeature` that names every value needs the two new ones.
- `ModelInstaller.ListModelsAsync` leaves out a model whose record cannot be read (no access, or in use) instead of failing the whole list
  with `ModelFolderAccessFailed`.
- `IndexRunReporter.Recount` sets the done units of a stage, also to a lower number, for applications that count a stage again. `Advance` still
  only counts up, and the rate still comes from it.
- `PromptText.NeutralizeSql` also defuses a source element with unquoted attributes or without `>`, role tags with spaces or not closed at the
  beginning of a line, string or comment, and `[inst]` in any case and with spaces (also a quoted SQL name `[inst]`).
- `LlamaCppChatModel.DisposeAsync` and `LlamaCppModelPool.DisposeAsync`: a running answer ends with `ObjectDisposedException` at its next step.
  Under load it could go on, even to its normal end, until the cancellation had reached it on another thread.
- New `OnnxEmbeddingSession.ApplyVectorPolicyAsync` overload that compares the device with the application's own `EmbeddingProbeRecord`.
- New package `ContextIndex.Engine.Natives.Sdk`, an MSBuild SDK (no code, no dependency): the way an application that has only NuGet packages gets the choice of
  native files described in the next entry. It names the SDK in its project file (`<Sdk Name="ContextIndex.Engine.Natives.Sdk" Version="..." />`, or once in
  `global.json` under `msbuild-sdks`) and sets `ContextIndexOnnx` and `ContextIndexLlama`; the SDK adds the ONNX Runtime and llama.cpp packages of that choice for the
  platform and publishes only that platform's files. The reason for an SDK: a `build/<id>.props` of a normal package cannot add a `PackageReference`, because
  NuGet restore does not import the build files of the packages it restores (tested with `build`, `buildTransitive` and a second restore: none of the added
  packages reached `project.assets.json`); an SDK is resolved before the project is evaluated, so its references are restored (tested). The SDK packs the same file
  as the repository, `build/ContextIndex.Engine.Natives.props`, which stays importable by path for an application with the repository. `scripts/test-natives-props.py`
  now publishes both ways and compares them with the choice written by hand (all rows equal); `check-packages.py` and `test-install.py` know SDK packages.
  See `docs/PACKAGES.md` ("Native files: choosing them for a platform") for the instructions.
- `build/ContextIndex.Engine.Natives.props`: the choice of the native ONNX Runtime and llama.cpp files for a platform, written once. An application sets
  `ContextIndexOnnx` (Cpu, DirectML, Cuda) and `ContextIndexLlama` (Cpu, Vulkan, Cuda12, Cuda13) and imports the file instead of keeping its own conditions on
  `RuntimeIdentifier`; only the files of the one platform are published. No package and no API changes; see `docs/PACKAGES.md` ("Native files: choosing them
  for a platform") and `scripts/test-natives-props.py`.
- A vision model is one catalog entry with a `model` and a `projector` file (`ModelFileRoles`), each with its own SHA-256 and size. It is installed, checked,
  repaired and removed as one model, and `ModelManifest.EstimateChatMemory` counts the projector. No new public member; `VisionModelTests` pins the behaviour.
- Which card holds a model, the same answer for every part of an application (`ContextIndex.Engine.Chat.LlamaCpp`):
  `LlamaCppGpus.Choose(estimatedBytes)` returns the card, its llama.cpp device name and its free memory, or null; a discrete card is taken before
  an integrated one. `LlamaCppGpus.DeviceName` and `ChatMemoryRules.MemoryOf` (`Abstractions`) are public, `GpuAdapter.FreeMemoryBytes` is new.
  `LlamaCppNativeLibrary.StartProcessorBuild` and `StartGpuBuild` load the build of llama.cpp by name. `LlamaCppGpuGuard`
  (`LlamaCppModelOptions.GpuGuard`) remembers across restarts a card on which the start of a model did not end well.
- Behaviour: the memory of an integrated GPU is now its own part and its shared part together (before: the shared part alone). Limits in percent,
  `GpuMemoryBudget`, `ChatModelMemory.FitsOn` and `ComputeDevice.MemoryBytes` count it that way, so they allow a little more on such a GPU where
  Windows states a part set aside for it.
- Thinking as a capability of every chat model, local or on a server (`ContextIndex.Engine.Chat` and both packages with chat models).
  `ChatModelInfo.CanSwitchReasoning` says whether to offer a "Think" button, `AlwaysReasons` that a model has no choice;
  `ChatTurnRequest.Thinking` and `ChatOptions.Thinking` are the switch of a turn; `ChatAnswer.Reasoning` and `ReasoningTime` have the reasoning beside
  the text; `ChatLimits.MaxReasoningTokens` (2,048) gives a turn with thinking turned on tokens of its own.
- `ChatServerModels.ListAsync` and `DescribeAsync` (`ContextIndex.Engine.Chat.OpenAICompatible`) list the models of a server and tell whether they can
  think, and `OpenAICompatibleChatModel.OpenAsync` and `OllamaChatModel.OpenAsync` create a model that knows it.
  `OpenAICompatibleChatOptions.ReasoningSwitch` chooses how the switch is sent: `reasoning_effort` (as before), `chat_template_kwargs`, or
  `/think` and `/no_think`. `ChatServerOptions.HttpHandler` takes an `HttpMessageHandler` for tests.
- `LlamaCppChatModel` with `ChatModelRequest.Thinking` true now opens the reasoning block in the prompt; before, true and null were the same. Models whose
  template has no switch (DeepSeek-R1) have `AlwaysReasons`; false still ends their reasoning. Granite 3.3 no longer counts as a reasoning model: it
  reasons only when its system prompt asks for it, so `Thinking` true had no effect and is refused now.
- The catalog of chat models says more (`ContextIndex.Engine.Models`): `ChatModelFacts.Sampling` and `ThinkingSampling` are the recommended
  temperature, top-p, top-k, min-p and repeat penalty (`SamplingFor`, `ChatModelSampling.OverriddenBy` for the host's own values),
  `ModelManifest.Texts` has description, notes and supported languages in English, Arabic, German and Turkish (`TextsFor`), and
  `ModelManifest.Recommended` marks the first choice. The four built-in chat models have them.
- **Behaviour:** `ModelManifest.EstimateChatMemory` no longer returns null for a chat model in a GGUF file whose facts are incomplete: it
  assumes rather large values and sets `ChatModelMemory.UsesAssumedValues`. A host that took null for "not known" reads that property.
- The documentation of `EstimateChatMemory` says that it counts `parallelAnswers` sequences, by default one.
- `EmbeddingTokenizer.IdsDifferFromPreview4(path)` (`ContextIndex.Engine.Embeddings.Onnx`) says per `tokenizer.json` whether
  `EmbeddingTokenizerIds.Reference` and `Preview4` can give other ids for it. An application that stored vectors of models outside its catalog embeds
  again, or keeps `Preview4`, only for the models where it is true. It is not part of `VectorSpace.Id`: that would change the id of every model.
  `docs/PACKAGES.md`, "Token ids of older versions".
- Several local chat models at once (`ContextIndex.Engine.Chat.LlamaCpp`): `LlamaCppModelPool` keeps the models added to it in GPU memory within a
  `GpuMemoryBudget`, with replicas of one model and a memory budget for each (`LlamaCppPooledModelOptions`). It chooses the GPU of each replica,
  loads on demand and unloads the idle weights used longest ago when another model needs the memory; `ModelUnloaded` then has the new reason
  `ModelUnloadReason.Evicted`. `LlamaCppChatModel` alone works as before.
- `LlamaCppModelPool` gets control for hosts: `LlamaCppPooledModelOptions.Keep` (also `LlamaCppPooledModel.Keep`) marks a model the pool never
  evicts for another one, and a load that only kept models block fails with `ChatModelOutOfMemory` instead of waiting; `WaitForRoom = false`
  fails at once instead of waiting for answers to end. `LlamaCppChatModel.SetIdleUnloadDelayAsync` and the same on `LlamaCppPooledModel`
  change `IdleUnloadDelay` while the weights are loaded. `LlamaCppPooledModel.UsesFallbackChatTemplate`, `ReplicaInfos` (card, counted GPU
  memory, file size), `LlamaCppModelPool.Models`, `LoadedBytes`, the event `Evicted` (`LlamaCppEviction`: model, replica, card, memory, and the
  model that needed the room) and `LlamaCppPoolLimits` (`MaxModels`, `MaxLoadedBytes`) show and bound what the pool holds.
  `LlamaCppTestRuntime.CreatePool` runs a pool without a model file, a native library or a graphics processor.
- `ChatPromptInput` gets `ContainsSql` (the question and earlier turns are neutralised with `PromptText.NeutralizeSql`), `SourcesAfterQuestion`
  (the application's sources stand behind the question) and `EnforceTokenLimit` (false: nothing is left out and nothing fails, the host budgets
  the context). `ChatSourceEntry` gets `Id` (an id of the host: the prefix of its kind and a number) and `ContainsSql` (per source). Source
  kinds may share an id prefix and are then numbered together. The defaults keep every prompt as it was.
- More host control of `LlamaCppModelPool` (`ContextIndex.Engine.Chat.LlamaCpp`). `LlamaCppModelOptions.BeforeLoad` is awaited before every
  load of the weights, also the one after an idle unload, so that a host can check the file; when it throws, nothing is loaded.
  `LlamaCppModelPool.SetLimitsAsync` changes `Limits` while the pool runs. `LlamaCppPooledModelOptions.GpuShortage` (also
  `LlamaCppPooledModel.GpuShortage`) chooses between unloading idle models and running with fewer GPU layers (`FewerLayers`), and
  `LlamaCppModelPool.FreeGpuMemory` states what is free on a card. `LlamaCppReplicaInfo.RamBytes`.
- **Behaviour of the pool limits** (new in this version): `MaxModels` counts the models with weights in memory, and one more unloads the idle
  model used longest ago instead of `AddAsync` refusing it. `MaxLoadedBytes` and `LoadedBytes` count the memory of the computer only, without
  the weights on a graphics processor with memory of its own. A model in several files counts all of them.
- `ChatPromptInput.QuestionSuffix` (`ContextIndex.Engine.Chat`) is a trusted text at the end of the user message, counted in the token limit.
  `ChatSourceKind.AsToolResponse` writes the sources of a kind as `<tool_response>` text after the question, with the new rule
  `ChatPromptProfile.ToolResponseRule`. Prompts without them stay as they were.
- `ChatPromptBuilder` (`ContextIndex.Engine.Chat`) builds the messages of a prompt from a profile, source kinds and sources without a
  `ChatOrchestrator`, which now uses it itself. Its prompts are unchanged.
- `ModelInstaller.ListUnrecordedModelsAsync` leaves out a model folder it cannot read (no access, or in use) instead of failing the whole list
  with `ModelFolderAccessFailed`.
- `ModelInstaller.AdoptInPlaceAsync` works when the models folder has no write access, and writes no lock file into it any more: the lock of a
  reference is `<id>.lock` in `ModelInstallerOptions.ReferencesFolder`. `RemoveAsync` of a reference and `OpenAsync` work there too.
- A model file that is no GGUF file at all is refused with the new code `ModelFileNotGguf` ("The model file {File} is not a valid GGUF
  file.") instead of `ModelFileCorrupt`, which said that its size or checksum was wrong: by `OpenModelAsync` and `AdoptInPlaceAsync` for a
  `.gguf` file that does not start as one, and by an installation for a new file with the described size and checksum whose header cannot be
  read. A host that handles `ModelFileCorrupt` should handle the new code the same way.
- `RunProposal` (`ContextIndex.Engine.Scheduling`) says why and since when a run is wanted: `DueSince`, `LastDueAt`, `DueStamp`, and what
  was completed: `CompletedStamp`, `CompletedRunStartedAt`. So a host can see that a startup run proposed after a requested run may have
  nothing left to do.
- A signed edition of a PostgreSQL index: `CollectionCopy.CopyAsync` (`ContextIndex.Engine`) copies collections from one store into another
  with their passages, vectors, facts, graphs and engine meta data, and `tools/ContextIndex.Engine.EditionTool` has `export-postgres`.
  The grants for a PostgreSQL role that can only read an index are in `docs/PACKAGES.md`, "PostgreSQL store".
- Store upgrades: measured time, memory and disk space for indexes of about 1 GB, and what cancelling an upgrade or ending its process does, in
  `docs/design/STORE-MIGRATION-POLICY.md`, with tests that cancel and kill running upgrades. No change of behaviour.
- A signed edition names its embedding models: `EditionManifest.EmbeddingModels` has each name the vectors are stored under, its length, the
  number of vectors and its collections; `EditionEmbeddingModel.Space` reads a `VectorSpace.Id` back into model and revision (new
  `VectorSpace.TryParse`).
- A signed edition has SHA-256 and size of each of its parts (`EditionManifest.Parts`, `EditionPartRoles`: schema, metadata, documents, keyword
  index, vectors, graph, statistics, facts). The verifier compares them and names what differs (`EditionVerification.ChangedParts`); it also
  returns SHA-256 and length of the manifest. The existing hashes stay.
- Editions signed earlier are read as before; the two new manifest members are then null. The other direction does not work: an earlier version
  reports an edition signed by this one as `SignatureInvalid`, because it refuses a manifest with members it does not know. Update the readers
  before the publisher.
- Verify and open a signed edition in one step (`ContextIndex.Engine.Store.Sqlite`): `EditionVerifier.VerifyAndHoldAsync` opens the file once,
  checks it and keeps it for `new SqliteIndexStore(edition)`, which serves exactly the checked bytes. `VerifyAsync` followed by an open by path
  left a gap in which the file could be exchanged.
- A store that opens a file checks the seal again on the open connection, so a file exchanged between the two is refused before anything is
  written to it.
- Anti-rollback for signed editions: `EditionHistory` records in a store of the host when the newest accepted edition of an identity was signed
  (`EditionManifest.CreatedAt`) and refuses an older one unless a downgrade is allowed. The format of editions is unchanged.
- Search over several stores (`ContextIndex.Engine`): `StoreSetSearchResult.VectorModels` names the embedding models whose vector hits took
  part. Hits of one model are merged by score; with several models each is ranked by itself, so their `VectorScore` values are not comparable.
- Devices and placement (`ContextIndex.Engine.Abstractions`): `ComputeDevice`, `ComputePlacements.Merge` and `Place` give one list of the
  processor and the GPUs and say where a model of a given size fits, with the limits and the GPU memory budget. The devices come from
  `ExecutionProviders.ListComputeDevices` and `LlamaCppGpus.ListComputeDevices`; how the loaders choose is unchanged.
- Models copied by hand (`ContextIndex.Engine.Models`): `ModelInstaller.ListUnrecordedModelsAsync` finds folders with GGUF or ONNX files and no
  record, `VerifyAsync` returns the SHA-256 of every file and compares it with the catalog or the record, and `IdentifyFileAsync` says which
  catalog file a loose file is. Folders and record ids that differ from the model id only in capitals are found, also by `FolderModelSource`.
- Models used where they lie (`ContextIndex.Engine.Models`): `ModelInstaller.AdoptInPlaceAsync` verifies a folder, for example a read-only shared
  one, and records it in `ModelInstallerOptions.ReferencesFolder` without writing into it (`InstalledModelEntry.IsReference`).
- Partial downloads (`ContextIndex.Engine.Models`): `PartialModelDownload.Manifest` and `Files` say what was downloaded (repository, commit, names,
  checksums), `InstallManifestAsync` continues it, `ModelInstallerOptions.PartialDownloadsFolder` gives each installation its own folder, and
  `ImportPartialDownloadAsync` takes over a partial file of the application when it belongs to the current version of the file.
- Behaviour changes of `ContextIndex.Engine.Models`: with `VerifyContentOnOpen = false` a file is trusted by its identity (volume and file id or
  device and inode, size, time of writing and change time), no longer by its time of writing alone, so a model installed before is read once
  more. A new `.gguf` file whose header cannot be read, or that is cut off, is refused (`ModelFileCorrupt`) and the installed model stays.
- `IndexRunReporter.SetCounts` never shows a lower count than one reported before (`ContextIndex.Engine.Abstractions`).
- Model search on Hugging Face (`ContextIndex.Engine.Models`): `HuggingFaceClient.SearchModelsAsync` finds chat models (GGUF) or embedding and ONNX
  models and returns typed hits (`HuggingFaceModelHit`: licence, languages, base models, parameter count, weight size, quantizations, precisions,
  files, access restriction), with the same rules for the address, mirrors, redirects and the access token as a download.
- A vector guard for a session used directly (`ContextIndex.Engine.Embeddings.Onnx`): `OnnxEmbeddingSession.ApplyVectorPolicyAsync` compares
  the device with stored probe vectors and lets an `IDeviceVectorPolicy` decide. A refused session no longer computes (`Run` fails with
  `EmbeddingDeviceMismatch`); with `QueriesOnly` only the new `RunQueries` computes. `VectorStatus` has the result.
- `ModelFileCheck.CheckAsync`: the size and SHA-256 check of `FolderModelSource` for a model file that an application takes over itself.
- A GPU memory budget that several resident models share: `GpuMemoryBudget` (bytes or percent per GPU, `Check`, `GetUsage`, `Reserve`), counted by
  `LlamaCppModelOptions.GpuMemory` and `OnnxEmbeddingOptions.GpuMemory`, with `LlamaCppChatModel.CheckGpuMemoryAsync`,
  `OnnxEmbeddingProvider.CheckGpuMemoryAsync` and `OnnxEmbeddingSession.OpenCountedAsync`. The numbers are estimates; nothing is refused or
  unloaded (`docs/PACKAGES.md`, "A GPU memory budget for several models").
- Application-defined source kinds (`ContextIndex.Engine.Chat`): register a `ChatSourceKind` (id prefix, element type, rule, introduction) in
  `ChatOptions.SourceKinds` and give the sources of a turn with `ChatOptions.Sources` (`IChatSourceProvider`). They are numbered, budgeted,
  neutralised and cited like passages (`ChatAnswer.ApplicationSources`, `CitedApplicationSources`). Without them the prompt is unchanged.
- `PromptText.NeutralizeSql`: neutralises text with SQL and leaves quotes, comment marks, brackets, comparisons and bracketed names alone.
- Scheduling for sources that are not folders: `RunScheduler.NotifyChanged` (debounced and approved like a folder change) and a change probe per
  collection (`CollectionSchedule.ChangeProbe` with `ProbeInterval`, `IChangeProbe`, `ChangeStamp`), whose unchanged stamp starts no rescan.
- `CollectionSchedule.RescanFromRunStart` counts `RescanInterval` from the start of the last run; the default is still its end.
- `WatchFolder.FileNames` watches only the named files of a folder.
- `CollectionSchedule.ReadStampAfterRun` saves the stamp that the change probe returns after a completed run, for a source the run writes to.
- `RunSkippedUnchanged`: a new scheduler event for a rescan or start that the change probe skipped.
- `CollectionSchedule.AcceptPartialResult`: the application may count a failed result as completed, so it is not tried again. By default every
  failed run is retried as before.
- `ScheduleState` has two new values, `LastStartedAt` and `ChangeStamp`. An `IScheduleStore` of an application should keep them.
- A `DirectML.dll` whose version is not 1.x or 2.x, for example one with a Windows number such as 10.0.19041, is now `TooOld`. It counted as
  `Usable` because that number compares as higher than 1.14.0; a GPU was offered and failed only when the model ran.
- The DXGI index of a graphics adapter (`ContextIndex.Engine.Embeddings.Onnx`): `ExecutionProviders.DirectMlAdapterPlaces()` returns every adapter of
  `DirectMlAdapters()` with the number DirectML opens it at, for an application that runs a model itself.
- Every heading of a document: `StoredDocument.Headings` (`DocumentHeading`: order, level, title and passage), for Markdown, Word, HTML,
  PowerPoint and Excel; not for PDF. A document indexed before has an empty list until it is read again (`docs/PACKAGES.md`, "Headings, and
  passages that stop at headings").
- Passages that never cross a heading: `ChunkerOptions.SectionSplit = SectionSplit.OnEveryHeading`, per source. The default,
  `SectionSplit.BySize`, cuts as before. Custom line classifiers name headings with `LineBoundary.HeadingLevel`.
- `ValueProtectionOptions.RandomizeTitlesAndHeadings`: `ValueProtectingIndexStore` encrypts titles and headings with a new random nonce per
  write, so that equal ones give different cipher texts. Off by default; a store is opened with the choice it was made with. With it, deduplication
  copies no vector to a passage that has a title or headings. Keyword tokens in the file and fact names still show equality (`docs/PACKAGES.md`,
  "Encrypting stored values").
- **Changed behaviour:** `IndexRunMonitor` shows a run that did nothing because another run was writing to the collection as the new
  `RunProgressState.Skipped`, not as `Cancelled`. The journal and the events are unchanged (`Cancelled` with `IndexingElsewhere`).

## 0.1.0-preview.7 (2026-12-25)

New public API, no change of existing signatures. No index is built again; PDF files are read again on the next sync.

### Index upgrades

- **Every index of 0.1.0-preview.1 to preview.6 is upgraded in place** on the first `OpenAsync` that may upgrade (the default). Passages, vectors,
  keyword index, facts, meta values, the store id, passage ids and generations stay; no document is read again and no embedding is computed again.
  The store reports it: `StoreInfo.UpgradedFromSchemaVersion` and the new event `StoreUpgraded`. `WasReset` and `IndexReset` now mean only that the
  content of a damaged index had to be discarded. `docs/design/STORE-MIGRATION-POLICY.md`.
- PostgreSQL (`PostgreSqlIndexStore.SchemaVersion` is 2): the rows of preview.1 to preview.5 are copied into new tables. The old tables
  (`documents_1`, `chunks_1` and the others that end in `_1`) are emptied and stay in the schema. An administrator can drop them, but not
  `run_journal_1`, which is still used. A process with an older engine must not use the schema any more: it refuses it with `StoreSchemaNewer`.
  Approximate vector indexes are built again by the next `MaintainVectorIndexAsync`; until then searches are exact.
- SQLite (`SchemaVersion` stays 2): a file with the earlier layout is converted to the smaller one described below. Engines of preview.6 and earlier
  still read and write it.

### Changes

- Search within a folder or a book: `SearchQuery.KeyPrefix` and `SearchFilter.KeyPrefix` (`ContextIndex.Engine.Abstractions`) keep only documents whose
  key begins with a text, before the limit cuts the hits, in keyword, semantic and hybrid searches and in fact queries. New
  `IndexStoreBase.FindDocumentIdsAsync`; a store of your own applies the filter in its searches and can override `FindDocumentIdsCoreAsync`
  (the default reads every document of the collection). New store feature `StoreFeature.KeyPrefixSearch` (emulated by default), not
  available with protected document keys.
- Pages that need text recognition: the PDF analyzer reports pages that are pictures without a text layer
  (`StoredDocument.PagesWithoutTextLayer`, `SearchHit.PageLacksTextLayer`; an analyzer of your own sets
  `AnalyzedDocument.PagesWithoutTextLayer`). Its analyzer version is 2, so PDF files are read again. `docs/PACKAGES.md`, "PDF".
- Listing and deleting conversations: the new port `IManagedConversationStore` (`ContextIndex.Engine.Abstractions`), implemented by
  `SqliteConversationStore` and `InMemoryConversationStore`, adds pages of conversations, count, exists and delete by age (`DeleteOlderThanAsync`) to
  what the SQLite store already had. The stored table is unchanged. `ManagedConversationStoreContractTests` checks a store of your own.
- **A PDF helper process reads one document by default** (`ContextIndex.Engine.Analyzers.Pdf`): `PdfAnalyzerOptions.MaxDocumentsPerHelper`
  stays 1, as in the releases before; a development build of this version had 32. A host may opt in to more for speed: starting a helper
  costs about 450 ms, reading a short file a few milliseconds, and at 32 the time for a small file falls from 451 ms to 17 ms (20-core
  Windows x64 computer). Files read by the same helper share its process, so never do it for files of people who must not affect each other,
  such as uploads to a server.
- `PdfHelper.RunIfRequested` throws `InvalidOperationException` when Velopack has already started in the process
  (`VelopackLocator.IsCurrentSet`), whatever the arguments are. A document whose helper started Velopack first is refused as
  `DocumentReaderUnavailable` with that exception as the cause. When `VelopackApp.Build().Run()` restarts or ends the process itself, the
  method is not reached.
- `PdfHelperCommand.ThisApplication` is tested in CI on Linux and macOS too, published as a single file and packed with Velopack. A Velopack
  app calls `PdfHelper.RunIfRequested` before `VelopackApp.Build().Run()`. `docs/PACKAGES.md`, "PDF".
- Ranking of hybrid searches (`ContextIndex.Engine`): the constant of the rank fusion is 10 instead of 60. A passage that is high in one of
  the two searches is no longer passed by passages that are low in both, so queries of unconnected words find the right passage more often.
  The order of hybrid results can differ from before, and `SearchHit.Score` falls faster from the first hit on, in every search mode: a host
  that compares it with a fixed limit chooses a new one.
- Search over several stores (`ContextIndex.Engine`, `StoreSet`): the keyword hits of all stores are fused as one ranking. Before, every store's
  keyword ranking counted by itself, so with six stores six keyword hits stood as high as the best hit found by its meaning, and pages whose
  words are spread over many pages were found much less often than in one store. A store searched alone ranks as before.
- Smaller SQLite index files (`ContextIndex.Engine.Store.Sqlite`): a new file holds the text of a passage once less, because the keyword index reads
  it from the passages, and a vector no longer takes pages of its own. A file of documentation is 42 % smaller with 384 dimensions, 23 % with
  768 and 19 % with 1,024 (`docs/MEASUREMENTS.md`, "Size of a SQLite index"). Search results and scores are the same. Nothing is rebuilt: an existing file
  is converted when it is opened (see "Index upgrades"). Engines of 0.1.0-preview.6 and earlier read and
  write a new file too, but refuse a sealed edition made from one (`StoreDamaged`; `EditionVerifier` reports `ContentChanged`): update the
  readers of editions before their publisher.
- Many collections in one PostgreSQL schema (`ContextIndex.Engine.Store.PostgreSql`): writes to different collections run at the same time. Only writes
  to the same collection wait for each other, and all wait for the few that concern the whole index. Before, one write at a time ran in the
  whole schema. `docs/LIMITS.md`, "Many collections in PostgreSQL".
- Keyword scores of the PostgreSQL store count only the searched collections, and so does the rule for common words. Before, every other collection in
  the schema changed them, and a search ranked the hits of all collections. For one collection in an index, and for a search in all
  collections, order and scores are as before and equal to those of the SQLite store. `docs/PACKAGES.md`, "PostgreSQL store".
- Beginnings of words in the keyword search: `KeywordQuery.PrefixTerms` (`ContextIndex.Engine.Abstractions`) finds *order* and *orders* for `ord` in the
  SQLite, PostgreSQL and in-memory stores; `HybridSearchOptions.KeywordPrefixTerms` and `StoreSetOptions.KeywordPrefixTerms`
  (`ContextIndex.Engine`) pass them on. Behind `ValueProtectingIndexStore` they find only whole words, unless the
  keyword index is in memory. `docs/PACKAGES.md`, "Search by words".
- Common words (`ContextIndex.Engine`): `LeaveOutCommonTerms` of `HybridSearchOptions` and `StoreSetOptions` turns off that a hybrid search leaves them
  out, and `IsCommonTerm` lets the application name such words, for hybrid and keyword searches. The defaults search as before.
- Embedding on several devices (`ContextIndex.Engine`): `EmbeddingDispatcher.ChangePlan` gives a run other devices and batch sizes while it goes on. The devices of
  the earlier plan take over when all of the new one have failed. `EmbeddingDispatcherOptions.DeviceRetryDelay` lets a device that failed
  try its batch once more. Both only when they are used. `docs/PACKAGES.md`, "Several devices".
- Schedulers of an application (`ContextIndex.Engine.Abstractions`): `IEmbeddingScheduler.Repeat` chooses which of the last batches a free device computes as well;
  by default the rule stays as it was. `EmbeddingRouteRequest` has `QueuedPassages` and `UnfinishedPassages`. New values of
  `EmbeddingSchedulerProblem`: `RepeatFailed` and `RepeatInvalid`.
- The order of equal scores is documented and tested: store id, document id, passage id.
- Live progress of a run: `IndexRunMonitor` (`ContextIndex.Engine.Abstractions`) shows at any moment the stages with their state, what is done and the
  total, the running workers, the devices, the source and the pauses. Give one to `IndexRunOptions.Monitor` or `RebuildOptions.Monitor`
  (`ContextIndex.Engine`); an index loop of the application uses `IndexRunner.RunMonitoredAsync`, `CollectionEmbedderOptions.Progress` or
  `EmbeddingDispatcherOptions.Progress`. The existing `IProgress<IndexProgress>` reports after every commit as before. `docs/PACKAGES.md`, "Watching a
  run".
- JSON Pointers of passages (`ContextIndex.Engine`): `StructuredTextChunker.TryChunkJson` cuts JSON and JSON Lines as `TryChunk` does and returns a
  `JsonPassage` for each passage, with the pointers (RFC 6901) of its first and last record and of the smallest element around them. `Chunk`,
  `TryChunk`, the other formats and the index are as before. `docs/PACKAGES.md`, "Indexing a collection".
- Sources page by page: a connector that implements `IPagedSourceConnector` (`ContextIndex.Engine.Abstractions`) lists its documents in pages with a
  cursor only it understands. The run commits each page and stores the cursor; a run after an interrupted one asks for the next page only,
  removes nothing and says so (`SourceRunReport.ResumedAtCursor`). New code: `SourceCursorRefused`. Other connectors work as before.
  `docs/PACKAGES.md`, "Sources page by page".
- A part of a source that cannot be read: `UnreadParts` of `SourceScan` and `SourcePage` names it by the beginning of its keys. Its documents
  stay, missing documents of the other parts are removed. `SourceScan.IsComplete` is then false, as with `Problems`.
- `IndexRunOptions.EmbedAfterEachPage` (`ContextIndex.Engine`) embeds the new passages after each page of a paged source instead of after the run;
  `IndexRunOptions.PageCommitted` tells the application that a page is in the store.
- Contract tests (`ContextIndex.Engine.Testing`): the required tests now check `KeywordQuery.PrefixTerms`. A store of your own that does not
  search them fails these tests until it does, or its factory says `IStoreFactory.FindsWordsByPrefix => false` when it finds whole words only.
- A share of a GPU in the resource budget (`ContextIndex.Engine.Abstractions`): `ResourceLimits.GpuLimits` (`GpuLimit`: at most this percentage of the
  memory of one GPU), `MaxGpuMemoryPercent` for all other GPUs, and `GpuId` for the GPU to use. `ToString()`, the equality and the JSON of
  `ResourceLimits` include the new members. `docs/PACKAGES.md`, "Resource budget"; what the limits do not cover: `docs/LIMITS.md`, "Share of a GPU".
- `LlamaCppModelOptions.Budget` (`ContextIndex.Engine.Chat.LlamaCpp`): a local chat model now follows `WorkKind.Chat`. It takes the chosen GPU, puts only as
  many layers on it as its share of memory holds, limits its threads, and waits while the work is paused. New: `EngineMessageCodes.ChatGpuLimited`, and
  `LlamaCppTestRuntime.LayerMemoryBytes` to test limits without a GPU. Without a budget nothing changes.
- A share of the computing time (`ContextIndex.Engine.Abstractions`): `ResourceLimits.MaxGpuTimePercent` and `MaxCpuTimePercent`. `LlamaCppChatModel` lets the GPU or the processor rest
  between tokens, so that it computes for at most this part of the time; answers at the same time take turns and share it. It counts beside the limits of the memory and from
  the next token. `LlamaCppModelStatus` (`ContextIndex.Engine.Chat.LlamaCpp`) shows the limits that count now. `ToString()`, the equality and the JSON of `ResourceLimits` and the
  `ToString()` and equality of `LlamaCppModelStatus` include the new members. A chat model now asks its budget for the limits before every token. `docs/PACKAGES.md`, "Resource budget".
- `OnnxEmbeddingProvider` (`ContextIndex.Engine.Embeddings.Onnx`) leaves out GPUs with 0 percent and those that were not chosen, and keeps the working memory
  of its inferences within the share. A device says which GPU it is with the new `EmbeddingDeviceInfo.GpuId`; `ExecutionProviders.DirectMlAdapter(id)`
  does, and knows its memory once it was loaded. `ToString()`, the equality and the JSON of `EmbeddingDeviceInfo` include the new member.
- The share of a GPU for a chat model (`ContextIndex.Engine.Chat.LlamaCpp`) counts 300 MiB for the driver and the runtime. Measured on a real GPU: without
  them a model could take more than its limit with CUDA, now none of those measured with flash attention does. `docs/LIMITS.md`, "Share of a GPU", has the numbers.

### Checking a device with texts of the application

- **`OnnxEmbeddingSession.CheckDevice`** (`ContextIndex.Engine.Embeddings.Onnx`): computes up to 64 texts of the application on the device and returns numbers:
  the lowest and the mean cosine against a stored `EmbeddingProbeRecord`, the same for each text alone against the text in a batch, and the
  vectors as a new record. The limits and the decision stay with the application; `EmbeddingDeviceCheck.ToComparison` hands the result to an
  `IDeviceVectorPolicy`.
- **`OnnxEmbeddingSession.ProbeIdentity`**: the versions of the driver, of ONNX Runtime, of DirectML and of the operating system, and the instruction set.
  An application that stores it knows when to check again. The driver is known for DirectML devices only (`docs/LIMITS.md`).
- **`EmbeddingProbeRecord.CompareWith`** compares two records, for example of two devices, without opening one.

### Addresses of the web search

- Addresses of the web search (`ContextIndex.Engine.WebSearch`): `ConnectionFilter` of `WebPageFetcherOptions` and `SearxngOptions` lets the application
  refuse connections the address rules allow, also after redirects. It cannot open an address they refuse. `WebAddresses.IsPublic` is the
  rule for connections an application opens itself. The defaults are as before: only public addresses. `docs/PACKAGES.md`, "Web search".

### Protection of stored values

- **`ValueProtectingIndexStore.Options`** (`ContextIndex.Engine.Abstractions`, `ValueProtectionOptions`): also encrypts the vectors, the values of
  meta (the checkpoint of a run has a document key) and the document keys. All off by default, and a store without them is written as before.
  With protected vectors the store reports no vector search and the engine ranks the decrypted vectors in memory. The first writable open
  records the choice; an open with another one fails with the new code `StoreProtectionMismatch`.
- **`IStoreValueCodec`** has two methods with a context (what a value is for), both with a default implementation, so that an existing codec
  still compiles and works. `AesGcmStoreValueCodec` binds the context: a value moved to another place cannot be decrypted there. It is used for the
  new kinds of values only; texts and hashes stay as they were written.
- **`SqliteIndexStore.KeywordIndex`** (`ContextIndex.Engine.Store.Sqlite`): with `SqliteKeywordIndexLocation.Memory` no word and no token of the
  keyword index is in the file. It is built when the store opens, below the protecting decorator from the decrypted texts. A file is made for
  one location; the new code is `StoreKeywordIndexMismatch`. `docs/LIMITS.md` has the cost. 0.1.0-preview.5 cannot open such a file. The port for
  other stores is `IMemoryKeywordIndexStore`.
- **`SqliteIndexStore.SecureDelete`** and **`TrustedSchema`**: deleted content is overwritten with zeros; SQLite does not trust definitions in the
  file. Both are as before by default.
- **`SqliteIndexStore.BeforeReset`**: called before the content of an older schema version is discarded; `SqliteOutdatedIndex.CopyToAsync` keeps a
  copy. When it throws, nothing is discarded.
- **`StoreCapabilityChecks`** (`ContextIndex.Engine.Testing`): a decorator may report less than the store below it, never more.
- `EmbeddingTokenizerIds.Preview4` (`ContextIndex.Engine.Embeddings.Onnx`) now also works for BPE files, not only for Unigram files: the ids are
  then exactly those of 0.1.0-preview.4, so an application can keep the vectors it stored for a model named under "Some models with a byte-level
  BPE tokenizer" of 0.1.0-preview.5. A file that 0.1.0-preview.4 refused has no such vectors and gives the reference ids with both values, so
  an application can use `Preview4` for all its models. **Changed:** if you already set `Preview4` for such a BPE model with 0.1.0-preview.5,
  it had no effect there, and the vectors made since then have the reference ids: remove the setting, or embed the passages again.
  The default stays `Reference`. `docs/PACKAGES.md`, "Token ids of older versions".

### Write lease between processes

- **`FileWriteLease`** (`ContextIndex.Engine`): one index run per store and collection across all processes that use the same folder. The lock is
  one of the operating system, so the lease of a process that crashed or was killed is free at once. `TryAcquireAsync` does not wait,
  `AcquireAsync` waits up to a time limit. Pass it to `UseWriteLease`; the default still works inside one process. The new code
  `WriteLeaseUnavailable` says that the folder cannot be written or its file system does not lock files. `docs/PACKAGES.md`, "Several processes".
### Comparing devices

- `EmbeddingCalibrationOptions.WarmUpTimeLimit` (`ContextIndex.Engine`): a limit of its own for the warm-up. `TimeLimit` then begins after it, so a slow
  load takes no time from the rounds. Without it `TimeLimit` includes the warm-up, as before.
- `EmbeddingCalibrationOptions.StopAtFirstFailure`: the comparison ends when a device fails, and names no fastest device. Off by default: the other
  devices go on, as before.
- `EmbeddingCalibration.Exceptions` (`ContextIndex.Engine.Abstractions`): the original exception of each device that failed. Its message can contain private
  values, so `System.Text.Json` leaves it out, and `Failures` still has only the code or the type. The equality of `EmbeddingCalibration` includes the
  new member. `docs/PACKAGES.md`, "Search by meaning".

### Reply language of the chat

- **Languages of a model**: `ChatModelInfo.SupportedReplyLanguages` (`ContextIndex.Engine.Chat`) lists the languages a model can answer in, as language tags. It
  comes from `LlamaCppModelOptions.SupportedReplyLanguages` or `ChatServerOptions.SupportedReplyLanguages`; a catalog names it in
  `ChatModelFacts.SupportedReplyLanguages` (`ContextIndex.Engine.Models`). Null, the default: no list, and turns are as before. The built-in models have none.
- **`ChatLanguageUnsupported`**, a new code: with a list, a turn fails before the search when the model does not support the reply language that was asked for
  or, without one, the language of the question. The engine recognises about 80 languages itself; an unclear question is answered.
- `ChatOptions.ReplyLanguage` and `ChatTurnRequest.ReplyLanguage` also take language tags such as `de` or `pt-BR`; English names work as before.
  `ChatModelInfo.SupportsReplyLanguage` says beforehand whether a language would be accepted. `docs/PACKAGES.md`, "Reply language".

### Local chat models: a named native library, and facts in the catalog

- `LlamaCppNativeLibrary.UseLibrary` (`ContextIndex.Engine.Chat.LlamaCpp`): names the one `llama` library this process uses, in a folder of any
  layout, for the processor or for graphics processors. It comes before `UseFolders`, `ChooseGpuBuild` and the files of the application, and is
  not replaced by another build when it cannot be loaded. Without a call nothing changes. `docs/PACKAGES.md`, "Local chat models".
- `ModelManifest.Chat` (`ContextIndex.Engine.Models`) with the new `ChatModelFacts`: the context window a chat model was trained for, its layers and heads,
  and with `CacheBytes` the memory of an answer, all known before the download. The models of `ModelCatalog.BuiltInChat` have them.
  `ToString()`, the equality and the JSON of `ModelManifest` include the new member; older versions of the engine ignore it in `model.json`.

### Local chat models: the image projector and the memory in the catalog

New in `ContextIndex.Engine.Models`; nothing is changed or removed, and older versions ignore the new values in `model.json`.

- `ModelFile.Role` with `ModelFileRoles` (`Model`, `Projector`) and `ModelManifest.FileOf`: a manifest names the file to open and the image projector of a
  vision model. Both are downloaded, checked and installed together. Manifests without roles stay valid.
- `ModelManifest.EstimateChatMemory` with `ChatModelMemory`: the memory for weights, answers, buffers and projector, known before the download, by the rules the
  loader of `ContextIndex.Engine.Chat.LlamaCpp` uses. `ChatModelMemory.FitsOn` says whether the whole model fits on a GPU under the `ResourceLimits` it will
  run with.
- `ChatModelFacts.AttentionHeads`, `EmbeddingLength` and `VocabularyTokens`: the facts the estimate needs besides. The models of `ModelCatalog.BuiltInChat` have
  them. `docs/PACKAGES.md`, "Installing models".


## 0.1.0-preview.6 (2026-12-24)

New public API, no change of existing signatures. Only PostgreSQL indexes are built again.

### Index rebuild required

- **Every PostgreSQL index** (`ContextIndex.Engine.Store.PostgreSql`): `PostgreSqlIndexStore.SchemaVersion` is 2. The first `OpenAsync` that may
  upgrade creates new tables and reports `WasReset`; the host indexes again. Nothing is migrated: passages, vectors, facts and meta values of the
  old index are gone. The generation counters and the run journal stay. The old tables (`documents_1`, `chunks_1` and the others
  that end in `_1`) are emptied and stay in the schema. An administrator can drop them, but not `run_journal_1`, which is still used. A process with an
  older engine must not use the schema any more: it finds an empty index, or refuses to open it with `StoreSchemaNewer`. SQLite indexes are not affected.

### Changes

- Many collections in one PostgreSQL schema (`ContextIndex.Engine.Store.PostgreSql`): writes to different collections run at the same time. Only writes
  to the same collection wait for each other, and all wait for the few that concern the whole index. Before, one write at a time ran in the
  whole schema. `docs/LIMITS.md`, "Many collections in PostgreSQL".
- Keyword scores of the PostgreSQL store count only the searched collections, and so does the rule for common words. Before, every other collection in
  the schema changed them, and a search ranked the hits of all collections. For one collection in an index, and for a search in all
  collections, order and scores are as before and equal to those of the SQLite store. `docs/PACKAGES.md`, "PostgreSQL store".
- Beginnings of words in the keyword search: `KeywordQuery.PrefixTerms` (`ContextIndex.Engine.Abstractions`) finds *order* and *orders* for `ord` in the
  SQLite, PostgreSQL and in-memory stores; `HybridSearchOptions.KeywordPrefixTerms` and `StoreSetOptions.KeywordPrefixTerms`
  (`ContextIndex.Engine`) pass them on. Behind `ValueProtectingIndexStore` they find only whole words, unless the
  keyword index is in memory. `docs/PACKAGES.md`, "Search by words".
- Common words (`ContextIndex.Engine`): `LeaveOutCommonTerms` of `HybridSearchOptions` and `StoreSetOptions` turns off that a hybrid search leaves them
  out, and `IsCommonTerm` lets the application name such words, for hybrid and keyword searches. The defaults search as before.
- Embedding on several devices (`ContextIndex.Engine`): `EmbeddingDispatcher.ChangePlan` gives a run other devices and batch sizes while it goes on. The devices of
  the earlier plan take over when all of the new one have failed. `EmbeddingDispatcherOptions.DeviceRetryDelay` lets a device that failed
  try its batch once more. Both only when they are used. `docs/PACKAGES.md`, "Several devices".
- Schedulers of an application (`ContextIndex.Engine.Abstractions`): `IEmbeddingScheduler.Repeat` chooses which of the last batches a free device computes as well;
  by default the rule stays as it was. `EmbeddingRouteRequest` has `QueuedPassages` and `UnfinishedPassages`. New values of
  `EmbeddingSchedulerProblem`: `RepeatFailed` and `RepeatInvalid`.
- The order of equal scores is documented and tested: store id, document id, passage id.
- Live progress of a run: `IndexRunMonitor` (`ContextIndex.Engine.Abstractions`) shows at any moment the stages with their state, what is done and the
  total, the running workers, the devices, the source and the pauses. Give one to `IndexRunOptions.Monitor` or `RebuildOptions.Monitor`
  (`ContextIndex.Engine`); an index loop of the application uses `IndexRunner.RunMonitoredAsync`, `CollectionEmbedderOptions.Progress` or
  `EmbeddingDispatcherOptions.Progress`. The existing `IProgress<IndexProgress>` reports after every commit as before. `docs/PACKAGES.md`, "Watching a
  run".
- JSON Pointers of passages (`ContextIndex.Engine`): `StructuredTextChunker.TryChunkJson` cuts JSON and JSON Lines as `TryChunk` does and returns a
  `JsonPassage` for each passage, with the pointers (RFC 6901) of its first and last record and of the smallest element around them. `Chunk`,
  `TryChunk`, the other formats and the index are as before. `docs/PACKAGES.md`, "Indexing a collection".
- Sources page by page: a connector that implements `IPagedSourceConnector` (`ContextIndex.Engine.Abstractions`) lists its documents in pages with a
  cursor only it understands. The run commits each page and stores the cursor; a run after an interrupted one asks for the next page only,
  removes nothing and says so (`SourceRunReport.ResumedAtCursor`). New code: `SourceCursorRefused`. Other connectors work as before.
  `docs/PACKAGES.md`, "Sources page by page".
- A part of a source that cannot be read: `UnreadParts` of `SourceScan` and `SourcePage` names it by the beginning of its keys. Its documents
  stay, missing documents of the other parts are removed. `SourceScan.IsComplete` is then false, as with `Problems`.
- `IndexRunOptions.EmbedAfterEachPage` (`ContextIndex.Engine`) embeds the new passages after each page of a paged source instead of after the run;
  `IndexRunOptions.PageCommitted` tells the application that a page is in the store.
- Contract tests (`ContextIndex.Engine.Testing`): the required tests now check `KeywordQuery.PrefixTerms`. A store of your own that does not
  search them fails these tests until it does, or its factory says `IStoreFactory.FindsWordsByPrefix => false` when it finds whole words only.
- A share of a GPU in the resource budget (`ContextIndex.Engine.Abstractions`): `ResourceLimits.GpuLimits` (`GpuLimit`: at most this percentage of the
  memory of one GPU), `MaxGpuMemoryPercent` for all other GPUs, and `GpuId` for the GPU to use. `ToString()`, the equality and the JSON of
  `ResourceLimits` include the new members. `docs/PACKAGES.md`, "Resource budget"; what the limits do not cover: `docs/LIMITS.md`, "Share of a GPU".
- `LlamaCppModelOptions.Budget` (`ContextIndex.Engine.Chat.LlamaCpp`): a local chat model now follows `WorkKind.Chat`. It takes the chosen GPU, puts only as
  many layers on it as its share of memory holds, limits its threads, and waits while the work is paused. New: `EngineMessageCodes.ChatGpuLimited`, and
  `LlamaCppTestRuntime.LayerMemoryBytes` to test limits without a GPU. Without a budget nothing changes.
- `OnnxEmbeddingProvider` (`ContextIndex.Engine.Embeddings.Onnx`) leaves out GPUs with 0 percent and those that were not chosen, and keeps the working memory
  of its inferences within the share. A device says which GPU it is with the new `EmbeddingDeviceInfo.GpuId`; `ExecutionProviders.DirectMlAdapter(id)`
  does, and knows its memory once it was loaded. `ToString()`, the equality and the JSON of `EmbeddingDeviceInfo` include the new member.
- The share of a GPU for a chat model (`ContextIndex.Engine.Chat.LlamaCpp`) counts 300 MiB for the driver and the runtime. Measured on a real GPU: without
  them a model could take more than its limit with CUDA, now none of those measured with flash attention does. `docs/LIMITS.md`, "Share of a GPU", has the numbers.

### Checking a device with texts of the application

- **`OnnxEmbeddingSession.CheckDevice`** (`ContextIndex.Engine.Embeddings.Onnx`): computes up to 64 texts of the application on the device and returns numbers:
  the lowest and the mean cosine against a stored `EmbeddingProbeRecord`, the same for each text alone against the text in a batch, and the
  vectors as a new record. The limits and the decision stay with the application; `EmbeddingDeviceCheck.ToComparison` hands the result to an
  `IDeviceVectorPolicy`.
- **`OnnxEmbeddingSession.ProbeIdentity`**: the versions of the driver, of ONNX Runtime, of DirectML and of the operating system, and the instruction set.
  An application that stores it knows when to check again. The driver is known for DirectML devices only (`docs/LIMITS.md`).
- **`EmbeddingProbeRecord.CompareWith`** compares two records, for example of two devices, without opening one.

### Addresses of the web search

- Addresses of the web search (`ContextIndex.Engine.WebSearch`): `ConnectionFilter` of `WebPageFetcherOptions` and `SearxngOptions` lets the application
  refuse connections the address rules allow, also after redirects. It cannot open an address they refuse. `WebAddresses.IsPublic` is the
  rule for connections an application opens itself. The defaults are as before: only public addresses. `docs/PACKAGES.md`, "Web search".

### Protection of stored values

- **`ValueProtectingIndexStore.Options`** (`ContextIndex.Engine.Abstractions`, `ValueProtectionOptions`): also encrypts the vectors, the values of
  meta (the checkpoint of a run has a document key) and the document keys. All off by default, and a store without them is written as before.
  With protected vectors the store reports no vector search and the engine ranks the decrypted vectors in memory. The first writable open
  records the choice; an open with another one fails with the new code `StoreProtectionMismatch`.
- **`IStoreValueCodec`** has two methods with a context (what a value is for), both with a default implementation, so that an existing codec
  still compiles and works. `AesGcmStoreValueCodec` binds the context: a value moved to another place cannot be decrypted there. It is used for the
  new kinds of values only; texts and hashes stay as they were written.
- **`SqliteIndexStore.KeywordIndex`** (`ContextIndex.Engine.Store.Sqlite`): with `SqliteKeywordIndexLocation.Memory` no word and no token of the
  keyword index is in the file. It is built when the store opens, below the protecting decorator from the decrypted texts. A file is made for
  one location; the new code is `StoreKeywordIndexMismatch`. `docs/LIMITS.md` has the cost. 0.1.0-preview.5 cannot open such a file. The port for
  other stores is `IMemoryKeywordIndexStore`.
- **`SqliteIndexStore.SecureDelete`** and **`TrustedSchema`**: deleted content is overwritten with zeros; SQLite does not trust definitions in the
  file. Both are as before by default.
- **`SqliteIndexStore.BeforeReset`**: called before the content of an older schema version is discarded; `SqliteOutdatedIndex.CopyToAsync` keeps a
  copy. When it throws, nothing is discarded.
- **`StoreCapabilityChecks`** (`ContextIndex.Engine.Testing`): a decorator may report less than the store below it, never more.
- `EmbeddingTokenizerIds.Preview4` (`ContextIndex.Engine.Embeddings.Onnx`) now also works for BPE files, not only for Unigram files: the ids are
  then exactly those of 0.1.0-preview.4, so an application can keep the vectors it stored for a model named under "Some models with a byte-level
  BPE tokenizer" of 0.1.0-preview.5. A file that 0.1.0-preview.4 refused has no such vectors and gives the reference ids with both values, so
  an application can use `Preview4` for all its models. **Changed:** if you already set `Preview4` for such a BPE model with 0.1.0-preview.5,
  it had no effect there, and the vectors made since then have the reference ids: remove the setting, or embed the passages again.
  The default stays `Reference`. `docs/PACKAGES.md`, "Token ids of older versions".

### Write lease between processes

- **`FileWriteLease`** (`ContextIndex.Engine`): one index run per store and collection across all processes that use the same folder. The lock is
  one of the operating system, so the lease of a process that crashed or was killed is free at once. `TryAcquireAsync` does not wait,
  `AcquireAsync` waits up to a time limit. Pass it to `UseWriteLease`; the default still works inside one process. The new code
  `WriteLeaseUnavailable` says that the folder cannot be written or its file system does not lock files. `docs/PACKAGES.md`, "Several processes".
### Comparing devices

- `EmbeddingCalibrationOptions.WarmUpTimeLimit` (`ContextIndex.Engine`): a limit of its own for the warm-up. `TimeLimit` then begins after it, so a slow
  load takes no time from the rounds. Without it `TimeLimit` includes the warm-up, as before.
- `EmbeddingCalibrationOptions.StopAtFirstFailure`: the comparison ends when a device fails, and names no fastest device. Off by default: the other
  devices go on, as before.
- `EmbeddingCalibration.Exceptions` (`ContextIndex.Engine.Abstractions`): the original exception of each device that failed. Its message can contain private
  values, so `System.Text.Json` leaves it out, and `Failures` still has only the code or the type. The equality of `EmbeddingCalibration` includes the
  new member. `docs/PACKAGES.md`, "Search by meaning".

### Reply language of the chat

- **Languages of a model**: `ChatModelInfo.SupportedReplyLanguages` (`ContextIndex.Engine.Chat`) lists the languages a model can answer in, as language tags. It
  comes from `LlamaCppModelOptions.SupportedReplyLanguages` or `ChatServerOptions.SupportedReplyLanguages`; a catalog names it in
  `ChatModelFacts.SupportedReplyLanguages` (`ContextIndex.Engine.Models`). Null, the default: no list, and turns are as before. The built-in models have none.
- **`ChatLanguageUnsupported`**, a new code: with a list, a turn fails before the search when the model does not support the reply language that was asked for
  or, without one, the language of the question. The engine recognises about 80 languages itself; an unclear question is answered.
- `ChatOptions.ReplyLanguage` and `ChatTurnRequest.ReplyLanguage` also take language tags such as `de` or `pt-BR`; English names work as before.
  `ChatModelInfo.SupportsReplyLanguage` says beforehand whether a language would be accepted. `docs/PACKAGES.md`, "Reply language".

### Local chat models: a named native library, and facts in the catalog

- `LlamaCppNativeLibrary.UseLibrary` (`ContextIndex.Engine.Chat.LlamaCpp`): names the one `llama` library this process uses, in a folder of any
  layout, for the processor or for graphics processors. It comes before `UseFolders`, `ChooseGpuBuild` and the files of the application, and is
  not replaced by another build when it cannot be loaded. Without a call nothing changes. `docs/PACKAGES.md`, "Local chat models".
- `ModelManifest.Chat` (`ContextIndex.Engine.Models`) with the new `ChatModelFacts`: the context window a chat model was trained for, its layers and heads,
  and with `CacheBytes` the memory of an answer, all known before the download. The models of `ModelCatalog.BuiltInChat` have them.
  `ToString()`, the equality and the JSON of `ModelManifest` include the new member; older versions of the engine ignore it in `model.json`.

### Local chat models: the image projector and the memory in the catalog

New in `ContextIndex.Engine.Models`; nothing is changed or removed, and older versions ignore the new values in `model.json`.

- `ModelFile.Role` with `ModelFileRoles` (`Model`, `Projector`) and `ModelManifest.FileOf`: a manifest names the file to open and the image projector of a
  vision model. Both are downloaded, checked and installed together. Manifests without roles stay valid.
- `ModelManifest.EstimateChatMemory` with `ChatModelMemory`: the memory for weights, answers, buffers and projector, known before the download, by the rules the
  loader of `ContextIndex.Engine.Chat.LlamaCpp` uses. `ChatModelMemory.FitsOn` says whether the whole model fits on a GPU under the `ResourceLimits` it will
  run with.
- `ChatModelFacts.AttentionHeads`, `EmbeddingLength` and `VocabularyTokens`: the facts the estimate needs besides. The models of `ModelCatalog.BuiltInChat` have
  them. `docs/PACKAGES.md`, "Installing models".

## 0.1.0-preview.5 (2026-12-24)

New public API, no change of existing signatures, stored data or schema versions. An index rebuild is required only for the models under
"Index rebuild required".

### Index rebuild required

#### Some models with a Unigram tokenizer

- **What changed** (`ContextIndex.Engine.Embeddings.Onnx`): Unigram tokenizers whose `tokenizer.json` splits at white space first
  (`pre_tokenizer`: `WhitespaceSplit`, then `Metaspace`) now give the token ids of the reference implementation. Before, several spaces in a
  row, line breaks and white space at the start or the end of a text could give extra or other tokens. Texts with only single spaces between
  their words keep their ids.
- **Which models:** gte-multilingual-base, snowflake-arctic-embed-m-v2.0, jina-embeddings-v3, paraphrase-multilingual-MiniLM-L12-v2 and
  -mpnet-base-v2, granite-embedding-278m-multilingual, xlm-roberta-base, and multilingual-e5-base and -large with the files of their authors.
  The `pre_tokenizer` of the file decides, not the name: another export of a model can differ. **The built-in `OnnxEmbeddingModels` are not
  affected**, and neither are WordPiece tokenizers.
- **What to do:** embed the passages of such a model again. The engine does not notice it by itself: `VectorSpace.Id` stays the same, and the
  probe texts have only single spaces. Give the model a new `OnnxEmbeddingModel.SpaceVariant`, so that old and new vectors never meet.
- **To keep the stored vectors**, set `OnnxEmbeddingModel.TokenizerIds = EmbeddingTokenizerIds.Preview4`, or pass it to the new overload of
  `EmbeddingTokenizer.Load`: the ids are then exactly those of 0.1.0-preview.4. `ToString()` and the equality of `OnnxEmbeddingModel`
  include the new member. This choice is only for Unigram tokenizers. `docs/PACKAGES.md`, "Search by meaning".

#### Some models with a byte-level BPE tokenizer

- Only for an embedding model of your own with a byte-level BPE `tokenizer.json`; the models in `OnnxEmbeddingModels` keep their token ids. Some
  files were accepted, but gave other ids than the model was trained with, so the vectors were poor: files whose `ByteLevel` step does not
  name `use_regex` (for example `all-distilroberta-v1`), files with `add_prefix_space` after a `Split` step, and texts with an added token that has
  `lstrip`, `rstrip`, `single_word` or `normalized`. The ids are now correct. Give such a model another `SpaceVariant` or `Revision` and index again.

### Changes

- Local chat models on graphics processors (`ContextIndex.Engine.Chat.LlamaCpp`): `LlamaCppModelOptions.GpuFallback` loads the model on the next graphics
  processor or on the processor when one fails; an answer that has not begun yet starts again there. The default is no fallback, as before.
  Without `GpuIndex` and `GpuId` the first discrete GPU is used, an integrated one only when there is no other. `LlamaCppModelStatus` says which
  adapter is used, how many layers are on it and how much of its memory the weights take. New:
  `EngineMessageCodes.ChatGpuFailed`; the unload event says `ModelUnloadReason.DeviceLost`. `docs/PACKAGES.md`, "Local chat models".
- `LlamaCppModelOptions.LoadProgress` and `LlamaCppChatModel.LoadAsync` (`ContextIndex.Engine.Chat.LlamaCpp`): the progress of a load, and loading before the
  first answer.
- `LlamaCppModelOptions.BeforeToken` (`ContextIndex.Engine.Chat.LlamaCpp`): the application decides before every token whether an answer goes on, and can
  slow it down.
- `ModelCatalog.BuiltInChat` and `ModelFormats.GgufChat` (`ContextIndex.Engine.Models`): four chat models as GGUF files with pinned checksums, for the
  installer and `ContextIndex.Engine.Chat.LlamaCpp`. `BuiltIn` and the formats an installer takes by default are unchanged.
- `LlamaCppTestRuntime` (`ContextIndex.Engine.Chat.LlamaCpp`): a made-up llama.cpp for the tests of an application, with GPUs that can be lost. No native
  library, model file or GPU is needed.
- Reasoning (`ContextIndex.Engine.Chat` and both packages with chat models): with `ChatOptions.IncludeReasoning` a turn passes on what the model reasons as
  `ChatReasoningDelta`. For a model of your own the switch is `ChatModelRequest.IncludeReasoning` and the update `ChatModelReasoning`. Off by default.
- `LlamaCppGpus.ListInstalled` (`ContextIndex.Engine.Chat.LlamaCpp`) lists the graphics cards without loading the native library, with the same ids as
  `List`. On Windows, `GpuAdapter.Kind` comes from DXCore, also for `ExecutionProviders.DirectMlAdapters`.
- Choosing the native build (`ContextIndex.Engine.Chat.LlamaCpp`): `LlamaCppNativeLibrary.ChooseGpuBuild` lets the application decide between Vulkan and
  CUDA builds, also in folders of its own. `GpuBuilds` lists what is there and `LoadedGpuBuild` says what is used. Without a call LLamaSharp
  chooses, as before.
- `GpuAdapter.Kind` (`ContextIndex.Engine.Abstractions`) says whether a GPU is discrete or integrated. **Changed value:** for an integrated GPU,
  `LlamaCppGpus.List` no longer reports the memory of the computer as `MemoryBytes`; it is in `SharedMemoryBytes`. The ids stay. `ToString()`, the
  equality and the JSON of `GpuAdapter` and `LlamaCppModelStatus` include the new members.
- A lost GPU (`ContextIndex.Engine.Embeddings.Onnx`): with `OnnxEmbeddingOptions.DeviceLoss = EmbeddingDeviceLoss.UseNextDevice` the next device of
  the list takes over the unfinished texts of the call, after it was compared with the stored vectors or with those of the lost device. The
  lost device is not tried again before `Unload` or `ChangeDevices`. The default stays `FailTexts`: the texts fail, and the application decides.
  New members: `EmbeddingDeviceStatus.Reference` and `ModelUnloadReason.DeviceLost`; `DeviceVectorReference.LostDevice` is now used. `ToString()`,
  the equality and the JSON of `EmbeddingDeviceStatus` include the new member. `docs/PACKAGES.md`, "Search by meaning".
- Fixed (`ContextIndex.Engine.Embeddings.Onnx`): with `EmbeddingDeviceLoss.UseNextDevice` and several inferences at the same time, a text could get
  `EmbeddingTextFailed` instead of moving to the next device when the GPU was lost.
- Taking over the device check of an application: `OnnxEmbeddingOptions.ImportedProbes` (`EmbeddingProbeRecord`, `ContextIndex.Engine.Embeddings.Onnx`)
  takes texts and vectors the application has kept. Devices are compared with them until one fits and stores the vectors of the engine
  (`DeviceVectorReference.Imported`). `VectorSpaceGuard.ImportAsync` (`ContextIndex.Engine`) records the vector space of a collection and never
  replaces another one. `docs/PACKAGES.md`, "Search by meaning".
- Fixed in `ContextIndex.Engine.Embeddings.Onnx`: a model whose tokenizer has no tokens for one of the short test texts for devices could not be
  loaded at all (`EmbeddingModelInvalid`). Now such a text is left out and reported: `OnnxEmbeddingProvider.ProbeProblem` with the new code
  `EmbeddingProbeTextsFailed`, and `HardwareProfile.SkippedProbeTexts`. When no text is left to compare a device with an index, only the
  processor works, or a device that fits `ImportedProbes`. `EmbeddingProbes.Compare` leaves out a pair with a vector that is all zero.
  `docs/PACKAGES.md`, "Search by meaning".
- New package `ContextIndex.Engine.Chat.OpenAICompatible`: chat models on a server as `IChatModel`. `OpenAICompatibleChatModel` for every server with the
  OpenAI-compatible interface, `OllamaChatModel` for Ollama; streamed answers, tool calls, images, sampling with a seed, reasoning on and off, time limits
  and repetitions. Addresses in the own network need `AllowInternalAddress`, public ones https. New codes in `EngineMessageCodes`: `ChatServerKeyRefused`,
  `ChatServerModelNotFound`, `ChatServerAnswerInvalid`. `docs/PACKAGES.md`, "Chat models on a server".
- Tokenizers (`ContextIndex.Engine.Embeddings.Onnx`): `EmbeddingTokenizer.Load` and the provider now read byte-level BPE files with `use_regex`, the form
  of GPT-2, RoBERTa and ModernBERT, also the older files that name neither `use_regex` nor the type of the model. The token ids are those of the
  `tokenizers` library of Hugging Face. `docs/PACKAGES.md`, "Search by meaning".
- Kinds of devices: `EmbeddingDeviceKind` and `EmbeddingDeviceInfo` (`ContextIndex.Engine.Abstractions`) tell a processor, a GPU and an NPU
  apart. A device of an application says what it is with `IExecutionProviderModule.Info`; without it, everything but `cpu` counts as a GPU, as
  before. `ResourceLimits.AllowNpu` allows or forbids NPUs on their own; without a value, `AllowGpu` decides for both, as before. `ToString()`,
  the equality and the JSON of `ResourceLimits` include the new member. `docs/PACKAGES.md`, "Resource budget".
- `EmbeddingDeviceMeasurement` is now in `ContextIndex.Engine.Abstractions`, so that other packages can use it. Its name and namespace stay, and
  `ContextIndex.Engine.Embeddings.Onnx` forwards it: applications need no change and need not be compiled again.
- The DirectML library (`ContextIndex.Engine.Embeddings.Onnx`): `DirectMlLibrary.Current` says which `DirectML.dll` a GPU on Windows uses and
  whether it is new enough, `Load` takes another one from a path, and `ExtractAsync` takes the library and its licence out of the NuGet package
  that the application has fetched. The package itself downloads nothing. A DirectML device with a library that is too old now fails with
  `EmbeddingDirectMlTooOld` instead of a general error; `EmbeddingDirectMlInUse` asks for a restart. `docs/PACKAGES.md`, "The DirectML library".
- Fixed input sizes (`ContextIndex.Engine.Embeddings.Onnx`): a device that compiles the graph for fixed sizes, as an NPU does, names them with
  `IExecutionProviderModule.Shapes`, or `OnnxProviderTarget.Shapes` for a provider library (`EmbeddingInputShape`; `EmbeddingInputShapes.For` has the
  usual ones). `OnnxEmbeddingProvider` and `OnnxEmbeddingSession` then open one native session per shape and give the same vectors as before. A device
  whose shapes are shorter than the token limit of the model fails with the new code `EngineMessageCodes.EmbeddingDeviceShapesTooShort`; no text is
  cut for a device. Without shapes nothing changes. Tested on the processor only, not on an NPU. `docs/PACKAGES.md`, "Search by meaning".
- `ContextIndex.Engine.Models`: two calls of `HuggingFaceClient` for a model that is not installed yet. `GetRepositoryAsync` says which commit a
  branch points to, which licence the repository states and whether its files need an account; `ReadFileAsync` reads a small file such as
  `config.json` up to a limit. Both use the `HttpClient`, the access token and the allowed hosts of the application. `docs/PACKAGES.md`,
  "Installing models".
- Facts of a document (`ContextIndex.Engine.Abstractions`, both stores): what a document states, stored with it and gone with it. New are the types in
  `ContextIndex.Engine.Facts`, `IndexDocument.FactSets`, six members of `IndexStoreBase` (`ReplaceFactSetsAsync`, `DeleteFactSetsAsync`,
  `GetFactSetStatesAsync`, `GetPendingFactsPageAsync`, `FindFactsAsync`, `SetFactLinksAsync`), `StoreFeature.Facts` and `StoreStatistics.Facts`. The
  application defines the kinds and keys. The first write of facts creates the tables, with a version of their own. `docs/PACKAGES.md`, "Facts".
- Facts from the index run (`ContextIndex.Engine`): `EngineBuilder.AddFactExtractors` and `IndexBuilder.AddFactExtractors` take an `IFactExtractor` of the
  application, and an analyzer can give facts with `AnalyzedDocument.Facts` and `IDocumentAnalyzer.FactsVersion`. A new extractor or version reads the
  documents of its kinds once and keeps passages and vectors; an unchanged document with current facts is skipped as before. A failing
  extractor does not fail the document or the run: `SyncResult.FactProblems` and `SyncResult.FactSets`. `EngineStage.Facts` measures the extractors.
  Without an extractor nothing changes.
- `IndexEngine.FindFactsAsync` and `IndexEngine.WalkFactsAsync` ask for facts and follow relations (`FactWalk`, `FactGraph`) with the collection ids
  of the application, also between collections and after a rebuild. Links to collections the caller did not name stay hidden.
- `RebuildAsync` makes the facts of extractors and analyzers again and copies those of the application, with their links, for every document whose content
  is the same. Links the application set on relations of an extractor stay while its version is the same. `RebuildResult.PendingFactSets` counts
  the sets that could not be copied; they are pending (`GetPendingFactsPageAsync`) and do not stop the rebuild. `ToString()` and the equality of
  `RebuildResult` include the new member. A rebuild without facts works as before.
- `SectionFactExtractor` (`ContextIndex.Engine.Facts`) finds numbered sections by the headings of a document, so that "section 4.2" can be looked up
  with `FindFactsAsync`. It is off until it is added with `AddFactExtractors`; an existing index keeps its passages and vectors.
- New sample `samples/Facts`: recipes, suppliers and what depends on what.
- An older engine may keep writing to the same index. The facts of the collection it changed are then no longer returned; the next write
  discards them and publishes `FactSetsDiscarded` to the new `Events` property of `SqliteIndexStore` and `PostgreSqlIndexStore`.
- Signed editions with facts are refused by the `EditionVerifier` of 0.1.0-preview.4 and older. Editions without facts keep their format.
- For a store of your own: `StoreCapabilities.AllNative` includes `Facts`. A store that returns it has to override the six new members or set
  `Facts = CapabilityLevel.NotSupported`; `StoreCapabilityChecks` reports the difference. Better name the features one by one.
- For a decorator of your own: `DelegatingIndexStore` passes facts on unchanged. A decorator that changes or encrypts values has to override the
  new members too. `ValueProtectingIndexStore` does.
- `ContextIndex.Engine.Testing`: `FactStoreContractTests` checks a store with the feature.
- Speed estimates (`ContextIndex.Engine`): `EmbeddingSpeedEstimator.Estimate` says how many passages per second a model computes on a device,
  also before it ran there, and `EmbeddingSpeedEstimate.TimeFor` how long a number of passages takes. `SpeedConfidence` tells a measured value
  from one that was corrected by other measurements and from a rough one. It opens no device and no file, and nothing in the engine decides
  by it. `docs/PACKAGES.md`, "Search by meaning".
- Comparing devices (`ContextIndex.Engine`): `EmbeddingCalibrator.CompareAsync` measures several devices with texts of the application in alternating
  rounds and names a fastest one only when its lead is larger than the noise of the measurement; otherwise there is no winner.
  `IEmbeddingCalibrationStore` and `EmbeddingCalibrationKey` (`ContextIndex.Engine.Abstractions`) and `JsonCalibrationStore`
  (`ContextIndex.Engine.Embeddings.Onnx`) keep results. Nothing in the engine starts a comparison or changes a device because of one. No index rebuild
  is required. `docs/PACKAGES.md`, "Search by meaning".
- Provider libraries (`ContextIndex.Engine.Embeddings.Onnx`): `ExecutionProviders.Provider` makes a device of an `OnnxProviderTarget`, for example an
  NPU, with a library and settings of the application. `OnnxProviderLibraries` loads such a library by its full path and lists its devices; two devices
  that fit are never guessed between. The package contains and downloads no library and has no tested values for any NPU. The telemetry switches are
  set before a library is loaded. `OnnxProviderLibraries.CheckTelemetry` and the new event `EmbeddingLibraryChecked` say whether the library reads
  them: a library can have telemetry that the engine cannot switch off. New error code `EmbeddingProviderLibraryFailed`. `docs/PACKAGES.md`,
  "Provider libraries".
- Conversations that survive a restart (`ContextIndex.Engine.Store.Sqlite`): `SqliteConversationStore` keeps the conversations of one subject, for
  example a user, in an SQLite file, lists them and deletes one or all of them. `IConversationStore`, `ChatTurn` and `ChatSource` are now in
  `ContextIndex.Engine.Abstractions`. Their names and namespace stay, and `ContextIndex.Engine.Chat` forwards them: applications need no change and
  need not be compiled again. `docs/PACKAGES.md`, "Chat".
- `ContextIndex.Engine.Chat`: `ChatOptions.Sampling` sets temperature, top-p, top-k, min-p, repeat penalty and seed for every answer.
  `ChatModelRequest.Seed` is new; `LlamaCppChatModel` honours it. An `IChatModel` of your own that has no seed should refuse the value.
- `ContextIndex.Engine.Chat`: every text the engine writes into a prompt can be replaced or left out with `ChatPromptProfile`, also the rules for
  citations and untrusted text and the label `Question: `. `ChatPromptProfile.Blank` begins with none. The default prompt is unchanged. If `Role` or
  `AnswerRules` was set to an empty text, the empty lines in its place are gone.
- `ContextIndex.Engine.Chat`: `ChatOrchestrator.MeasurePromptAsync` counts the tokens of the prompt of a turn before it runs.
- `ContextIndex.Engine.Testing`: `FakeChatModel`, a chat model for tests with scripted replies, tool calls, errors and cancellation, and
  `ConversationStoreContractTests` for a conversation store of your own. The package now references `ContextIndex.Engine.Chat`.
- Preparing a model for an NPU (`ContextIndex.Engine.Embeddings.Onnx`): `OnnxModelPreparation.RunAsync` compiles a model for the fixed shapes of a device in
  a helper process, compares its vectors with those of the processor, and keeps the result in a folder of the application; `Find` looks it up. A
  device with the new `OnnxProviderTarget.PreparedModelsFolder` loads only such a model and otherwise fails with the new code
  `EmbeddingDeviceNotPrepared`; without it nothing changes. `CacheFolderOption` is for providers with a cache of their own. A self-contained app calls
  `OnnxHelper.RunIfRequested` first in `Main`. The assembly now has an entry point, because it is its own helper; it is used as before. No NPU has been
  tested, and no index rebuild is required. `docs/PACKAGES.md`, "Preparing a model for an NPU".
- WebGPU (`ContextIndex.Engine.Embeddings.Onnx`): `ExecutionProviders.WebGpu` makes a device of a GPU with the library of the package
  `Microsoft.ML.OnnxRuntime.EP.WebGpu`, which the application adds. `WebGpuOptions` has the name of the device and the choice between an integrated and a
  discrete GPU. The provider only takes the kind of a card: when that does not say which card it is, the device fails instead of using another one.
  All sessions on WebGPU take turns, also those of a device from `ExecutionProviders.Provider`. `docs/PACKAGES.md`, "WebGPU".
- Graphs in memory (`ContextIndex.Engine.Embeddings.Onnx`): a second constructor of `ModelGraphLease` takes a graph as bytes whose weights stay in the
  files of the model, so an `IModelGraphSource` writes nothing into a shared folder and copies no weights. `docs/PACKAGES.md`, "Search by meaning".
- Several devices for one index run. `ContextIndex.Engine.Abstractions` has the contracts of a device pool (`IEmbeddingExecutor`,
  `IEmbeddingPool`, `IEmbeddingPoolSource`) and of its scheduler (`IEmbeddingScheduler`). `ContextIndex.Engine` has `EmbeddingDispatcher`, which gives
  batches of passages to free devices, moves the batch of a lost device to another one and returns every passage exactly once with bounded memory,
  and the schedulers `EmbeddingSchedulers.AllDevices` and `Only`. New events: `EmbeddingDeviceMeasured` and `EmbeddingSchedulerIssue`; new code:
  `EmbeddingSchedulerFailed`. `docs/PACKAGES.md`, "Several devices".
- `EngineBuilder.UseEmbeddingScheduler` and `CollectionEmbedderOptions.Scheduler` (`ContextIndex.Engine`) spread an index run over several devices, and
  `OnnxEmbeddingProvider` opens them (`ListPoolDevicesAsync`, `OpenPoolAsync`; `ContextIndex.Engine.Embeddings.Onnx`). A pool is never the
  default: without a scheduler everything works as before. Every device has its own copy of the model and is checked like any other; a lost one
  gives its passages to the others. `CollectionEmbeddingResult.Devices` says what each device did, and `SpeedSamples` gets one sample per device. A weak
  device can make a run slower: `docs/MEASUREMENTS.md`. No index rebuild is required.
- `EmbeddingSchedulers.FastDevices` (`ContextIndex.Engine`), a scheduler for a computer with one fast GPU. It leaves out devices that are much slower than
  the fastest one, by the stored speeds before a run and by the measured batches during it, tries them again now and then, and holds the last batches for a
  faster device. It must be chosen like the others; `AllDevices` and `Only` work as before. No index rebuild is required. `docs/PACKAGES.md`,
  "Several devices".
- Fixed (`ContextIndex.Engine.Embeddings.Onnx`): with `EmbeddingDeviceLoss.UseNextDevice` and several inferences at the same time, a passage could get
  `EmbeddingTextFailed` instead of moving to the next device when the GPU was lost. It stayed pending, so the next run gave it its vector.
- Models of your own (`ContextIndex.Engine.Embeddings.Onnx`): `EmbeddingModelReader.ReadAsync` reads the definition of an embedding model from its own
  files: vector length, pooling, prefixes, token limit and weight files. Each `EmbeddingModelFinding` says whether a value was read or assumed, or why
  the model cannot work. A model with assumed values is usable. The files are read as data within limits; nothing is run or downloaded.
  `OnnxEmbeddingModel.ToJson` and `Parse` store a definition, so that an index keeps its vector space. `docs/PACKAGES.md`, "Models of your own".
- `OnnxEmbeddingModel.WeightFiles` names the files beside the graph that hold its weights. They must exist and have a compared checksum before a load,
  like the graph. The list is empty by default and then not checked, so existing definitions work as before. `ToString()` and the equality of the
  record include the new member.

- Documentation: the known limit of 0.1.0-preview.4 about the start-up event also applies to the processor build of ONNX Runtime 1.24.4 on Windows, not
  only to the DirectML build. The processor build 1.32.0 reads the switch of the engine.

## 0.1.0-preview.4 (2026-12-23)

New public API, no change of existing signatures, stored data or schema versions. No index rebuild is required.

Known limit: the DirectML build of ONNX Runtime 1.24.4 on Windows sends one start-up event (runtime version, processor, memory) before the engine can switch its telemetry off. The engine cannot stop it; see `OnnxTelemetry.cs` and the README of `ContextIndex.Engine.Embeddings.Onnx`.

- Tuning and measuring per device (`ContextIndex.Engine.Embeddings.Onnx`): `ExecutionProviders.WithTuning` gives one device its own
  `MaxBatchTokens` and `ParallelBatches` (`EmbeddingDeviceTuning`), and `OnnxEmbeddingSession.Measure` returns the speed of a device with such
  values (`EmbeddingDeviceMeasurement`). The application chooses when to measure and what to use; without a tuning nothing changes.
  `docs/PACKAGES.md`, "Search by meaning".
- A graph file per device (`ContextIndex.Engine.Embeddings.Onnx`): `OnnxEmbeddingOptions.Graphs` and an overload of
  `OnnxEmbeddingSession.OpenAsync` take an `IModelGraphSource`. It gives a device another form of the same graph from a file of the
  application (`ModelGraphLease`), for example without an operator the GPU cannot run itself. The application makes the file, checks it and
  holds it while it is loaded; the package rewrites and downloads nothing. The vector space stays the same, and the device check compares the
  result. Without a source nothing changes. `docs/PACKAGES.md`, "Search by meaning".
- `ContextIndex.Engine.Embeddings.Onnx`: `OnnxEmbeddingSession`, one model on one device for an application that forms its own batches. It gives
  the vectors and the error codes of the provider, is safe with several threads and can be disposed during calls. `EmbeddingProbes` has the
  key and the comparison of the probe vectors, and `OnnxEmbeddingSession.ComputeProbes` computes them. `OnnxRuntimeSetup.Prepare` switches
  the telemetry of ONNX Runtime off before a session of the application. `docs/PACKAGES.md`, "Search by meaning".
- Fixed in `ContextIndex.Engine.Embeddings.Onnx`: with `BatchesPerDevice` above 1, a DirectML device ran several inferences of one session at
  the same time, which DirectML does not support. Now every slot has a session of its own, which needs more memory on the GPU. The default
  of 1 is not affected. Modules of an application can ask for the same with `IExecutionProviderModule.AllowsConcurrentRuns`.
- `ContextIndex.Engine.Embeddings.Onnx`: the tokenizers and the pooling are public, for an application that runs a model itself.
  `EmbeddingTokenizer.Load` reads a `tokenizer.json` and returns an `IEmbeddingTokenizer`; `VectorPooling` has `Pool`, `Finish` and
  `CosineSimilarity` with checked arguments. Both need no native library. The provider uses the same code as before, and its vectors, codes
  and existing signatures do not change. `docs/PACKAGES.md`, "Search by meaning".
- `ContextIndex.Engine.Embeddings.Onnx`: no change of the vectors. New tests pin what applications have stored: tokens and vectors of four
  kinds of tokenizers against data written by the ContextIndex code they came from, the space ids of the built-in models, and the limit of
  0.99 for a device that does not fit the stored vectors.
- The check of a device against the stored vectors is open to the application: `OnnxEmbeddingOptions.DeviceVectors` takes an
  `IDeviceVectorPolicy` (`ContextIndex.Engine.Abstractions`). `DeviceVectorPolicies` has `RefuseBelow`, `QueriesOnlyBelow` and
  `UseAndMarkBelow`. The default refuses a device below 0.99, as before. `EmbeddingDeviceStatus.StoredCosine` and `Decision` say what was
  found; `EmbeddingResult.DeviceId` and `Deviates` say which device computed a text and whether it deviates.
- `OnnxEmbeddingModel.SpaceVariant` gives the vectors of one model a space of their own. Without it every `VectorSpace.Id` stays the same.
- `OnnxEmbeddingProvider.ChangeDevices` replaces the devices of a provider for the next call, for example after a changed setting. Running
  calls finish on the old devices, and a load that is still running for them is discarded. The vector space and its id do not change.
- A device other than the processor that stops working after the load is recognised (`ContextIndex.Engine.Embeddings.Onnx`): after a text
  that failed alone, a short test text runs on it, and when that fails too, `OnnxEmbeddingProvider.Devices` has the new state
  `EmbeddingDeviceState.Lost` with the new code `EngineMessageCodes.EmbeddingDeviceLost`. Its texts fail as before, with the same code, and no
  other device takes over by itself: the application calls `ChangeDevices`. `docs/PACKAGES.md`, "Search by meaning".
- `ToString()`, the equality and the JSON of `EmbeddingDeviceStatus` and `EmbeddingResult` include the new members.
- Graphics adapters under ids of the application (`ContextIndex.Engine.Embeddings.Onnx`): `ExecutionProviders.DirectMlAdapter(hostId, pick)`.
  An application that has stored ids in a format of its own picks the adapter itself at every load; the engine never reads the id. A card
  that is missing is reported with `GpuAdapterMissing` as before, and no other GPU takes its place.
- `GpuAdapter.AdapterLuid` and `GpuAdapter.SharedMemoryBytes` (`ContextIndex.Engine.Abstractions`), filled on Windows by
  `ExecutionProviders.DirectMlAdapters()` and `LlamaCppGpus.List()`. The ids of adapters do not change. `ToString()` and the equality of the
  record include the new values: compare cards by `Id`.
- Records of another installer (`ContextIndex.Engine.Embeddings.Onnx`): `FolderModelSource(root, IModelFileRecords)` takes the paths, checksums
  and sizes (`ModelFileRecord`) of a model from your application instead of the `model.json` of the engine's installer. The model gets the same
  treatment: compared before every load, held while it is loaded, under the lock of the shared folder. A null falls back to `model.json`. A
  record with a path outside the folder of the model, no SHA-256 or no size fails with `EmbeddingModelInvalid`; the same now holds for each
  entry of a `model.json` before any file is opened. Nothing is downloaded.

## 0.1.0-preview.3 (2026-12-22)

No change of existing signatures, stored data or schema versions. No index rebuild is required.

- A hybrid search leaves out words of the query that are in more than a tenth of the passages (and in more than 10), such as "the" or "of".
  Each passage that had only such words was moved above the passages found by their meaning, so hybrid search was worse than semantic search,
  most of all when the answer is in another language. Queries with no other words, keyword search, and hybrid searches in which passages have
  no usable model or no vectors work as before. Numbers: `docs/MEASUREMENTS.md`.
- Images for vision models (`ContextIndex.Engine.Chat`, `.Chat.LlamaCpp`): `ChatImage` (PNG, JPEG, GIF, BMP from bytes or a stream; the media
  type is checked against the file's start, bytes and pixels against `ChatImageLimits`), `ChatMessage.Attachments`,
  `ChatTurnRequest.Attachments`, `ChatModelInfo.SupportsImages` and `ImageTokens`, `ChatLimits.MaxImages`. `LlamaCppModelOptions.ProjectorPath`
  names the `mmproj` file of a vision model; it is loaded by the first image and released with the weights. An image the model cannot take
  fails with `ChatImageUnsupported` or `ChatImageInvalid`, never with a code of the model or its graphics processor; the model stays loaded
  for text. New codes `ChatImageUnsupported`, `ChatImageInvalid`, `ChatImageTooLarge`, `ChatTooManyImages`, `ChatProjectorNotFound`,
  `ChatProjectorLoadFailed`. A turn without images gives the model the same requests as before.
- `KeywordQuery.LeaveOutCommonTerms` and `KeywordQuery.CommonTermLimit` (`ContextIndex.Engine.Abstractions`): how the engine asks a store for
  this. The SQLite, PostgreSQL and in-memory stores support it. A store of your own that ignores it stays correct and ranks as before.
- Stable ids of graphics adapters, to be stored in settings: `GpuAdapter` (`ContextIndex.Engine.Abstractions`),
  `ExecutionProviders.DirectMlAdapters()` and `DirectMlAdapter(id)` (`ContextIndex.Engine.Embeddings.Onnx`), `LlamaCppGpus.List()` and
  `LlamaCppModelOptions.GpuId` (`ContextIndex.Engine.Chat.LlamaCpp`). The id of a card stays the same after a restart, a driver update and a
  change of the order. A card that is gone is reported with the new code `GpuAdapterMissing`; no other GPU takes its place. The guarantees and
  their limits: `docs/PACKAGES.md`, "Choosing a graphics adapter". Devices chosen by index work as before.
- `EngineMessageCodes.EmbeddingRuntimeTooOld`: the native ONNX Runtime of the application is older than its managed part needs. The message
  names both versions. Before, a native library below 1.22 with the managed part 1.24.4 could end the process with an access violation, and an old
  library with the managed part 1.32.0 was reported as `EmbeddingRuntimeMissing`. Native libraries below 1.23 are now always refused. A native
  library newer than the managed part works; the tested combinations are in `docs/PACKAGES.md`.
- `ContextIndex.Engine.Embeddings.Onnx` switches the telemetry of ONNX Runtime off directly before every session. Before, the second attempt to
  open a model (without the later graph optimisations) relied on the switch of the first one.
New public API, no change of existing signatures. No index rebuild is required.

- A models folder can be shared by several applications (`docs/PACKAGES.md`, "Installing models"). `ModelInstaller.OpenModelAsync` and
  `FolderModelSource.OpenModelAsync` compare the checksums and keep the files unchanged until the `ModelFolderLease` is disposed;
  `OnnxEmbeddingProvider` does so at every load, which reads the model once more. `IEmbeddingModelSource.OpenModelAsync` has a default
  implementation, and `ModelInstaller` implements the port.
- `ModelInstallerOptions.Application` and `ConfirmReplaceAsync`: files another application put in the place of a model are replaced only after
  a confirmation. New codes: `ModelFolderHasOtherFiles`, `ModelInUse`.
- Every package except `Hosting` (and `Starter`, which brings it) works without a generic host and without a service container. This was so
  before; now tests check the project files and the compiled assemblies, and create the main objects of each package. `docs/PACKAGES.md`,
  "Without a host or a container".
- `docs/proposals/RUNTIME-RESIDENCY-INVENTORY.md`: what `Chat.LlamaCpp` and `Embeddings.Onnx` offer for shared residency, placement, load
  progress, a marker of a GPU start and a self-test, what is missing, and a small API for each missing part. No code changed.
- `LlamaCppNativeLibrary.UseFolders` (`ContextIndex.Engine.Chat.LlamaCpp`): native llama.cpp files in folders of their own, for example a
  Vulkan build the application downloads into its data folder. A folder that does not exist or has no complete build is refused
  (`ChatNativeFolderInvalid`), and so is a call after the native library was loaded (`ChatNativeFolderTooLate`). Without the call everything
  works as before.
- Values encrypted at rest (`ContextIndex.Engine.Abstractions`): `ValueProtectingIndexStore` decorates any store (SQLite, PostgreSQL, in memory, your
  own) and encrypts passage text, keyword text, titles, headings, attribute values, hashes and graph labels with an `IStoreValueCodec` of the
  host; `AesGcmStoreValueCodec` is the engine's (AES-256-GCM). The keyword index holds keyed word tokens, so the store's full-text search keeps
  working without plain text (whole words only, no stemming). Ids, keys, kinds, languages and vectors stay plain. A wrong key fails the open
  with the new code `StoreKeyMismatch`, an unreadable value the read with `StoreValueUnreadable`. A new key: export and import into a new
  store. Stores without the decorator are unchanged. Guarantees and limits: `docs/PACKAGES.md`, "Encrypting stored values"; cost on 10,000
  passages: `docs/MEASUREMENTS.md`.
- `StructuredTextChunker` and `StructuredFormat` (`ContextIndex.Engine.Text`): passages of JSON, JSON Lines, CSV and TSV that never end inside a
  row, an array element or an object member up to the maximum size, with the columns or the JSON path in `HeadingPath`. Larger records are cut
  between their members, single long values safely; input that is not of the format is cut like text, without an error.
  `ChunkerOptions.StructuredRecords` (off by default) lets the index pipeline use it for documents of these kinds; with it off, nothing
  changes and existing indexes are not read again. On invented documents with SQLite, the first keyword hit held the whole asked record for
  101 of 101 queries instead of 87 on nested JSON, and 152 of 152 instead of 148 on a CSV table of 5,000 rows (`docs/MEASUREMENTS.md`).
- `IEngineEventSink` is documented as the only outbound seam of the engine, with a guarantee that no event carries content (no text, title,
  key, path, file name, query, prompt, answer, address or exception message): `docs/PACKAGES.md`, "Observing the engine: the event sink".
- New events (`ContextIndex.Engine.Abstractions`): `IndexRunFinished` once per index run after its `StageMeasured` events (run id, state,
  wall time, `RunCounts`, reason code); `ModelLoadMeasured` and `ModelUnloaded` with `ModelKind`, `ModelLoadOutcome` and
  `ModelUnloadReason`. A sink that expects only `StageMeasured` from a run now also receives `IndexRunFinished`.
- `OnnxEmbeddingOptions.Events` and `LlamaCppModelOptions.Events`: one `ModelLoadMeasured` per load of the model (outcome, duration, devices,
  GPU or not, error code) and one `ModelUnloaded` when it leaves the memory (idle, requested, disposed).
- `PdfAnalyzerOptions.Events`: `PdfHelperStarted` and `PdfHelperEnded` (`PdfHelperEnd`: done, idle, crashed, timeout, too much memory or
  output, cancelled, failed, not started; documents read; lifetime) for every PDF helper process.
- `EngineEventContract` and `ContentScanningEventSink` (`ContextIndex.Engine.Testing`): the shape check of every event type (text only in
  the listed properties, `EngineEventContract.TextProperties`) and a sink that looks for marker texts in every event, for a host's own tests.
  The engine's tests run both over whole index runs with their error paths on the in-memory, SQLite and PostgreSQL stores.
- Without a sink nothing changes: every `Events` option stays null by default.
- `ImageAttachmentAnalyzer` (`ContextIndex.Engine.Analyzers.Documents`): the format, width, height and size of PNG, JPEG, GIF, WebP and BMP
  pictures from their headers, without decoding pixels and without text recognition (`Read` gives an `ImageHeaderResult` with an
  `ImageInfo` or an `EngineMessage`: `DocumentDamaged`, `DocumentFormatUnsupported`, `DocumentTooLarge`, `DocumentTooComplex`). New limits
  `DocumentAnalyzerOptions.MaxImageBytes` (64 MiB), `MaxImageHeaderBytes` (4 MiB), `MaxImageDimension` (32,768) and `MaxImagePixels`
  (16,384 x 16,384). A 50 MiB file costs a few kilobytes of reading. `DocumentAnalyzers.Default` is unchanged: pictures are indexed only
  with the new `DocumentAnalyzerOptions.ReadImages`.
- Prompt composition in `ContextIndex.Engine.Chat`, without replacing `ChatOrchestrator`: `ChatOptions.PromptSections`
  (`IPromptSectionProvider`, `FixedPromptSections`, `ChatPromptSection`) adds named sections of the host after the engine's rules in the system
  message; `ChatOptions.ReplyLanguage` sets the language of every answer (`ChatTurnRequest.ReplyLanguage` still overrides it for a turn);
  `ChatOptions.CitationFormatter` (`ChatCitationFormatter`) decides the attributes of a passage in the prompt and, through the new
  `ChatOrchestrator.FormatAnswer`, how the citation marks of an answer are written. With the default options the prompt is byte for byte the
  same as before. Order, budget and limits: `docs/PACKAGES.md`, "Chat".
- Resource budget (`ContextIndex.Engine.Abstractions`, namespace `ContextIndex.Engine.Resources`): the port `IResourceBudget` with limits per
  kind of work (`WorkKind`, `ResourceLimits`: threads, memory, GPU, background), a pause signal, `ResourceBudget` for the host to set and
  `UnlimitedResourceBudget`, the default, with which nothing changes. `IndexPipelineOptions.Budget`, `EngineBuilder.UseResourceBudget` and
  `CollectionEmbedderOptions.Budget`: index runs wait before every source and document while indexing is paused (after committing what they
  read), the embedder before every page, and a memory limit makes batches smaller. `OnnxEmbeddingOptions.Budget`: at most `MaxThreads`
  inferences at once, a memory limit within `MemoryBudgetBytes`, the processor only without the GPU, a lower thread priority for background
  passages, and a pause before every inference of passages; queries are never paused. `docs/proposals/RESOURCE-BUDGET.md`.

Changed:

- The installer no longer deletes files it did not install, a `model.json` of another application, or a model that appeared during a download;
  it fails with `ModelFolderHasOtherFiles` instead.
- Its work folders are now `.engine-staging` and `.engine-downloads`. `.staging` and `.downloads` can belong to other applications, whose
  paused downloads it removed. Partial downloads of an earlier preview are not continued; delete those folders by hand if nothing else uses them.

## 0.1.0-preview.2 (2026-12-22)

New public API, no change of existing signatures, stored data or schema versions. No index rebuild is required.

- `IgnoreMatcher` (`ContextIndex.Engine.Files`) is public: the matcher of `.gitignore` patterns that the file connector uses, with its
  semantics documented (last pattern wins, a negation does not bring back a path below an ignored folder, invalid patterns reported by line).
- `PromptText.Neutralize` (`ContextIndex.Engine.Chat`) is public: the neutralisation the engine applies to every untrusted text of a prompt.
- `SemanticVersion` (`ContextIndex.Engine.Abstractions`): strict SemVer 2.0.0 parsing and precedence with the pre-release order of the
  specification; build metadata takes no part in order and equality.
- `ChatModelRequest.TopP`, `TopK`, `MinP`, `RepeatPenalty` and `Thinking`, and `ChatModelInfo.SupportsReasoning`. `LlamaCppChatModel` passes
  them to llama.cpp and refuses values it cannot honour (out of range; top-p, top-k or min-p with a temperature of 0; `Thinking = true` on a
  model that cannot reason) with `ArgumentException`. Without them a generation is set up exactly as before.
- `DocumentSection.Level` and `DocumentSection.Lines`: the depth of a section and the lines of its passages, including its subsections.
  `IndexStoreBase.CollectSections` builds them for stores; the SQLite, PostgreSQL and in-memory stores use it.
- `IndexEngine.ReadLinesAsync` reads lines a..b of an indexed document from its source (`SourceLines`, with `Truncated` and
  `EndOfDocument`); a large document is read only up to the last asked line. At most 10,000 lines and 1,048,576 characters per read.
- `PdfAnalyzerOptions.MaxDocumentsPerHelper` (default 1: a new helper process for every document, as before) and
  `PdfAnalyzerOptions.MaxHelperLifetime` (5 minutes): a PDF helper process may read several documents one after the other, which saves the
  start of a process and of the reader for every file (200 files of 5 pages on 4 cores: 49 s with 2 helpers before, 3.6 s with 100 documents
  per helper). A crash, a timeout, too much memory, an answer to another request or unasked output ends the helper and refuses only its
  document. A stream that gives more or fewer bytes than its length is refused with `SourceDocumentChanged`. The protocol between the
  analyzer and its helper changed; the helper and the analyzer are always the same assembly.
- `ContextIndex.Engine.Testing`: the required store contract has a new test,
  `RequiredStoreContractTests.Sections_have_their_level_and_the_lines_of_their_passages`. A store of your own that derives the suite must
  report `DocumentSection.Level` and `DocumentSection.Lines`; `IndexStoreBase.CollectSections` builds both from the stored passages.

Fixed:

- A keyword search no longer returns the passage after the one with the word. The engine added the last words (about 200 characters) of the
  previous passage to the search text of every passage, so a hit could be cited with the wrong page or slide. Title, headings and path are
  still searched. The index format is unchanged. Documents that are already indexed keep their old search text until they change or
  `IndexEngine.RebuildAsync` rebuilds the collection, which reuses the stored vectors.

## 0.1.0-preview.1 (2026-12-21)

First preview.

- `ContextIndex.Engine.Abstractions`: document model, index-store contract with capability reporting, source connectors, run journal,
  events, stable error codes.
- `ContextIndex.Engine`: `EngineBuilder` and `IndexEngine`, source synchronisation, text decoding and chunking, file-system connector,
  in-memory vector ranking, hybrid search, search over several stores, journaled runs that can be resumed.
- `IndexBuilder` builds an index in one call. `IndexEngine.RebuildAsync` builds a new version of a collection while the old one is searched,
  checks it and swaps them in one step; `ResolvePassageAsync` finds stored passages again.
- `ContextIndex.Engine.Analyzers.Code`: analyzers for C#, ten languages with TreeSitter, SQL, Dart, Mermaid and project files.
- `ContextIndex.Engine.Analyzers.Documents`: analyzers for Word, PowerPoint, Excel, HTML and Markdown.
- `ContextIndex.Engine.Analyzers.Pdf`: PDF analyzer that reads every file in a helper process with limits. Arabic, Persian and
  Urdu text is checked with a corpus in eight fonts.
- `ContextIndex.Engine.Store.Sqlite`: the complete reference store, read snapshots, sealed read-only editions, run journal.
- Signed editions (`ContextIndex.Engine.Store.Sqlite`): `SqliteIndexStore.SealSignedAsync` signs an edition with a key of the publisher (ECDSA P-256),
  `EditionVerifier` shows who published it and finds every later change, with a trust list, key rotation and revocation. Unsigned editions work as
  before. `tools/ContextIndex.Engine.EditionTool` does the same on the command line; it is not packed.
- `ContextIndex.Engine.Store.PostgreSql`: the index in a PostgreSQL schema with the same contract, keyword search with word stems per language, vector
  search with pgvector, run journal, write lease for several processes.
- `samples/`: six small console samples (index and search, signed edition, search by meaning, chat with tool approval, scheduled reindex, documents and
  code), each with a README and a smoke test. They are not packed.
- Every package contains an SPDX SBOM and `natives.json`, the list of the native files it brings to an application.
- Public API: every package lists its API in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`; the build fails on any difference,
  `scripts/check-public-api.py` guards the files and the analyzer rules, and package validation compares the next stable release with this
  one. Rules for breaking changes: `docs/API-COMPATIBILITY.md`.
- `docs/LIMITS.md`: every limit for files, web pages, models and index files from others, with its default. New optional settings:
  `CodeAnalyzerOptions.MaxParserTime` (30 seconds) and `HuggingFaceOptions.ListTimeout` (1 minute). Damaged documents, index files, model
  lists, web pages and chat models fail with an engine error code instead of an exception of the library underneath.
- `RebuildAsync` with vectors in the SQLite store: the vector of an unchanged passage is found through the index on the text hash. Before, the time
  grew with the square of the number of passages. The file format did not change.
- `FileSystemConnector` opens only regular files. On Linux and macOS a named pipe in a folder no longer stops a run.
- Ruby files with a heredoc name of more than 255 characters are refused with `DocumentTooComplex` (limit `HeredocName`) before TreeSitter
  reads them. On Linux and macOS such a name ended the host process: the Ruby grammar of TreeSitter.DotNet 1.3.0 keeps the length of the
  name in one byte and fails a C assertion (SIGABRT). The check takes every `<<` of the file in linear time, also in strings and comments.
- Python and Ruby files whose scanner state does not fit into the 1,024 bytes that TreeSitter keeps for it are refused with
  `DocumentTooComplex` (limit `ScannerState`). The scanners of TreeSitter.DotNet 1.3.0 can write 1,025 bytes: Python for a string inside
  511 levels of indentation, Ruby for open strings and heredocs that fill the buffer up to 1,021 bytes (for example five heredocs opened at
  once with names of about 200 characters). On Linux and macOS the runtime then ended the host process (SIGABRT); on Windows the extra byte
  overwrote a pointer of the parser. Every grammar with an external scanner is now used through a copy of its language whose scanner saves
  into a larger buffer first; a grammar whose language layout is not known is not used.
- PDF files are refused the same way on every system. The helper reads on a thread with a stack of 1.5 MiB; before, it read on the main
  thread, which has 8 MiB on Linux and macOS, and a page tree of 50,000 levels that ended the helper on Windows was read there. A page tree
  of more than 1,024 levels is now refused with `DocumentTooComplex` (limit `PageTreeDepth`) before the helper reads a page.
- PDF pages that draw form XObjects more than 100 levels inside each other are refused with `DocumentTooComplex` (limit `FormDepth`) before
  the page is read. PdfPig 0.1.16 draws a form inside a form with recursion and leaves out only a form that draws itself by its own name, so
  20,000 nested forms, or two forms that draw each other, ended the stack of the helper (`DocumentReaderCrashed`). The helper now runs the
  `Do` operators of the page first, with the same resources, and counts the levels.
- `SqliteIndexStore` on macOS: an open while another connection wrote the file failed at once with `StoreFailure` ("being used by another
  process"). .NET takes a shared `flock` on every file it opens, and on macOS (and on Linux on NFS) that is the same lock as the exclusive
  `fcntl` lock of the SQLite writer. The read of the edition seal now waits for the writer, at most 30 seconds, as SQLite does.
- A search, a search over several stores and `ResolvePassageAsync` during rebuilds could answer with nothing (or `Missing`) and report
  the index as current. A search runs again when the version it used was replaced and deleted under it, but it gave up after three
  attempts and then returned what it had read from the deleted version. When three rebuilds finished during one search (a busy computer),
  it found no passages. It now runs again as often as the version is replaced meanwhile; each further attempt follows a swap, so there
  are never more attempts than swaps.
- `scripts/test-linux.sh` builds and tests the engine on Linux in a container; results in `docs/CROSS-PLATFORM.md`. It tests only the projects
  in `tests/` with `IsTestProject` (`--list` shows them) and skips helper applications.
- `docs/PLATFORMS.md`: operating systems and processors of every package. On Intel Macs `ContextIndex.Engine.Embeddings.Onnx` has no native
  ONNX Runtime.
- `ContextIndex.Engine.Models`: model catalog with pinned checksums, installer for downloads and local folders, Hugging Face client.
- `ContextIndex.Engine.Embeddings.Onnx`: local embeddings with ONNX Runtime. `EngineBuilder.UseEmbeddings` embeds new
  passages (title, headings and text) after every synchronisation, and `VectorSpaceGuard` keeps the vectors of different models apart.
  Without the native package it reports `EmbeddingRuntimeMissing`, also on Windows 11, which has an older `onnxruntime.dll` of its own.
- A security review before the first publication: limits and linear time for hostile folders, `.gitignore` files, Office files and source
  code, no control tokens or hidden text from passages and web pages in a prompt, a schema check for sealed editions.
- `ContextIndex.Engine.Chat`: answers over the index with citations, prompts within a token budget, streaming, conversations, tools that run
  only after the host approved the call, one measurement per turn. The model comes from the host (`IChatModel`).
- `ContextIndex.Engine.Chat.LlamaCpp`: local GGUF models through llama.cpp, loaded on demand and unloaded when idle. The application adds the
  native backend package. Models with the `<tool_call>` format (Qwen 2.5, Qwen 3, Granite 4.0) can ask for tools; a grammar keeps their calls to
  the offered names and argument types. The check of the GGUF header asks the file system for the length of the file once instead of once per
  token, so that a model on a slow file system opens about 20 times faster (Qwen 2.5 0.5B from a Windows drive mounted into WSL: 2.3 s instead
  of 47 s).
- `ContextIndex.Engine.Scheduling`: runs after file changes, periodic rescans, priorities and limits, pausing on conditions of the host, retries,
  continuing after a crash.
- `ContextIndex.Engine.WebSearch`: web search with a SearXNG instance of the host and a page fetcher that reaches only public addresses, with
  limits for time, size, redirects, content types and requests per host. Foreign text has the type `UntrustedText` (Abstractions).
- `ContextIndex.Engine.Hosting`: the engine and the scheduler in a .NET generic host, stopping within a time limit, settings from the
  configuration, health status, search by meaning with a registered `IEmbeddingProvider`.
- `ContextIndex.Engine.Starter`: a meta-package for beginners. It has no code, only dependencies, so that `dotnet add package
  ContextIndex.Engine.Starter` gives a working "index my files and search them" setup: the engine, the SQLite store, the analyzers for
  documents, code and PDF files, and hosting. Embeddings, chat, models, web search, the PostgreSQL store and the test kit are not part of
  it; its README says how to add each. Packages can have a package-specific icon (`docs/brand/icons/<package id>.png`).
- `ContextIndex.Engine.Testing`: contract tests for your own stores and run journals, an in-memory store, test fakes, a virtual clock.
- Documentation for a first-time user: `docs/GETTING-STARTED.md` (index a folder and search it in five steps), one table of all 16 packages at
  the top of `docs/PACKAGES.md`, and in every package README what it needs from the application and which packages go with it.
  `scripts/check-doc-snippets.py` compiles the C# blocks of these documents, `scripts/run-samples.py` builds and runs the samples and checks
  their output against their READMEs, and `tools/doc-coverage` counts public API without an XML summary.
