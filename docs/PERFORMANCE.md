<!-- Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026-2027 Husam Ebish -->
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

## Indexing

A first run over generated files into a new SQLite index, without vectors, and then a run with nothing changed. Text files are English,
Arabic and German, one language per file.

| Files | Kind | Source (MB) | Passages | Time (s) | Files per second | Passages per second | Peak of the process (MB) | Index (MB) | Unchanged run (s) |
|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 1,000 | text | 5.9 | 3,455 | 4.1 (3.9-4.1) | 247 (242-258) | 853 (835-890) | 90 (86-96) | 28 | 0.19 (0.19-0.19) |
| 10,000 | text | 59 | 34,473 | 49.9 (49.6-49.9) | 200 (200-202) | 691 (691-695) | 96 (95-103) | 269 | 0.40 (0.39-0.43) |
| 100,000 | text | 591 | 344,459 | 622 (621-793) | 161 (126-161) | 554 (434-555) | 136 (135-163) | 2,675 | 5.2 (5.2-5.2) |
| 1,000 | C# | 11 | 9,166 | 10.9 (10.6-12.6) | 92 (79-94) | 845 (725-865) | 161 (159-167) | 58 | 0.24 (0.22-0.24) |
| 10,000 | C# | 110 | 91,217 | 131 (128-133) | 77 (75-78) | 699 (684-710) | 214 (213-230) | 569 | 0.69 (0.65-0.76) |
| 100,000 | C# | 1,101 | 912,178 | 1,713 (1,626-1,934) | 58 (52-61) | 532 (472-561) | 269 (263-285) | 5,667 | 5.6 (5.4-5.6) |
| 100 | PDF | 0.8 | 800 | 56.8 (56.6-58.0) | 1.8 (1.7-1.8) | 14.1 (13.8-14.1) | 90 (89-93) | 8.9 | 0.02 (0.02-0.02) |
| 300 | PDF | 2.4 | 2,400 | 173 (172-177) | 1.7 (1.7-1.8) | 13.9 (13.6-14.0) | 96 (93-101) | 27 | 0.02 (0.02-0.03) |

Writing to the index takes most of the time for text and C# (573 of 622 s for 100,000 text files, 1,172 of 1,713 s for 100,000 C# files),
so the slow disk is in these numbers. Throughput falls as the index grows.

**PDF files are slow: about 0.57 s per file**, almost all of it reading the file, although the files are small (8 KB each). Each file is read
in a new helper process; the helper's peak was 67 MB.

## Search

One search at a time, 200 per kind after 20 that are not counted, 10 hits each. "3 words" are three words of medium frequency; a "question"
has nine words as frequent as in the text, so some are in almost every passage. Vector search is exact (in memory, int8 with a float32
re-rank) and found the same 10 passages as an exact float32 comparison in every case (recall 1.0). SQLite store, random vectors; the
clustered set gives the same picture (CSV file).

| Passages | Kind | p50 (ms) | p95 (ms) | p99 (ms) |
|---:|---|---:|---:|---:|
| 10,000 | keyword, 3 words | 3.0 (2.7-3.1) | 5.4 (5.2-5.8) | 7.7 (7.3-8.2) |
| 10,000 | keyword, question | 31.3 (31.1-31.3) | 37.9 (37.6-38.3) | 40.9 (40.8-41.1) |
| 10,000 | vector | 28.4 (28.3-29.2) | 32.9 (32.4-33.3) | 33.6 (33.6-34.5) |
| 10,000 | hybrid, 3 words | 29.1 (29.0-29.2) | 32.5 (32.3-33.0) | 33.9 (33.9-34.1) |
| 10,000 | hybrid, question | 39.7 (39.3-39.9) | 44.9 (43.4-45.4) | 49.0 (47.3-49.1) |
| 100,000 | keyword, 3 words | 21.5 (20.3-21.9) | 45.5 (43.5-46.6) | 55.0 (54.0-55.6) |
| 100,000 | keyword, question | 291 (287-302) | 355 (333-364) | 397 (359-418) |
| 100,000 | vector | 44.2 (43.2-46.6) | 50.4 (48.5-50.6) | 51.5 (51.1-58.3) |
| 100,000 | hybrid, 3 words | 50.9 (50.8-51.7) | 60.3 (59.7-61.3) | 66.2 (66.0-70.5) |
| 100,000 | hybrid, question | 307 (304-313) | 348 (348-357) | 383 (381-398) |
| 500,000 | keyword, 3 words | 94.3 (93.6-97.3) | 207 (206-212) | 266 (265-267) |
| 500,000 | keyword, question | 1,456 (1,444-1,460) | 1,639 (1,606-1,648) | 1,742 (1,683-1,747) |
| 500,000 | vector | 64.7 (64.1-65.3) | 72.1 (71.0-72.8) | 74.4 (73.1-74.8) |
| 500,000 | hybrid, 3 words | 112 (112-115) | 226 (223-228) | 281 (265-288) |
| 500,000 | hybrid, question | 1,475 (1,465-1,499) | 1,641 (1,613-1,662) | 1,737 (1,692-1,764) |

A slow kind of search stops after 60 seconds: the questions at 500,000 passages are 45 searches, not 200.

| Passages | First vector search after opening (s) | Vector index (MB) | Peak of the process (MB) |
|---:|---:|---:|---:|
| 10,000 | 1.8 (1.7-1.8) | 4 | 91 (91-92) |
| 100,000 | 21.2 (21.2-21.4) | 42 | 183 (182-183) |
| 500,000 | 114 (114-115) | 208 | 654 (654-672) |

**The first vector search after opening an index waits until all vectors are loaded: almost two minutes at 500,000 passages.** Even a
small index has a floor of about 28 ms per vector search; the in-memory part alone takes about 1 ms at this size
([MEASUREMENTS.md](MEASUREMENTS.md)), so the rest is probably the re-rank reading the float32 vectors of the candidates from the file (not
measured separately).
**Keyword questions with frequent words take 1.5 s at 500,000 passages.**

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
