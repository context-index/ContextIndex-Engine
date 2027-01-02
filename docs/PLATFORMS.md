<!-- Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026-2027 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Platforms

Every package is managed .NET code for any processor. What limits a platform are the native libraries that a package, or the host for it,
brings. This page lists them and says what is tested and what is only expected.

## Supported platforms

| Package | win-x64 | win-arm64 | linux-x64 | linux-arm64 | osx-arm64 | osx-x64 | Native library |
|---|---|---|---|---|---|---|---|
| `ContextIndex.Engine.Abstractions`, `ContextIndex.Engine` | yes | yes | yes | yes | yes | yes | none (calls the operating system) |
| `ContextIndex.Engine.Analyzers.Documents` | yes | yes | yes | yes | yes | yes | none |
| `ContextIndex.Engine.Analyzers.Pdf` | yes | yes | yes | yes | yes | yes | none (PdfPig is managed) |
| `ContextIndex.Engine.Analyzers.Code` | yes | yes | yes | yes | yes | yes | TreeSitter, comes with the package |
| `ContextIndex.Engine.Models`, `ContextIndex.Engine.Chat`, `ContextIndex.Engine.Chat.OpenAICompatible`, `ContextIndex.Engine.Scheduling`, `ContextIndex.Engine.Hosting`, `ContextIndex.Engine.WebSearch`, `ContextIndex.Engine.Testing` | yes | yes | yes | yes | yes | yes | none |
| `ContextIndex.Engine.Store.Sqlite` | yes | yes | yes | yes | yes | yes | SQLite, comes with the package |
| `ContextIndex.Engine.Natives.Sdk` | yes | yes | yes | yes | yes | yes | none (an MSBuild SDK; the packages it adds bring them) |
| `ContextIndex.Engine.Starter` | yes | yes | yes | yes | yes | yes | those of the Sqlite store and the code analyzers (TreeSitter), which come with it |
| `ContextIndex.Engine.Store.PostgreSql` | yes | yes | yes | yes | yes | yes | none (the database server is separate) |
| `ContextIndex.Engine.Chat.LlamaCpp` | yes | yes | yes | yes | yes | yes | llama.cpp, added by the host |
| `ContextIndex.Engine.Embeddings.Onnx` | yes | yes | yes | yes | yes | **no** | ONNX Runtime, added by the host |

"Yes" means that every native file exists for the platform. The next section says whether it was run.

## Tested or only expected

`ci.yml` builds and runs the whole test suite in Debug on one GitHub runner for each platform, on every push to `main` and `maintainer/**`
and on every pull request to `main`. "Tested in CI" means exactly that: what the suite runs there without a graphics processor, a database
server or a language model. The numbers are those of
[run 51989030660](https://github.com/context-index/ContextIndex-Engine/actions/runs/51989030660) (26 December 2026, commit `fdd01d4`, no test
failed).

| Platform | Runner | State | Tests run / skipped | PDF helper packaged (single file, Velopack) |
|---|---|---|---|---|
| win-x64 | `windows-latest` | tested in CI and on a developer's machine | 6,610 / 967 | tested in CI |
| win-arm64 | `windows-11-arm` | tested in CI | 6,605 / 972 | **not tested** |
| linux-x64 | `ubuntu-latest` | tested in CI and in a container ([CROSS-PLATFORM.md](CROSS-PLATFORM.md)) | 6,590 / 987 | tested in CI |
| linux-arm64 | `ubuntu-24.04-arm` | tested in CI | 6,586 / 991 | **not tested** |
| osx-arm64 | `macos-latest` | tested in CI | 6,585 / 992 | tested in CI |
| osx-x64 | `macos-15-intel` | tested in CI without embeddings (ONNX Runtime has no file) | 6,119 / 1,458 | tested in CI |

What runs on each platform, and what does not:

| Part | In CI | Not in CI |
|---|---|---|
| SQLite store, code analyzers (TreeSitter) | loaded and tested on all six | |
| ONNX Runtime | embeddings on the processor with small test models, on all but osx-x64 | real embedding models and their tokenizers |
| llama.cpp (`LLamaSharp.Backend.Cpu`) | the native library is loaded, on all six | no model is opened from a GGUF file, so no chat, tool call or image is computed |
| PostgreSQL store | the 53 tests that need no server | **883 tests are skipped on every platform**: CI has no PostgreSQL server. The last full run with one recorded here is older and smaller: 399 tests on Linux x64 in a container ([CROSS-PLATFORM.md](CROSS-PLATFORM.md)) |
| Web search | against local fake servers | the real web |

