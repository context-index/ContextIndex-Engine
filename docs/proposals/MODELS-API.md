<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Models: chat models, records, adoption, removal

Status: proposal. Implemented are only the format `gguf-chat-1`, `ModelCatalog.BuiltInChat`, and roles, facts and a memory estimate in the form
of [GGUF chat models](GGUF-CATALOG.md). The rest is not, and the open questions are not decided. The code was read at commit `4d79e7f` (after
0.1.0-preview.4). Statements about Hugging Face were checked against its public API on 2026-12-23.

`ContextIndex.Engine.Models` installs embedding models in ONNX form into a folder of its own layout. An application that also runs chat models,
has a models folder already, or lets its users manage models still writes most of that itself. This page proposes the missing parts. It is the
sibling of [Public building blocks of Embeddings.Onnx](EMBEDDINGS-ONNX-PUBLIC-API.md) and fits
[Embedding runtime](EMBEDDING-RUNTIME.md), whose slice R12 added the first two calls for repositories.

## Goals

1. **Chat models**: a format for GGUF files, with parts and an image projector, checked before they count as installed.
2. **Records**: list what is installed, and keep a record outside the shared folder.
3. **Adoption**: use the files of an existing folder where they are, without a download, a copy or a move.
4. **The whole life of a model**: list and discard partial downloads, check, repair, remove.
5. **Choice**: say whether a model fits this machine, and where it would run. Advice, never a refusal.
6. **Repositories**: search, facts before a download, and a manifest made from a repository.
7. **The models folder as a contract** that another program can follow.
8. Additions only. An application written for preview.4 compiles and behaves as before without a change.

## Non-goals

- Loading or running models, and which of them stay in memory ([inventory](RUNTIME-RESIDENCY-INVENTORY.md)).
- A queue of downloads, work in the background, notifications, settings, dialogs.
- Converting or quantising models. Running code from a repository.
- Reading the private formats of other programs (their manifests and databases). Adoption takes plain files.

## Hard constraints

| | Constraint | How the design keeps it | Test |
|---|---|---|---|
| C1 | Folders of today stay usable, also when a preview.4 process shares them | `model.json` only gets optional values, which older versions ignore. A model of a new format is `Incompatible` for them. No new work folder | `A_record_of_preview_4_is_read`, `An_older_reader_ignores_new_values` (M2) |
| C2 | Files of others are never deleted, moved or changed without a confirmation | adoption only reads; removal asks with the exact list of files, as `ConfirmReplaceAsync` does | `An_adopted_folder_is_byte_for_byte_the_same` (M5), `A_removal_does_not_cover_a_file_added_after_the_question` (M4) |
| C3 | Network only in `HuggingFaceClient`, only when it is called | every other new input is a local file or a value | `Only_an_installation_contacts_the_server` (exists), extended to every new call |
| C4 | The package needs the base library and `Abstractions` only | GGUF headers are read with an own reader; no llama.cpp and no ONNX Runtime | `The_package_needs_only_the_base_library_and_the_abstractions` (exists) |
| C5 | Nothing counts as installed before its checksums are right | new ways into the folder end in the same check; a header from a server never replaces it | `A_wrong_checksum_installs_nothing` (exists), repeated for GGUF and adoption |

## What exists today, and the gap

| Need | Today | Missing |
|---|---|---|
| Chat models | `EngineFormat` is a free text, so an application can install a GGUF file under a name of its own. `Chat.LlamaCpp` takes a path | a common name for the format; which file is the model, a part or the projector; a check of the content |
| A model outside the catalog | from a folder: `InstallFromDirectoryAsync`. For a download the application must write an `IModelCatalog` that changes | installing a manifest from a source |
| What is installed | `GetStatusAsync` for one id that is known | a list |
| Record | `model.json` in the folder of the model. Whoever can write there can write the checksums too | a record of the application |
| Existing files | a complete model in `<root>/<id>/` is taken over without a transfer when a manifest pins it; `model.json` is written into the folder | another place, another folder name, files without known checksums, no write access |
| Download: progress, resume | both exist: `ModelInstallProgress`, `.engine-downloads`, continued after a restart | the list of partial downloads, discarding one, that an installation waits for another one |
| Check | `GetStatusAsync(id, verifyContent: true)` | progress, and all damaged files instead of the first |
| Repair | installing again transfers only what is damaged | the intact files are **copied**, and free space for the whole model is asked for |
| Removal | none | everything |
| Repository | `ListFilesAsync` follows the pages of the list (at most 50, then it fails); `GetRepositoryAsync` has commit, licence, access; `ReadFileAsync` | search, facts of a GGUF repository, a manifest from chosen files |
| `X-Linked-ETag` | not read; a wrong file is noticed after its download | an early check |
| Locks | they work, and [PACKAGES.md](../PACKAGES.md) names two of them | a contract with modes, order and platforms |
| Choice by device | none | sizes, layers, a suggestion |

### Found while reading the code

These follow from the code and were not tried. They are corrections, need no new API except the last, and belong into the first slices.

1. `model.json` is read without a limit on its size, and it lies in a folder others can write to.
2. The check of a GGUF header in `Chat.LlamaCpp` allows 1,000,000 values of up to 64 KiB of text and keeps them. Only the size of the file limits
   the memory it needs.
3. The list of the files in a model's folder has no limit on number or depth.
4. `PartialDownloadLifetime = Timeout.InfiniteTimeSpan` looks like "never", but is minus one millisecond: the next start removes every
   partial download.
5. Repairing a small file of a model with a 20 GB file copies the 20 GB and needs that much free space.
6. `LlamaCppChatModel` loads its file again after an idle unload, inside an answer. The application cannot hold the `ModelFolderLease` around
   that load.

## 1. Formats and kinds

