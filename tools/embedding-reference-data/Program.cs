// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using ContextIndex.Infrastructure.Embeddings;
using EmbeddingReferenceData;
using Microsoft.ML.OnnxRuntime;

if (args is not [var output])
{
    Console.Error.WriteLine("Usage: EmbeddingReferenceData <output folder>");
    return 1;
}
Directory.CreateDirectory(output);
var json = new JsonSerializerOptions { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

(string Kind, object Content)[] tokenizers =
[
    ("wordpiece", Tokenizers.WordPiece()),
    ("bytelevel-bpe", Tokenizers.ByteLevelBpe()),
    ("sentencepiece-bpe", Tokenizers.SentencePieceBpe()),
    ("unigram", Tokenizers.Unigram()),
];
foreach (var (kind, content) in tokenizers)
{
    Write($"tokenizer-{kind}.json", JsonSerializer.Serialize(content, json) + "\n");
}

(string Name, int MaxTokens, string Text)[] texts =
[
    ("empty", 128, ""),
    ("spaces", 128, "   "),
    ("english", 128, "How is an order placed? It's shipped after the payment."),
    ("german", 128, "Bestellungen werden erst nach der Zahlungsbestätigung versendet; die Rückgabefrist beträgt DREIẞIG oder dreißig Tage."),
    ("french, decomposed accents", 128, "La commande est expe\u0301die\u0301e apre\u0300s le paiement a\u0300 Gene\u0300ve."),
    ("russian", 128, "Заказы отправляются после оплаты, ёлка."),
    ("greek, final sigma", 128, "ΟΙ ΠΑΡΑΓΓΕΛΙΕΣ χωρίς πληρωμή ακυρώνονται."),
    ("arabic with vowel signs", 128, "تُشحن الطلبات بعد تأكيد الدفع."),
    ("hindi", 128, "भुगतान के बाद ऑर्डर भेजा जाता है।"),
    ("chinese and japanese", 128, "订单在付款后发货。注文はお支払い後に発送されます。"),
    ("emoji", 128, "order 😀 👩‍💻 ok 🇨🇭"),
    ("compatibility characters", 128, "Ｏｒｄｅｒ　１００％ ﬁnal™ ½ … order\u200Bed\u00A0now"),
    ("code", 128, "public int Total(int order)\r\n{\r\n\treturn order + 100;\r\n}\n\n\nSELECT o.id FROM orders o;"),
    ("line breaks and control characters", 128, "order\n\norder\t\torder\u0001\u0007order  order   order"),
    ("special tokens", 128, "[CLS] order [SEP] <s>order</s> <bos>order<eos> order<|endoftext|><|im_start|> [MASK] <mask> <pad> [PAD] <unk>"),
    ("cut", 12, "The order is shipped after the payment is confirmed. Orders that are not paid are cancelled after thirty days."),
    ("cut inside a script", 12, "Заказ 订单 😀 Bestellung παραγγελία الطلبات"),
    ("cut at a special token", 12, "order order order order order order <s></s> [SEP] <bos> <|endoftext|> order"),
];

// A model row for every token of the largest vocabulary.
var loaded = tokenizers.Select(entry => (entry.Kind, Tokenizer: EmbeddingTokenizer.Load(Path.Combine(output, $"tokenizer-{entry.Kind}.json")))).ToList();
var encoded = loaded.ToDictionary(entry => entry.Kind, entry => texts.Select(text => entry.Tokenizer.Encode(text.Text, text.MaxTokens)).ToList());
var rows = (encoded.Values.SelectMany(ids => ids).SelectMany(ids => ids).Max() / 128 + 1) * 128;
rows = Math.Max(rows, 768);
var modelPath = Path.Combine(output, "model.onnx");
File.WriteAllBytes(modelPath, Model.Build(rows));

OrtEnv.Instance().DisableTelemetryEvents();
using var session = new InferenceSession(modelPath);
foreach (var (kind, tokenizer) in loaded)
{
    var cases = texts.Zip(encoded[kind], (text, ids) => JsonSerializer.Serialize(
        new
        {
            name = text.Name,
            maxTokens = text.MaxTokens,
            text = text.Text,
            ids,
            vectors = new
            {
                Mean = Vector(ids, EmbeddingPooling.Mean),
                Cls = Vector(ids, EmbeddingPooling.Cls),
                LastToken = Vector(ids, EmbeddingPooling.LastToken),
                Model = Vector(ids, EmbeddingPooling.SentenceEmbedding),
            },
        },
        json));
    Write($"expected-{kind}.json", $"{{\"padId\":{tokenizer.PadId},\"cases\":[\n{string.Join(",\n", cases)}\n]}}\n");
    Console.WriteLine($"{kind}: {encoded[kind].Sum(ids => ids.Length)} tokens in {texts.Length} texts");
}
Console.WriteLine($"model: {rows} rows");
return 0;

void Write(string name, string content) => File.WriteAllText(Path.Combine(output, name), content, new UTF8Encoding(false));

// One text, as the original provider runs it on the processor.
float[] Vector(int[] ids, EmbeddingPooling pooling)
{
    long[] shape = [1, ids.Length];
    using var input = OrtValue.CreateTensorValueFromMemory(ids.Select(id => (long)id).ToArray(), shape);
    using var mask = OrtValue.CreateTensorValueFromMemory(Enumerable.Repeat(1L, ids.Length).ToArray(), shape);
    using var options = new RunOptions();
    var pooledByModel = pooling == EmbeddingPooling.SentenceEmbedding;
    using var results = session.Run(
        options, ["input_ids", "attention_mask"], [input, mask], [pooledByModel ? "sentence_embedding" : "last_hidden_state"]);
    var states = results[0].GetTensorDataAsSpan<float>();
    var vector = pooledByModel ? states.ToArray() : EmbeddingPoolingMath.Pool(pooling, states, 0, ids.Length, ids.Length, Model.Dimensions);
    return EmbeddingPoolingMath.Finish(vector, Model.Dimensions);
}
