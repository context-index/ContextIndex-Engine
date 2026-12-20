<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Sample: search by meaning

Gives the passages of a folder vectors with a local ONNX model and finds them by meaning: "a pet that likes sleeping in the sun" finds the
text about the cat, which has none of these words.

**What it shows:** `OnnxEmbeddingProvider` with `FolderModelSource`, `CollectionEmbedder` (indexing does not compute vectors), and
`HybridSearchOptions.EmbedderFor` so that the search embeds the query with the same model. The sample makes no network call.

**You provide the model.** Make a folder, for example `models`, with the files of `multilingual-e5-small` in `models/multilingual-e5-small/`
(`model.onnx` and `tokenizer.json`). `ContextIndex.Engine.Models` can download them (`ModelCatalog.BuiltIn`), or take them from your own
installer. The native ONNX Runtime comes with the sample's `Microsoft.ML.OnnxRuntime` reference: your application adds it, the engine
package brings the managed part only.

**Run:**

```
dotnet run --project samples/SemanticSearch -- models
dotnet run --project samples/SemanticSearch -- models "how do I make dinner"
```

Without a models folder it prints how to use it and ends with exit code 2.

**Expect:** `Indexed 4 documents.`, `Embedded <n> passages (0 failed).`, then the two best documents per search text, for example
`animals.txt` first for the pet question and `cooking.txt` for the dinner question.

**In the tests** the sample runs only when `CONTEXTINDEX_SAMPLE_MODELS` names a models folder; otherwise that test is skipped.
Code: [SemanticSearchSample.cs](SemanticSearchSample.cs).
