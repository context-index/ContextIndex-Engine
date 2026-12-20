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
| `ContextIndex.Engine.Models`, `ContextIndex.Engine.Chat`, `ContextIndex.Engine.Scheduling`, `ContextIndex.Engine.Testing` | yes | yes | yes | yes | yes | yes | none |
| `ContextIndex.Engine.Store.Sqlite` | yes | yes | yes | yes | yes | yes | SQLite, comes with the package |
| `ContextIndex.Engine.Embeddings.Onnx` | yes | yes | yes | yes | yes | **no** | ONNX Runtime, added by the host |

"Yes" means that every native file exists for the platform. The next section says whether it was run.

## Tested or only expected

| Platform | Runner in `ci.yml` | State |
|---|---|---|
| win-x64 | `windows-latest` | tested on a developer's machine |
| win-arm64 | `windows-11-arm` | expected; no CI run yet |
| linux-x64 | `ubuntu-latest` | expected; no CI run yet |
| linux-arm64 | `ubuntu-24.04-arm` | expected; no CI run yet |
| osx-arm64 | `macos-latest` | expected; no CI run yet |
| osx-x64 | `macos-15-intel` | expected without embeddings; no CI run yet |

Change a row to "tested in CI" after the first green run of its job. GitHub no longer offers `macos-13`; `macos-15-intel` is the Intel runner.

CI builds and runs all tests in Debug on every platform, and packs once, in Release on `ubuntu-latest`. The Release tests run in
`release.yml`. Not tested anywhere: musl (Alpine), 32-bit and mobile platforms, although SQLite has files for them, and GPUs.

The tests of right-to-left PDF text draw their own glyphs and need no installed font, so they run on every platform. There is no test yet
that prints a document with real Arabic fonts.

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

`natives.json` lists every file that the packages themselves bring, also for other platforms. The ONNX Runtime files are not in it, because
the host chooses that package.

What the files need from the system:

| Library | Linux | Windows |
|---|---|---|
| SQLite | glibc 2.34 (or musl, with its own file) | nothing |
| ONNX Runtime | glibc 2.28; no musl file | Visual C++ runtime (`msvcp140.dll`, `vcruntime140.dll`) |

## When a file is missing

- `ContextIndex.Engine.Embeddings.Onnx` reports the error code `EmbeddingRuntimeMissing`. Keyword search does not need it.
- A test with `[RequiresNative("<package>")]` is reported as skipped, with the reason, when the referenced package has no file for the platform.
  When the package has the file but it is missing or does not load, the test fails.
- `NativeRuntimeTests` fails when ONNX Runtime gains or loses a platform, so a lost platform cannot hide behind skipped tests.
- `scripts/check-packages.py` fails when `natives.json` lists a file that the packed packages do not bring. `ClosureTests` of the SQLite store
  checks the same for the restored packages, for every platform named in `natives.json`.

## Known gaps

**Embeddings on Intel Macs.** ONNX Runtime 1.32.0 has no osx-x64 file. A host can supply its own `IEmbeddingProvider`.

**Planned: `ContextIndex.Engine.Chat.LlamaCpp`.** Checked in LLamaSharp 0.30.0 (MIT):

| Backend | win-x64 | win-arm64 | linux-x64 | linux-arm64 | osx-arm64 | osx-x64 |
|---|---|---|---|---|---|---|
| `LLamaSharp.Backend.Cpu` (5 to 7 files for each variant) | yes | yes | yes | yes | yes, with Metal | yes, no Metal |
| `LLamaSharp.Backend.Vulkan.Windows`, `.Linux` | yes | no | yes | no | no | no |

So chat on Windows ARM64 and Linux ARM64 runs on the processor only. The Linux ARM64 files need glibc 2.38 (Ubuntu 24.04 has 2.39, Ubuntu
22.04 and Debian 12 are too old); the x64 files need 2.34.

**Planned: `ContextIndex.Engine.Analyzers.Code`.** Roslyn is managed. Checked in TreeSitter.DotNet 1.3.0 (MIT), runtime and grammars:

| | win-x64 | win-arm64 | linux-x64 | linux-arm64 | osx-arm64 | osx-x64 |
|---|---|---|---|---|---|---|
| Files | 31 | 31 | 28 | 28 | 26 | 26 |
| Size of all files | 71627776 | 71734272 | 68535992 | 68711512 | 65300632 | 63614360 |
| Grammars missing compared with Windows | | | Swift, TOML, TSQ | Swift, TOML, TSQ | the same and OCaml (2 files) | the same and OCaml (2 files) |

The 15 grammars that ContextIndex uses (TypeScript, TSX, JavaScript, Python, Java, Go, Rust, PHP, Ruby, C, C++, Scala, Bash, Haskell, Julia)
exist on all six platforms. There is no musl file. Nobody has loaded the ARM64 files in a test of this repository. How the engine gets its
grammars is not decided:

1. Use TreeSitter.DotNet and only these 15 grammars. No build of our own; the ARM64 files are tested by the CI matrix.
2. Build the runtime and the grammars ourselves for every platform. Covers Swift, TOML and musl, but adds a native build, its provenance and
   its security updates.
3. Use TreeSitter.DotNet on x64 only and the line-based reader on ARM64. Gives different passages for the same file on different machines.
