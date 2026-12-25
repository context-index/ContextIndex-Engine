<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Measurements

Numbers in this file were measured on one machine and describe only that machine. They are not limits, guarantees or
recommendations. The same measurements on a low-end laptop and on a build machine are needed before a threshold is documented.

## In-memory vector path (`InMemoryVectorIndex`)

How measured: `dotnet run -c Release --project benchmarks/ContextIndex.Engine.Benchmarks -- --large`. The vectors come from a
synthetic store that generates them from the chunk id, so the store holds nothing and the "first search" time includes generating
the float32 vectors (a real store reads them instead). Index memory is computed from the index's arrays (int8 data, scales, ids,
filter fields). Latency: 200 random queries, 10 hits each, after the load; "with re-rank" re-scores the best 40 candidates with
float32 vectors (default options), "int8 only" turns re-ranking off. 1 000 000 chunks were measured at 384 dimensions only.

Machine (2026-12-18): AMD Ryzen AI 9 HX 370 (24 logical CPUs), 32 GB RAM, Windows 11 (10.0.26300), .NET 11.0.0, x64, Release
build, other work running on the machine at the same time.

| Chunks | Dimensions | First search incl. load (ms) | Index memory (MB) | p50 / p95 with re-rank (ms) | p50 / p95 int8 only (ms) |
|---:|---:|---:|---:|---:|---:|
| 10,000 | 384 | 166 | 4.2 | 0.98 / 1.20 | 0.59 / 0.60 |
| 10,000 | 768 | 280 | 7.8 | 0.54 / 0.58 | 0.33 / 0.34 |
| 10,000 | 1024 | 141 | 10.3 | 0.70 / 0.75 | 0.43 / 0.45 |
| 100,000 | 384 | 576 | 41.6 | 1.85 / 1.94 | 1.71 / 1.77 |
| 100,000 | 768 | 1055 | 78.2 | 3.58 / 3.76 | 3.34 / 3.45 |
| 100,000 | 1024 | 1374 | 102.6 | 4.62 / 4.80 | 4.34 / 4.45 |
| 1,000,000 | 384 | 5796 | 415.8 | 17.27 / 18.17 | 17.05 / 17.33 |

The first row also pays the JIT compilation of the search path. Index memory follows from the layout: about one
byte per dimension per chunk plus a fixed part per vector.

## Right passages of keyword, semantic and hybrid search

How measured: `search-quality` of the benchmarks (`benchmarks/README.md`) on 2026-12-22 with SQLite and `multilingual-e5-small` (int8), before
and after hybrid search left out common words. All texts are invented; the numbers compare the modes and say nothing about real books.
A slot is one right passage: a query with four right passages has four, and counts those among its first four hits. In brackets: the mean of
1 / rank of the first right hit.

| Set | Slots | Keyword | Semantic | Hybrid before | Hybrid now |
|---|---:|---:|---:|---:|---:|
| `cross-small`: 2 facts in 4 languages, 9 queries | 36 | 9 (1.000) | 22 (0.944) | 18 (1.000) | 22 (1.000) |
| `cross`: 5 facts in 4 languages, 40 queries | 160 | 27 (0.527) | 80 (0.930) | 49 (0.694) | 80 (0.947) |
| `cross-held-out`: 5 other facts, 40 queries | 160 | 16 (0.297) | 74 (0.787) | 35 (0.538) | 75 (0.828) |
| `mono`: question and answer in one language, 80 queries | 80 | 27 (0.402) | 58 (0.781) | 38 (0.542) | 60 (0.800) |
| `lookup`: by name or error code, 192 queries | 192 | 192 (1.000) | 163 (0.900) | 192 (1.000) | 192 (1.000) |

The limit of a tenth was chosen with `cross`. 5 % and 15 % give the same numbers there and in `cross-held-out`; from 20 % on, the common words
of one of four languages are no longer common in a mixed index, and most of the gain is lost. Tried with the same rankings and worse: another
constant of the rank fusion (5 to 20), fewer candidates, less weight for keywords, leaving out keyword hits far below the best one, and a
fixed list of stop words. The constant was chosen later, together with the words left out: see below.

## Queries of unconnected words, and search over several stores