Besides the six platform jobs: on `ubuntu-latest` CI packs once in Release, checks the packages and installs each of them into a new project,
and runs the WebGPU tests on a software driver. The Release tests run in `publish-nuget.yml`, on `ubuntu-latest` only.

Not tested anywhere: musl (Alpine), 32-bit and mobile platforms, although SQLite has files for them, and Linux distributions with an older
glibc than those of the runners and containers.

The tests of right-to-left PDF text draw their own glyphs and need no installed font, so they run on every platform. There is no test yet
that prints a document with real Arabic fonts.

## Native versions tested together

| Part | Versions | Tested in CI on |
|---|---|---|
| llama.cpp | `LLamaSharp` 0.30.0 (exactly) with `LLamaSharp.Backend.Cpu` 0.30.0: loading only | all six |
| ONNX Runtime, processor | managed 1.32.0 with `Microsoft.ML.OnnxRuntime` 1.32.0 | win-x64, win-arm64, linux-x64, linux-arm64, osx-arm64 |
| | managed 1.24.4 with a native library 1.32.0 | the same five |
| ONNX Runtime, DirectML build | managed 1.24.4 with `Microsoft.ML.OnnxRuntime.DirectML` 1.24.4, **on the processor only** | win-x64, win-arm64 |

`LLamaSharp.Backend.Vulkan.*` and `.Cuda*` are never installed in CI. Which other pairs of ONNX Runtime work is in [PACKAGES.md](PACKAGES.md),
under "Search by meaning".

## GPUs: Vulkan, DirectML and CUDA

The GitHub runners have no graphics processor. **No CI job computes on a GPU.**

| Path | Platforms with native files | In CI | By hand |
|---|---|---|---|
| llama.cpp, Vulkan | win-x64, linux-x64 | only the choice of a build, with a stand-in (the processor build beside a copy under the name of `ggml-vulkan`) | Windows x64, one NVIDIA card ([MEASUREMENTS.md](MEASUREMENTS.md)); not on Linux |
| llama.cpp, CUDA | win-x64, linux-x64 | nothing | Windows x64, the same card; not on Linux |
| ONNX Runtime, DirectML | win-x64, win-arm64 | finding `DirectML.dll` and loading the DirectML build; no session on a GPU | Windows x64 ([MEASUREMENTS.md](MEASUREMENTS.md)); **not on win-arm64** |
| ONNX Runtime, WebGPU | see "When a file is missing" | a software driver on linux-x64 | Windows x64 ([PACKAGES.md](PACKAGES.md), "WebGPU") |

How the two packages pair up on one card:

- They give a card the same id, so a stored choice works for embeddings (DirectML) and chat (llama.cpp). The one exception, and what keeps an id
  stable, are in [PACKAGES.md](PACKAGES.md), "Choosing a graphics adapter". The tests of these rules use made-up adapter lists.
- The two are independent: DirectML needs `Microsoft.ML.OnnxRuntime.DirectML` and a new enough `DirectML.dll`, Vulkan needs
  `LLamaSharp.Backend.Vulkan.*` beside `LLamaSharp.Backend.Cpu` and the Vulkan loader of the system.
- Embeddings on DirectML and chat on Vulkan in **one process on one card at the same time are not tested** by any automated test.
- Linux and macOS have no DirectML, and there is no Vulkan build for ARM64 (the table under "Known gaps").

## Starting llama.cpp natively

A program that uses llama.cpp itself (LLamaSharp) beside the engine, or that wants the build for graphics cards whenever a usable card exists,
starts the library before it opens a model. llama.cpp is loaded **once per process, and the first load decides the build**:

```csharp
LlamaCppNativeLibrary.UseFolders(packFolder);          // optional; also UseLibrary and ChooseGpuBuild, all before the load
if (LlamaCppGpus.ListInstalled().Count > 0)            // asks the system, loads nothing
{
    IReadOnlyList<GpuAdapter> usable = LlamaCppGpus.List();   // loads llama.cpp and looks for the Vulkan and CUDA builds
    LlamaCppBuild? build = LlamaCppNativeLibrary.LoadedGpuBuild;   // null: the processor build (always null on macOS)
}
```

