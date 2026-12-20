<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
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
| Microsoft.Extensions.Logging.Abstractions, Microsoft.Extensions.DependencyInjection.Abstractions | 11.0.0 | MIT | Microsoft Corporation | Store.PostgreSql |
| AngleSharp | 1.11.1 | MIT | 2013-2026 AngleSharp | Analyzers.Documents |
| PdfPig (seven assemblies `UglyToad.PdfPig.*`) | 0.1.16 | Apache-2.0 | UglyToad | Analyzers.Pdf |
| Microsoft.ML.OnnxRuntime.Managed | 1.24.4 | MIT | Microsoft Corporation | Embeddings.Onnx |
| System.Numerics.Tensors | 9.0.0 | MIT | .NET Foundation and Contributors | Embeddings.Onnx |
| xunit.v3.extensibility.core, xunit.v3.common, xunit.v3.assert | 4.0.4 | Apache-2.0 | .NET Foundation | Testing |
| Microsoft.Bcl.AsyncInterfaces | 6.0.0 | MIT | Microsoft Corporation | Testing |

`ContextIndex.Engine`, `ContextIndex.Engine.Abstractions`, `ContextIndex.Engine.Models`, `ContextIndex.Engine.Chat` and
`ContextIndex.Engine.Scheduling` have no third-party dependency. The models that `ContextIndex.Engine.Models` downloads are in no package; each
has its own licence, which the catalog names. The PostgreSQL server and its extension pgvector are not part of any package. The native ONNX Runtime is not a dependency: the application adds it, with its own third-party
notices.

## Build and test only

Not part of any package and not needed by applications.

| Package | Licence |
|---|---|
| Microsoft.CodeAnalysis.PublicApiAnalyzers | MIT |
| Microsoft.NET.Test.Sdk | MIT |
| Microsoft.ML.OnnxRuntime | MIT |
| xunit.v3, xunit.runner.visualstudio | Apache-2.0 |

Licence texts: [MIT](https://licenses.nuget.org/MIT), [Apache-2.0](https://licenses.nuget.org/Apache-2.0),
[PostgreSQL](https://licenses.nuget.org/PostgreSQL).