Measured on 2026-12-24 with `multilingual-e5-small`, on 1,023 pages of about 150 words cut from English Markdown documentation, in one store
and cut into eight. Each query was built from one page, which is the right answer: 200 queries of a word only that page has, 200 of ten words
that follow each other, and 200 of five words that are each in 6 to 127 of the pages, in no order. Right page first / among the first
five:

| Pages in | Fusion | One rare word | Ten words | Five words |
|---|---|---:|---:|---:|
| one store | constant 60 | 156 / 198 | 111 / 170 | 93 / 146 |
| one store | constant 10 | 156 / 198 | 114 / 180 | 96 / 186 |
| eight stores | 60, one keyword ranking per store | 157 / 198 | 100 / 149 | 74 / 126 |
| eight stores | 60, one keyword ranking over all stores | 156 / 198 | 116 / 166 | 102 / 154 |
| eight stores | 10, one keyword ranking over all stores | 156 / 198 | 119 / 171 | 109 / 179 |

The sets of the table above give the same numbers with 60 and with 10. `RankingQualityTests` repeats the comparison on every store type with
invented words and without a model.

## Structured records (JSON, JSON Lines, CSV)

How measured: `SqliteStructuredChunkingQualityTests` (in `tests/ContextIndex.Engine.Store.Sqlite.Tests`) on 2026-12-22, Debug build, default
sizes (target 1,200, maximum 2,400 characters). Three invented documents: `store.json` (pretty-printed, 400 customers and 300 orders with
1 to 6 items each, 700 records), `customers.csv` (5,000 rows, every 7th with a quoted comma, every 50th with a line break inside quotes) and
`events.jsonl` (3,000 records). Each document is indexed into SQLite by the pipeline, once with the default chunking and once with
`ChunkerOptions.StructuredRecords`. A query is a record's unique invented name and a field (`Jokaloka city`, `Cekaloka balance`). It is
answered when the first keyword hit holds the whole record. "Cut" counts records that a passage boundary splits, from the chunkers alone.

| Document | Records | Cut before / after | Queries | Answered before / after | Passages before / after | Passages with columns or path before / after |
|---|---:|---:|---:|---:|---:|---:|
| `store.json` | 700 | 91 / 0 | 101 | 87 / 101 | 95 / 156 | 0 / 156 |
| `customers.csv` | 5,000 | 4 / 0 | 152 | 148 / 152 | 254 / 254 | 254 / 254 |
| `events.jsonl` | 3,000 | 0 / 0 | 50 | 50 / 50 | 95 / 180 | 0 / 0 |

Before, pretty-printed JSON is plain text without paragraphs: a passage ends at the line break before the maximum, so one record in eight
was cut, and no passage said which array it came from. CSV passages already named their columns, but a row with a line break inside quotes
could be cut there. JSON Lines records are lines and were never cut; the structured passages are smaller because they are filled up to the
target, not up to the maximum.

## Several devices in one index run

How measured: `CollectionEmbedder` over a store in memory, without a scheduler for a device alone and with `EmbeddingSchedulers.AllDevices` for several.
Model: multilingual-e5-small with 16-bit weights (384 dimensions), made-up passages of 37 to 260 words (about 170 tokens). Three runs of each after a warm-up;
the order of the rows is turned round every time. The table has the middle value and the range. A run contains the reading, the tokens, the vectors and the storing. The vectors of all rows are the same (cosine
1.0000, first 300 passages).

Machine (2026-12-24): AMD Ryzen AI 9 HX 370 (24 logical CPUs) with the integrated GPU Radeon 890M, NVIDIA GeForce RTX 5080 Laptop GPU, 32 GB RAM,
Windows 11 (10.0.26300), .NET 11.0.0, DirectML with ONNX Runtime 1.24.4, on mains power.

| Devices | Passages | Seconds (range) | Passages per second | Against the best one alone |
|---|---:|---:|---:|---|
| integrated GPU | 600 | 9.37 (9.32 to 9.50) | 64 | |
| processor | 600 | 11.84 (11.18 to 11.87) | 51 | |
| **integrated GPU and processor** | 600 | 8.36 (8.28 to 8.42) | 72 | **12 % faster** |
| discrete GPU | 6,000 | 11.79 (11.55 to 12.72) | 509 | |
| discrete and integrated GPU | 6,000 | 12.97 (11.00 to 15.62) | 463 | no gain; the ranges overlap |
| discrete GPU | 3,000 | 6.46 (5.73 to 6.74) | 464 | |
| discrete GPU and processor | 3,000 | 13.48 (13.20 to 13.90) | 223 | takes twice as long |
| all three | 3,000 | 15.35 (12.89 to 15.75) | 195 | takes more than twice as long |

