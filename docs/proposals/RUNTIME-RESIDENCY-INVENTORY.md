<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Model runtime: what Chat.LlamaCpp and Embeddings.Onnx offer today

Status: inventory. The API sketches below are proposals; none is implemented or decided.

A downstream application with a model runtime of its own asked which parts the engine already has. The answers come from reading the code at
commit `2794be7` (after 0.1.0-preview.2); line numbers are of that commit. No model was run for this page. Two open pull requests change some
answers and are named where they do: #24 (shared models folder) and #25 (stable ids of graphics adapters).

Paths are shortened: `Llama/` is `src/ContextIndex.Engine.Chat.LlamaCpp/`, `Onnx/` is `src/ContextIndex.Engine.Embeddings.Onnx/`, `Models/` is
`src/ContextIndex.Engine.Models/`.

| Asked for | `Chat.LlamaCpp` | `Embeddings.Onnx` |
|---|---|---|
| [One runtime for chat and embeddings together](#1-one-resident-model-for-chat-and-embeddings) | absent; each `LlamaCppChatModel` manages itself | absent; each `OnnxEmbeddingProvider` manages itself |
| [The same loaded model for both](#1-one-resident-model-for-chat-and-embeddings) | absent | absent |
| [Placement: processor](#2-placement-per-device) | exists | exists |
| [Placement: one graphics processor](#2-placement-per-device) | exists; partly reported | exists |
| [Placement: hybrid](#2-placement-per-device) | partly: a number of layers, chosen by the application | partly: several devices side by side, never one model across them |
| [Load progress](#3-load-progress-with-a-verification-phase) | absent | absent |
| [Verification phase](#3-load-progress-with-a-verification-phase) | absent; only the file header is checked | absent |
| [Marker of a GPU start](#4-marker-of-a-gpu-start) | absent | absent |
| [Self-test](#5-self-test) | absent | partly: the first device is not compared with the processor |

An application that needs these parts keeps its own runtime for now. It can use the two packages below it: both load, unload and report on request.

## 1. One resident model for chat and embeddings

**Exists, for each model alone.**

| | `LlamaCppChatModel` | `OnnxEmbeddingProvider` |
|---|---|---|
| All callers share the loaded model | yes (`AcquireAsync`, `Llama/LlamaCppChatModel.cs:377`) | yes (`AcquireAsync`, `Onnx/OnnxEmbeddingProvider.cs:261`) |
| Load now | no; the first answer loads | `LoadAsync` (`:175`) |
| Unload now | `UnloadAsync` (`:151`): false while an answer runs | `Unload` (`:181`): a model in use leaves after its last call |
| Unload when idle | `LlamaCppModelOptions.IdleUnloadDelay`, 10 minutes | `OnnxEmbeddingOptions.UnloadAfter`, 10 minutes |
| State | `Status` (`:60`): `IsLoaded`, `UsesGpu`, `LoadTime`, `Warning` | `IsLoaded` (`:155`), `Devices` (`:167`) |

**Absent.**

- Nothing knows both models. Neither gives way when the other needs memory, and there is no limit on the number or the size of loaded models.
  `OnnxEmbeddingOptions.MemoryBudgetBytes` limits the working memory of inferences, by estimate and without the weights.
- Two `LlamaCppChatModel` objects for one file load it twice. The application keeps one object.
- A GGUF model cannot compute embeddings: `Chat.LlamaCpp` has no `IEmbeddingProvider`. Chat (GGUF) and embeddings (ONNX) always are two models.

**Without new API** the application can do the simplest rule itself: before a chat model loads, call `OnnxEmbeddingProvider.Unload`; before
an index run, call `LlamaCppChatModel.UnloadAsync`.

**Proposal**, in `Abstractions`, because it is the only package both already reference:

```csharp
public interface IResidentModel
{
    string Name { get; }
    bool IsLoaded { get; }
    long? WeightBytes { get; }                      // the size of the model files
    ValueTask<bool> TryUnloadAsync(CancellationToken cancellationToken = default);   // false: in use
}

public interface IModelResidency                    // the application's port, or a small default with a byte limit
{
    // Called before a load. It may unload others; an exception refuses the load.
    ValueTask MakeRoomAsync(IResidentModel model, CancellationToken cancellationToken = default);
}
```

Both classes implement `IResidentModel` and take an optional `IModelResidency? Residency` in their options. Queues, slots across models and
schedules stay in the application. One loaded model for both purposes is not proposed: it would be another embedding model, so every index
would have to be embedded again.

## 2. Placement per device

**Processor: exists.** `LlamaCppModelOptions.GpuLayers = 0` (default); `ExecutionProviders.Cpu` (default).

**One graphics processor: exists.**

- `Chat.LlamaCpp`: `GpuLayers = LlamaCppModelOptions.AllGpuLayers` and `GpuIndex` (`Llama/LlamaCppModelOptions.cs:13`, `:25`, `:28`).
- `Embeddings.Onnx`: `ExecutionProviders.DirectMl(index)`, `Cuda(index)` or an `IExecutionProviderModule` of the application, in
  `OnnxEmbeddingOptions.Devices`. If a device fails, the next one is tried, and `Devices` says what became of each.
- An index can mean another card after a restart. #25 adds ids that can be stored (`LlamaCppModelOptions.GpuId`,
  `ExecutionProviders.DirectMlAdapter(id)`) and lists of the cards.

**Hybrid: partly.**

- `Chat.LlamaCpp`: any `GpuLayers` between 0 and all splits the model between one graphics processor and the processor. It is never split across
  several (`SplitMode = GPUSplitMode.None`, `Llama/LlamaSharpBackend.cs:70`).
- `Embeddings.Onnx`: `EmbeddingDeviceUse.All` lets several devices, also the processor, work on different texts at once. Each has the whole model.

**Missing.**

- No automatic choice: neither package looks at free memory, and nothing suggests a number of layers.
- No fallback after a lack of memory in `Chat.LlamaCpp`: the load fails with `ChatModelOutOfMemory`, and the application tries again with fewer
  layers. (Without any graphics processor the model does run on the processor, with the warning `ChatGpuUnavailable`.)
- `LlamaCppModelStatus.UsesGpu` means that layers were asked for and that the native library can use a graphics processor
  (`Llama/LlamaSharpBackend.cs:31`). It is not read from the loaded model: how many layers are where, and on which card, is not reported.

**Proposal**, additive:

```csharp
public sealed record LlamaCppModelStatus(...)
{
    public int? TotalLayers { get; init; }          // null: not loaded
    public int? GpuLayers { get; init; }            // the layers that are really there
}

public sealed record LlamaCppModelOptions(string ModelPath)
{
    // Asked after ChatModelOutOfMemory with the layers of the failed attempt; null ends the attempts. Default: no second attempt.
    public Func<int, int?>? RetryWithGpuLayers { get; init; }
}
```

A choice by free memory stays in the application until the engine can read free graphics memory on every platform.

## 3. Load progress with a verification phase

**Absent in both packages.** No option or method takes an `IProgress<T>` for a load. `LlamaCppModelStatus.LoadTime` is known only afterwards.

- `Chat.LlamaCpp`: llama.cpp reports the share that is read to a callback. The package sets that callback, but only to cancel a load; the value is
  dropped (`Llama/LlamaSharpBackend.cs:78`). Passing it on is a small change.
- `Embeddings.Onnx`: the session is created by one blocking call (`Onnx/OnnxEmbeddingProvider.cs:252`) without a progress callback. Only steps can be
  reported there, no share.

**Verification.** Neither package compares a checksum before a load. `Chat.LlamaCpp` checks the structure of the GGUF header
(`Llama/GgufHeader.cs:31`) so that a damaged file does not end the process; `Embeddings.Onnx` checks that the files exist. What there is, is in
`Models`:

- `ModelInstaller.GetStatusAsync(id, verifyContent: true)` (`Models/ModelInstaller.cs:76`) computes every checksum, without progress.
- `ModelInstallProgress` with the step `ModelInstallStep.Checking` (`Models/ModelInstallerTypes.cs:88`) reports the check of files that are there
  already, but only during an installation.
- #24 adds `OpenModelAsync`: it compares the checksums before a load and keeps the files unchanged meanwhile. `OnnxEmbeddingProvider` uses it by
  itself; for a chat model the application holds the lease around the load. It reports no progress either.

**Proposal**, the types in `Abstractions`:

```csharp
public enum ModelLoadStep { Verifying, Reading, Testing, Ready }

// Fraction: 0 to 1 within the step; null when the runtime does not report it.
public sealed record ModelLoadProgress(string Model, ModelLoadStep Step, double? Fraction);
```

plus `IProgress<ModelLoadProgress>? LoadProgress` in both options, and `LlamaCppChatModel.LoadAsync(CancellationToken)`, so that an application can
load before the first question as with `OnnxEmbeddingProvider.LoadAsync`. `Verifying` needs #24. An estimate of the remaining time stays in the
application: `LoadTime` of the last load is there for it.

## 4. Marker of a GPU start

**Absent in both packages.** A driver that ends the process while a graphics processor is started leaves no trace, so the next start tries the same
again. An exception from a device is handled (`EmbeddingDeviceState.Failed`, `ChatFailureException`); the end of the process cannot be.

**Without new API** the application can write a marker file itself, remove it afterwards, and choose the processor when it finds one at its start.
The calls to put it around are:

| Package | Call | Why |
|---|---|---|
| `Chat.LlamaCpp` | `LlamaCppChatModel.OpenAsync` with `GpuLayers > 0` | the first one in the process loads the native library with its graphics backend (`Llama/LlamaSharpBackend.cs:64`) |
| `Chat.LlamaCpp` | the first answer after an open or unload, until its first update | it loads the weights; there is no `LoadAsync` |
| `Embeddings.Onnx` | `OnnxEmbeddingProvider.LoadAsync` | creates the session on every device and runs the test texts |

A model that was unloaded when idle loads again inside the next answer or `EmbedAsync`, where the application does not see the start.

**Proposal**, a port in `Abstractions`, called by both packages around every start on a device other than the processor:

```csharp
public interface IGpuStartGuard
{
    // False: an earlier start on this device never ended; the package treats the device as failed.
    ValueTask<bool> TryBeginAsync(string deviceId, CancellationToken cancellationToken = default);
    ValueTask EndAsync(string deviceId, CancellationToken cancellationToken = default);
}
```

with one implementation that keeps a file. Clearing it ("try the graphics processor again") belongs to that implementation. It needs a stable
device id, so #25 comes first.

## 5. Self-test

**`Embeddings.Onnx`: partly.** Every load runs five short texts on each device it tries (`ProbeTexts`, `Onnx/OnnxEmbeddingProvider.cs:96`; loop from
`:381`).

| Check | Limit | Result |
|---|---|---|
| the device can run the model | | `EmbeddingDeviceState.Failed`, the next device is tried |
| same vectors as the first active device | cosine 0.999 | `Inconsistent`, not used |
| same vectors as those stored with the index, with `OnnxEmbeddingOptions.ProbeVectors` | cosine 0.99 | `Inconsistent`, `EmbeddingDeviceMismatch` |
| same vector alone and in a batch | cosine 0.99999 | the device gets single texts (`BatchIndependent`) |

`IHardwareProfileStore` receives the states after every load, `ISpeedSampleStore` the measured speeds.

Missing:

- **The first device is compared with nothing** while no vectors are stored. With `DeviceUse.First` and a graphics processor in front, wrong
  vectors become the reference, and `ProbeVectors` stores them.
- A first device whose vectors are all unusable (not finite or zero) still counts as active; each text then fails with `EmbeddingTextFailed`. This
  follows from the code (`:389` to `:425`) and was not tried with a device.
- Speed is not compared with the processor.
- A result is not remembered: a failed device is tried again at every load. The hardware profile is written, never read by the package.

**Without new API:** `DeviceUse.All` with `[ExecutionProviders.Cpu, gpu]` makes the processor the reference, and `Devices` tells whether the graphics
processor agrees. An application can load once like this with a `ProbeVectors` store, which then has the vectors of the processor, and afterwards
use a second provider with the same store and `[gpu, ExecutionProviders.Cpu]`.

**`Chat.LlamaCpp`: absent.** No text is generated after a load. A graphics processor that computes nonsense gives nonsense as an answer. The
application can compare a short answer at temperature 0 on both devices; different answers alone do not prove a fault, because rounding differs.

**Proposal:**

```csharp
public sealed record OnnxEmbeddingOptions
{
    // Compares the first device with the processor when no probe vectors are stored. Costs one more load of the model, once.
    public bool CompareWithProcessor { get; init; }
}

public sealed class LlamaCppChatModel
{
    // A short generation on the loaded device: finished, readable, tokens per second. The application compares and remembers.
    public Task<LlamaCppSelfTest> TestAsync(CancellationToken cancellationToken = default);
}
```

An unusable vector in every test text should count as `Failed` without any option; that is a correction, not new API.

## Suggested order

1. `LlamaCppChatModel.LoadAsync` and `LoadProgress`: small, and the markers and self-tests of an application get a place to stand.
2. A first embedding device without a usable vector counts as failed; `CompareWithProcessor`.
3. The real layers in `LlamaCppModelStatus`.
4. `IGpuStartGuard` (after #25).
5. `IResidentModel` and `IModelResidency`: the largest part, useful only to applications that run both models on one graphics processor.
