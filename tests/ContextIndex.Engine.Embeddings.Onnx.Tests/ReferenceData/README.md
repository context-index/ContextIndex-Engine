<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Reference tokens and vectors

There are two sets, both with small vocabularies: what the imported code returned, and what the `tokenizers` library of Hugging Face returns for
byte-level BPE with `use_regex`. **Never write these files again to make a test pass**: a difference means that vectors stored by
applications no longer fit.

## From the imported code

What the code of ContextIndex returned at commit `07c5a1165`, from which the tokenizers and the pooling of the engine were imported.
`ReferenceVectorTests` compares the engine with it.

| File | Content |
|---|---|
| `tokenizer-wordpiece.json`, `tokenizer-bytelevel-bpe.json`, `tokenizer-sentencepiece-bpe.json`, `tokenizer-unigram.json` | tokenizers in the format of Hugging Face, with small vocabularies learned from nine sentences |
| `model.onnx` | a table with one row of 8 values per token. `last_hidden_state`: the row of the token plus the mean of the rows of the text. `sentence_embedding`: that mean times a matrix |
| `expected-*.json` of the same names | per tokenizer: the padding token, and per text the token limit, the token ids and the vector for each pooling, normalised to length 1 |

`whitespace-split.json` is different: its token ids come from the library `tokenizers` of Hugging Face, for `tokenizer-unigram.json` with the
pre-tokenizer named in each group. `WhitespaceSplitTests` compares the engine with it.

The names of the poolings are those of `EmbeddingPooling`; `Model` is `SentenceEmbedding` in the original code.

Compare ids exactly and vectors within 1e-6 per value: the order of a sum depends on the processor. Two implementations in one process on
one machine can be compared bit for bit. The files need nothing from this repository, so an application can copy them and run them through
its own code.

### How they were made

`tools/embedding-reference-data` writes the tokenizers and the model, then encodes and pools with the five original source files, compiled
unchanged. It references no project of the engine. ONNX Runtime 1.32.0 on x64 ran the model, one text at a time, as the original
provider does on the processor.

```
dotnet run --project tools/embedding-reference-data -p:ContextIndexClone=<ContextIndex clone at 07c5a1165> -- <output folder>
python tools/embedding-reference-data/whitespace_split.py <output folder>     # whitespace-split.json; needs tokenizers 0.23.2
```

## From the reference implementation

`ReferenceTokenTests` compares the engine with the ids of `tokenizers` 0.23.2.

| File | Form of the file |
|---|---|
| `tokenizer-gpt2.json` | GPT-2: names neither the type of the model nor `use_regex`, and adds no special tokens |
| `tokenizer-roberta.json` | RoBERTa: as GPT-2, with `<s>` and `</s>`, and a `<mask>` that takes the space before it |
| `tokenizer-roberta-prefix-space.json` | the same with `add_prefix_space` |
| `tokenizer-modernbert.json` | ModernBERT: `use_regex`, NFC, runs of spaces as tokens; also tokens with `rstrip` and `single_word` |
| `expected-*.json` of the same names | the padding token, and per text the token limit and the token ids |

The vocabularies are learned from a few sentences in the script; nothing is copied from a published model.

```
pip install tokenizers==0.23.2
python tools/tokenizer-reference-data/generate.py tests/ContextIndex.Engine.Embeddings.Onnx.Tests/ReferenceData
```

With `--file <tokenizer.json> <ids.json>` the script writes the ids for the real file of a model.
`TokenizerTests.Real_tokenizers_match_the_reference` compares them when `CONTEXTINDEX_TEST_MODELS_ROOT` and
`CONTEXTINDEX_TEST_TOKENIZER_IDS` name the folders. Six of the 101 texts differ for Qwen: its pattern runs as a
.NET regular expression, which sees letters outside the Basic Multilingual Plane as two characters that are no letters.
