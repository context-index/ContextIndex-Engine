<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Benchmarks

`ContextIndex.Engine.Benchmarks` measures the engine on the computer it runs on. Results and what they mean: `docs/PERFORMANCE.md`.

## Run everything

```
dotnet run -c Release --project benchmarks/ContextIndex.Engine.Benchmarks -- all
```

Run it from the repository root. It writes one CSV file per area to `benchmarks/results` and replaces the files of the areas it measures.
`-- summary` prints the median, the smallest and the largest value of every metric.

| Option | Meaning | Default |
|---|---|---|
| `--only <areas>` | comma-separated: `machine`, `index-text`, `index-csharp`, `index-pdf`, `hostile`, `search`, `embed`, `rebuild`, `sizes`, `vector-limits`, `postgres` | all |
| `--work <folder>` | generated files and indexes; about 15 GB are needed. Each area deletes its own | temporary folder |
| `--results <folder>` | where the CSV files go | `benchmarks/results` |
| `--repetitions <n>` | runs of every measurement | 3 |
| `--max-count <n>` | leaves out the larger scales, for a quick look | no limit |
| `--max-minutes <n>` | a single measurement is stopped after this time and recorded as failed | 60 |
| `--stop-after <minutes>` | no measurement starts after this time; the work folder is kept (exit code 3) | no limit |
| `--resume true` | leaves out what is already in the CSV files, to go on after `--stop-after` | `false` |
| `--max-memory-load <percent>` | no measurement starts while more of the computer's memory is in use | 80 |

PostgreSQL is measured when `CONTEXTINDEX_TEST_POSTGRES` has the connection string of a database with UTF-8 encoding whose user may create
the extension `vector`. The measurements leave schemas with the prefix `benchmark_` in it: use a database made for this.

`vector-limits` needs up to 7.5 GB of memory. Its case with 5,600,000 vectors is expected to fail: it shows the largest size of one index.

## What is measured

| Area | Case | What it does |
|---|---|---|
| `machine` | `disk` | speed of the work folder: sequential writing, and a small write that is flushed to the disk |
| `index-...` | `index <kind> <files>` | a first run over generated files (new SQLite index, no vectors), then a run with nothing changed |
| `hostile` | `hostile <variant>` | 20 normal files and one of 200 MB that is hard to read |
| `search` | `prepare`, `search <vectors> <passages>` | 200 searches per kind, one at a time, after 20 that are not counted; a slow kind ends after 60 seconds (`..._searches` has the number) |
| `embed` | `embed <passages>` | the engine gives every passage of an index a vector that costs nearly nothing to compute |
| `rebuild` | `rebuild <passages> alone\|searching\|no-vectors` | rebuild and swap of an index with vectors, without and with searches meanwhile, and of one without vectors |
| `sizes` | `sizes <passages>` | files of the index and of a sealed edition, without and with vectors |
| `vector-limits` | `vector-limit <vectors>` | one in-memory vector index of this size over generated vectors |
| `vector-limits` | `vector-budget <vectors> <MB>` | searches in an index that is larger than its memory budget |
| `postgres` | `postgres-prepare`, `postgres-search` | as `search`, with exact and with approximate vector search |
| (alone) | `value-protection [<passages> [<repetitions>]]` | the same passages written, embedded, read and searched by keyword in SQLite with and without `ValueProtectingIndexStore`; prints a table (`docs/MEASUREMENTS.md`) |
| (alone) | `facts [<facts> [<collections>]]` | the same documents written in SQLite with and without facts, the sizes of the files, and queries and walks for facts; prints a table (`docs/MEASUREMENTS.md`) |
| (alone) | `facts-runs [<documents>]` | index runs with and without an extractor of facts: the first one, one with nothing changed, one with a new version; prints a table |
| (alone) | `postgres-collections [<collections> [<documents> [<repetitions>]]]` | many collections written in one PostgreSQL schema one after the other and at the same time, and in a schema each; prints a table (`docs/MEASUREMENTS.md`) |
| (alone) | `upgrade-prepare-sqlite <fixture> <file> <MB>`, then `upgrade-sqlite <file> [<cancel after s>]` | a large index of an older layout from `OldFormats/preview6.db` or `v1.db` of the SQLite tests, then what its upgrade costs (`docs/design/STORE-MIGRATION-POLICY.md`) |
| (alone) | `upgrade-prepare-postgres <fixture> <MB>`, then `upgrade-postgres [<cancel after s>]` | the same from `OldFormats/preview5.sql` of the PostgreSQL tests, in the schema `benchmark_upgrade`; needs a superuser of a local server for the sizes and the server memory |

Every repetition is a new process, so its peak memory is its own. The columns of the CSV files are `case, scale, repetition, metric, value, unit, note`;
MB is 1,048,576 bytes. `other_processor_load_before` is how busy the processors were with other programs just before the measurement.

The indexes of `search` and `sizes` get their vectors from the store directly, because the engine's own way is slow on large indexes
(`embed` and `rebuild` measure it).

All data is generated from fixed seeds. No model is used except for the search quality: vectors are computed from the hash of a passage, so the time of an embedding model
is in no number. `random` vectors are independent directions, `clustered` ones form 200 groups.

## Search quality

```
dotnet run -c Release --project benchmarks/ContextIndex.Engine.Benchmarks -- search-quality <models folder>
```

prints how many right passages keyword, semantic and hybrid search find with the model `multilingual-e5-small`, which must be in the folder.
It takes about 20 seconds. The texts (`SearchQualityCorpus.cs`) are invented, in English, German, Turkish and Arabic, with filler that
consists mostly of the common words of a language. Results: `docs/MEASUREMENTS.md`.

| Set | What is asked |
|---|---|
| `cross-small`, `cross`, `cross-held-out` | facts that are there in all four languages, asked in one: four right passages per query |
| `mono` | the same facts in one language only: one right passage |
| `lookup` | data sheets that differ in a name and numbers, asked by name or error code: one right passage |

A setting is chosen with `cross` and checked with `cross-held-out`, which has other facts.

## Package sizes

`scripts/pack-sizes.py` measures the packages, not this project (`docs/RELEASING.md`).

## The in-memory vector index alone

Without a command the project prints the table of `docs/MEASUREMENTS.md`; `-- --large` adds one million vectors.
