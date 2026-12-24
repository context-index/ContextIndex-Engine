#!/usr/bin/env python3
# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Expected token ids of byte-level BPE tokenizers with use_regex, from the reference implementation (Hugging Face `tokenizers`).

    pip install tokenizers==0.23.2
    python tools/tokenizer-reference-data/generate.py tests/ContextIndex.Engine.Embeddings.Onnx.Tests/ReferenceData

writes small tokenizers in the form of the files of GPT-2, RoBERTa and ModernBERT, with vocabularies learned from the sentences below, and
the ids the library gives for the texts. To compare with the real file of a model, give its path; the ids are written to the second path:

    python tools/tokenizer-reference-data/generate.py --file <tokenizer.json> <ids.json>
"""

import json
import random
import sys
from pathlib import Path

import tokenizers
from tokenizers import Tokenizer, models, normalizers, pre_tokenizers, trainers

CORPUS = [
    "The order is shipped after the payment is confirmed. Orders that aren't paid are cancelled after thirty days.",
    "How is an order placed? The customer places the order, and we'll confirm it. It's the shop's job; they've done it, I'm sure, and you're told.",
    "Die Bestellung wird nach der Zahlung versendet. Bestellungen ohne Zahlung werden nach dreißig Tagen storniert.",
    "La commande est expédiée après le paiement. Les commandes non payées sont annulées après trente jours.",
    "Заказ отправляется после оплаты. Заказы без оплаты отменяются через тридцать дней.",
    "تشحن الطلبات بعد تأكيد الدفع. تلغى الطلبات غير المدفوعة بعد ثلاثين يوما.",
    "订单在付款后发货。未付款的订单在三十天后取消。",
    "SELECT o.id, o.total FROM orders o WHERE o.total > 100 ORDER BY o.total DESC;\n    public int Total(int order)\n    {\n        return order;\n    }\n",
    "2024 2025 2026 100 1000 10:30 3.14",
]

# Name -> text. The names appear in the messages of the tests.
TEXTS = {
    "empty": "",
    "one space": " ",
    "sentence": "The order is shipped after the payment is confirmed.",
    "leading space": " The order",
    "contractions": "It's we'll they've I'm you're aren't he'd",
    "contractions in capitals": "IT'S WE'LL I'M",
    "apostrophes alone": "' '' 's ''s '' s 'x' !'s 'l 'll 'r",
    "typographic apostrophe": "it’s we’ll",
    "several spaces": "the  order   is    here",
    "spaces at the end": "order   ",
    "spaces only": "     ",
    "line ends": "order\n\nis\r\n paid\n",
    "space before a line end": "order  \n  is \n\n  paid",
    "tabs": "\tif\t\torder\t",
    "code": "    public int Total(int order)\n    {\n        return order;\n    }\n",
    "numbers": "100 1000 3.14 10:30 ½ ² ٣٤ Ⅷ 二",
    "letters and digits": "order66 v2.0 a1b2",
    "punctuation": "order... (paid)! --- ?!? #1 @x $5 €5",
    "German": "Bestellungen nach dreißig Tagen",
    "French": "expédiée après",
    "decomposed accents": "expe\u0301die\u0301e apre\u0300s",
    "normalized token": "\u00e9 \u00e9\u00e9 e\u0301e\u0301 e\u0301\u00e9",
    "Russian": "Заказ отправляется",
    "Arabic": "تلغى الطلبات غير المدفوعة",
    "Chinese": "订单在付款后发货。 未付款",
    "Hindi with marks": "भुगतान के बाद",
    "emoji": "order 😀😀 paid 👩‍👩‍👧 !",
    "letters outside the first plane": "𝐀𝐁c 𠀀好 𠮷 a𝟏2 𐌰𐌱",
    "no-break space": "a\u00a0b \u00a0 c\u202f\u3000d",
    "other white space": "a\u0085b\u000bc\u000cd\u2028e\u2029f \u2028g",
    "no white space": "a\u200bb\u180ec\u001cd \u001fe\ufefff",
    "control characters": "a\u0000b\u0001 \u007f",
    "special tokens": "order<|endoftext|>paid</s> <s> [CLS] [SEP]",
    "mask": "the <mask> is paid. the   <mask>  is\n<mask>[MASK] order \t [MASK] .",
    "mask at the start": "  <mask> [MASK]",
    "repeated mask": "<mask> <mask>  [MASK]  [MASK]",
    "strip after": "a <r>  b<r>\n<r> \t\tc  <r>",
    "whole word": "a <w> b a<w> <w>b <w><w> .<w>. _<w> 二<w> <w>",
    "long word": "order" * 60,
    "cut in the middle": "The order is shipped after the payment is confirmed.",
    "cut in white space": "a" + " " * 40 + "b",
}
LIMITS = {"cut in the middle": 7, "cut in white space": 4}
FRAGMENTS = [
    " ", "  ", "\n", "\t", "\u00a0", "'", "'s", "'ll", "'re", "order", "The", "paid", "é", "e\u0301", "ß", "订", "单", "😀", "𝐀", "𠀀", "1", "20", "½",
    ".", ",", "!", "-", "_", "<mask>", "[MASK]", "<r>", "<w>", "<s>", "</s>", "<|endoftext|>", "[SEP]", "    ", "\u0301", "\u200b", "\r\n",
]


def cases(tokenizer):
    tokenizer.no_padding()
    generator = random.Random(20261223)
    texts = [(name, LIMITS.get(name, 512), text) for name, text in TEXTS.items()]
    for number in range(60):
        parts = generator.choices(FRAGMENTS, k=generator.randint(3, 16))
        texts.append((f"random {number}", generator.choice([512, 512, 9]), "".join(parts)))
    for name, limit, text in texts:
        tokenizer.enable_truncation(limit)
        yield {"name": name, "maxTokens": limit, "text": text, "ids": tokenizer.encode(text).ids}


def added(content, number, special=True, **flags):
    return {
        "id": number, "content": content, "single_word": False, "lstrip": False, "rstrip": False, "normalized": False, "special": special, **flags,
    }


def learn(normalizer=None):
    """Vocabulary and merges, learned with the words the tokenizer itself uses."""
    tokenizer = Tokenizer(models.BPE())
    if normalizer:
        tokenizer.normalizer = normalizer
    tokenizer.pre_tokenizer = pre_tokenizers.ByteLevel(add_prefix_space=False, use_regex=True)
    trainer = trainers.BpeTrainer(vocab_size=560, min_frequency=2, show_progress=False, initial_alphabet=pre_tokenizers.ByteLevel.alphabet())
    tokenizer.train_from_iterator(CORPUS * 2, trainer)
    model = json.loads(tokenizer.to_str())["model"]
    return model["vocab"], [" ".join(merge) for merge in model["merges"]]


def tokenizer_file(first, last, build):
    """The vocabulary with the special tokens `first` before and `last` after the learned pieces."""
    vocab, merges = learn(normalizers.NFC() if build is modernbert else None)
    names = [*first, *sorted(vocab, key=vocab.get), *last]
    ids = {name: number for number, name in enumerate(names)}
    return {"version": "1.0", "truncation": None, "padding": None, **build(ids, merges)}


def old_model(ids, merges):
    # As in the published files: no type of the model, no use_regex.
    return {
        "dropout": None, "unk_token": None, "continuing_subword_prefix": "", "end_of_word_suffix": "", "fuse_unk": False, "vocab": ids, "merges": merges,
    }


def gpt2(ids, merges):
    return {
        "added_tokens": [added("<|endoftext|>", ids["<|endoftext|>"], normalized=True)],
        "normalizer": None,
        "pre_tokenizer": {"type": "ByteLevel", "add_prefix_space": False, "trim_offsets": True},
        "post_processor": {"type": "ByteLevel", "add_prefix_space": True, "trim_offsets": False},
        "model": old_model(ids, merges),
    }


def roberta(ids, merges, prefix_space=False):
    return {
        "added_tokens": [
            *[added(name, ids[name], normalized=True) for name in ("<s>", "<pad>", "</s>", "<unk>")],
            added("<mask>", ids["<mask>"], normalized=True, lstrip=True),
        ],
        "normalizer": None,
        "pre_tokenizer": {"type": "ByteLevel", "add_prefix_space": prefix_space, "trim_offsets": True},
        "post_processor": {
            "type": "RobertaProcessing", "sep": ["</s>", ids["</s>"]], "cls": ["<s>", ids["<s>"]], "trim_offsets": True, "add_prefix_space": prefix_space,
        },
        "model": old_model(ids, merges),
    }


def roberta_prefix_space(ids, merges):
    return roberta(ids, merges, prefix_space=True)


def modernbert(ids, merges):
    def special(name):
        return {"id": name, "ids": [ids[name]], "tokens": [name]}

    return {
        "added_tokens": [
            *[added(" " * count, ids[" " * count], special=False, normalized=True) for count in (4, 3, 2)],
            added("[UNK]", ids["[UNK]"]), added("[CLS]", ids["[CLS]"]), added("[SEP]", ids["[SEP]"]), added("[PAD]", ids["[PAD]"]),
            added("[MASK]", ids["[MASK]"], lstrip=True),
            # Flags the published file does not use.
            added("<r>", ids["<r>"], rstrip=True), added("<w>", ids["<w>"], single_word=True),
            added("e\u0301e\u0301", ids["e\u0301e\u0301"], special=False, normalized=True),
        ],
        "normalizer": {"type": "NFC"},
        "pre_tokenizer": {"type": "ByteLevel", "add_prefix_space": False, "trim_offsets": True, "use_regex": True},
        "post_processor": {
            "type": "TemplateProcessing",
            "single": [
                {"SpecialToken": {"id": "[CLS]", "type_id": 0}}, {"Sequence": {"id": "A", "type_id": 0}}, {"SpecialToken": {"id": "[SEP]", "type_id": 0}},
            ],
            "pair": [{"Sequence": {"id": "A", "type_id": 0}}, {"Sequence": {"id": "B", "type_id": 0}}],
            "special_tokens": {name: special(name) for name in ("[CLS]", "[SEP]")},
        },
        "model": {
            "type": "BPE", "dropout": None, "unk_token": None, "continuing_subword_prefix": None, "end_of_word_suffix": None, "fuse_unk": False,
            "byte_fallback": False, "ignore_merges": False, "vocab": ids, "merges": [merge.split(" ") for merge in merges],
        },
    }


ROBERTA = (["<s>", "<pad>", "</s>", "<unk>"], ["<mask>"])
KINDS = {
    "gpt2": (gpt2, [], ["<|endoftext|>"], "<|endoftext|>"),
    "roberta": (roberta, *ROBERTA, "<pad>"),
    "roberta-prefix-space": (roberta_prefix_space, *ROBERTA, "<pad>"),
    "modernbert": (
        modernbert, [], [" " * 4, " " * 3, " " * 2, "[UNK]", "[CLS]", "[SEP]", "[PAD]", "[MASK]", "<r>", "<w>", "e\u0301e\u0301"], "[PAD]",
    ),
}


def write(path, pad, tokenizer):
    lines = ",\n".join("    " + json.dumps(case, ensure_ascii=True) for case in cases(tokenizer))
    path.write_text(f'{{\n  "padId": {pad},\n  "cases": [\n{lines}\n  ]\n}}\n', encoding="utf-8", newline="\n")


def main():
    if tokenizers.__version__ != "0.23.2":
        sys.exit(f"tokenizers 0.23.2 is needed, this is {tokenizers.__version__}.")
    if len(sys.argv) == 4 and sys.argv[1] == "--file":
        # The format of the test `Real_tokenizers_match_the_reference`.
        Path(sys.argv[3]).write_text(json.dumps(list(cases(Tokenizer.from_file(sys.argv[2])))), encoding="utf-8")
        return
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    folder = Path(sys.argv[1])
    for kind, (build, first, last, pad) in KINDS.items():
        content = json.dumps(tokenizer_file(first, last, build), ensure_ascii=False, separators=(",", ":"))
        (folder / f"tokenizer-{kind}.json").write_text(content + "\n", encoding="utf-8", newline="\n")
        tokenizer = Tokenizer.from_str(content)
        write(folder / f"expected-{kind}.json", tokenizer.token_to_id(pad), tokenizer)


if __name__ == "__main__":
    main()
