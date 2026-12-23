// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;
using ContextIndex.Engine.Embeddings.Onnx.Tests;

// Uses the tokenizer and the pooling, which need no native library. Then it embeds one word and prints the result or the error code with its
// values, then every ONNX Runtime library that is in the process. A session of its own and the setup must end in the same way as the provider;
// a line is printed only when they do not.
using var model = new TestModel();
var tokens = EmbeddingTokenizer.Load(Path.Combine(model.Folder, "tokenizer.json")).Encode("red", 8);
if (tokens.Length != 3 || VectorPooling.Finish(VectorPooling.Pool(EmbeddingPooling.Mean, [3, 4], 0, 1, 1, 2), 2, EmbeddingNormalization.L2) is null)
{
    Console.WriteLine("The tokenizer or the pooling does not work.");
}
await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, model.Source);
string? code = null;
try
{
    var result = (await provider.EmbedAsync(["red"], EmbeddingPurpose.Query))[0];
    Console.WriteLine(result.Error?.ToString() ?? "embedded");
}
catch (EmbeddingException exception)
{
    code = exception.ErrorCode;
    Console.WriteLine(code);
    foreach (var (name, value) in exception.EngineMessage.Args.OrderBy(arg => arg.Key, StringComparer.Ordinal))
    {
        Console.WriteLine($"{name}={value}");
    }
}
await ExpectAsync("Prepare", () => Task.Run(OnnxRuntimeSetup.Prepare));
await ExpectAsync("OpenAsync", async () =>
{
    using var session = await OnnxEmbeddingSession.OpenAsync(
        TestModel.Definition, new ModelFolderLease(model.Folder), ExecutionProviders.Cpu, EmbeddingTokenizer.Load(Path.Combine(model.Folder, "tokenizer.json")));
    session.Run([tokens], tokens.Length);
});
using var process = Process.GetCurrentProcess();
foreach (ProcessModule library in process.Modules)
{
    if (library.ModuleName.Contains("onnxruntime", StringComparison.OrdinalIgnoreCase)
        && !library.ModuleName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine(library.FileName);
    }
}

async Task ExpectAsync(string name, Func<Task> action)
{
    string? actual = null;
    try
    {
        await action();
    }
    catch (EmbeddingException exception)
    {
        actual = exception.ErrorCode;
    }
    if (actual != code)
    {
        Console.WriteLine($"{name}: {actual ?? "no error"}");
    }
}
