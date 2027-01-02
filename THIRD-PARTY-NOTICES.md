<!-- Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026-2027 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Third-party notices

The engine packages contain no third-party files. They depend on the packages below, which NuGet restores separately under their own
licences. An application that ships them must keep their notices. All licences below allow use in closed and paid applications; none is
copyleft.

## Dependencies of the packages

| Package | Version | Licence | Copyright | Brought in by |
|---|---|---|---|---|
| Microsoft.Data.Sqlite, Microsoft.Data.Sqlite.Core | 11.0.1 | MIT | Microsoft Corporation | Store.Sqlite |
| Dapper | 2.1.100 | Apache-2.0 | 2019 Stack Exchange, Inc. | Store.Sqlite |
| SQLitePCLRaw.bundle_e_sqlite3, SQLitePCLRaw.config.e_sqlite3, SQLitePCLRaw.core, SQLitePCLRaw.provider.e_sqlite3 | 3.0.5 | Apache-2.0 | 2014-2026 SourceGear, LLC | Store.Sqlite |
| SQLite (native library `e_sqlite3`) | 3.53.4 | Public domain ([statement](https://sqlite.org/copyright.html)) | none (SQLite authors); packaging by SourceGear, LLC | Store.Sqlite |
| Npgsql | 11.0.0 | PostgreSQL | The Npgsql Development Team | Store.PostgreSql |
| AngleSharp | 1.11.1 | MIT | 2013-2026 AngleSharp | Analyzers.Documents, WebSearch |
| PdfPig (seven assemblies `UglyToad.PdfPig.*`) | 0.1.16 | Apache-2.0 | UglyToad | Analyzers.Pdf |
| Microsoft.CodeAnalysis.CSharp, Microsoft.CodeAnalysis.Common | 5.12.0 | MIT | Microsoft Corporation | Analyzers.Code |
| Microsoft.CodeAnalysis.Analyzers (used only while building) | 5.9.0 | MIT | Microsoft Corporation | Analyzers.Code |
| TreeSitter.DotNet | 1.3.0 | MIT | 2025 Marius Greuel | Analyzers.Code |
| Microsoft.ML.OnnxRuntime.Managed | 1.24.4 | MIT | Microsoft Corporation | Embeddings.Onnx |
| LLamaSharp | 1.1.2 | MIT | SciSharp STACK 2026 | Chat.LlamaCpp |
| CommunityToolkit.HighPerformance | 8.4.2 | MIT | .NET Foundation and Contributors | Chat.LlamaCpp |
| Microsoft.Extensions.AI.Abstractions | 11.1.0 | MIT | Microsoft Corporation | Chat.LlamaCpp |
| Microsoft.Bcl.AsyncInterfaces, Microsoft.Bcl.Memory | 11.0.1 | MIT | Microsoft Corporation | Chat.LlamaCpp, Testing |
| Microsoft.Bcl.AsyncInterfaces | 6.0.0 | MIT | Microsoft Corporation | Chat.LlamaCpp, Testing |
| System.Numerics.Tensors | 11.0.1 | MIT | .NET Foundation and Contributors | Embeddings.Onnx, Chat.LlamaCpp |
| System.Numerics.Tensors | 9.0.0 | MIT | .NET Foundation and Contributors | Embeddings.Onnx, Chat.LlamaCpp |
| System.Linq.Async, System.Interactive.Async | 7.0.1 | MIT | .NET Foundation and Contributors | Chat.LlamaCpp |
| xunit.v3.extensibility.core, xunit.v3.common, xunit.v3.assert | 4.0.4 | Apache-2.0 | .NET Foundation | Testing |

`ContextIndex.Engine`, `ContextIndex.Engine.Abstractions`, `ContextIndex.Engine.Models`, `ContextIndex.Engine.Chat`,
`ContextIndex.Engine.Scheduling` and `ContextIndex.Engine.Hosting` have no third-party dependency. The models that
`ContextIndex.Engine.Models` downloads are in no package; each has its own licence, which the catalog names. The native ONNX Runtime is not a
dependency: the application adds it, with its own third-party notices. The PostgreSQL server and its extension pgvector are not part of any
package.

TreeSitter.DotNet contains the native libraries `tree-sitter*`: TreeSitter (MIT, 2018 Max Brunsfeld) and its grammars (MIT, the authors of the
grammars).

`ContextIndex.Engine.Chat.LlamaCpp` contains and brings in no native library. An application that adds a LLamaSharp backend package ships llama.cpp and ggml
(MIT, The ggml authors) and must keep their notice; the CUDA packages also need NVIDIA's libraries, which have their own terms.

## Build and test only

Not part of any package and not needed by applications.

| Package | Licence |
|---|---|
| Microsoft.CodeAnalysis.PublicApiAnalyzers | MIT |
| Microsoft.Extensions.Hosting | MIT |
| Microsoft.NET.Test.Sdk | MIT |
| Microsoft.ML.OnnxRuntime | MIT |
| Velopack, and its packaging tool vpk | MIT |
| LLamaSharp.Backend.Cpu (with llama.cpp and ggml) | MIT |
| xunit.v3, xunit.runner.visualstudio | Apache-2.0 |

Licence texts: [MIT](https://licenses.nuget.org/MIT), [Apache-2.0](https://licenses.nuget.org/Apache-2.0),
[PostgreSQL](https://licenses.nuget.org/PostgreSQL).
