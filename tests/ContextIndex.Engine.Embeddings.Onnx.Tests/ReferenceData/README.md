<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Reference tokens and vectors

What the code of ContextIndex returned at commit `07c5a1165`, from which the tokenizers and the pooling of the engine were imported.
`ReferenceVectorTests` compares the engine with it. **Never write these files again to make a test pass**: a difference means that
vectors stored by applications no longer fit.

| File | Content |
|---|---|
| `tokenizer-wordpiece.json`, `tokenizer-bytelevel-bpe.json`, `tokenizer-sentencepiece-bpe.json`, `tokenizer-unigram.json` | tokenizers in the format of Hugging Face, with small vocabularies learned from nine sentences |
| `model.onnx` | a table with one row of 8 values per token. `last_hidden_state`: the row of the token plus the mean of the rows of the text. `sentence_embedding`: that mean times a matrix |
| `expected-*.json` | per tokenizer: the padding token, and per text the token limit, the token ids and the vector for each pooling, normalised to length 1 |

`whitespace-split.json` is different: its token ids come from the library `tokenizers` of Hugging Face, for `tokenizer-unigram.json` with the
pre-tokenizer named in each group. `WhitespaceSplitTests` compares the engine with it.

The names of the poolings are those of `EmbeddingPooling`; `Model` is `SentenceEmbedding` in the original code.

Compare ids exactly and vectors within 1e-6 per value: the order of a sum depends on the processor. Two implementations in one process on
one machine can be compared bit for bit. The files need nothing from this repository, so an application can copy them and run them through
its own code.

## How they were made

`tools/embedding-reference-data` writes the tokenizers and the model, then encodes and pools with the five original source files, compiled
unchanged. It references no project of the engine. ONNX Runtime 1.32.0 on x64 ran the model, one text at a time, as the original
provider does on the processor.

```
dotnet run --project tools/embedding-reference-data -p:ContextIndexClone=<ContextIndex clone at 07c5a1165> -- <output folder>
python tools/embedding-reference-data/whitespace_split.py <output folder>     # whitespace-split.json; needs tokenizers 0.23.2
```
