<!-- Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026-2027 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Chat.LlamaCpp

Runs a local GGUF chat model for [ContextIndex.Engine.Chat](https://github.com/context-index/ContextIndex-Engine) with llama.cpp, through
[LLamaSharp](https://github.com/SciSharp/LLamaSharp). Nothing leaves the machine.

## Install

```
dotnet add package ContextIndex.Engine.Chat.LlamaCpp --prerelease
```

**The package contains no native library and no model.** Your application adds the LLamaSharp backend it wants, in exactly the version
0.30.0:

```
dotnet add package LLamaSharp.Backend.Cpu --version 0.30.0
```

On Linux the backend also needs the OpenMP runtime of the system, which the .NET container images do not have
(`apt-get install libgomp1` on Debian and Ubuntu). Without it `OpenAsync` fails with `ChatRuntimeMissing`.

Native files that are not next to your application, for example a Vulkan build in its data folder, are found after
`LlamaCppNativeLibrary.UseFolders(folder)`, called before the first model is opened. `LlamaCppNativeLibrary.UseLibrary(file)` names one library
instead, such as a build of your own.

<!-- snippet: params IndexEngine engine -->
```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Chat;
using ContextIndex.Engine.Chat.LlamaCpp;

await using var model = await LlamaCppChatModel.OpenAsync(new LlamaCppModelOptions("model.gguf")
{
    ContextTokens = 8192,
});
var chat = new ChatOrchestrator(model, new ChatOptions { Retriever = new EngineChatRetriever(engine) });
```

The first answer loads the model; after ten minutes without use its memory is released (`IdleUnloadDelay`).

With `GpuLayers = LlamaCppModelOptions.AllGpuLayers` the model runs on a graphics processor, a discrete one before an integrated one.
`GpuFallback = LlamaCppGpuFallback.NextGpu` moves it to the next device when that one fails, and `model.Status` says where it runs, with how many layers
and how much memory.

An application that runs other models on the card asks the package which one to take, so that all of them agree:

<!-- snippet: params string folder, long estimatedBytes -->
```csharp
using ContextIndex.Engine.Chat.LlamaCpp;

var guard = new LlamaCppGpuGuard(folder);              // cards whose start did not end well stay out, also after a restart
if (LlamaCppNativeLibrary.StartGpuBuild(guard) && LlamaCppGpus.Choose(estimatedBytes, guard) is { } card)
{
    var options = new LlamaCppModelOptions("model.gguf")
    {
        GpuLayers = LlamaCppModelOptions.AllGpuLayers,
        GpuId = card.Gpu.Id,
        GpuFallback = LlamaCppGpuFallback.Processor,
        GpuGuard = guard,
    };
    // card.DeviceName is its name in llama.cpp, card.FreeMemoryBytes what was free.
}
```

`LlamaCppNativeLibrary.StartProcessorBuild()` starts llama.cpp without graphics processors instead, when the person turned them off.

Several models at once, or copies of one, share the memory of the GPU in a pool. It loads them when they are asked and unloads the ones used longest ago
when another one needs the memory:

<!-- snippet: params string path, string otherPath -->
```csharp
using ContextIndex.Engine.Chat.LlamaCpp;

await using var pool = new LlamaCppModelPool();
var options = new LlamaCppModelOptions(path) { GpuLayers = LlamaCppModelOptions.AllGpuLayers };
var first = await pool.AddAsync(new LlamaCppPooledModelOptions(options) { Replicas = 2 });
var second = await pool.AddAsync(new LlamaCppPooledModelOptions(options with { ModelPath = otherPath }));
// Each one is an IChatModel.
```

A model can be marked `Keep` (the pool never unloads it for another one) or `WaitForRoom = false` (it fails at once instead of waiting for room);
`GpuShortage = LlamaCppGpuShortage.FewerLayers` makes a load take fewer GPU layers instead of unloading others. `LlamaCppPoolLimits` caps the number
of models and the memory of the computer and can change while the pool runs (`SetLimitsAsync`), `ReplicaInfos` and the `Evicted` event show what each
replica holds and what was unloaded. `LlamaCppModelOptions.BeforeLoad` lets you check the file before every load, also after an idle unload, and
before the image projector is loaded.
`LlamaCppTestRuntime.CreatePool` gives a pool for the tests of your application, without a model file or a graphics processor.

Models whose chat template writes tool calls as JSON between `<tool_call>` marks (Qwen 2.5, Qwen 3, Granite 4.0) can ask for the tools of your
application: `model.Info.SupportsTools`. A grammar keeps their calls to the offered names and argument types, and `ChatOrchestrator` runs none without
your approval.

A vision model reads images when `ProjectorPath` names its `mmproj` file: `model.Info.SupportsImages`. Images go with the question as
`ChatTurnRequest.Attachments` (`ChatImage.FromBytes` or `FromStreamAsync`); the projector is loaded by the first image, not with the model.

Which backends exist for which platform, graphics processors, error codes and limits:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md), section "Local chat models".

## What it needs

- A LLamaSharp backend in exactly version 0.30.0, added by your application (for example `LLamaSharp.Backend.Cpu`; graphics processors have their own backends). Without it opening the model fails.
- A chat model as a GGUF file, which you provide. The package contains no model and no native library.
- `ContextIndex.Engine.Chat` and an index to search.

## Related packages

- [`ContextIndex.Engine.Chat`](https://www.nuget.org/packages/ContextIndex.Engine.Chat): the orchestrator this package plugs into
- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): the index
- [`ContextIndex.Engine.Models`](https://www.nuget.org/packages/ContextIndex.Engine.Models): downloads and checks model files

## Status and licence

Preview: the API still changes. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
