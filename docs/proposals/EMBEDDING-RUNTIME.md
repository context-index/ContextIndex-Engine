<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Embedding runtime: pools, NPU, WebGPU, calibration, any model

Status: open questions decided on 2026-12-23. Slices R1 to R12 and R3b (the scheduler that learns) are implemented; the rest of this page is a proposal.

Some things differ from the text below:

- R1: `EmbeddingDeviceMeasurement` was published in 0.1.0-preview.4 before it moved to `Abstractions`, so it keeps its namespace
  `ContextIndex.Engine.Embeddings.Onnx` and the old package forwards it.
- R2: what it adds is listed under [The dispatcher](#the-dispatcher).
- R3b: what the implementation decided is listed under [The scheduler that learns](#the-scheduler-that-learns).
- R4 adds `OnnxProviderLibraries.CheckTelemetry`, `EmbeddingLibraryTelemetry` and the event `EmbeddingLibraryChecked`, because some libraries have
  telemetry that no switch reaches.
- R5 compares the shapes of a device with each other at each load, because the short probe texts reach only the shortest one.
- R6: what the implementation decided is listed under [Preparing a model](#preparing-a-model).
- R7: what the implementation decided is listed under [WebGPU](#5-webgpu).
- R8: ONNX Runtime prefers a `DirectML.dll` beside its own library to one that is loaded, so `DirectMlLibrary.Load` refuses another path then.
- R9: what the implementation decided is listed under [Calibration](#7-calibration).
- R10: a speed estimate is also null for a device of another computer and for a model of unknown size, and a measurement of the same model with another
  number of threads corrects it like those of other models. Reference speeds and `SpeedConfidence.Reference` came later
  ([decisions](../DESIGN-DECISIONS.md)).
- R11: the model reader reports a missing `Normalize` module as `Assumed`, also reports steps of a tokenizer that the engine leaves out, allows 8 MB
  for `tokenizer_config.json` (that of Gemma has more than 1 MB), blocks `EPContext` operators, and does not check that weight files exist, so that it
  can read a graph before they are downloaded.

The code was read at commit `1444f58` (after 0.1.0-preview.3) and, for the slices that are being added, at `1b173dd` of `maintainer/onnx-integration`
(pull request #43).

[Public building blocks of Embeddings.Onnx](EMBEDDINGS-ONNX-PUBLIC-API.md) (called "the ONNX proposal" here) opens the parts of one device:
tokenizer, pooling, session, device check, tuning, graph file. This page builds on them. It covers what an application still has to write
itself today: many devices working on one index run, NPUs, WebGPU, the right DirectML library, the choice of the fastest device, the
expected time, and models nobody has described yet.

## Goals

1. **Device pool.** A whole index run is spread over the processor, GPUs and NPUs. The scheduler is a contract; an application can replace
   it.
2. **NPU and WebGPU** through provider libraries the application supplies.
3. **DirectML library.** The engine says which one is in use and whether it is good enough, and loads another one from a path.
4. **Calibration and speed estimates**: measure which device is faster, remember it, and say how long a run will take.
5. **Any embedding model** in ONNX form, as published on Hugging Face, from its own files.
6. Additions only. An application that uses none of this behaves as before.

## Non-goals

- Splitting one model across devices. Each device has the whole model.
- One runtime for chat and embeddings ([inventory](RUNTIME-RESIDENCY-INVENTORY.md)). The pool leaves room for it but does not need it.
- Downloading provider libraries, DirectML or models inside the core or `Embeddings.Onnx`.
- Settings pages, stored choices, licences, notifications: these belong to the application.
- Conversion of models to ONNX, quantisation, execution of code from a model repository.

## Hard constraints

| | Constraint | How the design keeps it | Test |
|---|---|---|---|
| C1 | Index format and stored vectors do not change | no slice touches a store or the text of an existing `VectorSpace.Id`; every device of a pool passes the existing device check | `Existing_spaces_keep_their_ids`, `ReferenceVectorTests` (slice 1 of the ONNX proposal), `A_pool_stores_the_same_passages_as_one_device` (R3) |
| C2 | No forced ONNX Runtime package, no telemetry | the only package reference stays `Microsoft.ML.OnnxRuntime.Managed` 1.24.4 or newer; WebGPU, NPU and DirectML libraries come in as paths. Telemetry is switched off before a provider library is registered | `ClosureTests` (exists), `Telemetry_is_off_before_a_library_is_registered` (R4) |
| C3 | The application chooses the ids of its devices | `OnnxProviderTarget.DeviceId` is a name of the application, as in `DirectMlAdapter(hostId, pick)`. The engine never parses it | `A_host_id_names_a_provider_device` (R4) |
| C4 | No download code | every new input is a local file or a stream. Only `ContextIndex.Engine.Models`, which is there for downloads, gets network calls (R12) | `The_assembly_references_no_network_library` (slice 1 of the ONNX proposal) |

**C2 needs care with provider libraries.** The Windows x64 library of `Microsoft.ML.OnnxRuntime.EP.WebGpu` 0.6.0 contains telemetry code of
its own, separate from ONNX Runtime (its strings name a telemetry log manager and `ORT_DISABLE_TELEMETRY`). Whether that switch is enough in
every build was not tested. R4 has to find out per library, and the documentation has to say what remains, as `OnnxTelemetry` does today for
the DirectML build.

## What exists today, and the gap

| Need | Today | Missing |
|---|---|---|
| Several devices | `EmbeddingDeviceUse.All`: within one `EmbedAsync` call, free slots take the next batch from one list | a run is many calls. `CollectionEmbedder` waits for the end of each page (`PreferredBatchSize`, at most 256 texts, sized from the processor), so a fast GPU waits for the slowest device at every page. No scheduler, no smaller batches for a slow device |
| Loss of a device | slice 6: the provider goes on with the next device | in a pool, the batch must go to another device while the others keep working |
| Speed per device | `SpeedSample` has the ids of all devices joined with `+` | the speed of each device in a pool |
| Kind of a device | none. Every device but `cpu` counts as a GPU for `ResourceLimits.AllowGpu` | processor, GPU and NPU must be told apart |
| Other providers | `IExecutionProviderModule.Configure` can do anything, but the application must know the plug-in API of ONNX Runtime | registering a library once per process, listing its devices, picking one |
| NPU | none. Sessions have a dynamic shape, padded in steps of 16 tokens | fixed shapes, compilation in advance, a cache, protection against a compiler that ends the process |
| WebGPU | none | a module, the adapter, graphs that are built in memory |
| DirectML library | the first `DirectML.dll` the loader finds | which one, which version, is it enough, load another one |
| Calibration | slice 7: `OnnxEmbeddingSession.Measure` for one device | comparing devices fairly despite noise, and keeping the result |
| Time estimate | `ISpeedSampleStore` for what was measured | a value for a model or device that has not run yet, and how far to trust it |
| Models | seven definitions in `OnnxEmbeddingModels`; an application can write an `OnnxEmbeddingModel` by hand | reading the definition from the files of the model, and saying why a model cannot work |

Used as they are: slices 1 to 9 of the ONNX proposal. Slices 1, 2, 4, 5 and 9 are in pull request #43; 3, 6, 7 and 8 follow. Nothing here
changes them.

## 1. Kinds of devices

```csharp
namespace ContextIndex.Engine.Embeddings;                                // Abstractions

public enum EmbeddingDeviceKind { Unknown, Cpu, Gpu, Npu, Remote }

public sealed record EmbeddingDeviceInfo(EmbeddingDeviceKind Kind)
{
    public string? Name { get; init; }                                  // for people, never compared
    public int? VendorId { get; init; }                                 // PCI
    public bool SharesSystemMemory { get; init; }                       // integrated GPU, NPU
    public long? MemoryBytes { get; init; }                             // null: not known
}

namespace ContextIndex.Engine.Embeddings.Onnx;

public interface IExecutionProviderModule                                // existing; new member with a default body
{
    EmbeddingDeviceInfo Info => new(EmbeddingDeviceKind.Unknown);
}

namespace ContextIndex.Engine.Resources;

public sealed record ResourceLimits                                      // existing
{
    public bool? AllowNpu { get; init; }                                // null: the value of AllowGpu, as today
}
```

A module without `Info` keeps today's rule: `cpu` is the processor, everything else counts as a GPU.

## 2. The pool

Three parts: a **source** that can open devices, an **executor** per device, and a **dispatcher** that feeds them. Only the first two know
ONNX Runtime, so another provider (a server, a remote GPU) can take part.

```csharp
namespace ContextIndex.Engine.Embeddings;                                // Abstractions

public interface IEmbeddingExecutor                                      // one device with the model
{
    string DeviceId { get; }
    EmbeddingDeviceInfo Info { get; }
    int MaxConcurrentBatches { get; }                                   // may change; 0: takes no work now
    ValueTask<IReadOnlyList<EmbeddingResult>> EmbedPassagesAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default);
}

public interface IEmbeddingPool : IAsyncDisposable
{
    IReadOnlyList<IEmbeddingExecutor> Executors { get; }                // those that work now
    IReadOnlyList<EmbeddingDeviceStatus> Devices { get; }               // all that were tried, with the reason
    ValueTask<bool> WaitForChangeAsync(CancellationToken cancellationToken = default);   // false: the list is final
}

public interface IEmbeddingPoolSource                                    // OnnxEmbeddingProvider implements it
{
    ValueTask<IReadOnlyList<EmbeddingPoolDevice>> ListPoolDevicesAsync(CancellationToken cancellationToken = default);
    ValueTask<IEmbeddingPool> OpenPoolAsync(IReadOnlyList<EmbeddingPoolDeviceUse> devices, CancellationToken cancellationToken = default);
}

public sealed record EmbeddingPoolDevice(string DeviceId, EmbeddingDeviceInfo Info)
{
    public EngineMessage? Problem { get; init; }                        // null: the model can run there as far as is known
    public double? PassagesPerSecond { get; init; }                     // measured; null: never
}

public sealed record EmbeddingPoolDeviceUse(string DeviceId)
{
    public int? ParallelBatches { get; init; }                          // null: EmbeddingDeviceTuning (slice 7), else the options
}
```

**Opening.** `OpenPoolAsync` returns when the first device works. The others join while the run is on its way, because a compiled NPU model
or a large GPU model can take many seconds. A device that fails or does not fit appears in `Devices` with its `EmbeddingDeviceStatus`, and
the pool goes on without it.

**The vectors stay comparable.** Every device passes the check of the provider with the same code and limits: the policy of slice 5 against
the stored probe vectors, and cosine 0.999 between the devices. A device with `QueriesOnly` or `UseAndMark` never works beside one that
fits. Which device computes a passage depends on timing, so two runs can store vectors that differ within these limits. That is already so
with `EmbeddingDeviceUse.All`; a run without a pool is not affected.

**Queries.** They go to the provider as before, not into the pool. When the pool uses the device the provider is loaded on, both share the
session, so the weights are there once.

**After the run.** Disposing the pool gives the sessions back to the provider, which keeps them for the next run until `UnloadAfter`,
`Unload` or other devices. A pool that lost a device is not kept.

**Resource budget.** The dispatcher asks `WaitAsync(WorkKind.Embedding)` before each batch. When a limit forbids the GPU or the NPU during a
run, its executor finishes the current batch and closes; it opens again when it is allowed. If nothing else is left, the processor works, as
today. `MemoryBudgetBytes` covers all devices of the pool together and, as today, not the weights: **each device holds its own copy of the
model**, and the documentation has to say so.

### The scheduler

```csharp
public interface IEmbeddingScheduler
{
    // Once per run. Null, or no device: the run works without a pool.
    ValueTask<EmbeddingPoolPlan?> PlanAsync(EmbeddingPoolRequest request, CancellationToken cancellationToken = default);

    // For each batch, when at least one device is free. Must return at once.
    EmbeddingRoute Route(EmbeddingRouteRequest request) => EmbeddingRoute.Automatic;

    // After each batch, for schedulers that learn.
    void Completed(EmbeddingBatchCompletion completion) { }
}

public sealed record EmbeddingPoolRequest(string ModelId, long PendingPassages, IReadOnlyList<EmbeddingPoolDevice> Devices);

public sealed record EmbeddingPoolPlan(IReadOnlyList<EmbeddingPoolDeviceUse> Devices)
{
    public int? BatchTexts { get; init; }                               // null: chosen by the dispatcher; at most 1,000
    public IReadOnlyDictionary<string, int> MaxBatchTexts { get; init; }    // smaller batches for a slow device, by id
    public bool RepeatLastBatches { get; init; }
}

public readonly record struct EmbeddingRoute
{
    public static EmbeddingRoute Automatic { get; }                     // the free device with the fewest batches
    public static EmbeddingRoute Hold { get; }                          // wait for a busy device
    public static EmbeddingRoute To(string deviceId);
}

public sealed record EmbeddingRouteRequest(int Texts, long Characters, IReadOnlyList<EmbeddingExecutorLoad> Devices)
{
    public long? RemainingPassages { get; init; }
    public int Holds { get; init; }                                     // how often this batch was held
}

public sealed record EmbeddingExecutorLoad(string DeviceId, EmbeddingDeviceKind Kind, int Running, int MaxConcurrentBatches)
{
    public double? PassagesPerSecond { get; init; }                     // in this run; null: no batch finished yet
}

public sealed record EmbeddingBatchCompletion(string DeviceId, int Texts, long Tokens, TimeSpan Duration, EngineMessage? Error);

public static class EmbeddingSchedulers
{
    public static IEmbeddingScheduler AllDevices { get; }               // every usable device; a free one takes the next batch
    public static IEmbeddingScheduler Only(params string[] deviceIds);  // the same with a selection
    public static IEmbeddingScheduler FastDevices(double minShare = 0.3);   // without devices that are much slower than the fastest one (R3b)
}
```

- **A scheduler cannot damage an index.** It names devices; the pool still checks them. An unknown id, a device that is not free, or an
  exception of `Route` or `Completed` counts as `Automatic`. An exception of `PlanAsync` means no pool. Each is reported once per run
  (`EmbeddingSchedulerFailed`). There is no time limit: the scheduler is code of the application, which adds a limit when it runs foreign
  code.
- **`Hold`** ends after 2 seconds, or at once when no device is busy. Then `Automatic` applies.
- **`RepeatLastBatches`**: when nothing waits any more, a free device computes a batch that a slower one is still working on. The first
  result is kept, the other attempt is cancelled. Without it one slow batch can hold up the end of a run.

### The dispatcher

```csharp
namespace ContextIndex.Engine.Embeddings;                                // package ContextIndex.Engine

public sealed record EmbeddingWork(long Id, string Text);
public sealed record EmbeddedWork(long Id, EmbeddingResult Result);

public sealed class EmbeddingDispatcher
{
    public EmbeddingDispatcher(IEmbeddingPool pool, IEmbeddingScheduler scheduler, EmbeddingPoolPlan plan, EmbeddingDispatcherOptions? options = null);

    // Each work item comes back exactly once, in batches, in the order in which they finish.
    public IAsyncEnumerable<IReadOnlyList<EmbeddedWork>> RunAsync(IAsyncEnumerable<EmbeddingWork> work, CancellationToken cancellationToken = default);
}

public sealed record EmbeddingDispatcherOptions
{
    public int MaxWaitingBatches { get; init; } = 4;
    public IResourceBudget Budget { get; init; } = UnlimitedResourceBudget.Instance;
    public IEngineEventSink? Events { get; init; }
}

public sealed record CollectionEmbedderOptions                           // existing
{
    public IEmbeddingScheduler? Scheduler { get; init; }                // null: one call after the other, as today
}

public sealed record CollectionEmbeddingResult                           // existing
{
    public IReadOnlyList<EmbeddingDeviceWork> Devices { get; init; } = [];
}

public sealed record EmbeddingDeviceWork(string DeviceId, long Passages, long Tokens, TimeSpan Busy, EmbeddingDeviceState State);
```

- An application with its own index loop uses the dispatcher directly. `CollectionEmbedder` uses it when a scheduler is set and the provider
  is an `IEmbeddingPoolSource`; `EngineBuilder` passes a scheduler on.
- **The store sees one caller.** Reading pages and writing vectors stay on one flow, so no store needs to change. Unfinished passages have
  no vector and stay pending. That is the resume mechanism of today: a cancelled run keeps every batch that was written.
- **Memory** is bounded: `MaxWaitingBatches` plus the running ones. Reading stops when the store is slower than the devices.
- **A lost device** (`EmbeddingDeviceLost`, slice 6) leaves the pool and its batch goes to another device. When none is left, the run ends
  with that error and what was written stays. The recognition is that of slice 6: the shortest probe text fails too.
- **A text that fails** gets its error and is not tried on another device, as today.

What the implementation (R2) decided where this page left it open:

- An executor reports the loss of its device by throwing `EmbeddingException`; it is the executor that runs the short test text. Any other exception
  makes the device `Failed` for the run, with the same consequence. A device that failed in a run does not come back into it, also when the pool opens it
  again, so a run cannot fail for ever.
- `WaitForChangeAsync` also reports a changed `MaxConcurrentBatches`. After false, a run without a working device ends. So a pool returns false as
  soon as no closed device can come back by itself.
- `EmbeddingDispatcherOptions.TimeProvider` is new, for the 2 seconds of `Hold` and for tests. `EmbeddingRoute` has `DeviceId` and `IsHold` to read it.
- `BatchTexts` is 32 without a value. A batch that is not full starts when the source needs longer than 100 milliseconds, so a source that waits for
  results cannot stop a run.
- `MaxThreads` of the resource budget limits the running batches of all devices together. The pool applies the other limits.
- A batch is repeated only by a device that has finished one in this run: at once when the other device is slower, otherwise when it takes longer than
  the free device would.
- `EmbeddingSchedulerIssue` has an `EmbeddingSchedulerProblem`; the value `PlanFailed` is for the caller of `PlanAsync` (R3).
- The run waits for a cancelled attempt before it ends, so the pool can be disposed afterwards.

What the implementation (R3) decided where this page left it open:

- The devices are opened one after the other in the order of the plan, not at the same time: two loads at once need twice the memory for a moment, and
  the first device is the reference for the others.
- The provider and its pools share the sessions of a device, with a count of users; the last user frees it. A session that runs one inference at a time does
  so for all users together. After a run the devices stay for the next one, as long as the provider would keep its model.
- A lost device leaves the pool in any case and frees its session at once. `DeviceLoss` only decides whether the next load tries it again.
- A device that deviates works in a pool only alone and with `UseAndMark`. `QueriesOnly` is a refusal there, because a pool computes passages only.
- When the budget forbids all devices of the plan, the processor stands in, also when the plan does not name it. The dispatcher gives a device
  outside the plan work only while none of the plan is there.
- `MaxThreads` limits the inferences of all devices of the pool together, not only the batches.
- The speed of a device is measured over the time in which it had work. A paused run, a lost device and fewer than 8 passages give no sample.
- A plan without `BatchTexts` gets the `PreferredBatchSize` of the provider. With the 32 of the dispatcher a fast GPU had half its speed.
- An exception while the pool is opened ends the run like a failed load. Only a failed `PlanAsync` means a run without a pool.
- `IndexBuilder` has no scheduler: this page names only `EngineBuilder`.

### The scheduler that learns

`EmbeddingSchedulers.FastDevices` (R3b) is answer (b) of question 1. What the implementation decided:

- **The limit is a share of the speed of the fastest device, 0.3 by default.** In the measurements of R3 the pairs that gained nothing had a share of 0.13 and
  0.11, and the pair that gained had 0.8. Nothing between them was measured, so the value is a choice, and an application can change it.
- **The rule against noise is that of R9**: the medians of at least 3 batches, a lead of 5 % over the limit, and all batches agree when the lead is narrow.
  The speed is counted in tokens, because passages have different lengths.
- A stored speed is one number without its rounds. It leaves a device out only when the device misses the limit by a fifth more.
- The first batch of a device does not count, and the first ones have at most 32 texts. They are compared only with batches of that size.
- A device that is left out gets a whole batch after 19 times the duration of one. When that batch is fast enough, the older ones are forgotten, and at least 2 more
  decide. A run of 10 minutes or more by the stored speeds opens all devices.
- At the end a device gets no batch when the faster ones finish everything else before it would be done.
- **The dispatcher knows this scheduler.** Two things need more than the contract gives: a hold of more than 2 seconds, which has to last as long as a batch of
  the fast device, and small batches only at the beginning. Both are internal. The measurements belong to one run, so several runs can share the object.
- Not covered: devices of similar speed that slow each other down. Only runs with and without a device would show that.

## 3. Provider libraries

ONNX Runtime 1.24.4 and newer can load further providers from a library of their own
([documentation](https://onnxruntime.ai/docs/execution-providers/plugin-ep-libraries/usage.html)). WebGPU and the NPU providers of the
vendors come this way.

```csharp
public static class OnnxProviderLibraries                                // Embeddings.Onnx
{
    public static void Register(string name, string libraryPath);       // once per process; the same name and path again: nothing happens
    public static IReadOnlyList<OnnxProviderDevice> Devices();
}

public sealed record OnnxProviderDevice(string ProviderName, EmbeddingDeviceKind Kind, int VendorId, int HardwareId)
{
    public string? Name { get; init; }
    public long? AdapterLuid { get; init; }                             // as in GpuAdapter: never store it
    public IReadOnlyDictionary<string, string> Metadata { get; init; }
}

public sealed record OnnxProviderTarget(string DeviceId, string ProviderName)     // data only, so a helper process can use it
{
    public EmbeddingDeviceKind Kind { get; init; }
    public string? LibraryPath { get; init; }                           // null: the provider is built into ONNX Runtime (CoreML)
    public int? VendorId { get; init; }
    public int? HardwareId { get; init; }
    public IReadOnlyDictionary<string, string> ProviderOptions { get; init; }
    public IReadOnlyDictionary<string, string> SessionConfig { get; init; }
    public IReadOnlyList<EmbeddingInputShape>? Shapes { get; init; }    // section 4
    public bool UsesBatches { get; init; }
    public bool AllowsConcurrentRuns { get; init; }                     // default false: the safe value
}

public static class ExecutionProviders                                   // existing
{
    public static IExecutionProviderModule Provider(
        OnnxProviderTarget target, Func<IReadOnlyList<OnnxProviderDevice>, OnnxProviderDevice?>? pick = null);
}
```

- **Only by full path.** A relative path is refused, so nothing is loaded from the working directory. The library runs with all rights of
  the process: the application vouches for it. Another path under a registered name is an error.
- **No guess between two cards.** Without `pick`, exactly one device must match the target. Two equal cards give
  `EmbeddingDeviceUnavailable` (reason `ambiguous`), never the first of them.
- **Never unregistered.** ONNX Runtime requires that no session uses the library any more, which one part of a process cannot know. It stays
  until the process ends.
- Registering loads native code of a vendor and can end the process. The guard of the
  [inventory](RUNTIME-RESIDENCY-INVENTORY.md#4-marker-of-a-gpu-start) (`IGpuStartGuard`) fits around it; it is not part of this proposal.
- Keys and values of the options go to the provider unread. They are never logged: a value can be a path.

## 4. NPU

An NPU runs a graph that was compiled for fixed input shapes. The provider of Qualcomm, for example, refuses dynamic shapes, and its NPU
backend asks for quantised models ([documentation](https://onnxruntime.ai/docs/execution-providers/QNN-ExecutionProvider.html)). Compiling
can take minutes.

```csharp
public sealed record EmbeddingInputShape(int Texts, int Tokens);

public static class EmbeddingInputShapes
{
    // 128, 256 and 512 tokens with 8, 4 and 2 texts, up to the limit of the model. Empty when the limit is above 512.
    public static IReadOnlyList<EmbeddingInputShape> For(int maxInputTokens);
}

public interface IExecutionProviderModule                                // existing
{
    IReadOnlyList<EmbeddingInputShape>? Shapes => null;                 // null: any shape
}
```

**Fixed shapes in `OnnxEmbeddingSession`.** One native session per shape. A text goes to the smallest shape that holds it, padded under the
mask, and empty rows are filled with a copy of the last text whose result is thrown away. `Run` accepts at most the rows of the shape. The
caller sees no difference.

**A text is never cut for a device.** When the largest shape is shorter than `MaxInputTokens`, long passages would get other vectors than on
the other devices. Such a device is refused with `EmbeddingDeviceShapesTooShort`. An application that wants the NPU for such a model
compiles a longer shape, or uses a definition with a lower limit, which is another vector space.

### Preparing a model

```csharp
public static class OnnxModelPreparation
{
    public static Task<ModelPreparation> RunAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, OnnxProviderTarget target, ModelPreparationOptions options,
        IProgress<ModelPreparationProgress>? progress = null, CancellationToken cancellationToken = default);

    // Null: not prepared, or for another model file, library, provider version or shape.
    public static ModelPreparation? Find(OnnxEmbeddingModel model, ModelFolderLease folder, OnnxProviderTarget target, string cacheFolder);
}

public sealed record ModelPreparationOptions(string CacheFolder)
{
    public TimeSpan Timeout { get; init; }                              // for all shapes together; default 60 minutes
    public double MinProviderShare { get; init; } = 0.5;
    public OnnxHelperCommand? Helper { get; init; }                     // null: started like the PDF helper
}

public enum ModelPreparationState { Ready, Unsuitable, Failed }

public sealed record ModelPreparation(ModelPreparationState State, IReadOnlyList<PreparedShape> Shapes, EngineMessage? Problem);

public sealed record PreparedShape(EmbeddingInputShape Shape, TimeSpan CompileTime, TimeSpan RunTime, double MinCosine, double? ProviderShare);
```

- **In a helper process**, because a compiler of a vendor can end its process on a model it does not handle, and needs a lot of memory. The
  helper is the assembly of the package itself (decision 17, as for PDF); a self-contained application calls `OnnxHelper` first in `Main`.
  It gets data, never code of the application: hence the plain record `OnnxProviderTarget`.
- **What it checks per shape**: the cosine of the probe texts against the processor, the time of a full batch, and the share of the
  computing time that was really spent on the NPU (from the profile of ONNX Runtime). A provider can leave most operators to the processor
  without an error; below `MinProviderShare` the result is `Unsuitable`.
- **The cache** belongs to the application and lies outside the models folder. A compiled model is executable content: its checksum is in
  the record and is compared before each load, and the documentation says that only the application may write there. Providers that keep
  their own cache get a folder per key.
- **A prepared model is still checked** at every load with the probe vectors, like any device.
- An NPU that is not prepared gives `EmbeddingDeviceNotPrepared`. The engine never starts a compilation by itself.

**Models that generate text** (with a key/value cache as input) cannot be prepared: the length of the cache is dynamic. The result is
`Unsuitable`.

What the implementation (R6) decided where this page left it open:

- `OnnxProviderTarget.PreparedModelsFolder` is new: the page did not say how a device learns of the cache. Only a device with it gives
  `EmbeddingDeviceNotPrepared`; every other one behaves as before.
- `OnnxProviderTarget.CacheFolderOption` is new, for providers with a cache of their own: the name of the option that takes the folder.
- `ModelPreparationOptions.MinCosine` is new (0.99, the limit of the default policy), because a policy of the application can accept less.
- The model is compiled with the compile API of ONNX Runtime into a file with `EPContext` operators. Without such an operator the result is `Unsuitable`
  (`not-compiled`): the provider would compile in the process of the application at every load.
- The shapes are compared with each other already here, as at every load.
- The cache is found by a hash of the graph, its weight files, the library, the version of ONNX Runtime, the settings and the shapes. `Unsuitable` is kept
  too, `Failed` is not. Each run has a folder of its own, and the record names the one that counts, so a crash or a second process
  leaves a whole result.
- The answer of the helper is a file, not its standard output, because libraries of vendors write there. It counts also when the process crashes after it.
- `EmbeddingPreparationFailed` has reasons for an unsuitable model too.

## 5. WebGPU

```csharp
public static class ExecutionProviders
{
    // libraryPath: from the package Microsoft.ML.OnnxRuntime.EP.WebGpu, which the application adds.
    public static IExecutionProviderModule WebGpu(string libraryPath, WebGpuOptions? options = null);
}

public sealed record WebGpuOptions
{
    public string DeviceId { get; init; } = "webgpu:0";
    public WebGpuPower Power { get; init; } = WebGpuPower.HighPerformance;      // or LowPower
    public Func<IReadOnlyList<OnnxProviderDevice>, OnnxProviderDevice?>? Pick { get; init; }
}

public sealed class ModelGraphLease                                      // slice 8 of the ONNX proposal; new constructor
{
    public ModelGraphLease(ReadOnlyMemory<byte> graph, string weightsFolder, IDisposable? hold = null);
}
```

- **Purpose**: GPUs on Linux without CUDA, and a second way on Windows and macOS. The package names ONNX Runtime 1.24.4 as its minimum, the
  lowest version of the engine too. On Linux it needs the Vulkan loader of the system.
- **Which card?** The provider chooses by power class, not by an id that can be stored. With one GPU, or one integrated and one discrete
  one, the class names the card. Otherwise the module reports `EmbeddingDeviceUnavailable` (`ambiguous`), because measurements and a stored
  choice would belong to another card.
- **`AllowsConcurrentRuns` is false** until a test shows otherwise: the documentation says nothing about it.
- **Graphs in memory.** A graph can need another precision on this provider. The new constructor takes a graph as bytes that points to the
  weights of the original file, so nothing is written into a shared models folder and no weights are copied. ONNX Runtime 1.24.4 has the
  setting for the folder (`session.model_external_initializers_file_folder_path`).

What the implementation (R7) decided where this page left it open:

- A card is also named when it is the only one of its class among more than two. A second card whose class ONNX Runtime does not know makes the choice
  ambiguous.
- `Pick` chooses the card, and its class goes to the provider; `Power` is not read then. It cannot make a difference between two cards of one class.
- The provider has one device per process, and without `adapterIndex` a second session silently gets the card of the first one. The module sets it, so
  such a session fails.
- With ONNX Runtime before 1.31 (except 1.28.3 and 1.30.1) the sessions of a process must not use that device at the same time, and the provider has no
  lock. So all sessions on WebGPU take turns, and the device has one session.
- `ModelGraphLease.Path` of a graph in memory is the folder with the weights.
- The ready-made graph sources (decision R-Q5) are not part of R7: they follow it.

## 6. The DirectML library

ONNX Runtime loads `DirectML.dll` by name. Windows 10 and early versions of Windows 11 have one that is too old. A newer one takes effect
only when it is loaded by its path before the first DirectML session.

```csharp
public static class DirectMlLibrary
{
    public static DirectMlLibraryInfo Current(string? preferredPath = null);         // loads nothing
    public static void Load(string path);
    public static Task<string> ExtractAsync(
        Stream package, string sha512, string targetFolder, CancellationToken cancellationToken = default);
}

public sealed record DirectMlLibraryInfo(DirectMlLibraryState State, string? Path, Version? Version, bool IsLoaded);

public enum DirectMlLibraryState { NotSupported, Missing, TooOld, Usable }           // NotSupported: not Windows
```

- `Load` fails with `EmbeddingDirectMlInUse` when another one is loaded already: the application has to restart. It never replaces a loaded
  library.
- `ExtractAsync` takes the NuGet package `Microsoft.AI.DirectML` that the application has fetched. It compares the checksum first, then
  writes only the library for this processor and the licence text. Names in the package are not used as paths, and sizes are limited.
  **Where the package comes from, and whether the user accepts its licence, is up to the application.**
- The minimum is version 1.14.0. It comes from tests with ONNX Runtime 1.24.4 outside this repository: 1.13.1 and older opened a session and
  then failed at the first inference. R8 repeats this before the number becomes a promise.
- A DirectML device with an old library fails with `EmbeddingDirectMlTooOld` instead of a general error.
- ONNX Runtime calls DirectML "in sustained engineering"
  ([documentation](https://onnxruntime.ai/docs/execution-providers/DirectML-ExecutionProvider.html)). It stays the main way on Windows for
  now; sections 3 and 5 are the ways after it.

## 7. Calibration

Slice 7 measures one device. Comparing two needs more care: the first batches compile shaders, a laptop changes its clock, and other
programs run.

```csharp
public static class EmbeddingCalibrator                                  // package ContextIndex.Engine: works with any executor
{
    public static Task<EmbeddingCalibration> CompareAsync(
        IReadOnlyList<IEmbeddingExecutor> devices, IReadOnlyList<string> texts, EmbeddingCalibrationOptions? options = null,
        CancellationToken cancellationToken = default);
}

public sealed record EmbeddingCalibrationOptions
{
    public int Rounds { get; init; } = 3;
    public double MinLead { get; init; } = 0.05;
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(90);
}

public sealed record EmbeddingCalibration(IReadOnlyList<EmbeddingDeviceMeasurement> Devices, string? Fastest);   // null: no clear winner

public interface IEmbeddingCalibrationStore                              // Abstractions; JsonCalibrationStore in Embeddings.Onnx
{
    ValueTask<EmbeddingCalibration?> ReadAsync(string key, CancellationToken cancellationToken = default);
    ValueTask SaveAsync(string key, EmbeddingCalibration calibration, CancellationToken cancellationToken = default);
}

public static class EmbeddingCalibrationKey
{
    // conditions: what else makes a result invalid, for example the driver version or the tuning.
    public static string For(VectorSpace space, IReadOnlyList<string> deviceIds, IReadOnlyList<string> conditions);
}
```

- Two warm-up rounds per device, then rounds in alternating order, so a slow moment hits all devices. A winner needs a lead of `MinLead` in
  the median of the rounds and in the median of the ratios; a narrow lead also needs all rounds to agree. Otherwise `Fastest` is null and
  the application keeps what it has.
- The devices run one after the other, never at the same time. Whether they are faster **together** shows only in a run:
  `CollectionEmbeddingResult` has the numbers.
- The engine measures when it is asked, and never switches a device by itself. A found winner goes to `ChangeDevices` (slice 6).
- `EmbeddingDeviceMeasurement` moves from the plan of slice 7 to `Abstractions`. This must happen **before** slice 7 is released, otherwise
  it is a break. `JsonCalibrationStore` treats a damaged file as empty, like the other JSON stores.

What the implementation (R9) decided where this page left it open:

- `Rounds` is at least 3 and `MinLead` at least 0.01. When the time limit ends a comparison, the complete rounds count, and fewer than three name no winner.
  The limit includes the warm-up.
- `MinRoundTime` (500 milliseconds) is new: a device repeats the texts until a round has lasted that long. `BatchTexts` (32) is the size of a call, as in
  the dispatcher. A device gets as many calls at the same time as it takes, at most 64.
- A lead is narrow up to four times `MinLead`. Above that, one round in four may disagree, and one in any case.
- `Devices` has the median round of each device; of an even number the slower one of the two in the middle, so it is always a measured value.
- `EmbeddingCalibration` also has `Rounds`, `Failures` and `MeasuredAt`. A device that returns an error for a text counts as failed: by the clock alone it would
  be the fastest one.
- A key is a hash that does not depend on the order of the devices. `JsonCalibrationStore` keeps at most 100 keys.

## 8. Speed estimates

```csharp
public enum EmbeddingPrecision { Unknown, Float32, Float16, Int8, Int4 }

public sealed record EmbeddingModelCost(EmbeddingPrecision Precision)
{
    public long? Parameters { get; init; }
    public long? WeightBytes { get; init; }
}

public enum SpeedConfidence { Rough, Adjusted, Measured }

public sealed record EmbeddingSpeedEstimate(string DeviceId, double PassagesPerSecond, SpeedConfidence Confidence)
{
    public TimeSpan TimeFor(long passages);
}

public static class EmbeddingSpeedEstimator
{
    // Null: nothing is known about this kind of device.
    public static EmbeddingSpeedEstimate? Estimate(
        string modelId, EmbeddingModelCost cost, string deviceId, EmbeddingDeviceInfo device, int threads,
        IReadOnlyList<SpeedMeasurement> measured, Func<string, EmbeddingModelCost?>? costOf = null);
}
```

- **`Measured`**: this model ran on this device with at least 200 passages (on the processor with the same number of threads).
- **`Adjusted`**: other models ran on the device here, and their ratio of measured to expected speed corrects the rough value (limited to
  0.25 to 4).
- **`Rough`**: from size, precision, instruction set, and the vendor and memory of a GPU. The constants come from one reference computer, so
  a rough value can be wrong by a factor. An application must not show it like a measurement; that is why the confidence is part of the
  type.
- An NPU has no rough value: there is no reference for it. The result is null until it was measured.
- Pure functions without a device, a file or a clock. The constants are not a promise and can improve in any version.

## 9. Any model

The engine can run a model when it knows seven things: vector length, pooling, normalisation, two prefixes, token limit and files.
Repositories in the layout of Sentence Transformers say most of them in small JSON files.

```csharp
public static class EmbeddingModelReader                                 // Embeddings.Onnx
{
    // Reads local files. A value in `options` wins over what the files say.
    public static Task<EmbeddingModelReading> ReadAsync(
        string folder, string modelId, string revision, EmbeddingModelReaderOptions? options = null, CancellationToken cancellationToken = default);
}

public sealed record EmbeddingModelReaderOptions
{
    public string ModelFile { get; init; } = "model.onnx";
    public int? Dimensions { get; init; }
    public EmbeddingPooling? Pooling { get; init; }
    public int? MaxInputTokens { get; init; }
    public string? QueryPrefix { get; init; }
    public string? PassagePrefix { get; init; }
    public string? SpaceVariant { get; init; }                          // null: from the name of ModelFile
}

public sealed record EmbeddingModelReading(OnnxEmbeddingModel? Model, IReadOnlyList<EmbeddingModelFinding> Findings);   // null: cannot work

public sealed record EmbeddingModelFinding(EmbeddingModelAspect Aspect, EmbeddingFindingLevel Level, string? Value);

public enum EmbeddingFindingLevel { Read, Assumed, Blocked }

public enum EmbeddingModelAspect
{
    Inputs, Outputs, Operators, WeightFiles, Tokenizer, Pooling, Projection, Dimensions, TokenLimit, Prefixes, Normalization, Precision,
}

public sealed record OnnxEmbeddingModel                                  // existing
{
    public IReadOnlyList<string> WeightFiles { get; init; } = [];       // files next to ModelFile that the graph names
    public string ToJson();
    public static OnnxEmbeddingModel Parse(ReadOnlySpan<byte> utf8Json);
}
```

- **Blocked**: an input the engine does not feed, no usable output, operators outside ONNX and ONNX Runtime, an unsupported tokenizer or
  pooling, and a projection layer after the pooling that the graph does not contain (the vectors would not be those of the model).
- **Assumed**: a value is missing and the usual one is taken (mean pooling, 512 tokens, no prefixes). The model runs, but its results can be
  poor without any error. An application shows these findings before it builds an index.
- **The definition is stored, not read again.** It decides about `VectorSpace.Id`. A later version of the reader may read a file better, and
  that must not turn an index into one of another space. The application keeps `ToJson()` next to the model and uses `Parse`.
- **Two files of one repository** (for example `int8` and `fp16`) have the same revision but other vectors. The reader sets `SpaceVariant`
  (slice 5) to the name of the file without its ending, unless it is `model.onnx`. **An installer that renames the file to `model.onnx`
  hides the difference**: the application then passes the variant itself. Existing definitions do not change.
- **Weight files.** Today the provider requires a checksum for the model file and the tokenizer only. `WeightFiles` get the same rule, and
  the paths inside a graph are checked: plain names in the same folder. For the built-in models the list stays empty and nothing changes.
- **Hostile files.** Everything here comes from strangers. The graph is read as a stream of fields with limits on size, depth and count,
  without loading weights. JSON files are limited to 1 MB. No code of a repository is ever run.
- **Trial.** Whether the model really works is shown by `OnnxEmbeddingSession.OpenAsync` and `ComputeProbes` (slice 3). It should run before
  an application offers the model.

**In `ContextIndex.Engine.Models`**, so that an application can say before a download of gigabytes that a model cannot work:

```csharp
public sealed class HuggingFaceClient                                    // existing
{
    public Task<HuggingFaceRepository> GetRepositoryAsync(string repository, string revision = "main", CancellationToken cancellationToken = default);
    public Task<byte[]> ReadFileAsync(string repository, string revision, string path, int maxBytes, CancellationToken cancellationToken = default);
}

public sealed record HuggingFaceRepository(string Id, string Revision, string? Licence, bool RequiresAccess);
```

Both use the `HttpClient`, the token and the allowed hosts of the application, like the calls that exist. `Revision` is the full commit.
Searching Hugging Face is left out until an application asks for it.

## Behaviour and error codes

New codes in `EngineMessageCodes`, each with an English default text. An existing code keeps its meaning.

| Code | When | What an application does |
|---|---|---|
| `EmbeddingSchedulerFailed` | the scheduler threw or named an unknown device; the run went on | log it |
| `EmbeddingProviderLibraryFailed` | a library cannot be registered, or its name has another path | check path and version |
| `EmbeddingDeviceNotPrepared` | an NPU without a prepared model | offer the preparation |
| `EmbeddingDeviceShapesTooShort` | the shapes are shorter than the token limit | other shapes or another device |
| `EmbeddingPreparationFailed` | the helper crashed, ran out of time or could not start, or the model does not fit (`Reason`) | try again or leave the NPU out |
| `EmbeddingDirectMlTooOld`, `EmbeddingDirectMlInUse` | section 6 | offer a newer library, or a restart |

Messages carry a device id, a code or a number, never a path, a text of the index or a message of a driver.

New events for `IEngineEventSink`: `EmbeddingDeviceMeasured` (one per device and run: passages, tokens, busy time, state) and
`EmbeddingSchedulerIssue`. A pool still publishes one `StageMeasured` for the whole run, whose duration is the time on the clock, not the
sum of the devices.

## Data and format impact

| | Changes? |
|---|---|
| Index format, tables, resume points | no |
| Stored vectors and `VectorSpace.Id` of existing definitions | no. No rebuild is required |
| Vectors of a run with a pool | within the limits of the device check, like `EmbeddingDeviceUse.All` |
| Probe vectors and their key | no |
| `JsonSpeedSampleStore` | same format. A pool records each device by itself, not the joined id |
| New files, all chosen by the application | calibrations (JSON), definitions of models (JSON), compiled NPU models. All can be deleted and made again, except a definition: keep it as long as its index |

## Packages

| Package | Gets |
|---|---|
| `ContextIndex.Engine.Abstractions` (net10.0 and net11.0) | device kinds, contracts of pool and scheduler, `EmbeddingDeviceMeasurement`, `IEmbeddingCalibrationStore`, `AllowNpu`, codes, events |
| `ContextIndex.Engine` | `EmbeddingDispatcher`, `EmbeddingSchedulers`, `EmbeddingCalibrator`, `EmbeddingSpeedEstimator`, the options of `CollectionEmbedder` |
| `ContextIndex.Engine.Embeddings.Onnx` | the pool source, provider libraries, shapes, preparation, WebGPU, DirectML library, model reader |
| `ContextIndex.Engine.Models` | two calls of `HuggingFaceClient` |

No new package and no new dependency. `Embeddings.Onnx` becomes its own helper, like `Analyzers.Pdf`; `check-packages.py` has to know that.

## Tests and fixtures

| Where | What |
|---|---|
| any machine, CI on every platform | pool and scheduler with executors that need no model: a slow one, one that fails after n batches, one that joins late, one that never answers until cancelled; a clock of the test instead of waiting |
| | fixed shapes **on the processor**: a module with `Shapes` over the tiny model gives the vectors of the dynamic session within 1e-5 |
| | preparation with a helper that is replaced: it crashes, hangs, writes a damaged result |
| | reader with small folders made by a script: each pooling, a projection layer, missing files, two weight files, paths with `..`, damaged and endless graphs |
| | estimates and the choice of a winner as tables of numbers |
| CI on Linux with a software Vulkan driver | WebGPU loads, lists devices and computes the tiny model. To be tried in R7; if the provider refuses software adapters, this becomes a test by hand |
| Windows with an integrated and a discrete GPU, by hand | a pool of processor and both GPUs with a real model: same passages as one device, time against the best single device, a driver restart during the run |
| computers with an NPU, by hand | one per vendor that is named as supported: preparation, `ProviderShare`, `MinCosine`, speed |
| Windows 10 or an early Windows 11, by hand | `TooOld`, `Load`, and the minimum version |

Properties that need a test of their own: each passage is stored exactly once, also with a repeated last batch and with a lost device; a
cancelled run continues; a scheduler that throws, holds forever or names nonsense does not stop a run; without a scheduler the calls to
store and provider are those of today, one by one; memory stays bounded with a slow store.

**A pool must be worth it.** R3 is finished only when a measurement in [MEASUREMENTS.md](../MEASUREMENTS.md) shows a run that is faster than
on its best device alone. A weak device can also make a run slower; the documentation says when.

## Order of implementation

`S` numbers are slices of the ONNX proposal. Each slice is one change that can be merged alone. Lines are rough estimates of code plus
tests.

| Slice | Content | Needs | Lines | Risk |
|---|---|---|---|---|
| R1 | kinds of devices, `Info`, `AllowNpu`; `EmbeddingDeviceMeasurement` in `Abstractions` | before S7 is released | 120 + 150 | low |
| R2 | contracts, dispatcher, built-in schedulers, with executors of the tests only | R1 | 700 + 900 | high: concurrency |
| R3 | `OnnxEmbeddingProvider` as pool source, `CollectionEmbedderOptions.Scheduler`, speed per device | R2, S3, S6 | 500 + 600 | high: lifetime of sessions; needs real GPUs |
| R3b | `EmbeddingSchedulers.FastDevices` | R3, R9 | 250 + 600 | medium: noise |
| R4 | provider libraries, `OnnxProviderTarget`, telemetry of libraries | R1, S3 | 300 + 300 | medium: native code of others |
| R5 | fixed shapes in the session | S3 | 250 + 300 | medium |
| R6 | preparation in a helper process, cache | R4, R5 | 600 + 500 | high: processes, vendors, hardware |
| R7 | WebGPU, graphs in memory | R4, S8 | 200 + 200 | medium: choice of the card |
| R8 | DirectML library | | 250 + 250 | low |
| R9 | comparing devices, store for calibrations | R2, S7 | 250 + 300 | medium: noise |
| R10 | speed estimates | R1 | 250 + 250 | low |
| R11 | model reader, stored definition, weight files | S5 | 600 + 700 | medium: hostile files |
| R12 | two calls of `HuggingFaceClient` | | 120 + 200 | low |

R1, R8 and R12 can start at once, R11 when pull request #43 is merged, and R2 and R10 right after R1. None of these waits for S3, S6, S7 or
S8. R2 uses the code `EmbeddingDeviceLost` of S6; whichever of the two comes first adds it. By use to an application: R1, R2, R3 (pool), R8,
R11 and R12 (any model), R9 and R10, then R4, R7, R5, R6. NPU comes last because it needs the most hardware and the most trust in code of
others.

## Entries for `PublicAPI.Unshipped.txt`

All members are additive. Nothing in `PublicAPI.Shipped.txt` changes. Members of records that the analyzer generates are left out. `Onnx`
stands for `ContextIndex.Engine.Embeddings.Onnx`.

| Package | Member | Slice |
|---|---|---|
| Abstractions | `EmbeddingDeviceKind` (`Unknown = 0`, `Cpu = 1`, `Gpu = 2`, `Npu = 3`, `Remote = 4`), `EmbeddingDeviceInfo`, `ResourceLimits.AllowNpu.get -> bool?`, `EmbeddingDeviceMeasurement` | R1 |
| Onnx | `IExecutionProviderModule.Info.get -> EmbeddingDeviceInfo!` | R1 |
| Abstractions | `IEmbeddingExecutor`, `.DeviceId.get -> string!`, `.Info.get`, `.MaxConcurrentBatches.get -> int`, `.EmbedPassagesAsync(…) -> ValueTask<IReadOnlyList<EmbeddingResult!>!>` | R2 |
| Abstractions | `IEmbeddingPool`, `.Executors.get`, `.Devices.get`, `.WaitForChangeAsync(…) -> ValueTask<bool>`; `IEmbeddingPoolSource`, `.ListPoolDevicesAsync(…)`, `.OpenPoolAsync(…) -> ValueTask<IEmbeddingPool!>`; `EmbeddingPoolDevice`, `EmbeddingPoolDeviceUse` | R2 |
| Abstractions | `IEmbeddingScheduler`, `.PlanAsync(…) -> ValueTask<EmbeddingPoolPlan?>`, `.Route(…) -> EmbeddingRoute`, `.Completed(…) -> void`; `EmbeddingPoolRequest`, `EmbeddingPoolPlan`, `EmbeddingRoute`, `EmbeddingRouteRequest`, `EmbeddingExecutorLoad`, `EmbeddingBatchCompletion` | R2 |
| Abstractions | `EmbeddingDeviceMeasured`, `EmbeddingSchedulerIssue`, `EmbeddingSchedulerProblem`, `const EngineMessageCodes.EmbeddingSchedulerFailed` | R2 |
| Engine | `EmbeddingDispatcher`, `.RunAsync(…) -> IAsyncEnumerable<IReadOnlyList<EmbeddedWork!>!>!`, `EmbeddingDispatcherOptions`, `EmbeddingWork`, `EmbeddedWork`, `EmbeddingSchedulers`, `static .AllDevices.get`, `static .Only(…)` | R2 |
| Engine | `CollectionEmbedderOptions.Scheduler.get -> IEmbeddingScheduler?`, `CollectionEmbeddingResult.Devices.get`, `EmbeddingDeviceWork`, `EngineBuilder.UseEmbeddingScheduler(IEmbeddingScheduler! scheduler) -> EngineBuilder!` | R3 |
| Onnx | `OnnxEmbeddingProvider.ListPoolDevicesAsync(…)`, `OnnxEmbeddingProvider.OpenPoolAsync(…)` | R3 |
| Engine | `static EmbeddingSchedulers.FastDevices(double minShare = 0.3) -> IEmbeddingScheduler!` | R3b |
| Onnx | `OnnxProviderLibraries`, `static .Register(string! name, string! libraryPath) -> void`, `static .Devices()`, `OnnxProviderDevice`, `OnnxProviderTarget`, `static ExecutionProviders.Provider(…) -> IExecutionProviderModule!` | R4 |
| Abstractions | `const EngineMessageCodes.EmbeddingProviderLibraryFailed` | R4 |
| Onnx | `EmbeddingInputShape`, `EmbeddingInputShapes`, `static .For(int maxInputTokens)`, `IExecutionProviderModule.Shapes.get`, `OnnxProviderTarget.Shapes.get` | R5 |
| Abstractions | `const EngineMessageCodes.EmbeddingDeviceShapesTooShort` | R5 |
| Onnx | `OnnxModelPreparation`, `static .RunAsync(…)`, `static .Find(…)`, `ModelPreparation`, `ModelPreparationState` (`Ready = 0`, `Unsuitable = 1`, `Failed = 2`), `ModelPreparationOptions`, `ModelPreparationProgress`, `PreparedShape`, `OnnxHelper`, `OnnxHelperCommand`, `OnnxProviderTarget.PreparedModelsFolder.get`, `.CacheFolderOption.get` | R6 |
| Abstractions | `const EngineMessageCodes.EmbeddingDeviceNotPrepared`, `.EmbeddingPreparationFailed` | R6 |
| Onnx | `static ExecutionProviders.WebGpu(…) -> IExecutionProviderModule!`, `WebGpuOptions`, `WebGpuPower` (`HighPerformance = 0`, `LowPower = 1`), second constructor of `ModelGraphLease` | R7 |
| Onnx | `DirectMlLibrary`, `static .Current(…)`, `static .Load(string! path) -> void`, `static .ExtractAsync(…) -> Task<string!>!`, `DirectMlLibraryInfo`, `DirectMlLibraryState` (`NotSupported = 0`, `Missing = 1`, `TooOld = 2`, `Usable = 3`) | R8 |
| Abstractions | `const EngineMessageCodes.EmbeddingDirectMlTooOld`, `.EmbeddingDirectMlInUse` | R8 |
| Abstractions | `EmbeddingCalibration`, `IEmbeddingCalibrationStore`, `.ReadAsync(…)`, `.SaveAsync(…)`, `EmbeddingCalibrationKey`, `static .For(…) -> string!` | R9 |
| Engine, Onnx | `EmbeddingCalibrator`, `static .CompareAsync(…)`, `EmbeddingCalibrationOptions`, `const .MinRounds = 3`; `JsonCalibrationStore` | R9 |
| Engine | `EmbeddingSpeedEstimator`, `static .Estimate(…) -> EmbeddingSpeedEstimate?`, `EmbeddingSpeedEstimate`, `.TimeFor(long passages) -> TimeSpan`, `EmbeddingModelCost`, `EmbeddingPrecision`, `SpeedConfidence` | R10 |
| Onnx | `EmbeddingModelReader`, `static .ReadAsync(…)`, `EmbeddingModelReaderOptions`, `EmbeddingModelReading`, `EmbeddingModelFinding`, `EmbeddingFindingLevel`, `EmbeddingModelAspect`, `OnnxEmbeddingModel.WeightFiles.get`, `.ToJson() -> string!`, `static .Parse(ReadOnlySpan<byte> utf8Json) -> OnnxEmbeddingModel!` | R11 |
| Models | `HuggingFaceClient.GetRepositoryAsync(…)`, `.ReadFileAsync(…) -> Task<byte[]!>!`, `HuggingFaceRepository` | R12 |

## Documentation

`docs/PACKAGES.md` gets the sections "Several devices", "NPU and WebGPU", "The DirectML library", "Models of your own"; `docs/PLATFORMS.md`
the libraries and what was tested on which hardware; `docs/PROVENANCE.md` a row for each imported part; `CHANGELOG.md` an entry per slice
with "No index rebuild is required". Two samples: an own scheduler, and a model from a folder.

## Options that were considered

| | Shape | Why not |
|---|---|---|
| A | larger pages for `EmbeddingDeviceUse.All` instead of a pool | the wait at the end of each page stays, only rarer, and there is still no scheduler. More unwritten work is lost when a run is cancelled |
| B | the pool inside `Embeddings.Onnx` | other providers could not take part, and `CollectionEmbedder` could not see the devices |
| C | a scheduler that gets the texts and returns the vectors | each scheduler would have to repeat the device check, the retry and the exactly-once rule |
| D | a new package per provider (NPU, WebGPU) | they would hold no native file, only a few settings. It can still be done later for settings of one vendor |
| E | compiling an NPU model in the process of the application | a compiler that ends its process would take the application with it |
| F | an automatic device choice inside the engine | the moment to measure and the right to use a GPU belong to the application |

## Open questions

1. **Which schedulers come with the engine?** (a) `AllDevices` and `Only`: simple rules; (b) also one that learns from measured speeds,
   leaves out devices that slow a run down and holds batches for faster ones. Recommendation: (a) first, and (b) as a slice after R3, when
   the measurements of R3 show what it gains.
2. **Settings for the NPU providers of each vendor?** (a) the application passes them as data; (b) the engine also ships tested values per
   vendor. Recommendation: (a) with R6, and (b) one vendor at a time, only after a test on its hardware.
3. **Which NPU first?** (a) the one the project has hardware for, the others "not tested"; (b) none is released before all are tested.
   Recommendation: (a).
4. **Who fetches DirectML?** (a) the application, with `ExtractAsync` for the safe part; (b) `ContextIndex.Engine.Models` learns to fetch a
   NuGet package. Recommendation: (a). It is one file of one vendor, with a licence the user has to see.
5. **The graph changes for DirectML and WebGPU** (question 4 of the ONNX proposal, where the recommendation is the extension point only for
   its preview)? (a) stay with that; (b) import both as ready-made graph sources after S8 and R7, off by default. Recommendation: (b).
   Another application needs them for the same models, and the device check covers a mistake.
6. **Is a pool ever the default?** (a) no, only with a scheduler; (b) yes, as soon as `Devices` names several. Recommendation: (a). It costs
   one copy of the model per device, and a weak device can slow a run down.
7. **An assumed value in a model from a repository** (pooling, token limit, prefixes)? (a) the model is usable and the finding says
   `Assumed`; (b) it is refused until the application gives the value. Recommendation: (a). Many good models lack these files, and the
   application can be stricter.
8. **One preview or several?** (a) all slices together; (b) three steps: R1 to R3 with R8; then R9 to R12; then R4 to R7. Recommendation:
   (b). The pool and the arbitrary models do not have to wait for hardware tests of NPUs.
