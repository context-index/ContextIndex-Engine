<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Tests on other systems

What has been run outside Windows x64, with the numbers, and what has not. Which native files exist for which platform is in
[PLATFORMS.md](PLATFORMS.md).

## How to run the tests on Linux

```
bash scripts/test-linux.sh
```

needs Docker and Git; on Windows run it in Git Bash. It builds the engine in the container image of the .NET SDK named in `global.json`,
starts a PostgreSQL server with pgvector beside it, runs every test project, packs the packages, checks them and installs them
into new projects (`scripts/test-install.py`). The head of the script lists the options: one project, one class, only tests, only packages,
another processor, real models.

The container may use 7 GB of memory by default. On a computer with little free memory, `ENGINE_LINUX_MEMORY=3g ENGINE_LINUX_BUILD_JOBS=1` is enough.

The sources are a Git checkout inside the container, not a mounted folder. A folder of a Windows computer ignores upper and lower case in file
names, so it would hide an error of that kind.

## Results

Measured on 21 December 2026 at commit `e450d8a`, on an x64 computer. The container had 4 GB of memory and 4 processors; the models were on the
disk of the Linux system.

| System | What ran | Result |
|---|---|---|
| Linux x64: Ubuntu 26.04, glibc 2.43, .NET SDK 11.0.100 | all test projects in Debug, PostgreSQL 18 with pgvector 0.8.7, real models | 2,954 tests: 2,917 passed, 0 failed, 37 skipped |
| the same | all test projects at the same time (`--together`), as in CI | the same numbers, 0 failed |
| the same | pack in Release, SBOM, `check-packages.py` | 16 packages without an error |
| the same | `test-install.py`: every package installed into a new project, built and used | 16 packages installed and used |
| Linux ARM64, **emulated** on the same computer | `ContextIndex.Engine.Analyzers.Documents.Tests` only, at the earlier commit `dab4880` | 38 tests: 38 passed |

### Linux x64 by test project

| Test project | Total | Passed | Failed | Skipped | Seconds |
|---|---:|---:|---:|---:|---:|
| `ContextIndex.Engine.Analyzers.Code.Tests` | 230 | 230 | 0 | 0 | 192.5 |
| `ContextIndex.Engine.Analyzers.Documents.Tests` | 96 | 96 | 0 | 0 | 10.2 |
| `ContextIndex.Engine.Analyzers.Pdf.Tests` | 73 | 68 | 0 | 5 | 29.8 |
| `ContextIndex.Engine.Chat.LlamaCpp.Tests` | 180 | 179 | 0 | 1 | 95.0 |
| `ContextIndex.Engine.Chat.Tests` | 125 | 125 | 0 | 0 | 0.5 |
| `ContextIndex.Engine.Embeddings.Onnx.Tests` | 106 | 100 | 0 | 6 | 11.7 |
| `ContextIndex.Engine.Hosting.Tests` | 45 | 45 | 0 | 0 | 1.1 |
| `ContextIndex.Engine.Models.Tests` | 123 | 123 | 0 | 0 | 61.8 |
| `ContextIndex.Engine.Samples.Tests` | 7 | 7 | 0 | 0 | 1.8 |
| `ContextIndex.Engine.Scheduling.Tests` | 72 | 72 | 0 | 0 | 1.8 |
| `ContextIndex.Engine.Store.PostgreSql.Tests` | 399 | 399 | 0 | 0 | 80.9 |
| `ContextIndex.Engine.Store.Sqlite.Tests` | 512 | 512 | 0 | 0 | 105.9 |
| `ContextIndex.Engine.Tests` | 747 | 735 | 0 | 12 | 41.1 |
| `ContextIndex.Engine.WebSearch.Tests` | 239 | 226 | 0 | 13 | 13.5 |
| **All** | 2,954 | 2,917 | 0 | 37 | 647.6 |

Seconds are the run time of the project on its own, without the build. Most of the time of the chat tests is the real model on the processor,
and most of the time of the code analyzer tests is the tests for long names and hostile input. `tests/ContextIndex.Engine.Embeddings.Onnx.BareApp`
is a helper application for a test, not a test project, so the script skips it, as it does the two `FakeHelper` projects.

With the real models `multilingual-e5-small` (ONNX Runtime) and Qwen2.5 0.5B Instruct Q4_K_M (llama.cpp, on the processor) the tests of embeddings
and chat ran too. Without the variables that name the models these tests are skipped.

Skipped on Linux:

| Number | Project | Reason |
|---:|---|---|
| 13 | `WebSearch.Tests` | tests against the real web, which run only on request (`CONTEXTINDEX_WEB_LIVE=1`) |
| 12 | `ContextIndex.Engine.Tests` | behaviour that exists on Windows only: device names (10), Windows paths, files on demand |
| 4 | `Analyzers.Pdf.Tests` | print a PDF file with Microsoft Edge and a Windows font |
| 1 | `Analyzers.Pdf.Tests` | writes the stored PDF files anew, only on request |
| 3 | `Embeddings.Onnx.Tests` | tokenizers of three models that were not on the computer |
| 3 | `Embeddings.Onnx.Tests` | the guard against the ONNX Runtime library of the Windows system folder, which exists on Windows only |
| 1 | `Chat.LlamaCpp.Tests` | only Windows refuses too much memory at once |

### Linux ARM64 under emulation