- **Devices of similar speed gain.** Here the two were 64 and 51 passages per second. Together they reach less than the sum, because the integrated GPU
  and the processor share memory and power.
- **A device that is several times slower gains nothing**, and it can hold up the end of the run with its last batch.
- **The processor slows a fast GPU down.** It also prepares the texts for the GPU, and when it computes itself, the GPU waits.
- Not measured: two discrete GPUs, an NPU, a larger model, and `EmbeddingSchedulers.FastDevices` with real devices.

## Deployment size of the SQLite store closure

How measured: `ClosureTests.The_win_x64_deployment_size_of_the_sqlite_store_closure_is_measured` sums the engine assemblies of the
closure of `ContextIndex.Engine.Store.Sqlite` (Store.Sqlite, Engine, Abstractions as built for the tests), the runtime assemblies
of its restored packages and their native assets for `win-x64` (from the NuGet packages folder). No limit is enforced yet: this is
the first recorded number. A larger package set can be measured the same way once its packages exist.

| Date | Build | Engine assemblies (B) | Package assemblies (B) | Native assets (B) | Total (B) |
|---|---|---:|---:|---:|---:|
| 2026-12-18 | Release | 381,952 | 528,696 | 1,972,224 | 2,882,872 |

Native assets: `e_sqlite3.dll` (win-x64) from the `SQLite` package that `Microsoft.Data.Sqlite` 11.0.1 pulls in.

## Signed editions

How measured: `LargeEditionTests` with `CONTEXTINDEX_TEST_EDITION_MB`, one run per size. Vectors of 16 KiB fill most of the file. "SQLite at most" is the
highest memory of SQLite during `EditionVerifier.VerifyAsync`, above its start; ".NET allocated" is the sum of all allocations of the process during
the check. The file had just been written, so a part of it was still in the cache of the operating system: the first check of a file from
a slow disk takes longer.

Machine (2026-12-20): 32 GB RAM, Windows 11, .NET 11.0.1, x64, files on a slow data disk, other work running at the same time.

| Edition | Build | Full check (s) | SQLite at most (MiB) | .NET allocated (MiB) |
|---:|---|---:|---:|---:|
| 150 MiB | Debug | 0.9 | 16.8 | 0.2 |
| 5,309 MiB | Release | 28.5 | 16.9 | 0.2 |

Sealing, signing and the check before the file appears took 1,083 s for the large file: the index is copied, compacted and read twice.

## Headings of documents

What recording `StoredDocument.Headings` costs, measured 2026-12-25 with the `index text 10000` case of the benchmarks (Release, SQLite, no
vectors) before and after the change, on the machine below. For the rows with headings the corpus was changed for the measurement: Markdown
files with a `##` heading before every paragraph, about one for every 550 characters. Median of five or six runs.

| 10,000 documents | Before | After |
|---|---:|---:|
| plain text: index (MB) / first run (s) / run with nothing changed (s) | 176.8 / 13.5 / 0.33 | 176.8 / 12.7 / 0.30 |
| headings of 2 to 5 words: index (MB) | 208.6 | 215.8 (+3.5%) |
| headings of 2 to 5 words: first run (s) / run with nothing changed (s) | 20.1 / 0.26 | 19.7 / 0.64 |
| headings of a whole sentence: index (MB) | 229.3 | 248.5 (+8.3%) |
| headings of a whole sentence: first run (s) / run with nothing changed (s) | 18.8 / 0.27 | 19.6 / 1.16 |

The list is a part of the row of its document, so a run with nothing changed, which marks every row as seen, writes more. With
`SectionSplit.OnEveryHeading` the short headings give 2.8% more passages and an index 0.4% larger again.

Machine: AMD Ryzen AI 9 HX 370 (24 logical CPUs), 32 GB RAM, Windows 11, other work running on it at the same time.

