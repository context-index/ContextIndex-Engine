<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Public building blocks of Embeddings.Onnx

Status: proposal. Nothing on this page is implemented. The code was read at commit `197a817` (0.1.0-preview.3).

`ContextIndex.Engine.Embeddings.Onnx` offers one whole provider, `OnnxEmbeddingProvider`. An application with an embedding runtime of its
own (a "consumer" on this page) cannot use a part of it: the tokenizers, the pooling, the session of one device and the check of a device
against stored vectors are internal, and what the provider does with a deviating or a lost device is fixed. This page proposes public
building blocks below the provider, and extension points in it.

## Goals

1. Public: the tokenizer loader, the pooling, a session for one device, and the device check with policies.
2. Extension points for what differs per application: adapter identity, a lost GPU, tuning per device, the graph file of a device, the
   record of the model files.
3. Additions only. An application written for preview.3 compiles and behaves as before without a change.
4. `OnnxEmbeddingProvider` uses the same building blocks, so there is one implementation of each.

## Non-goals

- A second id format for GPUs, or knowledge of the format of any application.
- An automatic choice of the device, a cache of measurements, the moment to measure, notifications: these are decisions of the application.
- New execution providers in the package (CoreML, WebGPU, NPU). `IExecutionProviderModule` stays the way to add one.
- A rewriter for ONNX graphs (question 4), a migration of stored vectors, a change of the index format.
- One runtime for chat and embeddings ([inventory](RUNTIME-RESIDENCY-INVENTORY.md)).

## Hard constraints

| | Constraint | How the design keeps it | Test |
|---|---|---|---|
| C1 | The index format does not change. Space ids, dimensions and vectors that a consumer has stored stay valid, and the same text gives the same vector | no slice touches a store; `VectorSpace.Id` stays the same text; tokenizers, pooling and normalisation keep their results | `ReferenceVectorTests`, `Existing_spaces_keep_their_ids` (slice 1) |
| C2 | The consumer chooses the native ONNX Runtime, for example a build without telemetry. The package forces no other one and adds no telemetry | the only package reference stays `Microsoft.ML.OnnxRuntime.Managed`, 1.24.4 or newer; no native file; every new path to a session goes through the existing telemetry switch and library check | `ClosureTests` (exists), `OnnxTelemetryTests` (exists), extended to the new entry points (slice 3) |
| C3 | GPU ids that a consumer has stored, in a format of its own, keep working | a mapping hook: the consumer picks the adapter, the engine never reads the id | `A_host_id_leads_to_the_adapter_the_host_picks` (slice 4) |
| C4 | Downloads of models stay with the consumer and its network rules | the package has no download code and gets none; all new inputs are local files | `The_assembly_references_no_network_library` (slice 1) |

C2 was checked for this page: `ContextIndex.Engine.Embeddings.Onnx.csproj` references `Abstractions` and `Microsoft.ML.OnnxRuntime.Managed`
only.

## What exists today

| Internal type | What it does |
|---|---|
| `IEmbeddingTokenizer` | `PadId` and `Encode(text, maxTokens)`: ids with the special tokens, cut at the end |
| `EmbeddingTokenizer` | `Load(path)` reads a `tokenizer.json` and picks the implementation; `SupportedModelTypes` |
| `BpeTokenizer`, `UnigramTokenizer`, `WordPieceTokenizer` | the implementations: byte-level BPE and SentencePiece BPE, SentencePiece Unigram, WordPiece |
| `PoolingMath` | `Pool` (mean, first token, last token), `Finish` (cut, then L2; null for a vector without a direction), `Cosine`. No check of the arguments |
| `ModelSession` | one model on one device: checks the inputs, picks the output for the pooling, pads, runs, pools, normalises. `Dispose` does not wait for a running inference |
| `LoadedModel`, `PooledDevice` | the free slots of the devices. All slots of a device share one session |
| `OnnxEmbeddingProvider` (private parts) | opens sessions (all graph optimisations, then only the basic ones), runs five probe texts, compares devices, forms batches |
| `MemoryGate` | lets inferences start within the estimated memory budget |
| `DxgiAdapters`, `GpuIdentity`, `DetectedGpu` | the adapters of Windows in DirectML's order, and how `GpuAdapter.Id` is made |
| `OnnxTelemetry`, `OnnxNativeLibrary` | telemetry off before every session; refuses a native library that is too old |
| `ModelFolderUse` | the locks and open files of a shared models folder |

The limits of the device check are constants: 0.99 against the stored vectors, 0.999 between devices, 0.99999 alone against in a batch.
`MemoryGate`, `LoadedModel`, `GpuIdentity` and `ModelFolderUse` stay internal: no need for them was named that the types below do not meet.

