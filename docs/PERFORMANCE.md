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

## Giving passages their vectors

The engine gives every passage of a SQLite index a vector that costs almost nothing to compute (under 1 second in total for 50,000), so this
is the engine's own work:

| Passages | Time (s) | Passages per second | Processor time (s) |
|---:|---:|---:|---:|
| 10,000 | 9.6 (9.6-9.8) | 1,037 (1,020-1,044) | 7.1 (7.1-7.1) |
| 25,000 | 54.8 (52.7-59.0) | 456 (424-474) | 47.4 (45.1-47.9) |
| 50,000 | 234.7 (231.8-235.1) | 213 (213-216) | 215.7 (214.1-217.2) |

**This is slow, and it gets slower with size:** twice the passages take about four times as long.

## Rebuild and swap

`RebuildAsync` builds a new version of the collection next to the old one, checks it and swaps them. All passages are unchanged, so with
vectors the new version takes over the stored ones. SQLite store.

| Passages | Vectors | Time (s) | Of it for the vectors (s) | Index before (MB) | Extra disk at the peak (MB) | Index after (MB) |
|---:|---|---:|---:|---:|---:|---:|
| 5,000 | yes | 106 (106-109) | 98 (97-99) | 61 | 84 | 122 |
| 10,000 | yes | 402 (398-404) | 382 (378-383) | 122 | 166 | 242 |
| 20,000 | yes | 1,569 and 1,601; the third run was stopped after 1,800 | 1,520 and 1,558 | 241 | 335 | 483 |
| 100,000 | yes | not finished: stopped after about 90 minutes | | 1,204 | | |
| 100,000 | no | 271 (247-292) | | 751 | 1,028 | 1,502 |

**A rebuild with vectors is far too slow for large indexes.** Twice the passages take about four times as long, and nearly all of the time
goes into finding the stored vectors again. If it goes on like that, 100,000 passages take about 11 hours (an estimate from 20,000). The
attempt with 100,000 was made with the same code before the list of cases was shortened, and is not in the CSV file.

**The index file stays twice as large after a rebuild.** The space of the old version is free inside the file, but is not given back.

Searches go on during a rebuild. Hybrid searches, one after the other, 10,000 passages:

| | p50 (ms) | p95 (ms) | p99 (ms) | Slowest (ms) |
|---|---:|---:|---:|---:|
| Before the rebuild | 29.7 (28.7-30.6) | 34.0 (33.6-34.0) | 35.4 (34.9-36.3) | |
| During the rebuild | 35.4 (35.3-36.2) | 39.6 (39.3-40.6) | 43.3 (41.5-44.8) | 2,936 (2,914-3,201) |

## Memory of the in-memory vector index

One index over generated vectors with 384 dimensions, no store behind it. An index needs 436 bytes per vector. The process needs more: its
peak is what a memory limit of the process has to allow.

| Vectors | Index (MB) | Peak of the process (MB) | Search p50 (ms) | p95 (ms) | p99 (ms) |
|---:|---:|---:|---:|---:|---:|
| 1,000,000 | 416 | 1,166 (1,166-1,167) | 34.3 (33.6-34.5) | 39.1 (39.0-43.2) | 40.6 (40.2-45.6) |
| 2,000,000 | 832 | 2,333 (2,318-2,339) | 67.5 (64.7-67.7) | 71.7 (71.6-72.7) | 75.5 (74.0-79.2) |
| 4,000,000 | 1,663 | 4,524 (4,409-4,614) | 138.3 (134.1-138.5) | 151.7 (149.3-160.6) | 161.2 (155.6-164.1) |
| 5,500,000 | 2,287 | 7,157 (7,155-7,173) | 182.7 (181.5-186.3) | 195.9 (192.9-216.9) | 204.3 (198.1-218.9) |
| 5,600,000 | fails | | | | |

Where it stops fitting:

| Budget | For the index alone (calculated) | For the whole process (measured sizes) |
|---|---|---|
| 2 GB | 4.9 million vectors | between 1 and 2 million |
| 4 GB | not reachable with one index | between 2 and 4 million |
| 8 GB | not reachable with one index | 5.5 million fit; the next measured size fails for another reason |

One index cannot hold more than about 5.59 million vectors of 384 dimensions, whatever the memory: its data is one array, and loading more
ends with an `OverflowException`.

**An index above its configured budget is loaded again for every search.** With 1,000,000 vectors and a budget of 256 MB, six searches loaded
it six times and took 10.2 s each (10.1-10.7, including generating the vectors).

## One very large file

Twenty normal files and one file of 200 MB that is hard to read. Every run completed, and the 20 normal files were always indexed.

| Large file | Result | Time of the run (s) | Peak of the process (MB) | Peak of the helper process (MB) |
|---|---|---:|---:|---:|
| Text in lines | indexed | 86.7 (82.1-87.1) | 87 (87-88) | |
| Text in one line | indexed | 80.2 (80.0-80.7) | 89 (87-90) | |
| C# | indexed | 86.9 (84.3-87.5) | 87 (87-88) | |
| Zero bytes with a text name | refused, `DocumentNotText` | 0.7 (0.4-1.0) | 73 (73-74) | |
| HTML | refused, `DocumentTooLarge` | 0.5 (0.4-0.5) | 72 (72-72) | |
| Word | refused, `DocumentTooComplex` | 1.3 (1.3-1.4) | 96 (96-97) | |
| PDF with damaged content | refused, `DocumentDamaged` | 13.7 (13.4-15.4) | 76 (76-76) | 229 (229-229) |
| PDF with one huge page | refused, `DocumentTooComplex` | 8.5 (8.3-9.1) | 81 (81-82) | 932 (932-932) |

PDF files are read in a helper process, which is limited to 1 GB. Its peak is sampled four times a second, so a shorter peak can be missed.

## Size on disk

100,000 passages of about 1,350 characters (159 MB of text in UTF-8), SQLite store, 384 dimensions, a new file (the compact layout). Measured
once on 2026-12-24 on another computer than the rest of this file (AMD Ryzen AI 9 HX 370); the sizes do not depend on it.

| File | Without vectors | With vectors |
|---|---:|---:|
| Index | 482 MB | 689 MB |
| Sealed edition | 480 MB | 686 MB |

The index without vectors is 3.0 times as large as its text, because a passage is stored as text and as search text, and its words in the
full-text index. The vectors add 207 MB, of which their numbers are 146 MB. An index of 0.1.0-preview.6 or earlier keeps its layout: 751 MB
and 1,204 MB for the same passages (`docs/MEASUREMENTS.md`, "Size of a SQLite index"). The disk sizes under "Rebuild and swap" were measured
with that layout.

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