```csharp
public static class ModelFormats                                         // existing
{
    public const string GgufChat = "gguf-chat-1";                       // a GGUF model that writes text, for llama.cpp

    // Null: a format of the application.
    public static ModelKind? KindOf(string engineFormat);               // ModelKind of Abstractions: Embedding, Chat
}

public static class ModelFileRoles                                       // texts, so that an unknown one does no harm
{
    public const string Model = "model";
    public const string ModelPart = "model-part";                       // the second and further parts of a split GGUF model
    public const string Projector = "projector";                        // mmproj: reads images
    public const string Tokenizer = "tokenizer";
}

public sealed record ModelFile                                           // existing
{
    public string? Role { get; init; }                                  // null: not said, as in every manifest of today
}

public sealed record ModelManifest                                       // existing
{
    public ChatModelFacts? Chat { get; init; }                          // section 7
    public IReadOnlyDictionary<string, string> Properties { get; init; }    // data of the application; the engine never reads it
    public ModelFile? FileOf(string role);
}
```

**Rules for `gguf-chat-1`**, checked with the manifest: exactly one `model`; at most one `projector`; every one of these files ends in
`.gguf`; parts are named `…-00001-of-00003.gguf`, are complete and lie in one folder, because llama.cpp finds them by their names. Other
files are allowed.

**`SupportedEngineFormats` stays `[OnnxEmbedding]`.** An application that can run chat models adds `GgufChat`. Without it nothing changes, and a
chat model in a shared folder is `Incompatible`.

**One model, one quantisation.** `Q4_K_M` and `Q8_0` of one repository are two models with two ids: their files, sizes and answers differ.

**Embedding models in GGUF form** get no format yet: no package of the engine can run one. The name `gguf-embedding-1` is kept for it.

### Reading a GGUF header

```csharp
public static class GgufFile
{
    // Reads the header only. Throws ModelException (ModelFileUnsuitable) for a damaged one.
    public static ValueTask<GgufHeaderInfo> ReadAsync(string path, CancellationToken cancellationToken = default);
}

public sealed record GgufHeaderInfo(string Architecture)
{
    public ChatModelFacts Facts { get; init; }
    public bool IsProjector { get; init; }                              // architecture "clip"
    public bool HasVocabulary { get; init; }
    public bool HasChatTemplate { get; init; }
    public int Parts { get; init; }                                     // 1: not split
}
```

The reader is the one of `Chat.LlamaCpp`, moved to `src/Shared` and compiled into both packages, like the locks. It gets limits (section 9)
and reads the numbers of section 7. The installer runs it on every GGUF file **before** the model becomes visible: a file with the right
checksum can still be the wrong file. `Chat.LlamaCpp` keeps its own check at every load.

## 2. Installing

```csharp
public sealed class ModelInstaller                                       // existing
{
    // A model outside the catalog, from any source. The rules of InstallFromDirectoryAsync apply: it must not contradict the catalog.
    public ValueTask<ModelInstallResult> InstallAsync(
        ModelManifest manifest, IModelSource source, IProgress<ModelInstallProgress>? progress, CancellationToken cancellationToken);
}

public sealed record ModelInstallProgress                                // existing
{
    public string? File { get; init; }                                  // the file being checked or transferred
    public long ResumedBytes { get; init; }                             // of DoneBytes: not transferred now, they were there
}

public enum ModelInstallStep { Checking, Transferring, Finished, Waiting }   // Waiting is new, at the end

public sealed record ModelInstallerOptions                               // existing
{
    public long? MaxModelBytes { get; init; }                           // null: only the free space counts, as today
    public TimeSpan InUseTimeout { get; init; }                         // 30 seconds; internal today
}
```

- **`Waiting`** is reported while another installation of the model runs, or while an application still uses it. Today such an installation
  looks as if it hangs. `ResumedBytes` lets an application show a speed that is not wrong after a resume.
- **Pausing is cancelling.** The partial download stays, as today, and the next installation continues it. There is no second mechanism.
- **Speed, remaining time, retries and the number of downloads at once** are up to the application. The engine never tries again by itself.

### Partial downloads

```csharp
public sealed class ModelInstaller
{
    public ValueTask<IReadOnlyList<ModelPartialDownload>> ListDownloadsAsync(CancellationToken cancellationToken = default);

    // False: there is none. ModelInUse: an installation of the model is running; cancel it first.
    public ValueTask<bool> DiscardDownloadAsync(string modelId, CancellationToken cancellationToken = default);
}

public sealed record ModelPartialDownload(string ModelId, long DoneBytes, DateTimeOffset LastWritten)
{
    public ModelManifest? Model { get; init; }                          // null: started by an older version
    public string? Application { get; init; }                           // who started it
    public bool IsRunning { get; init; }                                // in this or another process
}
```

- Today `.engine-downloads/<id>` holds only files named by checksum, so nobody can say after a restart what a partial download of a model outside
  the catalog was. The installer adds `download.json` with the manifest. Older versions ignore and remove it with the folder.
- **`Model` is a claim.** The file lies in the shared folder. It is checked like every manifest and must not contradict the catalog, but for a
  model outside the catalog an application continues with the manifest of its own record (section 3) when it has one.
- `PartialDownloadLifetime = Timeout.InfiniteTimeSpan` means "never" from now on.

## 3. Records

