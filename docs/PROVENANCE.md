<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Provenance

This repository has a fresh history. Code that is copied from ContextIndex arrives as a copy: each import commit names its origin
with a trailer `Imported-From: ContextIndex@<commit> <path>`, and the table below lists every imported area with its ContextIndex
commit. ContextIndex's history stays the record of older changes.

Code written new in this repository (not copied) is not listed here.

| Area | Engine path | ContextIndex commit | ContextIndex path(s) | Import commit | Notes |
|---|---|---|---|---|---|
| Chunk building, line index | `src/ContextIndex.Engine/Text/ChunkBuilder.cs`, `LineIndex.cs`, `TextChunker.cs` | `07c5a1165` | `src/ContextIndex.Plugins.Sdk/Text/ChunkBuilder.cs`, `src/ContextIndex.Plugins.Sdk/Text/LineIndex.cs`, `src/ContextIndex.Modules.Indexing/Pipeline/DocumentBuilder.cs` | see the commit trailer | adapted; options and splitting of overlong lines are new |
| Streamed chunking, line classifiers | `src/ContextIndex.Engine/Text/StreamingTextChunker.cs`, `LineClassifiers.cs` | `07c5a1165` | `src/ContextIndex.Modules.Indexing/Pipeline/LargeFiles/` | see the commit trailer | adapted; JSON has no structure-aware chunker yet |
| Text decoding, keyword text, languages | `src/ContextIndex.Engine/Text/TextDecoder.cs`, `KeywordText.cs`, `SourceLanguages.cs` | `07c5a1165` | `src/ContextIndex.Modules.Indexing/Pipeline/TextDecoder.cs`, `src/ContextIndex.Core/Text/KeywordText.cs`, `src/ContextIndex.Core/Text/SourceLanguages.cs` | see the commit trailer | adapted; no process-wide encoding provider |
| File selection | `src/ContextIndex.Engine/Files/ScanPolicy.cs`, `IgnoreMatcher.cs`, `SensitiveFiles.cs`, `FileKinds.cs` | `07c5a1165` | `src/ContextIndex.Modules.Indexing/FileSelection/FileFilter.cs`, `src/ContextIndex.Core/Text/IgnoreMatcher.cs`, `src/ContextIndex.Core/ClientAgents/`, `src/ContextIndex.Core/Indexing/AttachmentFormats.cs` | see the commit trailer | adapted to policy objects |
| Web search | `src/ContextIndex.Engine.WebSearch/` | `07c5a1165` | `src/ContextIndex.Infrastructure/Chat/Web/`, `src/ContextIndex.Modules.Chat/Web/WebSearchService.cs`, `src/ContextIndex.Core/Security/NetworkAddresses.cs` | see the commit trailer | adapted; stricter address rules, main text without a document tree |
| Real paths of opened files | `src/ContextIndex.Engine/Files/RealPath.cs` | `07c5a1165` | `src/ContextIndex.Modules.Projects/OpenedFiles.cs`, `WindowsPaths.cs`, `MacPaths.cs` | see the commit trailer | adapted |
| Right-to-left text of PDF pages | `src/ContextIndex.Engine.Analyzers.Pdf/RightToLeftText.cs`; test lines in `tests/ContextIndex.Engine.Analyzers.Pdf.Tests/RightToLeftTests.cs`, glyph pages in `PdfFile.cs` | `ee443aac5` | `src/ContextIndex.Analyzers/Attachments/RightToLeftText.cs`, `tests/ContextIndex.UnitTests/Analyzers/Attachments/PdfRightToLeftTests.cs`, `tests/Shared/AttachmentFixtures.cs` | see the commit trailer | copied; the tests are adapted |
| Model catalog, downloads, Hugging Face client | `src/ContextIndex.Engine.Models/` | `07c5a1165` | `src/ContextIndex.Infrastructure/Embeddings/ModelCatalog.cs`, `src/ContextIndex.Infrastructure/Embeddings/ModelDownloadService.cs`, `src/ContextIndex.Infrastructure/Chat/ChatModelDownloadService.cs`, `src/ContextIndex.Infrastructure/Chat/HuggingFaceClient.cs` | see the commit trailer | catalog data copied; the code is new, with the redirect, resume and size rules of these files |
| Embeddings | `src/ContextIndex.Engine.Embeddings.Onnx/` | `07c5a1165` | `src/ContextIndex.Infrastructure/Embeddings/` (`BpeTokenizer.cs`, `UnigramTokenizer.cs`, `WordPieceTokenizer.cs`, `EmbeddingTokenizer.cs`, `EmbeddingPooling.cs`, `OnnxTelemetry.cs`, `ModelCatalog.cs`) | see the commit trailer | tokenizers and telemetry switch copied, pooling and model data adapted; provider, devices and stores are new |
| Expected tokens and vectors of the embedding tests | `tests/ContextIndex.Engine.Embeddings.Onnx.Tests/ReferenceData/expected-*.json` for `wordpiece`, `bytelevel-bpe`, `sentencepiece-bpe` and `unigram` | `07c5a1165` | `src/ContextIndex.Infrastructure/Embeddings/` (`BpeTokenizer.cs`, `UnigramTokenizer.cs`, `WordPieceTokenizer.cs`, `EmbeddingTokenizer.cs`, `EmbeddingPooling.cs`) | not copied | written by this code, compiled unchanged by `tools/embedding-reference-data`; the tokenizer files, the model and the texts are new |
| Embedded text | `src/ContextIndex.Engine.Abstractions/Embeddings/EmbeddingText.cs` | `07c5a1165` | `src/ContextIndex.Core/Text/EmbeddingText.cs` | see the commit trailer | adapted; title and headings are optional, the cut keeps characters whole |
| Speed estimates | `src/ContextIndex.Engine/Embeddings/EmbeddingSpeedEstimator.cs` | `485a9a10a` | `src/ContextIndex.Infrastructure/Embeddings/EmbeddingSpeed.cs` | see the commit trailer | adapted: the constants and the correction are copied, the types are new; no catalog of models, no list of devices |
| PostgreSQL keyword search | `src/ContextIndex.Engine.Store.PostgreSql/FullText.cs`, keyword query in `PostgreSqlIndexStore.Search.cs` | `4c939acec` | `src/ContextIndex.Infrastructure.PostgreSql/PostgresFullText.cs`, `PostgresKnowledgeStore.cs` | see the commit trailer | adapted: marks are kept, stems per language, no prefix search |

Everything else in the repository is new code written for the engine.
