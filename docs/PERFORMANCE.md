<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Performance

These numbers were measured on one computer and describe only that computer. They are not limits or guarantees. Nothing in the engine was
changed to improve them.

## How it was measured

```
dotnet run -c Release --project benchmarks/ContextIndex.Engine.Benchmarks -- all
```

measures everything again; `benchmarks/README.md` describes every case and option. The raw results are the CSV files in
`benchmarks/results`.

- Release build, three repetitions, each in a new process. Tables show the median and, in brackets, the smallest and the largest value.
- All data is generated from fixed seeds: English, Arabic and German text, C# files, PDF files.
- No embedding model is used. Vectors have 384 dimensions and are computed from a hash, so the time of a model is in no number.
- MB is 1,048,576 bytes.

## The computer

| | |
|---|---|
| Processor | AMD Ryzen AI 9 365, 20 logical processors |
| Memory | 32 GB |
| System | Windows 11 (10.0.26300), x64, antivirus active |
| .NET | 11.0.1 |
| Disk of the indexes | a slow second disk: 28 to 31 MB/s sequential writing, 4 to 8 ms for a small write that is flushed |

Other programs worked on the same computer and the same disk during the measurements. The disk decides many of the times below, and the
spread between repetitions is large for that reason. `other_processor_load_before` in the CSV files is how busy the processors were just
before each measurement.

## Size on disk

100,000 passages of about 1,350 characters (159 MB of text in UTF-8), SQLite store, 384 dimensions. All three repetitions gave the same sizes.

| File | Without vectors | With vectors |
|---|---:|---:|
| Index | 751 MB | 1,204 MB |
| Sealed edition | 750 MB | 1,195 MB |

The index without vectors is 4.7 times as large as its text, because a passage is stored as text, as search text and again in the full-text
index. The vectors add 452 MB, although their numbers alone are 146 MB.

## Size of an application

Published for `win-x64` without the .NET runtime, from `scripts/pack-sizes.py --apps win-x64`:

| Application | Files | Engine | Other assemblies | Native | Total | Zipped |
|---|---:|---:|---:|---:|---:|---:|
| Engine and SQLite store | 9 | 900 KiB | 516 KiB | 1.88 MiB | 3.26 MiB | 1.59 MiB |
| The same with ONNX embeddings and ONNX Runtime 1.32.0 | 17 | 1,013 KiB | 1.14 MiB | 42.46 MiB | 44.59 MiB | 13.88 MiB |

An embedding model is not included. The sizes of the packages are in [PACKAGES.md](PACKAGES.md).

## What was not measured

- Real embedding models, and the quality of search results with them.
- Other computers, low-end hardware, a fast disk, Linux and macOS.
- Several searches at the same time.
- OCR and scanned PDF files.
- Vectors with more than 384 dimensions, except in [MEASUREMENTS.md](MEASUREMENTS.md).
