// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;
using ContextIndex.Engine.Embeddings.Onnx.Tests;

// Embeds one word and prints the result or the error code with its values, then every ONNX Runtime library that is in the process.
using var model = new TestModel();
await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, model.Source);
try
{
    var result = (await provider.EmbedAsync(["red"], EmbeddingPurpose.Query))[0];
    Console.WriteLine(result.Error?.ToString() ?? "embedded");
}
catch (EmbeddingException exception)
{
    Console.WriteLine(exception.ErrorCode);
    foreach (var (name, value) in exception.EngineMessage.Args.OrderBy(arg => arg.Key, StringComparer.Ordinal))
    {
        Console.WriteLine($"{name}={value}");
    }
}
using var process = Process.GetCurrentProcess();
foreach (ProcessModule library in process.Modules)
{
    if (library.ModuleName.Contains("onnxruntime", StringComparison.OrdinalIgnoreCase)
        && !library.ModuleName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine(library.FileName);
    }
}
