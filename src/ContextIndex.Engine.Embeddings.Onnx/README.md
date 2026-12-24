<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Embeddings.Onnx

Search by meaning for ContextIndex Engine, computed on the user's machine with ONNX Runtime: tokenizers, pooling, batches within a memory
budget, and a choice of devices. It makes no network call and downloads nothing.

## Install

```
dotnet add package ContextIndex.Engine.Embeddings.Onnx --prerelease
```

<!-- snippet: params string modelsFolder, IndexStoreBase store -->
```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Embeddings.Onnx;
using ContextIndex.Engine.Storage;

// modelsFolder/multilingual-e5-small/ holds model.onnx and tokenizer.json; store is your store, for example a SqliteIndexStore.
await using var provider = new OnnxEmbeddingProvider(
    OnnxEmbeddingModels.Find("multilingual-e5-small")!, new FolderModelSource(modelsFolder));

// SyncAsync now embeds new passages, and SearchAsync finds by meaning.
await using var engine = await EngineBuilder.Create().UseStore(store).UseEmbeddings(provider).OpenAsync();
```

Without `IndexEngine`, call `CollectionEmbedder` after an index run and set `HybridSearchOptions.EmbedderFor` to
`provider.ToQueryEmbedder()`.

## Another device, or a lost one

`provider.ChangeDevices(devices)` replaces the devices for the next call; running calls finish on the old ones. When a GPU stops working during a
call, `provider.Devices` says `Lost`. By default its texts fail and the application decides:

<!-- snippet: params OnnxEmbeddingProvider provider, IReadOnlyList<string> passages -->
```csharp
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;

var results = await provider.EmbedAsync(passages, EmbeddingPurpose.Passage);
if (provider.Devices.Any(device => device.State == EmbeddingDeviceState.Lost))
{
    provider.ChangeDevices([ExecutionProviders.Cpu]);
    string[] failed = [.. passages.Where((_, index) => results[index].Error is not null)];
    var repaired = await provider.EmbedAsync(failed, EmbeddingPurpose.Passage);
}
```

With `OnnxEmbeddingOptions.DeviceLoss = EmbeddingDeviceLoss.UseNextDevice` the next device of `Devices` takes over the unfinished texts in the same
call, when its vectors fit; name `ExecutionProviders.Cpu` last to have the processor as the fallback. The lost device is not tried again before
`Unload` or `ChangeDevices`.

Set `OnnxEmbeddingOptions.ProbeVectors`, so that the other device is compared with the vectors the index has. Details:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#search-by-meaning).

## Several devices for one index run

With a scheduler, an index run spreads its passages over the devices of the provider. It is off by default:

<!-- snippet: params IndexStoreBase store, OnnxEmbeddingModel model, IEmbeddingModelSource source -->
```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;
using ContextIndex.Engine.Storage;

await using var provider = new OnnxEmbeddingProvider(model, source, new OnnxEmbeddingOptions
{
    Devices = [ExecutionProviders.DirectMl(0), ExecutionProviders.DirectMl(1)],
});
await using var engine = await EngineBuilder.Create().UseStore(store).UseEmbeddings(provider)
    .UseEmbeddingScheduler(EmbeddingSchedulers.AllDevices)
    .OpenAsync();
```

Every device loads its own copy of the model. A device that is much slower than the others can make the run slower.
`EmbeddingSchedulers.FastDevices()` measures and leaves such a device out; set `SpeedSamples`, so that the next run knows it from the start. Details:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#several-devices).

## Below the provider

An application that runs a model itself can use parts alone. The first two need no native library and load no model.