## Value protection

How measured: `dotnet run -c Release --project benchmarks/ContextIndex.Engine.Benchmarks -- value-protection 10000 3` on 2026-12-22. The same
1,000 generated documents of 10 passages each (about 1,300 characters per passage, a title, one attribute, a heading) are written to a new
SQLite file in writes of 50 documents, once with `SqliteIndexStore` alone and once through `ValueProtectingIndexStore` with
`AesGcmStoreValueCodec`. Then every pending passage is read in pages of 500 and gets a 384-dimension vector, every passage is read back, and
200 keyword searches of two words each (after 20 that are not counted, common words left out) are timed one after the other. Median of three
runs, smallest and largest in brackets.

Machine (2026-12-22): AMD Ryzen AI 9 365 (20 logical CPUs), 32 GB RAM, Windows 11 (10.0.26300), .NET 11.0.1, x64, Release build, other work
running on the machine at the same time.

| 10,000 passages | Plain | Protected | Protected / plain |
|---|---:|---:|---:|
| write (ms) | 2,226 (2,052-2,491) | 4,764 (4,754-5,011) | 2.14 |
| pending pages read and vectors stored (ms) | 3,601 (3,558-3,677) | 3,893 (3,786-3,898) | 1.08 |
| every passage read back (ms) | 139 (136-170) | 334 (312-358) | 2.41 |
| keyword search p50 (ms) | 2.14 (2.11-2.20) | 2.40 (1.94-2.53) | 1.12 |
| keyword search p95 (ms) | 20.4 (19.3-22.2) | 16.8 (15.5-17.3) | 0.82 |
| keyword hits of the 200 searches | 3,362 | 3,362 | same ids in the same order |
| file with its log (MB) | 99.9 | 175.2 | 1.75 |

The extra time is the encryption of every value and the keyed token of every word on write, and the decryption on read. A keyword search costs
about the same, because the store ranks the tokens as it ranks words; the lower p95 with protection is within the noise of this machine. The
file is larger because a cipher text is Base64 with 29 bytes of nonce and tag, and a token has 24 letters where a word has about 6.

## Keyword index in memory

How measured: `dotnet run -c Release --project benchmarks/ContextIndex.Engine.Benchmarks -- memory-keywords 10000 5`, then `100000 3`, on 2026-12-24.
The generated documents of "Value protection" are written to a new SQLite file for each row. Then the store is opened 5 (3) times; every time the open
is timed, the memory that SQLite holds more than before is read (`sqlite3_memory_used`), and 200 keyword searches of two words are timed one after
the other. The time of an open and the memory are the median, smallest and largest in brackets. "Protected" is `ValueProtectingIndexStore` with its
default options.

Machine (2026-12-24): Intel Core i5-6500 (4 cores), 15.4 GB RAM, Windows 10 (10.0.19045), .NET 11, x64, Release build.

| Passages | Keyword index | Open (ms) | SQLite memory (MiB) | Search p50 (ms) | Search p95 (ms) | File (MiB) |
|---:|---|---:|---:|---:|---:|---:|
| 10,000 | file | 2.7 (2.6-13.6) | 0.2 | 2.1 | 22.4 | 55 |
| 10,000 | memory | 929 (923-975) | 34 | 0.9 | 5.0 | 26 |
| 10,000 | file, protected | 2.7 (2.7-6.8) | 0.2 | 2.4 | 18.3 | 130 |
| 10,000 | memory, protected | 1,009 (1,006-1,027) | 34 | 0.8 | 4.9 | 35 |
| 100,000 | file | 4.0 (3.4-12.8) | 0.2 | 22.9 | 222 | 540 |
| 100,000 | memory | 11,110 (11,013-11,122) | 304 | 3.5 | 46 | 260 |
| 100,000 | file, protected | 3.6 (2.7-6.7) | 0.2 | 25.1 | 181 | 1,264 |
| 100,000 | memory, protected | 12,022 (11,903-12,076) | 304 | 3.5 | 45 | 345 |

All four stores of one size gave the same passages in the same order. A search is faster in memory because the ranking reads no pages of the file;
decryption adds less than a tenth to the open.

## Many collections in PostgreSQL