```csharp
public sealed class ModelInstaller
{
    // Every model in the folder and every adopted one. Compares names and sizes, no checksums.
    public ValueTask<IReadOnlyList<ModelEntry>> ListModelsAsync(CancellationToken cancellationToken = default);
}

public sealed record ModelEntry(ModelStatus Status)
{
    public ModelRecord? Record { get; init; }                           // null: a folder without a record; AdoptAsync can take it
    public ModelProof Proof { get; init; }
    public long SizeBytes { get; init; }                                // what lies there, including files that are not part of the model
}

// What the checksums of a model are compared with. The strongest one that knows the model counts.
public enum ModelProof { None, SharedRecord, OwnRecord, Catalog }

public enum ModelOrigin { Installed, Found, Adopted }

public sealed record ModelRecord(ModelManifest Model, string Folder, ModelOrigin Origin)
{
    public bool LicenceAccepted { get; init; }
    public string? InstalledBy { get; init; }
    public DateTimeOffset? RecordedAt { get; init; }
}

public interface IModelRecordStore                                       // of the application, outside the shared folder
{
    ValueTask<IReadOnlyList<ModelRecord>> ReadAllAsync(CancellationToken cancellationToken = default);
    ValueTask<ModelRecord?> ReadAsync(string modelId, CancellationToken cancellationToken = default);
    ValueTask SaveAsync(ModelRecord record, CancellationToken cancellationToken = default);
    ValueTask RemoveAsync(string modelId, CancellationToken cancellationToken = default);
}

public sealed class JsonModelRecordStore : IModelRecordStore             // one file, written in one step
{
    public JsonModelRecordStore(string path);
}

public sealed record ModelInstallerOptions                               // existing
{
    public IModelRecordStore? Records { get; init; }                    // null: model.json only, as today
}
```

- **Why a second record.** `model.json` tells other applications what a folder holds. It proves nothing against a program that changes both a
  model and its record. A record outside the folder does. For models outside the catalog this is the only proof.
- **Order:** catalog, own record, `model.json`. A model that is in none of them has `ModelProof.None`.
- `model.json` is still written for every installed model, because other applications need it. The own record is saved after the model is
  visible. When a process dies in between, the next installation finds the model complete and saves the record.
- **A damaged own record is an error** (`ModelRecordsUnreadable`), not an empty one. Going on with `model.json` would silently take the weaker proof.
  This differs from the JSON stores for speeds and calibrations, where a loss costs only time.
- Every record is checked like a manifest when it is read, whoever stored it. `Folder` is an absolute path: it appears in no message, event
  or log of the engine.
- A folder without a record is listed with the state it has today (`Corrupt`). Names that are no valid id are listed too, with `Status.ModelId`
  as the name of the folder; only `AdoptAsync` accepts them, under a valid id.

`IModelFileRecords` of `Embeddings.Onnx` stays for applications without this package. Who uses `ModelInstaller` does not need it: the installer is
an `IEmbeddingModelSource` and also finds adopted models.

## 4. Adopting an existing folder

```csharp
public sealed class ModelInstaller
{
    // Reads the files where they are and records them. Writes nothing into their folder. Needs ModelInstallerOptions.Records.
    public ValueTask<ModelInstallResult> AdoptAsync(
        ModelAdoption adoption, IProgress<ModelInstallProgress>? progress = null, CancellationToken cancellationToken = default);
}

public sealed record ModelAdoption(string ModelId, string Folder)
{
    // What the files must be. Null: the catalog's model of this id; without one, the checksums are computed from Files.
    public ModelManifest? Manifest { get; init; }

    // For computed checksums:
    public string? EngineFormat { get; init; }
    public IReadOnlyList<ModelFileChoice> Files { get; init; } = [];
    public ModelLicence? Licence { get; init; }
    public string? DisplayName { get; init; }
}

public sealed record ModelFileChoice(string Path, string? Role = null);
```

| Rule | Why |
|---|---|
| The folder can be anywhere, with any name | files from another program, a second disk, a read-only network folder |
| Nothing is written, moved or locked there | they belong to somebody else (C2). The locks of an adopted model are in the engine's own folder, under its id |
| Files are named one by one; the engine does not guess the model file | a folder can hold several models. A program that stores files by checksum works too: `Folder` is its store, `Path` the name in it |
| Links are refused, for the folder and for each file | a link can point elsewhere tomorrow. The application passes the real path |
| Every file is read once: checksum, and the header of a GGUF file | the same check as for a download (C5), with progress |
| Computed checksums prove only that nothing changed **since the adoption** | nobody knows where the files came from. `Repository` and `Revision` stay null |
| `Licence` is required for computed checksums | "unknown" is a valid name, but the application has to say it. `AcceptLicenceAsync` is asked as for an installation |

**Later:**

- **A changed or missing file** makes the model `Corrupt`. The engine never repairs an adopted folder: the application adopts again or installs the
  model normally. An installation goes to `<root>/<id>`, takes over the record, and leaves the adopted files alone.
- **Removing** an adopted model removes the record, never a file.
- **On Windows** the lease keeps the files open, so no program can change them while they are loaded. Elsewhere a program that does not know the
  engine can.
- An id that is already installed or adopted elsewhere is refused with `ModelIdTaken`.

A complete model in `<root>/<id>/` can still be taken over without `Records`, through `InstallFromDirectoryAsync` with that folder, as today.

## 5. Checking, repairing, removing

```csharp
public sealed class ModelInstaller
{
    // Reads every byte of the model. Unlike GetStatusAsync it reports progress and does not stop at the first damaged file.
    public ValueTask<ModelCheckResult> CheckAsync(
        string modelId, IProgress<ModelInstallProgress>? progress = null, CancellationToken cancellationToken = default);

    public ValueTask<ModelRemoval> RemoveAsync(string modelId, CancellationToken cancellationToken = default);
}

public sealed record ModelCheckResult(ModelStatus Status, IReadOnlyList<ModelFile> Damaged)
{
    public long BytesToTransfer { get; }                                // what a repair would download
}

public sealed record ModelRemoval(string ModelId, bool Removed, long FreedBytes);

public sealed record ModelRemovalQuestion(string ModelId, IReadOnlyList<string> OtherFiles, string? InstalledBy);

public sealed record ModelInstallerOptions                               // existing
{
    public Func<ModelRemovalQuestion, CancellationToken, ValueTask<bool>>? ConfirmRemoveAsync { get; init; }
}
```