- `LlamaCppGpus.List()` both starts the library and asks it for the cards; `LlamaCppNativeLibrary.StartProcessorBuild()` and `StartGpuBuild(guard)`
  only start it, without asking. With only the CPU backend any of them loads that and `List()` returns an empty list. They throw
  `ChatRuntimeMissing` when no library can be loaded.
- A first model with `GpuLayers = 0` loads without the graphics builds, and nothing in the process gets one afterwards.
- No test in CI checks that a `List()` which is the first call picks a Vulkan or CUDA build: no build of those is installed there.
- On macOS `ListInstalled()` is empty, and Metal is part of the processor build: call `List()` there without asking first.
- ONNX Runtime has no such step. For an `InferenceSession` of the application, call `OnnxRuntimeSetup.Prepare` before it.

## How an application can be published

Tried on win-x64 with the packages of 0.1.0-preview.1 and an application that uses the engine, the SQLite store, the document analyzers and
hosting:

| Publish | Result |
|---|---|
| framework-dependent | works |
| self-contained, single file | works; `e_sqlite3.dll` lies next to the program, or inside it with `IncludeNativeLibrariesForSelfExtract` |
| trimmed (`PublishTrimmed`) | **not supported**: the build warns (`IL2026`, `IL2070` and others), and the SQLite store does not open |
| Native AOT (`PublishAot`) | **not supported**: the build warns (`IL3050` and others), and the SQLite store does not open |

The reasons are Dapper, which makes code at run time and reads properties by reflection, and JSON serialisation by reflection in the engine
and the store. Do not suppress these warnings: the program builds and then fails when it starts.

## Native files

Sizes in bytes. The processor was read from the files, not from the folder names.

| Package | Platform | File | Size | State | Licence |
|---|---|---|---|---|---|
| SQLite 3.53.4 | win-x64 | `e_sqlite3.dll` | 1972224 | present | public domain (`blessing`) |
| | win-arm64 | `e_sqlite3.dll` | 1816064 | present | |
| | linux-x64 | `libe_sqlite3.so` | 1470824 | present | |
| | linux-arm64 | `libe_sqlite3.so` | 1534416 | present | |
| | osx-arm64 | `libe_sqlite3.dylib` | 1696624 | present | |
| | osx-x64 | `libe_sqlite3.dylib` | 1724472 | present | |
| Microsoft.ML.OnnxRuntime 1.32.0 (host) | win-x64 | `onnxruntime.dll` | 20602168 | present | MIT |
| | win-arm64 | `onnxruntime.dll` | 19053920 | present | |
| | linux-x64 | `libonnxruntime.so` | 34824680 | present | |
| | linux-arm64 | `libonnxruntime.so` | 27165936 | present | |
| | osx-arm64 | `libonnxruntime.dylib` | 47622768 | present | |
| | osx-x64 | | | **missing** | |

`natives.json` lists every file that the packages themselves bring, also for other platforms, among them the files of TreeSitter (below). The
files of ONNX Runtime and llama.cpp are not in it, because the host chooses those packages.

What the files need from the system:

| Library | Linux | Windows |
|---|---|---|
| SQLite | glibc 2.34 (or musl, with its own file) | nothing |
| ONNX Runtime | glibc 2.28, `libstdc++6`; no musl file | Visual C++ runtime (`msvcp140.dll`, `vcruntime140.dll`) |
| TreeSitter | glibc 2.14 (x64), 2.17 (ARM64) | nothing |
| llama.cpp (`LLamaSharp.Backend.Cpu`) | glibc (see "Known gaps"), `libstdc++6` and **`libgomp1`**, which the .NET container images do not have | not checked |

## When a file is missing

- `ContextIndex.Engine.Embeddings.Onnx` reports the error code `EmbeddingRuntimeMissing`, or `EmbeddingRuntimeTooOld` for a library that is
  older than the managed part needs ([PACKAGES.md](PACKAGES.md), "Search by meaning"). Keyword search does not need it. The older
  `onnxruntime.dll` in the system folder of Windows 11 is never used: it does not fit and would end the process. An application that
  registers its own resolver for ONNX Runtime, or uses ONNX Runtime before the engine does, decides for itself.