How measured: `dotnet run -c Release --project benchmarks/ContextIndex.Engine.Benchmarks -- postgres-collections 24 40 3` on 2026-12-24, once with
one write lock and one row of totals for each collection, and once with the store of 0.1.0-preview.5, which had one for the whole schema. 24
collections of 40 generated documents with 10 passages each are written in writes of 10 documents: into one schema by one writer, into one schema by
24 writers, and by 24 writers into a schema each. The connections are open before the clock starts. Then 100 keyword searches of two words each
(after 10 that are not counted) are asked in the first collection. No vectors. Median of three runs, smallest and largest in brackets.

Machine (2026-12-24): AMD Ryzen AI 9 HX 370 (24 logical CPUs), 32 GB RAM, Windows 11 (10.0.26300), .NET 11, x64, Release build, PostgreSQL 18 on the same
machine, other work running at the same time.

| A lock for each collection | one schema, one writer | one schema, 24 writers | 24 schemas, 24 writers |
|---|---:|---:|---:|
| create the schemas (ms) | 122 (64-663) | 77 (69-91) | 2,095 (1,745-4,201) |
| write all (ms) | 5,498 (5,298-5,756) | 2,758 (2,639-2,845) | 898 (824-932) |
| one write, p50 (ms) | 41 (36-41) | 260 (216-360) | 152 (147-178) |
| longest write (ms) | 216 (194-232) | 1,827 (1,606-2,029) | 606 (385-723) |
| connections of the writers at most | 1 | 24 | 24 |
| tables, indexes and sequences | 35 | 35 | 840 |
| keyword search in one collection, p50 (ms) | 4.4 (4.4-8.4) | 5.4 (4.7-5.6) | 4.4 (4.0-4.5) |
| keyword search in one collection, p95 (ms) | 9.2 (8.7-14.1) | 9.9 (7.8-10.7) | 7.5 (6.6-9.2) |

| A lock for the whole schema (preview.5) | one schema, one writer | one schema, 24 writers | 24 schemas, 24 writers |
|---|---:|---:|---:|
| write all (ms) | 5,620 (5,133-5,849) | 6,371 (6,057-11,081) | 1,429 (1,200-1,960) |
| one write, p50 (ms) | 39 (34-45) | 1,446 (1,400-2,484) | 111 (98-200) |
| longest write (ms) | 196 (179-830) | 1,997 (1,735-4,720) | 919 (814-1,708) |
| keyword search in one collection, p50 (ms) | 17.3 (17.2-18.9) | 17.3 (17.2-20.2) | 3.7 (3.7-3.8) |
| keyword search in one collection, p95 (ms) | 98.9 (98.5-99.1) | 94.8 (93.3-105.4) | 6.4 (6.1-6.4) |

The search is faster because it ranks only the hits of its own collection. In an index with one collection it costs the same as before: 10,000 passages in
one collection, p50 of three runs, 112 to 133 ms, and 119 to 131 ms with preview.5. The 24 schemas have the same code path in both versions; the
difference between their columns is the noise of this machine.

## Facts of a document

How measured: `dotnet run -c Release --project benchmarks/ContextIndex.Engine.Benchmarks -- facts 1000000 <collections>` on 2026-12-23, one run per
column. 10,000 generated documents with 5 passages of about 60 words are written to a new SQLite file in writes of 50 documents, once without
and once with 100 facts each: half declarations with a name, a parent and lines, half relations, and 1 % of all facts have the same target.
Every query is then asked 5 to 500 times one after the other, after one that is not counted. The first column has all documents in one collection,
the second has 100 collections of 100 documents.

Machine (2026-12-23): Intel Core i5-6500 (4 cores), 15.4 GB RAM, Windows 10, .NET 11, x64, Release build, no other build or test run on the machine.