**Repair** stays `InstallAsync`. For a model outside the catalog the manifest comes from its record. Intact files are no longer copied: they get a
second name in the staging folder with `File.CreateHardLink`, and where the file system has no hard links they are copied as today. The free
space that is asked for then covers only the damaged files. The new folder still appears in one rename.

**Removal**, step by step:

1. Take the lock of the installation, then the lock of use. While somebody uses the model it waits for `InUseTimeout` and then fails with
   `ModelInUse`. The application unloads its own model first.
2. Files that are not part of the model, or a model another application installed, need `ConfirmRemoveAsync`. Without it nothing is removed
   (`ModelFolderHasOtherFiles`). If the files change until then, it fails.
3. Rename `<root>/<id>` to `.engine-staging/<id>`: from here on the model is gone for everybody.
4. Delete it there, then the own record. When the process dies, the next start deletes the rest, also when that is a preview.4 process: it
   already empties this folder. `.replaced` would be wrong, because the next start puts its content back.

An id that is not installed gives `Removed = false`. A partial download stays; `DiscardDownloadAsync` removes it. Whether anything still needs the
model, for example an index with its vectors, only the application knows.

## 6. Opening, also for chat models

```csharp
public enum ModelContentCheck
{
    EveryTime,          // as today
    WhenChanged,        // computed once by this installer, again when size, time or identity of a file changed
}

public sealed record ModelInstallerOptions                               // existing
{
    public ModelContentCheck ContentCheck { get; init; } = ModelContentCheck.EveryTime;
}

public sealed class ModelInstaller
{
    // OpenModelAsync with the progress of the check.
    public ValueTask<ModelFolderLease?> OpenModelWithProgressAsync(
        string modelId, IProgress<ModelInstallProgress> progress, CancellationToken cancellationToken = default);
}

public sealed record LlamaCppModelOptions                                // existing; in Chat.LlamaCpp
{
    // Called before every read of the files; the result is held until the weights leave the memory. Null: ModelPath is opened as it is.
    public Func<CancellationToken, ValueTask<ModelFolderLease?>>? OpenFilesAsync { get; init; }
}
```

```csharp
var options = new LlamaCppModelOptions(Path.Combine(folder, manifest.FileOf(ModelFileRoles.Model)!.Path))
{
    OpenFilesAsync = ct => installer.OpenModelAsync(manifest.Id, ct),
};
```

- With `OpenFilesAsync` a chat model gets what `OnnxEmbeddingProvider` has: the check before every load, also after an idle unload, and no
  replacement meanwhile. `ModelPath` and `ProjectorPath` must be among `CheckedFiles`. The lease is held as long as the weights, because
  llama.cpp can map the file and read it later.
- `Chat.LlamaCpp` gets no reference to `Models`: `ModelFolderLease` is in `Abstractions`.
- **What the check costs.** One desktop computer computes SHA-256 at about 1.6 GB per second in one thread (OpenSSL, data in memory). A model of
  20 GB therefore takes about 13 seconds at every load, and more when the disk is slower. `WhenChanged` saves this for a chat model that is
  unloaded when idle. The price: a program that changes a file and restores its time is not noticed until the application starts again.
  Question 5.

## 7. Does it fit, and where

```csharp
public sealed record ChatModelFacts                                      // from the catalog or a GGUF header; every value can be missing
{
    public int? ContextTokens { get; init; }                            // trained for
    public int? Layers { get; init; }
    public int? KeyValueHeads { get; init; }
    public int? HeadSize { get; init; }
    public int? SlidingWindowTokens { get; init; }
    public double? SlidingWindowShare { get; init; }                    // share of the layers that use it
    public long? Parameters { get; init; }
    public string? Quantization { get; init; }

    public long? CacheBytes(int contextTokens);                         // null: a value is missing
}

public sealed record ModelMachine                                        // what the application measured; null: not known
{
    public long? FreeMemoryBytes { get; init; }
    public IReadOnlyList<ModelGpu> Gpus { get; init; } = [];
}

public sealed record ModelGpu(string Id, long? FreeBytes)                // Id as in GpuAdapter.Id
{
    public bool SharesSystemMemory { get; init; }
}

public sealed record ModelUse
{
    public int ContextTokens { get; init; } = 4096;
    public int ParallelAnswers { get; init; } = 1;
}

public enum ModelPlacementKind { Unknown, Gpu, GpuAndCpu, Cpu, TooLarge }

public sealed record ModelPlacement(ModelPlacementKind Kind)
{
    public string? GpuId { get; init; }
    public int GpuLayers { get; init; }                                 // for LlamaCppModelOptions; int.MaxValue: all
    public long GpuBytes { get; init; }
    public long MemoryBytes { get; init; }
}

public static class ModelAdvisor
{
    public static ModelPlacement Place(ModelManifest model, ModelMachine machine, ModelUse? use = null);

    // Models that fit whole on a GPU first, then split, then on the processor; within each, the largest first. Nothing is left out.
    public static IReadOnlyList<(ModelManifest Model, ModelPlacement Placement)> Rank(
        IEnumerable<ModelManifest> models, ModelMachine machine, ModelUse? use = null);
}
```

- **Pure functions**: no device, file or clock. The application passes what it measured. `LlamaCppGpus.List` gives the ids and the size of each
  GPU, not what is free, and the engine cannot read free graphics memory on every platform.
- **Advice only.** The installer never asks it. A model that is `TooLarge` can be installed: memory can be added, the estimate can be wrong, and
  a user may accept a slow model. An application asked for exactly that.
- **The estimate**: weights, plus the cache per answer (2 values × heads × head size × 2 bytes × tokens × layers, a sliding window counted at its
  size), plus a fixed amount per model and per answer. For `GpuAndCpu` the weights and the cache are split evenly over the layers. It is too
  high for models with a compressed cache or recurrent layers. Without the facts the size of the files and a share per context are used.
  The constants are not a promise and can improve in any version.
