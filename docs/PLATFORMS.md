<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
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
| `ContextIndex.Engine.Starter` | yes | yes | yes | yes | yes | yes | those of the Sqlite store and the code analyzers (TreeSitter), which come with it |
| `ContextIndex.Engine.Store.PostgreSql` | yes | yes | yes | yes | yes | yes | none (the database server is separate) |
| `ContextIndex.Engine.Chat.LlamaCpp` | yes | yes | yes | yes | yes | yes | llama.cpp, added by the host |
| `ContextIndex.Engine.Embeddings.Onnx` | yes | yes | yes | yes | yes | **no** | ONNX Runtime, added by the host |

"Yes" means that every native file exists for the platform. The next section says whether it was run.

## Tested or only expected

| Platform | Runner in `ci.yml` | State |
|---|---|---|
| win-x64 | `windows-latest` | tested on a developer's machine |
| win-arm64 | `windows-11-arm` | expected; no CI run yet |
| linux-x64 | `ubuntu-latest` | tested in a container ([CROSS-PLATFORM.md](CROSS-PLATFORM.md)); no CI run yet |
| linux-arm64 | `ubuntu-24.04-arm` | expected; only one small test project ran, emulated; no CI run yet |
| osx-arm64 | `macos-latest` | expected; no CI run yet |
| osx-x64 | `macos-15-intel` | expected without embeddings; no CI run yet |

Change a row to "tested in CI" after the first green run of its job. GitHub no longer offers `macos-13`; `macos-15-intel` is the Intel runner.

CI builds and runs all tests in Debug on every platform, and packs once, in Release on `ubuntu-latest`. The Release tests run in
`publish-nuget.yml`. Not tested anywhere: musl (Alpine), 32-bit and mobile platforms, although SQLite has files for them, and GPUs.

The tests of right-to-left PDF text draw their own glyphs and need no installed font, so they run on every platform. There is no test yet
that prints a document with real Arabic fonts.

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
read as plain text. The ARM64 files have not been loaded in a test yet; the CI matrix will do it.