## 1. Tokenizers

The two types become public and move to the namespace of the package. The three implementations stay internal.

```csharp
namespace ContextIndex.Engine.Embeddings.Onnx;

public interface IEmbeddingTokenizer
{
    int PadId { get; }
    int[] Encode(string text, int maxTokens);
}

public static class EmbeddingTokenizer
{
    public static IReadOnlySet<string> SupportedModelTypes { get; }     // model.type of tokenizer.json
    public static IEmbeddingTokenizer Load(string tokenizerJsonPath);
}
```

- `Load` throws `EmbeddingException` with `EmbeddingModelInvalid` (reason `tokenizer`) for a missing, damaged or unsupported file. The
  mapping moves there from the provider, which reports the same code as today.
- `Encode` throws `InvalidDataException` or `ArgumentException` for a text it cannot encode, as the internal type does.
- The number of tokens is the length of the result.
- An application may implement the interface. A member added later gets a default body.
- The ids a tokenizer returns are promised behaviour from now on. A correction that changes them for a valid file is announced under "Index
  rebuild required".

## 2. Pooling

```csharp
public static class VectorPooling
{
    // states: [rows, paddedLength, dimensions], real tokens first
    public static float[] Pool(EmbeddingPooling pooling, ReadOnlySpan<float> states, int row, int paddedLength, int tokens, int dimensions);

    // Keeps the first `dimensions` values, then normalises. Null: all zero, or a value that is not finite.
    public static float[]? Finish(ReadOnlySpan<float> vector, int dimensions, EmbeddingNormalization normalization);

    public static double CosineSimilarity(ReadOnlySpan<float> first, ReadOnlySpan<float> second);
}
```

A facade over `PoolingMath`: it checks the arguments (sizes, overflow, `EmbeddingPooling.Model` in `Pool`), and `Finish` copies where the
internal one writes into its argument. The provider keeps calling the internal methods.

`EmbeddingPooling` gets no "automatic" member. The pooling is part of `VectorSpace.Id`, so the id must name what was really done. An
application that chooses by the outputs of the model decides first and then names `Model` or `Mean`.

## 3. One session per device

```csharp
public sealed class OnnxEmbeddingSession : IDisposable
{
    public static Task<OnnxEmbeddingSession> OpenAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, IExecutionProviderModule device, IEmbeddingTokenizer tokenizer,
        CancellationToken cancellationToken = default);

    public OnnxEmbeddingModel Model { get; }
    public string DeviceId { get; }

    // One inference. The host chooses the batch and the padded length. Null: a vector that cannot be used.
    public float[]?[] Run(IReadOnlyList<int[]> texts, int paddedLength, CancellationToken cancellationToken = default);

    // The vectors an IProbeVectorStore keeps; null when one of them cannot be used.
    public IReadOnlyList<ReadOnlyMemory<float>>? ComputeProbes(CancellationToken cancellationToken = default);

    public void Dispose();
}

public static class EmbeddingProbes
{
    public static string KeyFor(VectorSpace space);                     // the value of OnnxEmbeddingProvider.ProbeKey
    public static double Compare(IReadOnlyList<ReadOnlyMemory<float>> stored, IReadOnlyList<ReadOnlyMemory<float>> current);
}

public static class OnnxRuntimeSetup
{
    public static void Prepare();                                       // before a host creates an InferenceSession of its own
}

public interface IExecutionProviderModule                               // existing; new member with a default body
{
    bool AllowsConcurrentRuns => true;
}
```

- **Opening** checks what the provider checks: both files exist, both are in `ModelFolderLease.CheckedFiles` when that is known. The caller
  holds the lease until `OpenAsync` returns. Errors are `EmbeddingException` with the codes of the provider. Cancelling uses
  `SessionOptions.SetLoadCancellationFlag`, which the lowest supported version 1.24.4 has.
- **Running** checks the arguments. A failed inference is an `EmbeddingException` with `EmbeddingTextFailed` and the cause as its inner
  exception. Batches, memory and priority belong to the caller. Prefixes too: `Run` gets token ids.
- **Threads.** `Run` may be called from several threads. `Dispose` returns at once, later calls throw `ObjectDisposedException`, and the
  native session is freed when the last inference ends. Today only the provider guarantees that; a public type has to do it itself.