- **One GPU.** `Chat.LlamaCpp` never splits a model across several, so neither does the advice. Embedding models are never `GpuAndCpu`.
- An integrated GPU counts against the memory of the computer, not in addition to it.

Starting a GPU safely, the real number of layers after a load, and one budget for several models are proposals of the
[inventory](RUNTIME-RESIDENCY-INVENTORY.md) and are not repeated here.

## 8. Hugging Face

```csharp
public sealed class HuggingFaceClient                                    // existing
{
    // Follows the pages of the result until MaxResults. Each page is one request, sent when it is needed.
    public IAsyncEnumerable<HuggingFaceSearchHit> SearchAsync(HuggingFaceSearch search, CancellationToken cancellationToken = default);

    // A manifest for chosen files, pinned to the commit. Transfers only small files without a stated checksum.
    public Task<ModelManifest> PinAsync(HuggingFacePin pin, CancellationToken cancellationToken = default);
}

public sealed record HuggingFaceSearch(string Text)
{
    public IReadOnlyList<string> Tags { get; init; } = [];              // "gguf", "onnx", a language, a licence
    public HuggingFaceSort Sort { get; init; }                          // Downloads, Likes, LastModified
    public int MaxResults { get; init; } = 100;                         // at most 1,000
}

public sealed record HuggingFaceSearchHit(string Id)
{
    public string? Licence { get; init; }
    public bool RequiresAccess { get; init; }
    public long Downloads { get; init; }
    public DateTimeOffset? LastModified { get; init; }
    public HuggingFaceGguf? Gguf { get; init; }
}

public sealed record HuggingFaceGguf(string? Architecture, int? ContextTokens, long? Parameters);

public sealed record HuggingFaceRepository                               // existing
{
    public HuggingFaceGguf? Gguf { get; init; }
}

public sealed record HuggingFacePin(string ModelId, string Repository, string EngineFormat, IReadOnlyList<ModelFileChoice> Files)
{
    public string Revision { get; init; } = "main";                     // resolved to the commit
    public ModelLicence? Licence { get; init; }                         // null: what the repository states, with RequiresAcceptance
}
```

**What was asked for and exists already:** `ListFilesAsync` follows all pages of a file list, and `GetRepositoryAsync` (slice R12) has commit, licence
and access. New here are search, the facts of a GGUF repository and the manifest.

The embedding runtime page left search out until an application asks for it; that has happened.

**`PinAsync`.** Hugging Face states a SHA-256 only for large files. For the others the list has a git id, which is another hash. `PinAsync`
reads such a file (at most 10 MiB) and computes the checksum. The manifest says what the repository contained **at that moment**; it does not say that the
content is good. A repository that states no licence, or several, needs one from the application.

**`X-Linked-ETag`.** The first answer to a download names the checksum of the file, before the redirect to the server that delivers it.

- When it is a SHA-256 (64 digits) and another one than the manifest pins, the download fails at once with `ModelFileCorrupt`, instead of after
  gigabytes. `X-Linked-Size` is compared in the same way. A partial download stays.
- For small files the header has the git id (40 digits, seen on 2026-12-23). That, a missing header and every other form count as "says nothing", so
  mirrors keep working.
- Only the answer of `BaseAddress` counts, never that of a host it redirects to.
- It can only refuse. The checksum of the received bytes is always computed (C5).

**Too many requests.** Hugging Face allowed 500 requests in 5 minutes without an account on 2026-12-23. An answer 429 stays `ModelDownloadFailed` and
gets the argument `RetryAfterSeconds` when the server says it. The engine does not wait by itself.

**Everything in an answer was written by strangers.** Names, architectures and tags are cut to a length and checked against the characters
allowed for them; an entry that does not fit is left out. The chat template in the answer is not passed on.

## 9. Hostile files

Limits for [LIMITS.md](../LIMITS.md). All are fixed except where an option is named. A file above one is refused, never read in part.

| What | Limit | Today |
|---|---|---|
| `model.json`, `download.json`, a manifest given as JSON | 4 MiB | none |
| Files of a manifest | 1,000 | same |
| `Properties` of a manifest | 50; names of 100, values of 4,000 characters | |
| Size of a model | `MaxModelBytes`; without it 1 PiB and the free space | the same without the option |
| Files in the folder of a model that is replaced or removed | 10,000, in 32 levels | none |
| GGUF: length of the header | 128 MiB | the size of the file |
| GGUF: values and tensors | 100,000 each | 1,000,000 each |
| GGUF: text that is kept in memory | 16 MiB for all values together; vocabularies are counted, not kept | 64 KiB for each value |
| GGUF: context, layers, heads, head size, window | 1 to 100,000,000, otherwise "not known"; products are checked for overflow | |
| Search | 1,000 hits, 50 pages, 8 MiB for each page | 50 pages and 8 MiB for lists |
| `PinAsync`: a file without a stated checksum | 10 MiB | |
| Records of an application (`JsonModelRecordStore`) | 64 MiB | |

The numbers for GGUF are chosen from the shape of the format, not measured. M2 reads the headers of all models of the catalog and of the largest
vocabularies it can find, and raises a limit that is close.

**What this does not do.** A header that passes can still be made to attack llama.cpp; LIMITS.md says so today and keeps saying it. A checksum proves
that a file is the one that was pinned, not that it is harmless. Chat templates are data for llama.cpp's own renderer and are never run by this
package.

## 10. The models folder as a contract

A new page `docs/MODELS-FOLDER.md` describes what other programs may rely on, and
[API-COMPATIBILITY.md](../API-COMPATIBILITY.md) lists it as part of the public API. The content is what the code does today:

| Path below the root | Content | Who holds it, and how |
|---|---|---|
| `<id>/` | a model. Complete whenever it exists | |
| `<id>/model.json` | the record: manifest, licence accepted, installed by, found | written before the folder appears, or replaced in one step |
| `.locks/<id>.lock` | empty | **alone**, during an installation, a removal or the discarding of a download |
| `.locks/use/<id>.lock` | empty | **shared** while files of the model are open; **alone** while its folder is renamed |
| `.engine-staging/<id>/` | an unfinished installation or removal | only with `.locks/<id>.lock`; deleted at the next start |
| `.engine-downloads/<id>/` | partial files and `download.json` | only with `.locks/<id>.lock` |
| `.replaced/<id>/` | the previous version between two renames | only with both locks; goes back when `<id>/` is missing |

- **Order:** first `.locks/<id>.lock`, then `.locks/use/<id>.lock`. Who only reads takes the second alone.
- **Windows:** the lock file is open for reading and shared for reading, or open for reading and writing and shared with nobody.
  **Linux and macOS:** `flock`, shared or exclusive, on the open file.
- Lock files are never deleted: on Linux and macOS two processes could then hold two locks of the same name. The system frees the locks of a
  process that ends.
- A file system without locks, as some network folders are, gives no protection between processes.
- Names and meaning stay. A layout that needs others gets new names, so an old program never misreads it.

```csharp
public static class ModelFolderLocks                                     // for a program with an installer or a loader of its own
{
    public static ValueTask<IDisposable> UseAsync(string root, string modelId, CancellationToken cancellationToken = default);
    public static IDisposable? TryInstall(string root, string modelId);     // null: held by somebody
    public static IDisposable? TryReplace(string root, string modelId);     // null: the model is in use
}
```

## 11. Catalog

```csharp
public sealed class ModelCatalog                                         // existing
{
    public static ModelCatalog BuiltInChat { get; }                     // chat models tested with Chat.LlamaCpp

    // A list of manifests as JSON, the form of the built-in catalogs.
    public static ModelCatalog Parse(ReadOnlySpan<byte> utf8Json);
}
```

- **`BuiltIn` does not change.** Applications show it as a list of embedding models. Both together:
  `new ModelCatalog([.. ModelCatalog.BuiltIn.Models, .. ModelCatalog.BuiltInChat.Models])`.
- **What an entry needs:** a repository at a commit, checksums and sizes, the licence as read in the repository, `ChatModelFacts` compared with
  the header of the file, and an answer from the real model through `Chat.LlamaCpp`. A script makes and checks an entry; a person reads the
  licence.
- **What it does not contain:** recommendations, descriptions, languages, sampling values. They are opinions or texts for people. An application
  adds them in `Properties` or in a list of its own by id.
- The catalog is part of the package. The engine never fetches a newer one. An application can ship or download its own and use `Parse`.

## What stays in the application

| Subject | The engine gives | The application decides |
|---|---|---|
| Consent | asks before a licence, a replacement, a removal | the dialog, who may accept, the proof of acceptance |
| Downloads | one installation with progress | queue, number at once, retries, time of day, notifications, audit |
| Network | allowed hosts, HTTPS, no token for other hosts | the `HttpClient`: proxy, certificates, refusing private addresses; storage of the token |
| Models offered | the catalogs, search | which are offered, recommended or forbidden |
| Device | advice from given numbers | measuring free memory, the choice, what happens when it fails |
| Memory | | which models are loaded, when they leave |
| Existing files | adoption | finding the folders of other programs; asking the user |
| Removal | removes the files safely | whether an index, a setting or a conversation still needs the model |

## Behaviour and error codes

New codes in `EngineMessageCodes`, each with an English default text. An existing code keeps its meaning.

| Code | When | What an application does |
|---|---|---|
| `ModelFileUnsuitable` | the checksum is right, but the file does not fit the format (`File`, `Reason`) | choose another file |
| `ModelTooLarge` | above `MaxModelBytes` | say so |
| `ModelIdTaken` | an adoption under an id that is in use | another id, or remove the first |
| `ModelRecordsUnreadable` | the own record is damaged | restore it, or start a new one |

One new event for `IEngineEventSink`: `ModelRemoved(string ModelId, long FreedBytes)`. `ModelInstallFinished` is also published for adoptions, with 0
transferred bytes. Neither has a path or an address. Messages name files relative to their model, as today.

**What an existing application can notice without changing anything:** the step `Waiting`; `role` and other optional values in new `model.json` files;
`ToString()` and the equality of the extended records; less copying in a repair; damaged records and GGUF headers above the new limits are
refused; an infinite `PartialDownloadLifetime` keeps downloads.

## Data and format impact

| | Changes? |
|---|---|
| Index format, stored vectors | no. No index rebuild is required |
| `model.json` | optional values only. Read by preview.4, and files of preview.4 are read |
| Layout and locks | no change; `download.json` is new |
| New files | the record store, at a path of the application |

## Packages

| Package | Gets |
|---|---|
| `ContextIndex.Engine.Models` | everything except the two lines below |
| `ContextIndex.Engine.Chat.LlamaCpp` | `LlamaCppModelOptions.OpenFilesAsync`; its GGUF reader moves to `src/Shared` |
| `ContextIndex.Engine.Abstractions` | four error codes |

No new package, no new dependency, no native file. The chat catalog adds a few KiB.

## Tests

| Where | What |
|---|---|
| any machine, CI on every platform | everything with small made-up GGUF files, the fake server and the fake disk of today |
| | each step of a removal and an adoption with a process that dies there; two processes at once, with the second program of the tests (`Models.OtherApp`) |
| | **a folder shared with the published preview.4**: both install, read, repair and remove in turn. This is the test for C1 |
| | hostile input: headers that lie about lengths, endless lists, a `model.json` of 1 GB (sparse file), folders in folders, links in every place, records with `..` |
| | the server: `X-Linked-ETag` right, wrong, of 40 digits, missing, only on the redirected host; pages without end; 429 with and without a time |
| | placement as a table of numbers |
| with network, by hand before a release | search, `PinAsync` and the first bytes of one download at the real server; every entry of both catalogs |
| Windows with a GPU, by hand | every chat model of the catalog: load, one answer, and the estimate against the memory really used. The result goes to [MEASUREMENTS.md](../MEASUREMENTS.md) |
| file systems | hard links on NTFS, ext4 and APFS in CI. exFAT and a network folder by hand: the copy takes over |