It works, but slowly: the build of the one project took 4 minutes 38 seconds and its tests 25.8 seconds, against about 1 second on x64. That is
usable to check a single project, not for the whole suite. The project has no native library, so it says nothing about SQLite, TreeSitter,
ONNX Runtime or llama.cpp on ARM64.

## What the first run on Linux found

| Finding | Kind | Solution |
|---|---|---|
| A named pipe in an indexed folder (a document name, or `.gitignore`) blocked the run for good. A `.gitignore` that links to a device was read, which for an endless device would fill the memory | error in the engine, Linux and macOS | only regular files are opened |
| `ChatRuntimeMissing` although the backend package was installed | system library `libgomp1` missing in the .NET container image | documented; the test image installs it |
| The memory test of the streamed write in the PostgreSQL store failed in some runs | test: it measures the whole process, and other tests ran beside it | tests that measure memory run alone |
| The test of ignored files in the file watcher failed | test: writing a file is a different number of events on Linux | markers that cause exactly one event |
| The test of searches during rebuilds failed | test: all rebuilds could end before the first search | the test waits for searches |
| A Ruby file with a heredoc name of 256 to about 1,029 characters ended the test process (SIGABRT, exit code 134). The Ruby grammar of TreeSitter.DotNet 1.3.0 keeps the length of the name in one byte, and its Linux and macOS builds keep the C assertion that notices it. The Windows builds have no assertions | error in the engine, Linux and macOS | such files are refused with `DocumentTooComplex` (limit `HeredocName`, 255 characters) before TreeSitter reads them, on every system |
| A Python file with a string inside 511 levels of indentation, and a Ruby file with open strings and heredocs that fill 1,021 bytes of the scanner state, ended the process (SIGABRT, exit code 134, `Assertion 'length <= 1024' failed` in the TreeSitter runtime). The two scanners of TreeSitter.DotNet 1.3.0 write 1,025 bytes into the buffer of 1,024. On Windows the same files ended the process with an access violation: the extra byte overwrites a pointer of the parser | error in the engine, every system | the scanners save their state into a larger buffer first; a state that does not fit is refused with `DocumentTooComplex` (limit `ScannerState`, 1,024 bytes) |

There was no error from upper and lower case, path separators, line endings or file locks. The container has no language set and runs in UTC, so
other system languages and time zones were not tried.

## What the first run on the six GitHub runners found

| Finding | Kind | Solution |
|---|---|---|
| A PDF file with a page tree of 50,000 levels was refused on Windows (`DocumentReaderCrashed`: PdfPig numbers the pages with one recursive call per level and the stack of the helper ended) but read on Linux and macOS. The helper read on its main thread, whose stack is 1.5 MiB on Windows and 8 MiB on Linux and macOS | error in the engine, Linux and macOS | the helper reads on a thread with a stack of 1.5 MiB on every system; a page tree of more than 1,024 levels is refused with `DocumentTooComplex` (limit `PageTreeDepth`) |
| On macOS an SQLite store failed to open (`StoreFailure`, "being used by another process") while builders started at the same time. .NET takes a shared `flock` on every file it opens and fails at once when it is not free; on macOS `flock` and the `fcntl` locks of SQLite are the same locks, so the exclusive lock of a writer excluded the read of the edition seal | error in the engine, macOS (and Linux on NFS) | the read of the seal waits for the writer, at most 30 seconds, as SQLite does |
| On macOS the test of ignored files in the file watcher failed in about 1 of 20 runs with one `Changed` too many. FSEvents starts "now", but still reported the folder `sub` that the test had made just before the watch started; that signal was taken for the first folder of the test, and the signal of the last folder was left over. No ignored file was ever reported | test, macOS | before the watch only the ignored folder is made; `sub` is made after it and its signal is awaited |

## What a Windows account without rights found

| Finding | Kind | Solution |
|---|---|---|
| Four tests that follow links between folders failed when the tests were started through the SSH server of Windows. It runs programs with the redirection guard: they may create a junction, but following it fails with error 448, "untrusted mount point". An account without the right to create symbolic links is a different case, and there the four tests run | test, Windows | the tests ask once whether a junction is followed, and are skipped only when Windows answers with this error; tests that need a symbolic link to a file ask for that right on their own |
| `Workers_do_not_wait_for_the_end_of_a_pass` failed on a busy computer: the second of the measurement could be over before all four threads had started, and the first ones then waited for the others in vain | test, every system | the test moves the clock itself, once all four workers are in an inference |

## Not tested

- **macOS**, on ARM64 and on Intel: nothing has run. The file connector has its own code for macOS.
- **Linux ARM64** on a real processor, and every native library there.
- **Windows ARM64**: nothing has run.
- Other Linux distributions than Ubuntu 26.04, also older ones with the lowest glibc of the libraries, and Alpine (musl).
- Graphics processors on Linux (CUDA, Vulkan, ONNX Runtime providers).
- The tests in a Release build on Linux, and the CI workflows on Linux.
- The script to its end on Windows with Docker Desktop. The results above come from Docker in an Ubuntu system under WSL 2. With Docker Desktop the
  script started and built, but the computer had too little free memory and the run was stopped.
- PDF files printed with Windows fonts on Linux. The PDF files of the corpus that are in the repository are read there.
- Large indexes and long runs on Linux. The numbers above are tests, not measurements of speed.