- **DirectML allows one `Run` at a time per session**
  ([documentation](https://onnxruntime.ai/docs/execution-providers/DirectML-ExecutionProvider.html)). The module of DirectML therefore
  returns false for `AllowsConcurrentRuns`, and a session on such a device lets inferences wait for each other. An application that
  wants more opens several sessions.
- **The provider breaks this rule today** when `BatchesPerDevice` is above 1 on DirectML: its slots share one session. Slice 3 gives every slot
  its own session where `AllowsConcurrentRuns` is false. The default (1) is not affected. No failure was observed; this follows from the
  code and the documentation (question 3).
- `Prepare` switches the telemetry off and checks the native library, as the package does for its own sessions. ONNX Runtime can switch
  events on again, so it is called before every session.

## 4. GPUs without a second id format

```csharp
public static class ExecutionProviders
{
    // hostId: any name of the application. pick: asked at every load, with the adapters that are there now. Null: the card is missing.
    public static IExecutionProviderModule DirectMlAdapter(string hostId, Func<IReadOnlyList<GpuAdapter>, GpuAdapter?> pick);
}

public sealed record GpuAdapter                                          // existing; in Abstractions
{
    public long? AdapterLuid { get; init; }                             // Windows; valid until the next start: never store it
    public long SharedMemoryBytes { get; init; }                        // 0: not known
}
```

- An application that stores ids in its own format computes them from the values of the adapter (`VendorId`, `DeviceId`, `SubsystemId`,
  `PciAddress`, `Name`) and returns the match. The engine never parses `hostId`. It appears as `directml:<hostId>` in statuses, speeds
  and hardware profiles, so measurements stay under the id the application knows.
- Null, or an adapter that is no longer in the list, gives `GpuAdapterMissing` and the next device is tried. An exception of `pick` makes
  the device `Failed`.
- `AdapterLuid` finds the same card in the list of another Windows API or of another runtime in the same process.
- `GpuAdapter.Id` and how it is made do not change. No new member goes into its hash. The new members take part in the equality of the record:
  compare cards by `Id`.
- The place of an adapter in DirectML's order stays hidden. It can mean another card a moment later.

## 5. The device check with policies

Today a device whose stored probe vectors differ (cosine below 0.99) is refused. That stays the default.

```csharp
namespace ContextIndex.Engine.Embeddings;                                // Abstractions, next to IProbeVectorStore

public enum DeviceVectorDecision
{
    Refuse,             // not used; the value of an unset variable
    Use,                // the vectors fit
    QueriesOnly,        // computes queries; passages are rejected
    UseAndMark,         // computes everything; the results say so
}

public enum DeviceVectorReference { Stored, LostDevice }

public sealed record DeviceVectorComparison(string DeviceId, string SpaceId, double MinCosine, DeviceVectorReference Reference);

public interface IDeviceVectorPolicy
{
    ValueTask<DeviceVectorDecision> DecideAsync(DeviceVectorComparison comparison, CancellationToken cancellationToken = default);
}

public static class DeviceVectorPolicies
{
    public static IDeviceVectorPolicy Default { get; }                  // RefuseBelow(0.99)
    public static IDeviceVectorPolicy RefuseBelow(double minCosine);
    public static IDeviceVectorPolicy QueriesOnlyBelow(double minCosine);
    public static IDeviceVectorPolicy UseAndMarkBelow(double minCosine);
}

public sealed record OnnxEmbeddingOptions                                // existing; in Embeddings.Onnx
{
    public IDeviceVectorPolicy DeviceVectors { get; init; } = DeviceVectorPolicies.Default;
}

public sealed record EmbeddingDeviceStatus                               // existing
{
    public double? StoredCosine { get; init; }
    public DeviceVectorDecision? Decision { get; init; }                // null: nothing to compare with
}

public sealed record EmbeddingResult                                     // existing
{
    public string? DeviceId { get; init; }                              // null: not known
    public bool Deviates { get; init; }                                 // computed under UseAndMark
}
```

- The policy is asked for every device that is compared with stored vectors, also when they are equal, so the threshold belongs to the
  policy alone. An application implements the interface to read the setting of an administrator, or to decide per model.
- **Order.** A device that fits always wins over one that deviates, whatever its place in `Devices`. A `QueriesOnly` or `UseAndMark` device is
  used only when no device fits: the first of them, alone, also with `EmbeddingDeviceUse.All`. It is closed while the others are tried and
  opened again, so two models are not in memory for it.
- **`QueriesOnly`**: a call for passages throws `EmbeddingDeviceMismatch`, as a refused load does today. `CollectionEmbedder` ends and the
  passages stay pending. Searching goes on.
- **`UseAndMark`**: the engine does not store the mark. The application records which passages have `Deviates` and embeds them again later.
- A cosine that is not a number counts as below every threshold. A policy that throws counts as `Refuse`.
- A deviating device never writes probe vectors. The limits 0.999 (between devices) and 0.99999 (batches) stay constants.
- **Another vector space for another device** is not a decision of the policy, because the `Space` of a provider never changes. The
  application takes `Refuse`, and creates a second provider for a model with another `SpaceVariant` (section 9).
- **An index that has vectors but no probe vectors**: the first load stores those of the device at hand, also when another device made the index.
  This is so today. With slice 3 an application avoids it: it opens a session on the device that made the index, and saves
  `ComputeProbes()` under `EmbeddingProbes.KeyFor(space)` first.

## 6. Changing the devices, and a lost GPU

```csharp
public sealed class OnnxEmbeddingProvider                                // existing
{
    public void ChangeDevices(IReadOnlyList<IExecutionProviderModule> devices);
}

public enum EmbeddingDeviceLoss
{
    FailTexts,          // today: each text gets an error
    UseNextDevice,
}

public sealed record OnnxEmbeddingOptions
{
    public EmbeddingDeviceLoss DeviceLoss { get; init; } = EmbeddingDeviceLoss.FailTexts;
}

public enum EmbeddingDeviceState { Active, Failed, Inconsistent, Lost }  // Lost is new, at the end
public enum ModelUnloadReason { Idle, Requested, Disposed, DeviceLost }  // DeviceLost is new, at the end
// EngineMessageCodes.EmbeddingDeviceLost is new: a device was lost and no other one could take over.
```

**`ChangeDevices`** replaces `OnnxEmbeddingOptions.Devices` for the next call. Running calls finish on the old sessions. This is what
`IResourceBudget.AllowGpu` already does inside the provider, opened to the application: a changed setting or a measurement needs no new
provider. A load that is still running for the old devices is discarded.

**Recognising a loss.** ONNX Runtime reports a removed device, a reset driver and an unsuitable text with the same exception type, without a
public error code (checked for 1.24.4 and 1.32.0). Reading its messages would depend on the provider and the version. Instead, when a text
fails alone on a device other than the processor, the provider runs its shortest probe text there. If that fails too, the device is lost;
if it works, the text is the problem.

**With `UseNextDevice`:**

1. The device becomes `Lost`. Vectors that are finished are kept.
2. The model is loaded on the remaining devices of the list. Nothing is added: without the processor in the list there is no fallback to it.
3. The replacement passes the device check, against the stored vectors or, without them, against the probe vectors of the lost device, which
   the provider keeps from the load (`DeviceVectorReference.LostDevice`).
4. The unfinished texts of the call run there. If the check refuses the replacement for passages they get `EmbeddingDeviceMismatch`; if no
   device is left, `EmbeddingDeviceLost`. Both stay pending in an index.
5. The lost device is not tried again until the application calls `ChangeDevices` or `Unload`. An idle unload does not bring it back, so a
   faulty driver is not started again and again without anyone asking.

A call that hangs in a driver is not recognised: ONNX Runtime does not return from it. A text that is too large for the memory of the GPU
while the probe works fails alone, as today.

## 7. Tuning per device

The engine measures and accepts values. It does not decide.

```csharp
public sealed record EmbeddingDeviceTuning
{
    public int? MaxBatchTokens { get; init; }                           // null: the value of OnnxEmbeddingOptions
    public int? ParallelBatches { get; init; }                          // null: BatchesPerDevice, or Parallelism without batches
}

public interface IExecutionProviderModule
{
    EmbeddingDeviceTuning? Tuning => null;
}

public static class ExecutionProviders
{
    public static IExecutionProviderModule WithTuning(IExecutionProviderModule device, EmbeddingDeviceTuning tuning);
}

public sealed record EmbeddingDeviceMeasurement(string DeviceId, int Texts, long Tokens, TimeSpan Duration)
{
    public double TextsPerSecond { get; }
}

public sealed class OnnxEmbeddingSession
{
    // One warm-up batch, then whole passes over the texts until `atLeast` is reached. Cancelling throws.
    public EmbeddingDeviceMeasurement Measure(
        IReadOnlyList<int[]> texts, EmbeddingDeviceTuning tuning, TimeSpan atLeast, CancellationToken cancellationToken = default);
}
```

A calibration of an application is then: open a session per candidate, `Measure` with different values, compare, keep the result in a store of
its own, and call `ChangeDevices` with `WithTuning(...)`. When to measure, with which texts, and what counts as faster stays outside. An
integrated GPU gets small batches in the same way.

Where `AllowsConcurrentRuns` is false, `ParallelBatches` is a number of sessions, each with its own copy of the weights in the memory
of the GPU. `MemoryBudgetBytes` counts working memory only, as today. `WithTuning` changes neither `DeviceId` nor `Configure`.

## 8. A graph file per device

Some devices need another form of the same graph, for example because they have no kernel for an operator and would copy the values to the
processor and back in every layer.

```csharp
public interface IModelGraphSource
{
    // Null: the ModelFile of the definition.
    ValueTask<ModelGraphLease?> OpenGraphAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, string deviceId, CancellationToken cancellationToken = default);
}

public sealed class ModelGraphLease(string path, IDisposable? hold = null) : IDisposable
{
    public string Path { get; }
    public void Dispose();
}
```

`OnnxEmbeddingOptions.Graphs` and a new overload of `OnnxEmbeddingSession.OpenAsync` take it.

- It is asked once per device and load, while the folder is held. The lease is disposed when the session exists. An exception makes the
  device `Failed`, and the next one is tried.
- **Safety.** The checksums of the folder do not cover a derived file. The source guarantees its content: made or compared by the
  application just now, and held until the lease is disposed. It must not return a file merely because it lies in a shared folder.
- A graph with weights in a second file must lie where its relative paths lead to them.
- **The function must be the same.** The graph is not part of the vector space. The device check compares the result, when there is something to
  compare with. A graph that computes other vectors needs another `Revision` or `SpaceVariant`.

## 9. Vector space and model files

```csharp
public sealed record OnnxEmbeddingModel                                  // existing
{
    public string? SpaceVariant { get; init; }                          // letters, digits, '.', '-', '_'; at most 64
}

public sealed record ModelFileRecord(string Path, string Sha256, long SizeBytes);

public interface IModelFileRecords
{
    // Null: this application has no record of the model.
    ValueTask<IReadOnlyList<ModelFileRecord>?> ReadAsync(string modelId, string folder, CancellationToken cancellationToken = default);
}

public sealed class FolderModelSource                                    // existing; new constructor
{
    public FolderModelSource(string root, IModelFileRecords records);
}
```

**Rules for `VectorSpace.Id`**

1. The text of the id never changes for a definition that exists today. `SpaceVariant = null` gives exactly the id of preview.3; a value is
   added to the end of the input format (`t512-1a2b3c4d-<variant>`).
2. In the space: model, revision, length, pooling, normalisation, passage prefix, token limit, text format, variant.
3. Not in the space: device, tuning, graph file, version of ONNX Runtime, query prefix. The device check covers the first four.
4. The building blocks do not need a space. An application with keys of its own keeps them and stores the vectors of `OnnxEmbeddingSession`
   under them. The engine never rewrites or parses a stored key.
5. `CollectionEmbedder` stores under `VectorSpace.Id`. An application that moves to an engine store maps its keys once, when it moves the
   vectors (question 5).

**Records.** `FolderModelSource` reads the record of the engine's installer (`model.json`). With `IModelFileRecords`, the record of another
installer gets the same treatment: sizes and checksums compared before every load, files held, the lock of the shared folder. A null
falls back to `model.json`. Paths are checked as today: no `..`, no absolute path. An unsafe path or a checksum that is no SHA-256 is
`EmbeddingModelInvalid`, never "no record". `ModelFileRecord` says nothing about where a file came from, and nothing is downloaded.

## What does not change for the existing provider

These tests exist and stay green **unchanged** in every slice. A slice that has to edit one of them is not additive.

| Behaviour | Tests |
|---|---|
| vectors, order, prefixes, cutting, batches against single texts | `OnnxEmbeddingProviderTests`: `Vectors_are_the_normalised_mean_…`, `Padded_batches_give_…`, `A_device_whose_vectors_depend_on_the_batch_…`, `The_prefix_belongs_…`, `Long_texts_are_cut_…`, `The_model_can_pool_itself` |
| errors per text, fallback at load, codes | `Only_the_text_that_fails_gets_an_error`, `The_next_device_takes_over_…`, `Several_devices_work_together_…`, `A_first_device_is_enough_by_default`, `Missing_and_damaged_files_have_their_own_codes` |
| loading once, idle, dispose during calls, cancel | `The_model_is_loaded_once_…`, `An_idle_model_leaves_…`, `Unloading_and_disposing_during_calls_…`, `Cancelling_stops_the_call_…` |
| the 0.99 check | `SemanticSearchTests`: `A_device_that_does_not_fit_…`, `A_small_difference_…`, `A_read_only_store_…`, `Damaged_probe_vectors_…` |
| space ids, built-in models | `The_space_changes_with_everything_that_changes_vectors`, `The_built_in_models_are_valid_…` |
| tokenizers, hostile files | `TokenizerTests`, `OnnxRobustnessTests` |
| ids of adapters | `GpuAdapterTests`, above all `The_way_an_id_is_made_never_changes` |
| budget, events, telemetry, packages | `ResourceBudgetTests`, `OnnxEventTests`, `OnnxTelemetryTests`, `ClosureTests`, `BareAppTests` |

New tests in slice 1, before any code moves:

- **`ReferenceVectorTests`**: a tiny model with **four tokenizer files** (WordPiece, byte-level BPE, SentencePiece BPE, Unigram). For each: texts in
  several scripts, special tokens in the text, a cut text and an empty one, with each pooling. The expected token ids and vectors are
  data files, written once by the code these tokenizers were imported from (`ContextIndex@07c5a1165`, [PROVENANCE](../PROVENANCE.md)), not
  by the engine. Ids are compared exactly, vectors within 1e-6 per value, because the order of a sum depends on the processor.
- The other half runs at the consumer, the only place that has both: the same files through its own code and the engine in one process, there bit
  for bit. The data files are plain JSON and ONNX so that it can take them over. **Until this has run, equality with the consumer's own code
  is an expectation, not a result.**
- `Existing_spaces_keep_their_ids`: the `Space.Id` and `ProbeKey` of every built-in model as literal texts.
- `The_default_check_refuses_below_0_99_only`: pinned just below, at and just above the limit.
- `The_assembly_references_no_network_library`: no `System.Net.*` in the references of the compiled assembly.

Differences to the imported code that exist already and stay: a pattern of a tokenizer stops after 5 seconds, a damaged character table is refused,
and a vector without a direction is null instead of zeros. The provider also cuts a text at 256 characters per allowed token before it
encodes it; `EmbeddingTokenizer` does not.

What an existing application can notice without changing anything: the JSON of a hardware profile gets the new fields, and `ToString()` and
the equality of the extended records include the new members.

## Packages

| Package | Gets |
|---|---|
| `ContextIndex.Engine.Abstractions` (net10.0 and net11.0) | the policy types, `EmbeddingResult.DeviceId` and `Deviates`, `EmbeddingDeviceStatus.StoredCosine` and `Decision`, `EmbeddingDeviceState.Lost`, `ModelUnloadReason.DeviceLost`, `GpuAdapter.AdapterLuid` and `SharedMemoryBytes`, the code `EmbeddingDeviceLost` |
| `ContextIndex.Engine.Embeddings.Onnx` | everything else |
| `ContextIndex.Engine.Chat.LlamaCpp` | no new API; its adapters carry the two new values where DXGI knows them, because it compiles the same file |

No new package, no new dependency, no native file. `Microsoft.ML.OnnxRuntime.Managed` stays at 1.24.4 or newer.

## Tests: where they run

| Where | What |
|---|---|
| any machine without a GPU, and CI on every platform | everything with the tiny model. Devices are stand-ins: a module on the processor with another graph (deviates), one whose session fails after n inferences (lost), one that forbids concurrent runs and records overlaps; made-up adapter lists for section 4 |
| the full suite on a second machine | after every slice, also against the managed versions 1.24.4 and 1.32.0 |
| Windows with a discrete GPU, by hand | DirectML: vectors against the processor for one real model per tokenizer kind; several sessions; `Measure`; an id in a host format after the order of the adapters was swapped; a lost device (driver restart or disabled adapter during a call) |
| Windows with an integrated and a discrete GPU | `AdapterLuid` and `SharedMemoryBytes` against the system; small batches on the integrated one |
| not covered | CUDA, AMD, a real CoreML module; to be said in the release notes |

New stand-in cases per section: dispose during a run; `Run` after dispose; no overlap on a device that forbids it; each decision with one
and with two devices; the order "fits before deviates"; a policy that throws; a loss in the first, a middle and the last batch, with two calls
at once; a loss without another device; no second try after an idle unload; `ChangeDevices` during a load and during a call; a graph source that
throws; records with an unsafe path.

## Documentation and translations

- `docs/PACKAGES.md`: "Search by meaning" (building blocks, policies, lost GPU), "Choosing a graphics adapter" (ids of the application), the table of
  packages and the sizes. README of the package: a section "Below the provider" with one compiled example.
- `docs/PROVENANCE.md`: the origin of the reference data. `CHANGELOG.md`: one entry per slice; "No index rebuild is required".
- The engine is documented in English and does not translate messages. One new code (`EmbeddingDeviceLost`) gets an English default text; every
  application that shows engine messages translates it by its code. Enum values and decisions have no text in the engine.

## Order of implementation

Each slice is one pull request that can be merged alone. Lines are rough estimates of code plus tests.

| Slice | Content | Needs | Lines | New API lines | Risk |
|---|---|---|---|---|---|
| 1 | reference data for four tokenizer kinds, pinned ids and limits, no-network test; no product code | | 50 + 500 | 0 | low |
| 2 | tokenizers and pooling public (1, 2) | 1 | 150 + 200 | about 10 | low |
| 3 | `OnnxEmbeddingSession`, probes, `Prepare`, `AllowsConcurrentRuns`, one session per slot on DirectML (3) | 2 | 450 + 450 | about 15 | medium: lifetime of native sessions |
| 4 | `DirectMlAdapter(hostId, pick)`, `AdapterLuid`, `SharedMemoryBytes` (4) | | 100 + 150 | 5 | low |
| 5 | policies, `SpaceVariant`, `DeviceId` and `Deviates` of a result (5, 9) | 1 | 350 + 450 | about 45 | medium: the load loop is rebuilt around the default |
| 6 | `ChangeDevices`, lost GPU (6) | 5 | 400 + 500 | about 10 | high: concurrency; needs a real GPU |
| 7 | tuning and measuring (7) | 3, 6 | 250 + 250 | about 40 | low |
| 8 | graph file per device (8) | 3 | 150 + 200 | about 8 | medium: files outside the checksums |
| 9 | records of another installer (9) | | 120 + 200 | about 20 | low |

Slices 1, 4 and 9 can start at once and in parallel; 2 and 5 follow 1. The order by use to a consumer is 1, 2, 3, 4, 5, 6, 8, 7, 9. After slice 4 a
consumer can already put its own provider on top of the building blocks; 5 to 9 are for one that wants to use the engine's provider. A preview
after slice 4 would bring the four-tokenizer comparison at the consumer forward, before the larger slices.

## Entries for `PublicAPI.Unshipped.txt`

Every new member is additive and goes into `PublicAPI.Unshipped.txt` of its package; `PublicAPI.Shipped.txt` stays empty until 0.1.0. No line is
removed or changed. The list has the declared members; for records the code fix of the analyzer adds the generated ones (`Equals`,
`GetHashCode`, `ToString`, operators, `<Clone>$`, `Deconstruct`, `init`). `Onnx` stands for `ContextIndex.Engine.Embeddings.Onnx`.

| Package | Member | Slice |
|---|---|---|
| Onnx | `IEmbeddingTokenizer`, `.PadId.get -> int`, `.Encode(string! text, int maxTokens) -> int[]!` | 2 |
| Onnx | `EmbeddingTokenizer`, `static .SupportedModelTypes.get -> IReadOnlySet<string!>!`, `static .Load(string! tokenizerJsonPath) -> IEmbeddingTokenizer!` | 2 |
| Onnx | `VectorPooling`, `static .Pool(…) -> float[]!`, `static .Finish(…) -> float[]?`, `static .CosineSimilarity(…) -> double` | 2 |
| Onnx | `OnnxEmbeddingSession`, `static .OpenAsync(…) -> Task<OnnxEmbeddingSession!>!`, `.Model.get`, `.DeviceId.get -> string!`, `.Run(…) -> float[]?[]!`, `.ComputeProbes(…) -> IReadOnlyList<ReadOnlyMemory<float>>?`, `.Dispose() -> void` | 3 |
| Onnx | `EmbeddingProbes`, `static .KeyFor(VectorSpace! space) -> string!`, `static .Compare(…) -> double` | 3 |
| Onnx | `OnnxRuntimeSetup`, `static .Prepare() -> void` | 3 |
| Onnx | `IExecutionProviderModule.AllowsConcurrentRuns.get -> bool` | 3 |
| Onnx | `static ExecutionProviders.DirectMlAdapter(string! hostId, Func<IReadOnlyList<GpuAdapter!>!, GpuAdapter?>! pick) -> IExecutionProviderModule!` | 4 |
| Abstractions | `GpuAdapter.AdapterLuid.get -> long?`, `GpuAdapter.SharedMemoryBytes.get -> long` | 4 |
| Abstractions | `DeviceVectorDecision` (`Refuse = 0`, `Use = 1`, `QueriesOnly = 2`, `UseAndMark = 3`), `DeviceVectorReference` (`Stored = 0`, `LostDevice = 1`), `DeviceVectorComparison` | 5 |
| Abstractions | `IDeviceVectorPolicy`, `.DecideAsync(…) -> ValueTask<DeviceVectorDecision>` | 5 |
| Abstractions | `DeviceVectorPolicies`, `static .Default.get`, `static .RefuseBelow(double)`, `static .QueriesOnlyBelow(double)`, `static .UseAndMarkBelow(double)`, each `-> IDeviceVectorPolicy!` | 5 |
| Abstractions | `EmbeddingDeviceStatus.StoredCosine.get -> double?`, `.Decision.get -> DeviceVectorDecision?`, `EmbeddingResult.DeviceId.get -> string?`, `.Deviates.get -> bool` | 5 |
| Onnx | `OnnxEmbeddingOptions.DeviceVectors.get -> IDeviceVectorPolicy!`, `OnnxEmbeddingModel.SpaceVariant.get -> string?` | 5 |
| Onnx | `OnnxEmbeddingProvider.ChangeDevices(IReadOnlyList<IExecutionProviderModule!>! devices) -> void`, `EmbeddingDeviceLoss` (`FailTexts = 0`, `UseNextDevice = 1`), `OnnxEmbeddingOptions.DeviceLoss.get` | 6 |
| Abstractions | `EmbeddingDeviceState.Lost = 3`, `ModelUnloadReason.DeviceLost = 3`, `const EngineMessageCodes.EmbeddingDeviceLost = "EmbeddingDeviceLost" -> string!` | 6 |
| Onnx | `EmbeddingDeviceTuning`, `.MaxBatchTokens.get -> int?`, `.ParallelBatches.get -> int?`, `IExecutionProviderModule.Tuning.get -> EmbeddingDeviceTuning?`, `static ExecutionProviders.WithTuning(…) -> IExecutionProviderModule!` | 7 |
| Onnx | `EmbeddingDeviceMeasurement`, `.TextsPerSecond.get -> double`, `OnnxEmbeddingSession.Measure(…) -> EmbeddingDeviceMeasurement!` | 7 |
| Onnx | `IModelGraphSource`, `.OpenGraphAsync(…) -> ValueTask<ModelGraphLease?>`, `ModelGraphLease`, `.Path.get -> string!`, `.Dispose() -> void`, `OnnxEmbeddingOptions.Graphs.get -> IModelGraphSource?`, second `static OnnxEmbeddingSession.OpenAsync(…)` | 8 |
| Onnx | `ModelFileRecord`, `IModelFileRecords`, `.ReadAsync(…) -> ValueTask<IReadOnlyList<ModelFileRecord!>?>`, `FolderModelSource.FolderModelSource(string! root, IModelFileRecords! records) -> void` | 9 |

## Options that were considered

| | Shape | Why not |
|---|---|---|
| B | make the internal types public as they are | `ModelSession` is not safe to dispose during a run, `PoolingMath` checks nothing, and every internal detail becomes a promise |
| C | only more options on the provider | does not help an application that keeps its own provider; tokens cannot be counted without loading a model |
| D | a new package for the building blocks | a second package with the same dependency; the provider would need it anyway |
| E | recognise a lost GPU by the message of ONNX Runtime | differs per execution provider and version |
| F | a second id in `GpuAdapter`, or an id format chosen by an option | the engine would have to know formats of applications |

## Open questions

1. **A preview between the slices?** (a) one preview when all slices are merged; (b) a preview after slice 4, a second one at the end.
   Recommendation: (b). The comparison at the consumer can show a difference before slices 5 to 9 are built.
2. **The default for a lost GPU?** (a) `FailTexts` as today; (b) `UseNextDevice`, which changes what an application with a list of devices sees.
   Recommendation: (a) now, and (b) as an announced change before 0.1.0 when it has been tried on real hardware.
3. **`BatchesPerDevice` above 1 on DirectML?** (a) one session per slot: correct, more GPU memory; (b) one session, inferences wait: correct, no
   gain. Recommendation: (a), listed as a fix in the changelog.
4. **Should the engine also bring a graph rewriter for DirectML?** ContextIndex has one for an activation operator without a DirectML kernel.
   (a) only the extension point; (b) import it as slice 10, off by default. Recommendation: (a) for this preview, and (b) after a
   measurement with the built-in models.
5. **A `VectorSpace` with an id given by the application**, so that `CollectionEmbedder` could continue under keys it has stored? (a) no:
   the keys are mapped once when the vectors move to an engine store; (b) yes. Recommendation: (a). A free id can name two
   different settings alike, which is what `VectorSpace` prevents.
6. **All slices in this preview?** (a) all nine; (b) slices 1 to 6 and 8, with 7 and 9 as the first to move out when time is short.
   Recommendation: (a) as the plan and (b) as the order of what may slip: an application can keep its own measuring, and can implement
   `IEmbeddingModelSource` for its own record.
