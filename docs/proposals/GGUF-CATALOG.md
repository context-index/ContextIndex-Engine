<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# GGUF chat models: catalog, projector and memory before the download

Status: implemented.

An application that runs local chat models needs a list of them with downloads and checksums, the image projector of a vision model, an estimate of
the memory, and a choice of the GPU. Most of this exists. This page says what does, and what was added. It takes the parts of
[Models](MODELS-API.md) that are needed for it (roles of files, facts, "does it fit"); the rest of that proposal stays open.

## What already exists

| Need | Use |
|---|---|
| A catalog of the application, with the built-in models or without | `ModelCatalog`, `ModelCatalog.BuiltInChat`, `ModelFormats.GgufChat` |
| Where a model is downloaded from | `ModelManifest.Repository` and `Revision` (a commit), `ModelFile.RemotePath` |
| Another source: a mirror, a folder | `HuggingFaceOptions.BaseAddress`, `IModelSource.FromDirectory`, an own `IModelSource` |
| Checksums | `ModelFile.Sha256` and `SizeBytes`, required for every file |
| Download, resume, check, repair, shared folder, licence | `ModelInstaller` with `HuggingFaceClient`. Nothing in them depends on the kind of the model; an installer takes chat models when `SupportedEngineFormats` has `GgufChat` |
| Sizes and checksums for an entry of your own | `HuggingFaceClient.ListFilesAsync` |
| Protection of the files while they are used | `ModelInstaller.OpenModelAsync` |
| The graphics processors | `LlamaCppGpus.List`, `LlamaCppGpus.ListInstalled` (before a native library is loaded) |
| **This model on this GPU** | `LlamaCppModelOptions.GpuId` with `GpuLayers` |
| **With this share of its memory** | `LlamaCppModelOptions.Budget` with `ResourceLimits.GpuLimits`. The loader reads the sizes of the layers from the file and puts as many on the GPU as fit |
| Another GPU when one fails or is missing | `LlamaCppModelOptions.GpuFallback` |
| Reading images | `LlamaCppModelOptions.ProjectorPath` |

## What is new

All of it is in `ContextIndex.Engine.Models`, and additive.

```csharp
public static class ModelFileRoles
{
    public const string Model = "model";
    public const string Projector = "projector";
}

public sealed record ModelFile                       // existing
{
    public string? Role { get; init; }
}

public sealed record ChatModelFacts                  // existing
{
    public int? AttentionHeads { get; init; }
    public int? EmbeddingLength { get; init; }
    public int? VocabularyTokens { get; init; }
}

public sealed record ModelManifest                   // existing
{
    public ModelFile? FileOf(string role);
    public ChatModelMemory? EstimateChatMemory(int contextTokens, int parallelAnswers = 1);
}

public sealed record ChatModelMemory(long WeightsBytes, long CacheBytes, long OverheadBytes, long ProjectorBytes)
{
    public long TotalBytes { get; }
    public bool? FitsOn(GpuAdapter gpu, ResourceLimits? limits = null);
}
```

The models of `ModelCatalog.BuiltInChat` have the role and the three facts, read from the headers of the pinned files on 2026-12-24.

**The estimate** is the one of the loader. Both packages compile the same rules (`src/Shared/ChatMemoryEstimate.cs`): keys and values with 16 bits for a
multiple of 256 tokens, the buffers to compute in without flash attention, and 300 MiB for the driver
([measured](../MEASUREMENTS.md#share-of-a-gpu)). They differ only in the weights: before the download the whole file counts, the loader leaves out the
header and the embeddings that stay in the memory of the computer. For the four built-in models the estimate is 4 to 100 MB (Qwen3 8B: 356 MB) above
that of the loader, never below.

## Decisions

| # | Question | Decision | Reason |
|---|---|---|---|
| GC1 | Where the projector is named | A file of the same model with a role, not a second model | One installation, one licence question and one check for both; a model never appears with half of its files. |
| GC2 | A projector from another repository | Not supported | A manifest has one repository and commit. The usual repositories have both files; for others an own `IModelSource` works. |
| GC3 | Several download sources in an entry | One | The checksum decides what arrives. A mirror is a setting of the application, not of the model. |
| GC4 | Manifests without roles | Stay valid. `FileOf` returns null instead of guessing from names | A wrong guess would open the projector as the model. |
| GC5 | Unknown roles | Allowed | A manifest of a later version, or a role of the application, does no harm. |
| GC6 | Roles and installed models | A role is no part of what is pinned | A catalog that adds roles must not make an installed model incomplete. |
| GC7 | A model in several parts | The first part has the role `model`, the others none | llama.cpp gets the first part and finds the others by name. |
| GC8 | A missing fact | No estimate (null); changed on 2026-12-27 (CD5 in [Design decisions](../DESIGN-DECISIONS.md)) | With a long context window the buffers to compute in take more than a gigabyte; a number without them would mislead. |
| GC9 | A second mechanism to place models | None. `FitsOn` only answers yes, no or not known | The loader already places the layers under the same limits, from the file itself. |
| GC10 | How many layers would fit | Not before the download | The sizes of single layers are in the file only. |
| GC11 | Free memory | All memory of the GPU counts | The engine cannot read free graphics memory on every platform. An application that can passes a `GpuAdapter` with that number. |
| GC12 | A refusal by the installer | None | The estimate is rather too high, and a user may accept a model that runs partly on the processor. |
| GC13 | A vision model in `BuiltInChat` | Not now | Built-in models are tested with the engine first. The types are ready for one. |

## Tests

JSON and equality with a projector; contradicting roles; download of a model with its projector from a fake server, and nothing installed when the
projector is damaged; the estimate for two real models calculated by hand; for all four built-in models the comparison with the loader; the limits.