| 1,000,000 facts | 1 collection | 100 collections |
|---|---:|---:|
| write without facts (s) | 6.6 | 7.7 |
| write with facts (s) | 96.1 | 96.7 |
| file without facts (MB) | 83 | 83 |
| file with facts (MB) | 297 | 297 |
| by key, p50 / p95 (ms) | 0.23 / 0.31 | 0.35 / 0.43 |
| by target, p50 / p95 (ms) | 0.32 / 0.38 | 0.45 / 0.58 |
| by whole name, p50 / p95 (ms) | 0.22 / 0.29 | 0.36 / 0.43 |
| by the beginning of a name, 100 facts, p50 / p95 (ms) | 5.9 / 6.4 | 7.6 / 8.2 |
| first 100 of 10,000 facts with one target, p50 / p95 (ms) | 64 / 68 | 67 / 80 |
| all facts of one document, p50 / p95 (ms) | 0.86 / 0.95 | 0.96 / 1.13 |
| first 100 undecided relations of the last collection, p50 / p95 (ms) | 0.66 / 0.71 | 299 / 302 |
| `Contains` without a match, p50 / p95 (ms) | 258 / 263 | 185 / 188 |
| one document written again with its 100 facts (ms) | 25 | 23 |
| all sets of a producer deleted in one collection (s) | 27.0 (1,000,000 facts) | 1.0 (10,000 facts) |

A fact costs about 0.09 ms to write and 214 bytes in the file. The time goes into the six indexes: keys arrive in no order, so nearly every fact
changes several pages. It is paid once per changed document. Two queries read facts they do not return: `Contains`, and a query without a key,
target, parent or name for a collection whose facts were written last. Both read the whole table in about 0.3 s, so there is no further
index for them: it would make every write slower. These numbers are for SQLite; the PostgreSQL store was not measured.

**Walks.** The same program then walks with `IndexEngine.WalkFactsAsync` over all collections of the file, forwards and backwards, 5 to 200 times. An
item has one relation to another item or to the common key, and on average one item relates to it. The common key is the target of 10,000
relations. Nothing declares it, so each collection has its own: with 100 collections, 100 of the 10,000 relations belong to the walk.

| walk, p50 / p95 (ms) | 1 collection | 100 collections |
|---|---:|---:|
| from an item, 1 level (3 things) | 2.5 / 2.8 | 4.0 / 4.9 |
| from an item, 3 levels (6 things) | 5.6 / 6.5 | 8.6 / 9.7 |
| from an item, 8 levels (11 things) | 9.2 / 10.3 | 13.4 / 14.9 |
| from the common key, `MaxRelations` 100 | 68 / 74 (ends early) | 320 / 410 |
| from the common key, `MaxRelations` 1,000 | 73 / 78 (ends early) | 224 / 231 |
| from the common key, `MaxRelations` 10,000 | 144 / 157 | 152 / 175 |
| from the common key, `MaxRelations` 10,000, 3 levels | 898 / 978 (ends early) | 181 / 186 |

A walk from an ordinary thing costs milliseconds. A common key costs at least the 65 ms in which SQLite finds and sorts its 10,000 relations, once for
each page. That is why a small walk among many collections is the slower one: its first pages are small and have mostly relations of others. Pages grow
by four within a query; with pages of one size the same walk took 3,604 ms. "Ends early" is `FactGraph.IsTruncated`. Fewer `Kinds`, a higher
`MinCertainty` or fewer collections in the filter make such a walk smaller.

**Runs.** `facts-runs 10000` on the same machine and day, one run: `SyncAsync` of 10,000 documents in memory with 100 facts each, without an embedding
model.

| run | time (s) | documents read | sets of facts written |
|---|---:|---:|---:|
| first run without facts | 9.6 | 10,000 | 0 |
| nothing changed, without facts | 0.41 | 0 | 0 |
| first run with facts | 90.7 | 10,000 | 10,000 |
| nothing changed, with facts | 0.81 | 0 | 0 |
| new version of the extractor | 81.1 | 10,000 | 10,000 |
| facts turned on for an index without them | 88.7 | 10,000 | 10,000 |

An unchanged document is still skipped without being read; the look at the versions of its sets costs 0.04 ms for each document. Writing a million
facts is nearly all of the time of the other runs.

## Share of a GPU

How measured: `RealGpuShareTests` of `tests/ContextIndex.Engine.Chat.LlamaCpp.Tests` on 2026-12-24, one process for each run, with the Vulkan and the CUDA 12
build of LLamaSharp 0.30.0. Two chat models are loaded one after the other with the same limit (`GpuLimits`), all layers asked for and a context window of
16,384 tokens. Each begins an answer that may fill the window and stays open, so that the weights and contexts of both are in memory at the same time.
"Measured" is what Windows counts for the process (`GPU Process Memory`, `Dedicated Usage`); what the driver takes for the process counts with the
first model. For the first pair, `nvidia-smi` showed the same for the whole card, within 20 MiB. "Estimate" is what the engine expects for the layers it chose.