Existing tests of the package stay green **unchanged** in every slice. A slice that has to edit one is not additive.

## Order of implementation

Each slice can be merged alone. Lines are rough estimates of code plus tests.

| Slice | Content | Needs | Lines | New API lines | Risk |
|---|---|---|---|---|---|
| M1 | folder contract, `ModelFolderLocks`, limits for records and folders, infinite lifetime, `InUseTimeout` (9, 10) | | 200 + 300 | about 5 | low |
| M2 | `gguf-chat-1`, roles, `GgufFile`, check before the model appears (1, 9) | M1 | 450 + 600 | about 45 | medium: hostile files; a limit that is too low refuses a good model |
| M3 | installing a manifest from a source, partial downloads, `Waiting`, `MaxModelBytes` (2) | M1 | 250 + 350 | about 25 | low |
| M4 | `ListModelsAsync`, `CheckAsync`, `RemoveAsync` (3, 5) | M1 | 350 + 500 | about 50 | **high: it deletes files** |
| M5 | record store, adoption (3, 4) | M2, M4 | 450 + 600 | about 60 | high: what counts as proof must have no gap |
| M6 | repair without a copy (5) | | 120 + 200 | 0 | medium: file systems |
| M7 | `ContentCheck`, progress when opening, `OpenFilesAsync` (6) | | 200 + 300 | about 8 | medium: lifetime of a lease in a chat model |
| M8 | `X-Linked-ETag`, search, repository facts, `PinAsync`, `RetryAfterSeconds` (8) | M2 for the types | 350 + 450 | about 60 | low |
| M9 | `ModelAdvisor` (7) | M2 | 250 + 250 | about 45 | low: wrong advice, no wrong data |
| M10 | `BuiltInChat`, `Parse`, the script for entries (11) | M2, M9 | 150 + 150, and data | 2 | low in code; needs real models and licences read by a person |

M1, M6 and M7 can start at once and in parallel. M3 and M4 follow M1; M2 can run beside them. By use to an application: M1, M2, M3, M4 (chat
models can be installed and removed), M8, M7, M5, M9, M6, M10.

## Entries for `PublicAPI.Unshipped.txt`

All members are additive. Nothing is removed or changed, and `PublicAPI.Shipped.txt` stays empty until 0.1.0. Members of records that the analyzer
generates are left out. The new overload of `InstallAsync` has no optional parameters, because RS0026 allows them on one overload only.
`OpenModelWithProgressAsync` has a name of its own: as a longer overload, RS0027 would take the default value from the existing method.
Everything is in `Models` unless a package is named.

| Member | Slice |
|---|---|
| `ModelFolderLocks`, `static .UseAsync(…) -> ValueTask<IDisposable!>`, `static .TryInstall(string! root, string! modelId) -> IDisposable?`, `static .TryReplace(…) -> IDisposable?`; `ModelInstallerOptions.InUseTimeout.get -> TimeSpan` | M1 |
| `const ModelFormats.GgufChat = "gguf-chat-1" -> string!`, `static ModelFormats.KindOf(string! engineFormat) -> ModelKind?`; `ModelFileRoles` with `Model`, `ModelPart`, `Projector`, `Tokenizer`; `ModelFile.Role.get -> string?` | M2 |
| `ModelManifest.Chat.get -> ChatModelFacts?`, `.Properties.get -> IReadOnlyDictionary<string!, string!>!`, `.FileOf(string! role) -> ModelFile?`; `ChatModelFacts` with its values and `.CacheBytes(int contextTokens) -> long?` | M2 |
| `GgufFile`, `static .ReadAsync(…) -> ValueTask<GgufHeaderInfo!>`; `GgufHeaderInfo` | M2 |
| Abstractions: `const EngineMessageCodes.ModelFileUnsuitable` | M2 |
| `ModelInstaller.InstallAsync(ModelManifest! manifest, IModelSource! source, IProgress<ModelInstallProgress!>? progress, CancellationToken cancellationToken) -> ValueTask<ModelInstallResult!>` | M3 |
| `ModelInstaller.ListDownloadsAsync(…) -> ValueTask<IReadOnlyList<ModelPartialDownload!>!>`, `.DiscardDownloadAsync(…) -> ValueTask<bool>`; `ModelPartialDownload`; `ModelInstallStep.Waiting = 3`; `ModelInstallProgress.File.get -> string?`, `.ResumedBytes.get -> long`; `ModelInstallerOptions.MaxModelBytes.get -> long?` | M3 |
| Abstractions: `const EngineMessageCodes.ModelTooLarge` | M3 |
| `ModelInstaller.ListModelsAsync(…) -> ValueTask<IReadOnlyList<ModelEntry!>!>`; `ModelEntry`; `ModelRecord`; `ModelOrigin` (`Installed = 0`, `Found = 1`, `Adopted = 2`); `ModelProof` (`None = 0`, `SharedRecord = 1`, `OwnRecord = 2`, `Catalog = 3`) | M4 |
| `ModelInstaller.CheckAsync(…) -> ValueTask<ModelCheckResult!>`, `.RemoveAsync(…) -> ValueTask<ModelRemoval!>`; `ModelCheckResult`, `ModelRemoval`, `ModelRemovalQuestion`; `ModelInstallerOptions.ConfirmRemoveAsync.get`; `ModelRemoved` | M4 |
| `IModelRecordStore`, `.ReadAllAsync(…)`, `.ReadAsync(…)`, `.SaveAsync(…)`, `.RemoveAsync(…)`; `JsonModelRecordStore`, `.JsonModelRecordStore(string! path) -> void`; `ModelInstallerOptions.Records.get -> IModelRecordStore?` | M5 |
| `ModelInstaller.AdoptAsync(…) -> ValueTask<ModelInstallResult!>`; `ModelAdoption` | M5 |
| Abstractions: `const EngineMessageCodes.ModelIdTaken`, `.ModelRecordsUnreadable` | M5 |
| `ModelContentCheck` (`EveryTime = 0`, `WhenChanged = 1`), `ModelInstallerOptions.ContentCheck.get`, `ModelInstaller.OpenModelWithProgressAsync(string! modelId, IProgress<ModelInstallProgress!>! progress, CancellationToken cancellationToken = default) -> ValueTask<ModelFolderLease?>` | M7 |
| Chat.LlamaCpp: `LlamaCppModelOptions.OpenFilesAsync.get -> Func<CancellationToken, ValueTask<ModelFolderLease?>>?` | M7 |
| `HuggingFaceClient.SearchAsync(…) -> IAsyncEnumerable<HuggingFaceSearchHit!>!`, `.PinAsync(…) -> Task<ModelManifest!>!`; `HuggingFaceSearch`, `HuggingFaceSearchHit`, `HuggingFaceSort` (`Downloads = 0`, `Likes = 1`, `LastModified = 2`), `HuggingFaceGguf`, `HuggingFacePin`; `HuggingFaceRepository.Gguf.get` | M8 |
| `ModelFileChoice` | M5 or M8, whichever comes first |
| `ModelAdvisor`, `static .Place(…) -> ModelPlacement!`, `static .Rank(…)`; `ModelMachine`, `ModelGpu`, `ModelUse`, `ModelPlacement`, `ModelPlacementKind` (`Unknown = 0`, `Gpu = 1`, `GpuAndCpu = 2`, `Cpu = 3`, `TooLarge = 4`) | M9 |
| `static ModelCatalog.BuiltInChat.get -> ModelCatalog!`, `static ModelCatalog.Parse(ReadOnlySpan<byte> utf8Json) -> ModelCatalog!` | M10 |