- `EmbeddingTokenizer.Load` reads the `tokenizer.json` of a model (WordPiece, Unigram, and BPE including GPT-2, RoBERTa and
  ModernBERT). The result turns text into token ids, or counts the tokens of a text. For vectors made with 0.1.0-preview.4 or older, see
  [Token ids of older versions](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#search-by-meaning).
- `VectorPooling` turns the token states of a model into one vector, in the same way as the provider.
- `OnnxEmbeddingSession` is one model on one device: token ids in, finished vectors out. The application forms the batches.

<!-- snippet: params string modelFolder, float[] states -->
```csharp
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;

var tokenizer = EmbeddingTokenizer.Load(Path.Combine(modelFolder, "tokenizer.json"));
int[] ids = tokenizer.Encode("query: how do I reset my password", maxTokens: 512);
Console.WriteLine($"{ids.Length} tokens");

// states: what your session returned for these ids, one row of 384 values per token.
float[] pooled = VectorPooling.Pool(EmbeddingPooling.Mean, states, row: 0, paddedLength: ids.Length, tokens: ids.Length, dimensions: 384);
float[]? vector = VectorPooling.Finish(pooled, dimensions: 384, EmbeddingNormalization.L2);
```

`Load` fails with `EmbeddingModelInvalid` for a missing, damaged or unsupported file. `Finish` returns null for a vector that cannot be used.

With a session, the application chooses the device and the batch, and the package does the rest:

<!-- snippet: params string modelsFolder -->
```csharp
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;

var model = OnnxEmbeddingModels.Find("multilingual-e5-small")!;
IEmbeddingModelSource source = new FolderModelSource(modelsFolder);

OnnxEmbeddingSession session;
IEmbeddingTokenizer tokenizer;
// The files are checked and stay unchanged until the lease is disposed; the session does not need them afterwards.
using (var folder = await source.OpenModelAsync(model.Id) ?? throw new FileNotFoundException("The model is not installed."))
{
    tokenizer = EmbeddingTokenizer.Load(Path.Combine(folder.Folder, model.TokenizerFile), model.TokenizerIds);
    session = await OnnxEmbeddingSession.OpenAsync(model, folder, ExecutionProviders.Cpu, tokenizer);
}
using (session)
{
    string[] passages = ["Orders are shipped after the payment.", "Returns are free for 30 days."];
    int[][] ids = [.. passages.Select(passage => tokenizer.Encode(model.PassagePrefix + passage, model.MaxInputTokens))];
    float[]?[] vectors = session.Run(ids, paddedLength: ids.Max(text => text.Length));
}
```

- `Run` may be called from several threads. `Dispose` returns at once, and the calls that have begun finish.
- DirectML runs one inference at a time per session, so calls on one session wait for each other. Open several sessions for more; each has its
  own copy of the weights.
- `ComputeProbes` gives the vectors an index keeps to check other devices against. For an index that has vectors but none of these, save them
  with a session on the device that made it, under `EmbeddingProbes.KeyFor(model.Space)`, before a provider loads the model. When the application
  has texts and vectors of a check of its own, set `OnnxEmbeddingOptions.ImportedProbes` instead.
- `CheckDevice` compares the device with texts and vectors of your own ([below](#checking-a-device-with-your-own-texts)).
- `Measure` gives the speed of the device ([below](#measuring-a-device)).
- Before an `InferenceSession` of your own, call `OnnxRuntimeSetup.Prepare()`: it switches the telemetry off and checks the native library.

### Checking a device with your own texts

`CheckDevice` returns numbers; the limits, and when to check again, are yours. Store the result: its vectors are what the next device is compared with.

<!-- snippet: params OnnxEmbeddingSession session, string[] texts, EmbeddingDeviceCheck? stored -->
```csharp
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;

// texts: up to 64, short and long, with the prefix of the model. stored: the last check of the device that made the index.
if (stored is null || stored.DeviceId != session.DeviceId || stored.Identity != session.ProbeIdentity)
{
    var check = session.CheckDevice(texts, stored?.Current);
    if (check.ToComparison() is { } comparison)
    {
        var decision = await DeviceVectorPolicies.RefuseBelow(0.999).DecideAsync(comparison);
        Console.WriteLine($"{check.DeviceId}: lowest {check.Stored!.Min:F5}, mean {check.Stored.Mean:F5}: {decision}");
    }
    // Null: no two texts shared a batch, so nothing is known about batches.
    var useBatches = check.Batched is { Min: >= 0.99999 };
}
```

- Texts and vectors belong together: a record with other texts, or in another order, is refused.
- A text without a usable vector counts as 0, and `Current` is null: such a device is no reference.
- The driver is known for DirectML devices only. For others add it: `session.ProbeIdentity with { DriverVersion = "…" }`.

### Measuring a device

The package measures and accepts values. When to measure, with which texts, and what counts as faster is a decision of your application.
Open one session per device, check that it fits the index, measure it with several values, and keep the best ones in a store of your own:

<!-- snippet: params OnnxEmbeddingSession session, IExecutionProviderModule device, int[][] ids, IProbeVectorStore probes -->
```csharp
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;

// Only a device that fits the vectors of the index is worth measuring. 0.99 is the limit of the provider.
var stored = await probes.ReadAsync(EmbeddingProbes.KeyFor(session.Model.Space));
var current = session.ComputeProbes();
if (current is not null && (stored is null || EmbeddingProbes.Compare(stored, current) >= 0.99))
{
    // ids: the token ids of a few hundred passages of your index.
    var best = new[] { 2_048, 8_192, 16_384 }
        .Select(tokens => new EmbeddingDeviceTuning { MaxBatchTokens = tokens })
        .Select(tuning => (Tuning: tuning, Result: session.Measure(ids, tuning, TimeSpan.FromSeconds(2))))
        .MaxBy(measured => measured.Result.TextsPerSecond);
    Console.WriteLine($"{best.Result.DeviceId}: {best.Result.TextsPerSecond:F0} texts per second with {best.Tuning.MaxBatchTokens} tokens");

    var options = new OnnxEmbeddingOptions { Devices = [ExecutionProviders.WithTuning(device, best.Tuning), ExecutionProviders.Cpu] };
}
```

- `Measure` warms the device up with one batch, then runs whole passes over the texts in the batches the provider would form.
- A batch that needs more memory than the device has fails with `EmbeddingTextFailed`. The session stays usable: try smaller batches.
- On a device that runs one inference at a time per session (DirectML), `Measure` refuses `ParallelBatches` above 1. Open as many sessions,
  measure them at the same time, and add up `TextsPerSecond`.
- A tuning changes neither the vectors nor the id of the device. `MemoryBudgetBytes` of the provider can still make a batch smaller.

### Comparing devices

`EmbeddingCalibrator` (in `ContextIndex.Engine`) compares devices that are measured in turns, and names a fastest one only when its lead is larger
than the noise. Each device is an `IEmbeddingExecutor`; a provider with one device is enough for that:

<!-- snippet: types -->
```csharp
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;

/// <summary>One device to compare: a provider that has only this device.</summary>
sealed class ComparedDevice(OnnxEmbeddingModel model, IEmbeddingModelSource source, IExecutionProviderModule device)
    : IEmbeddingExecutor, IAsyncDisposable
{
    private readonly OnnxEmbeddingProvider _provider = new(model, source, new OnnxEmbeddingOptions { Devices = [device] });

    public string DeviceId => device.DeviceId;
    public EmbeddingDeviceInfo Info => device.Info;
    public int MaxConcurrentBatches => 1; // the provider spreads the texts of a call itself

    public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedPassagesAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
        _provider.EmbedAsync(texts, EmbeddingPurpose.Passage, cancellationToken);

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}
```

<!-- snippet: params OnnxEmbeddingProvider provider, IReadOnlyList<IEmbeddingExecutor> compared, IExecutionProviderModule gpu, IReadOnlyList<string> passages, string driverVersion -->
```csharp
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;

IEmbeddingCalibrationStore store = new JsonCalibrationStore("calibrations.json");
var key = EmbeddingCalibrationKey.For(provider.Space, [.. compared.Select(device => device.DeviceId)], [driverVersion]);

var result = await store.ReadAsync(key);
if (result is null)
{
    // passages: a few dozen texts of your index.
    result = await EmbeddingCalibrator.CompareAsync(compared, passages);
    if (result.Rounds >= EmbeddingCalibrationOptions.MinRounds && result.Failures.Count == 0)
    {
        await store.SaveAsync(key, result);
    }
}
if (result.Fastest == gpu.DeviceId)
{
    provider.ChangeDevices([gpu, ExecutionProviders.Cpu]);
}
```

- `Fastest` is null when the lead is too small, the rounds disagree or the time was too short: keep the device you have.
- Every compared device holds its own copy of the model until it is disposed.
- It measures speed only. Set `OnnxEmbeddingOptions.ProbeVectors` in the provider of the index: that checks the vectors of a new device.

## Fixed input sizes

A device that compiles the graph for fixed sizes, such as an NPU, says so in its module. The provider then opens one session per shape, pads every
batch to the shortest one that holds it, and returns the same vectors as before:

<!-- snippet: types -->
```csharp
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;
using Microsoft.ML.OnnxRuntime;

/// <summary>An NPU through an execution provider that your application ships.</summary>
sealed class NpuDevice(OnnxEmbeddingModel model, string providerName, Dictionary<string, string> settings) : IExecutionProviderModule
{
    public string DeviceId => "npu:0";
    public EmbeddingDeviceInfo Info => new(EmbeddingDeviceKind.Npu);
    public bool UsesBatches => true;
    public bool AllowsConcurrentRuns => false;

    // 8 texts of 128 tokens, 4 of 256 and 2 of 512, up to the limit of the model.
    public IReadOnlyList<EmbeddingInputShape> Shapes { get; } = EmbeddingInputShapes.For(model.MaxInputTokens);

    public void Configure(SessionOptions options) => options.AppendExecutionProvider(providerName, settings);
}
```

- A text is never cut for a device: shapes shorter than `MaxInputTokens` fail with `EmbeddingDeviceShapesTooShort`, and the next device is tried.
  `For` is empty above 512 tokens; name longer shapes yourself then.
- Each shape has its own copy of the weights in memory.
- Tested on the processor only. Rules:
  [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#search-by-meaning).

A device behind a provider library of its vendor needs no class of your own: set `OnnxProviderTarget.Shapes`. `OnnxModelPreparation` compiles a model for
such a device before it is used, in a helper process, and `OnnxProviderTarget.PreparedModelsFolder` loads only the result. A self-contained or
single-file application calls `OnnxHelper.RunIfRequested(args)` first in `Main` for it:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#preparing-a-model-for-an-npu).

## A graph file per device

A device can load another form of the same graph, for example one without an operator that the GPU cannot run itself. Your application makes the
file and decides which device gets it; the package rewrites and downloads nothing.

<!-- snippet: types -->
```csharp
using System.Security.Cryptography;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;

/// <summary>Gives every DirectML device a rewritten graph. The file stays in the cache, its checksum with the settings of the application.</summary>
sealed class DirectMlGraphs(string cacheFile, string sha256) : IModelGraphSource
{
    public async ValueTask<ModelGraphLease?> OpenGraphAsync(
        OnnxEmbeddingModel model, ModelFolderLease folder, string deviceId, CancellationToken cancellationToken = default)
    {
        if (model.Id != "multilingual-e5-small" || !deviceId.StartsWith("directml:", StringComparison.Ordinal))
        {
            return null;   // the graph of the model folder
        }
        // Open for reading only, so on Windows nobody can change the file between this check and the end of the load.
        var file = new FileStream(cacheFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
            return string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase)
                ? new ModelGraphLease(cacheFile, file)
                : throw new InvalidDataException("The rewritten graph was changed.");
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }
}
```

The graph can also stay in memory: `new ModelGraphLease(bytes, folder.Folder)` loads a graph that names its weights in the files of the model
(external data of ONNX), so nothing is written into a folder that other applications may share.

Set it as `OnnxEmbeddingOptions.Graphs`, or pass it to `OnnxEmbeddingSession.OpenAsync`. When it throws, the device fails and the next one is tried.
The graph must compute the same vectors: it is not a part of the vector space. `OnnxEmbeddingOptions.ProbeVectors` compares the result with
the index and refuses a graph that does not fit. Rules and lifetime:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#search-by-meaning).

## A model of your own

`EmbeddingModelReader` reads the definition of an embedding model from its own files, as they are published on Hugging Face. It runs no code of the
model and downloads nothing.

<!-- snippet: params string modelsFolder, string commit, string definitionFile -->
```csharp
using ContextIndex.Engine.Embeddings.Onnx;

// modelsFolder/my-model/ holds model.onnx, tokenizer.json and the JSON files of the repository.
var reading = await EmbeddingModelReader.ReadAsync(Path.Combine(modelsFolder, "my-model"), "my-model", commit);
foreach (var finding in reading.Findings.Where(finding => finding.Level != EmbeddingFindingLevel.Read))
{
    Console.WriteLine($"{finding.Level}: {finding.Aspect} {finding.Value}");   // for example "Assumed: Prefixes none"
}
if (reading.Model is { } model)
{
    // The definition belongs to the index: store it, and do not read the files again for an index that exists.
    await File.WriteAllTextAsync(definitionFile, model.ToJson());
    await using var provider = new OnnxEmbeddingProvider(
        OnnxEmbeddingModel.Parse(await File.ReadAllBytesAsync(definitionFile)), new FolderModelSource(modelsFolder));
}
```

**`Assumed` means that the files do not say it.** The model runs, but a wrong pooling or a missing prefix makes its results poor without any error. Set
what you know in `EmbeddingModelReaderOptions`. Levels, limits and what is not supported:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#models-of-your-own).

## The native library

The package contains the managed part of ONNX Runtime only. **Your application adds the native package**, for example
`Microsoft.ML.OnnxRuntime` (processor; Windows, Linux and macOS) or `Microsoft.ML.OnnxRuntime.DirectML` (GPU on Windows). Without one, the
first call fails with `EmbeddingRuntimeMissing`.

The native package must have the version of `Microsoft.ML.OnnxRuntime.Managed` in your application, or a newer one. The lowest managed version
is 1.24.4. A native library that is too old fails with `EmbeddingRuntimeTooOld`, which names both versions. A build of your own, for example one
without telemetry, works like the packages when it keeps the file name (`onnxruntime.dll`, `libonnxruntime.so`, `libonnxruntime.dylib`).
Tested combinations: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#search-by-meaning).

On Windows a GPU also needs a `DirectML.dll` of version 1.14.0 or newer, and Windows 10 has an older one. `DirectMlLibrary.Current()` says which one
is used, and `DirectMlLibrary.Load(path)` loads the one your application brings. Without a newer one, the device fails with
`EmbeddingDirectMlTooOld` and the next device is tried:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#the-directml-library).

Before every session the package switches off the telemetry of ONNX Runtime with the environment variables `ORT_DISABLE_TELEMETRY` and,
on Windows, `ORT_RUNNING_UNIT_TESTS`. They apply to the whole process. The Windows builds of version 1.24.4, for the processor and for
DirectML, ignore both; there only the events after the start are switched off. The processor build 1.32.0 reads the second one.

An NPU or another device behind a provider library of its vendor is an `OnnxProviderTarget` for `ExecutionProviders.Provider`. Your application brings
the library and its settings. Such a library can have telemetry of its own: `OnnxProviderLibraries.CheckTelemetry(path)` says whether the switches above
reach it, before anything is loaded, and the provider reports the same as the event `EmbeddingLibraryChecked`:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#provider-libraries).

## What it needs

- The native ONNX Runtime, added by your application (`Microsoft.ML.OnnxRuntime`, or `.DirectML` for a GPU on Windows).
- The files of a model, for example `multilingual-e5-small` (`model.onnx` and `tokenizer.json`) in a folder you provide. `ContextIndex.Engine.Models` can download and verify them. If your application installs models itself, pass its checksums with `IModelFileRecords`; they are compared before every load.
- `ContextIndex.Engine` to use it with, and a store package.

## Related packages

- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): `EngineBuilder.UseEmbeddings` takes the provider
- [`ContextIndex.Engine.Models`](https://www.nuget.org/packages/ContextIndex.Engine.Models): downloads and checks the model files
- [`ContextIndex.Engine.Chat`](https://www.nuget.org/packages/ContextIndex.Engine.Chat): answers from the index, with citations

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
All packages, their dependencies and sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md).