Machine (2026-12-24): NVIDIA GeForce RTX 5080 Laptop GPU (16 GB; 16,003 MiB for Vulkan, 16,303 MiB for CUDA; driver 591.84), Windows 11, 32 GB RAM, Debug
build, other programs open.

| Limit | Model | Layers, Vulkan / CUDA | Limit (MiB) | Estimate (MiB) | Measured (MiB) |
|---:|---|---:|---:|---:|---:|
| 30 % | Llama 3.1 8B Q6_K | 13 / 13 of 33 | 4,801 / 4,891 | 4,679 / 4,679 | 3,537 / 3,715 |
| 30 % | Ministral 3 3B Q4_K_M | 24 / 25 of 27 | 4,801 / 4,891 | 4,737 / 4,871 | 3,573 / 3,701 |
| 50 % | Llama 3.1 8B Q6_K | 27 / 27 of 33 | 8,001 / 8,151 | 7,964 / 7,964 | 6,820 / 6,996 |
| 50 % | Ministral 3 3B Q4_K_M | all 27 | 8,001 / 8,151 | 5,076 / 5,076 | 3,978 / 3,971 |
| 70 % | Llama 3.1 8B Q6_K | all 33 | 11,202 / 11,412 | 9,308 / 9,308 | 8,226 / 8,400 |
| 70 % | Ministral 3 3B Q4_K_M | all 27 | 11,202 / 11,412 | 5,076 / 5,076 | 3,978 / 3,971 |
| 70 % | DeepSeek R1 Distill Qwen 14B Q4_K_M | 41 / 42 of 49 | 11,202 / 11,412 | 11,138 / 11,350 | 9,785 / 10,159 |
| 70 % | Gemma 3 1B Q4_0, beside it | all 27 | 11,202 / 11,412 | 1,927 / 1,927 | 1,647 / 1,645 |

Where the difference comes from:

- **Weights and contexts** agree with the buffers llama.cpp reports, except that one layer of contexts too many is counted when not all layers are on the GPU,
  because the output counts as a layer.
- **The buffer to compute in** was 259 to 541 MiB with flash attention; the estimate has 530 to 1,360 MiB, because it counts the attention as without it.
- **The driver.** A process with CUDA has 194 MiB before the first model, one with Vulkan 2 MiB. Until 2026-12-24 the estimate did not have it. Gemma 3 4B Q6_K
  with 4,096 tokens and CUDA then took 3,871, 4,051 and 4,231 MiB with limits of 3,750, 3,913 and 4,076 MiB (23, 24 and 25 percent). With 300 MiB counted for
  it, 3,602, 3,781 and 3,871 MiB.
- **Without flash attention** (turned off for this measurement, 16,384 tokens, 32 heads) the buffer took 1,088 MiB with CUDA, as estimated, and 2,116 MiB with
  Vulkan. With 8,192 tokens Vulkan took 564 MiB, as estimated.

Gemma 2 9B, Gemma 3 4B, Gemma 3n E4B, Phi 4 mini, Qwen 3.5 9B, Nemotron 3 Nano 4B and Granite 4.0 H Tiny were measured once each with Vulkan before the
change: at most 13 MiB above the estimate of that time and up to 587 MiB below it. Flash attention was on for all of them.

## Computing time of a chat model

How measured: `RealBusyTimeTests` of `tests/ContextIndex.Engine.Chat.LlamaCpp.Tests` on 2026-12-24, on the machine of "Share of a GPU" (24 logical processors), Debug build, other
programs open, LLamaSharp 0.30.0. One or two answers run on while the limit changes; each value is the mean of 4 seconds, one second after the change. For the GPU it is what Windows
counts for the process (`GPU Engine`, `Utilization Percentage`, the engine that computes), with the Vulkan build and all layers on the GPU. For the processor it is the processor time of the process, as a share
of the 4 threads the model has.