- A GPU on Windows needs a `DirectML.dll` of version 1.14.0 or newer. With an older one, for example that of Windows 10, the device fails with
  `EmbeddingDirectMlTooOld` ([PACKAGES.md](PACKAGES.md), "The DirectML library").
- An NPU or another device behind a provider library needs the library of its vendor, which the application brings. Without it the device fails with
  `EmbeddingProviderLibraryFailed` ([PACKAGES.md](PACKAGES.md), "Provider libraries"). No NPU has been tested.
- Preparing a model for an NPU starts a helper process with the .NET host of the app. A self-contained or single-file app calls
  `OnnxHelper.RunIfRequested(args)` first in `Main` ([PACKAGES.md](PACKAGES.md), "Preparing a model for an NPU").
- WebGPU needs the library of the package `Microsoft.ML.OnnxRuntime.EP.WebGpu`, which has no file for Intel Macs, and on Linux the Vulkan loader
  (`libvulkan.so.1`). `WebGpuLibraryTests` run only when `CONTEXTINDEX_TEST_WEBGPU_LIBRARY` has the full path of that library
  ([PACKAGES.md](PACKAGES.md), "WebGPU").
- A test with `[RequiresNative("<package>")]` is reported as skipped, with the reason, when the referenced package has no file for the platform.
  When the package has the file but it is missing or does not load, the test fails.
- `NativeRuntimeTests` fails when ONNX Runtime gains or loses a platform, so a lost platform cannot hide behind skipped tests.
- `scripts/check-packages.py` fails when `natives.json` lists a file that the packed packages do not bring. `ClosureTests` of the SQLite store
  checks the same for the restored packages, for every platform named in `natives.json`.
- It also fails when a native library is missing for win-x64, linux-x64, linux-arm64 or osx-arm64. The only exceptions are the grammars
  below, listed with the reason under `acceptedNativeGaps` in `scripts/third-party-licences.json`.
- The tests of the code analyzers fail when a grammar that they use is missing on one of the six platforms.

## Known gaps

**Embeddings on Intel Macs.** ONNX Runtime 1.32.0 has no osx-x64 file. A host can supply its own `IEmbeddingProvider`.

**Backends of `ContextIndex.Engine.Chat.LlamaCpp`.** The host adds one. Checked in LLamaSharp 0.30.0 (MIT):

| Backend | win-x64 | win-arm64 | linux-x64 | linux-arm64 | osx-arm64 | osx-x64 |
|---|---|---|---|---|---|---|
| `LLamaSharp.Backend.Cpu` (5 to 7 files for each variant) | yes | yes | yes | yes | yes, with Metal | yes, no Metal |
| `LLamaSharp.Backend.Vulkan.Windows`, `.Linux` | yes | no | yes | no | no | no |

So chat on Windows ARM64 and Linux ARM64 runs on the processor only. The Linux ARM64 files need glibc 2.38 (Ubuntu 24.04 has 2.39, Ubuntu
22.04 and Debian 12 are too old); the x64 files need 2.34.

**Grammars of `ContextIndex.Engine.Analyzers.Code`.** Roslyn is managed. Checked in TreeSitter.DotNet 1.3.0 (MIT), runtime and grammars:

| | win-x64 | win-arm64 | linux-x64 | linux-arm64 | osx-arm64 | osx-x64 |
|---|---|---|---|---|---|---|
| Files | 31 | 31 | 28 | 28 | 26 | 26 |
| Size of all files | 71627776 | 71734272 | 68535992 | 68711512 | 65300632 | 63614360 |
| Grammars missing compared with Windows | | | Swift, TOML, TSQ | Swift, TOML, TSQ | the same and OCaml (2 files) | the same and OCaml (2 files) |

The 11 grammars that the code analyzers use (TypeScript, TSX, JavaScript, Python, Java, Go, Rust, PHP, Ruby, C, C++) exist on all six
platforms. The missing ones are not used; TOML is read without TreeSitter. There is no musl file. Where a file is missing, the language is
read as plain text. The tests load these grammars on all six platforms, ARM64 included.