## Documentation

`docs/MODELS-FOLDER.md` is new (M1). `docs/PACKAGES.md`, "Installing models", gets chat models, records, adoption, removal and placement;
`docs/LIMITS.md` the table of section 9; `docs/API-COMPATIBILITY.md` the folder; `docs/PROVENANCE.md` a row for each part that is imported;
`CHANGELOG.md` one entry per slice with "No index rebuild is required". One sample: find a chat model that fits, install it, ask it a
question.

## Options that were considered

| | Shape | Why not |
|---|---|---|
| A | a package of its own for chat models | the installer, the locks and the client would be the same code twice, and two packages would write into one folder |
| B | adoption that moves the files into the engine's layout | breaks the program they belong to, needs write access and, across disks, the space twice |
| C | adoption that writes `model.json` into the foreign folder | the same objection, smaller: another program may delete, copy or refuse files it does not know |
| D | adoption that finds the folders of known programs | the engine would have to follow their private formats |
| E | a removal that deletes in place | a process that dies in the middle leaves half a model that looks installed |
| F | one database for all records instead of `model.json` | other applications could not read it, and the folders of today would lose their record |
| G | refusing a model that does not fit the memory | the numbers are estimates, and an application could not override it |
| H | trusting `X-Linked-ETag` instead of computing the checksum | it says what the server means to send, not what arrived |
| I | a state "paused" for downloads | a partial download that nobody runs is exactly that |

## Open questions

1. **Should the engine ship a catalog of chat models?** (a) yes, as `BuiltInChat`, small (three to five models from under 1 to about 8 billion
   parameters), only with licences that need no special acceptance; (b) no, only the types, and every application brings its list.
   Recommendation: (a). A beginner needs one model that is known to work, and a small list can be kept tested. It comes last (M10), so (b) is what
   the first previews have anyway.
2. **Where does an own record live, and is it required?** (a) optional (`Records`), required only for adoption; (b) required for every
   model outside the catalog. Recommendation: (a). (b) would break applications of today, and `ModelProof` shows the difference.
3. **Adoption of files without known checksums?** (a) allowed: they are computed, and the model is protected against changes from then on; (b) only
   files that a manifest or the catalog pins. Recommendation: (a). Most existing chat models are such files. The record says `Adopted`
   and names no repository.
4. **What does a removal do with a model that another application installed?** (a) it asks with `ConfirmRemoveAsync`; (b) it always refuses.
   Recommendation: (a), the same rule as for a replacement. Without the callback nothing of others is removed.
5. **The checksum before every load of a large model?** (a) `EveryTime` stays the default and `WhenChanged` can be chosen; (b) `WhenChanged` becomes the
   default for `gguf-chat-1`; (c) no choice. Recommendation: (a). A weaker check should be a decision of the application, not a surprise.
6. **The lock layout: only a document, or also `ModelFolderLocks`?** (a) both; (b) the document alone. Recommendation: (a). The modes differ
   between the systems, and a mistake there shows only when a model is damaged.
7. **Search in this package?** (a) yes, small as described; (b) no, applications call the API of Hugging Face themselves. Recommendation: (a). An
   application asked for it, and paging, limits and the token rules exist here already. Filters beyond text, tags and order stay outside.
8. **Is `X-Linked-ETag` checked always?** (a) always when the header has a SHA-256; (b) as an option. Recommendation: (a). A wrong value means
   that the download would fail at its end.
9. **One preview or several?** (a) all slices together; (b) three steps: M1 to M4 with M8; then M5 to M7; then M9 and M10. Recommendation: (b). The
   first step already lets an application install, list and remove chat models, and adoption gets more time for its tests.