| Limit | GPU, Llama 3.1 8B Q6_K: 1 / 2 answers | GPU, Ministral 3 3B Q4_K_M: 1 / 2 answers | Processor, Gemma 3 1B Q4_0: 1 / 2 answers |
|---:|---:|---:|---:|
| none | 94 / 95 % | 50 / 55 % | 65 / 71 % |
| 75 % | 71 / 70 % | 49 / 50 % | 45 / 49 % |
| 50 % | 47 / 46 % | 32 / 32 % | 30 / 31 % |
| 25 % | 23 / 23 % | 15 / 15 % | 15 / 15 % |

| Tokens per second | GPU, Llama 3.1 8B | GPU, Ministral 3 3B | Processor, Gemma 3 1B |
|---:|---:|---:|---:|
| none | 52.7 / 28.9 each | 83.7 / 42.3 each | 41.9 / 23.8 each |
| 50 % | 33.0 / 16.4 each | 49.3 / 25.7 each | 22.5 / 10.9 each |
| 25 % | 16.5 / 8.4 each | 24.2 / 12.6 each | 10.8 / 5.2 each |

- **No value is above its limit**, and two answers share it equally.
- **They are below it** by what the engine counts and the device does not: the time to prepare and hand over a step and to wait for its end. That is a part of every token, so it weighs more
  for a small model. It uses the GPU for only half of the time also without a limit, and 75 percent then change nothing.
- The tests accept 5 points above the limit and, measured against the share without a limit, 10 points below it. They need a computer that is otherwise idle.
- **Threads that do not sleep** (`OMP_WAIT_POLICY` not set, the limit set after the library was loaded): 164, 164 and 127 percent of 4 threads with limits of 75, 50 and 25 percent, 101 percent without a limit.
  With `PASSIVE` the model without a limit made 42 to 46 tokens per second instead of 63 to 66.

## Size of a SQLite index

How measured: 213 Markdown files of public documentation in several languages (6.1 MB) are indexed through the engine with its default
chunking (4,394 passages, keyword index in the file) and vectors of random numbers, which take the room real ones take. The file is measured
after the store is closed, and its pages are counted per table and index. Measured on 2026-12-24 with SQLite 3.53.4 and pages of 4 KiB.

The layout of 0.1.0-preview.6, 384 dimensions, 48.9 MB (8 times the text):

| Part | MB | Share | What it holds |
|---|---:|---:|---|
| `embeddings` | 20.6 | 42 % | 6.7 MB of vectors |
| `chunks` | 15.9 | 32 % | 6.1 MB of text and 6.7 MB of search text |
| `chunks_fts_content` | 9.2 | 19 % | a second copy of the search text |
| `chunks_fts_data` | 2.3 | 5 % | the words of the keyword index |
| everything else | 0.9 | 2 % | documents and the indexes of the tables |

- A vector of 384 dimensions (1,536 bytes) takes more than 4 KiB: a row of a `WITHOUT ROWID` table keeps at most about a quarter of a page
  in the tree, and the rest gets a whole overflow page. With 768 dimensions the file has exactly the same size.
- The search text is in the file twice beside the text itself.
- No vector index is stored: it is built in memory at the first search.

The compact layout of a new file keeps the vectors in a table with row ids and lets the keyword index read the search text from the passages
(FTS5 with external content). The same files:

| Dimensions | Before (MB) | Compact (MB) | Smaller by |
|---:|---:|---:|---:|
| 384 | 48.9 | 28.5 | 42 % |
| 768 | 48.9 | 37.5 | 23 % |
| 1,024 | 49.0 | 39.8 | 19 % |

At 384 dimensions `chunks` is now the largest part (15.9 MB), then `embeddings` (9.0 MB) and the words of the keyword index (2.3 MB).

What was tried on copies of the file and not taken:

- **A contentless keyword index** (`contentless_delete`). After deletions its BM25 scores and their order differ from those of an index that has
  the text, and the words of deleted passages stay in the file also with `SecureDelete`.
- **Pages of 16 KiB.** 7 % smaller at 384 dimensions, 10 % at 768, but 9 % larger at 1,024.
- **The search text without its copy of the text** (only the title, headings and identifiers around it). The 384-dimension file would be about
  24 MB instead of 29 MB. Earlier engines would read such a column wrongly, so it needs a new schema version, and every index would be built again.
