# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Writes whitespace-split.json: token ids of Unigram tokenizers with WhitespaceSplit, from Hugging Face tokenizers.

Usage: python whitespace_split.py <folder with tokenizer-unigram.json>     (pip install tokenizers==0.23.2)

Each group is tokenizer-unigram.json with another pre-tokenizer and with or without the folding of spaces. The test makes the same change.
"""
import json
import pathlib
import random
import sys

import tokenizers
from tokenizers import Tokenizer

SPLIT = {"type": "WhitespaceSplit"}


def metaspace(**values):
    return {"type": "Metaspace", "replacement": "▁", **values}


GROUPS = [
    ("always", False, metaspace(prepend_scheme="always", split=True)),
    ("always-folded", True, metaspace(prepend_scheme="always", split=True)),
    ("old-file", False, metaspace(add_prefix_space=True)),
    ("first", False, metaspace(prepend_scheme="first", split=True)),
    ("never", False, metaspace(prepend_scheme="never", split=True)),
    ("without-split", False, metaspace(prepend_scheme="always", split=False)),
]

TEXTS = [
    "", " ", "   ", "\n", "the order", "the  order", "the     order", " the order", "the order ", "  the order  ", "the order\n",
    "Title\n\nThe order is placed.\n\n\tpayment\r\n", "the\u00a0\u00a0order", "the\u3000 order", "the\u2028order", "the\u0085order", "the \u0085 order",
    "the\u200border", "the \u200b order", "\ufeffthe order", "\u0001the order", "the\u001forder", "▁", "▁▁", "▁the", "▁▁the ▁ order", "the▁order", "the▁▁order ▁",
    "the</s>order", "the </s> order", " </s> ", "</s>  </s>", "the  <mask>  order", "<s> the", "<unk>☃", "☃", "☃ ☃", "☃  ☃☃ the☃ ☃", "<unk> ☃",
    "付款  订单\u3000订单", "الطلبات  بعد ", "Zahlung  über\t\tBestellung  ", "e\u0301  e\u0301", "😀  😀",
]


def main(folder):
    source = json.loads((folder / "tokenizer-unigram.json").read_text(encoding="utf-8"))
    # The library wants a template for pairs of texts, too. It is not used.
    source["post_processor"].setdefault("pair", source["post_processor"]["single"] + [{"Sequence": {"id": "B", "type_id": 1}}])
    dice = random.Random(1)
    parts = ["the", "order", "placed", "o.total", "Zahlung", "παραγγελία", "оплаты", "订单", "☃", "▁", "</s>", ".", "a", " ", " ", " ", "  ", "\n", "\t", "\u00a0", "\u3000", "\u0085"]
    texts = TEXTS + ["".join(dice.choice(parts) for _ in range(dice.randint(2, 14))) for _ in range(60)]
    cases = [(text, 128) for text in texts] + [(text, limit) for text in ("the  order  is  placed ", "  the\n\norder", "   ") for limit in (2, 3, 4, 6)]
    groups = []
    for name, folds, last in GROUPS:
        pre_tokenizer = {"type": "Sequence", "pretokenizers": [SPLIT, last]}
        normalizer = source["normalizer"] if folds else source["normalizer"]["normalizers"][0]
        tokenizer = Tokenizer.from_str(json.dumps({"truncation": None, "padding": None, "decoder": None, **source, "normalizer": normalizer, "pre_tokenizer": pre_tokenizer}))
        ids = []
        for text, limit in cases:
            tokenizer.enable_truncation(limit)
            ids.append({"text": text, "maxTokens": limit, "ids": tokenizer.encode(text).ids})
        groups.append((name, folds, pre_tokenizer, ids))
    lines = [f'{{"tokenizers":"{tokenizers.__version__}","groups":[']
    for number, (name, folds, pre_tokenizer, ids) in enumerate(groups):
        lines.append(json.dumps({"name": name, "foldsSpaces": folds, "preTokenizer": pre_tokenizer}, separators=(",", ":"))[:-1] + ',"cases":[')
        lines += [json.dumps(item, separators=(",", ":")) + ("," if index < len(ids) - 1 else "") for index, item in enumerate(ids)]
        lines.append("]}" + ("," if number < len(groups) - 1 else ""))
    lines.append("]}")
    (folder / "whitespace-split.json").write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main(pathlib.Path(sys.argv[1]))
