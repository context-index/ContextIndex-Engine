// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// What a model takes of the memory of a graphics processor, by the number of its layers there. The weights are read from the file; the memory of the
/// contexts is an estimate that is rather too high: all answers at once, each with the whole context window.
/// </summary>
/// <param name="LayerBytes">The weights of each layer without the output, in their order.</param>
/// <param name="OutputBytes">The weights of the output, which counts as one more layer.</param>
/// <param name="ContextBytesPerLayer">The memory of all contexts for one layer (keys and values).</param>
/// <param name="FixedBytes">What is needed as soon as one layer is there: the driver, the buffers to compute in, and the image projector.</param>
public sealed record LlamaModelMemory(IReadOnlyList<long> LayerBytes, long OutputBytes, long ContextBytesPerLayer, long FixedBytes)
{
    /// <summary>The prompt is read in parts of this size (<see cref="LlamaSharpBackend"/>).</summary>
    internal const int BatchTokens = ChatMemoryEstimate.BatchTokens;

    /// <summary><see cref="ChatMemoryEstimate.RuntimeBytes"/>.</summary>
    internal const long RuntimeBytes = ChatMemoryEstimate.RuntimeBytes;

    /// <summary>All layers, counted as llama.cpp does: the output is one.</summary>
    public int Layers => LayerBytes.Count + 1;

    /// <summary>The part of <see cref="OutputBytes"/> that is a copy of what stays in the memory of the computer: the input of a model without an output of its own.</summary>
    public long CopiedBytes { get; init; }

    /// <summary>The weights of the file that move to the graphics processor with this many layers, and so need no memory of the computer.</summary>
    public long FileBytesOnGpu(int layers) =>
        LayerBytes.Skip(LayerBytes.Count - Math.Clamp(layers, 0, LayerBytes.Count)).Sum() + (layers > LayerBytes.Count ? OutputBytes - CopiedBytes : 0);

    /// <summary>What this many layers take. llama.cpp puts the last ones on the graphics processor.</summary>
    public long BytesFor(int layers)
    {
        if (layers <= 0)
        {
            return 0;
        }
        checked
        {
            var last = Math.Min(layers, LayerBytes.Count);
            long weights = 0;
            for (var layer = LayerBytes.Count - last; layer < LayerBytes.Count; layer++)
            {
                weights += LayerBytes[layer];
            }
            if (layers > LayerBytes.Count)
            {
                weights += OutputBytes;
            }
            else
            {
                // Versions of llama.cpp differ in whether the output is the first layer there or the last one: the larger result counts.
                weights = Math.Max(weights, weights - LayerBytes[LayerBytes.Count - last] + OutputBytes);
            }
            return FixedBytes + weights + (last * ContextBytesPerLayer);
        }
    }

    /// <summary>The most layers that stay within this memory; 0: not even one.</summary>
    public int LayersWithin(long bytes)
    {
        var layers = 0;
        while (layers < Layers && BytesFor(layers + 1) <= bytes)
        {
            layers++;
        }
        return layers;
    }

    /// <summary>Reads the sizes from the headers of the file and its other parts. Null: they do not say enough.</summary>
    /// <param name="options">The options of the model.</param>
    /// <param name="contextTokens">The context window of an answer.</param>
    public static LlamaModelMemory? Read(LlamaCppModelOptions options, int contextTokens)
    {
        try
        {
            var first = ReadSizes(options.ModelPath);
            var parts = first.Numbers.GetValueOrDefault("split.count", 1);
            var tensors = new List<(string Name, long Bytes)>(first.Tensors);
            for (var part = 2; part <= parts; part++)
            {
                if (PartPath(options.ModelPath, part, parts) is not { } path)
                {
                    return null;
                }
                tensors.AddRange(ReadSizes(path).Tensors);
            }
            var projector = options.ProjectorPath is { } file ? new FileInfo(file).Length : 0;
            return Create(first with { Tensors = tensors }, contextTokens, options.MaxParallelGenerations, projector);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OverflowException or ChatFailureException)
        {
            // The load reports what is wrong with the file.
            return null;
        }
    }

    /// <summary>The path of another part of a model: llama.cpp names them <c>name-00001-of-00003.gguf</c>.</summary>
    internal static string? PartPath(string first, int part, long parts)
    {
        var ending = string.Create(CultureInfo.InvariantCulture, $"-00001-of-{parts:D5}.gguf");
        return first.EndsWith(ending, StringComparison.OrdinalIgnoreCase)
            ? string.Create(CultureInfo.InvariantCulture, $"{first[..^ending.Length]}-{part:D5}-of-{parts:D5}{first[^5..]}") : null;
    }

    internal static LlamaModelMemory? Create(GgufSizes sizes, int contextTokens, int parallel, long projectorBytes)
    {
        var layers = Number("block_count");
        var width = Number("embedding_length");
        var heads = Number("attention.head_count");
        if (layers is < 1 or > 100_000 || width < 1 || heads < 1 || sizes.Tokens < 1)
        {
            return null;
        }
        checked
        {
            var weights = new long[layers];
            long output = 0, embeddings = 0;
            var hasOutput = false;
            foreach (var (name, bytes) in sizes.Tensors)
            {
                if (name.StartsWith("blk.", StringComparison.Ordinal))
                {
                    var number = name.AsSpan(4);
                    var end = number.IndexOf('.');
                    if (end < 1 || !int.TryParse(number[..end], NumberStyles.None, CultureInfo.InvariantCulture, out var layer))
                    {
                        return null;
                    }
                    // Some files have more layers than the model runs with, for guessing tokens ahead.
                    weights[Math.Min(layer, weights.Length - 1)] += bytes;
                }
                else if (name.StartsWith("token_embd", StringComparison.Ordinal) || name.StartsWith("per_layer_token_embd", StringComparison.Ordinal))
                {
                    // The input always stays in the memory of the computer.
                    embeddings += name == "token_embd.weight" ? bytes : 0;
                }
                else
                {
                    output += bytes;
                    hasOutput |= name == "output.weight";
                }
            }
            // Without an output of its own a model uses its embeddings, and llama.cpp keeps a second copy of them for that.
            var copied = hasOutput ? 0 : embeddings;
            output += copied;

            // Of the keys and values llama.cpp keeps 16-bit numbers, for a multiple of 256 tokens.
            var cells = ChatMemoryEstimate.Cells(contextTokens);
            var pairs = NumberOr("attention.head_count_kv", heads);
            var key = NumberOr("attention.key_length", (width + heads - 1) / heads);
            var value = NumberOr("attention.value_length", (width + heads - 1) / heads);
            var context = cells * pairs * (key + value) * 2 * parallel;
            var compute = (long)ChatMemoryEstimate.ComputeBytes(cells, sizes.Tokens, heads, width, parallel);
            return new LlamaModelMemory(weights, output, context, RuntimeBytes + compute + projectorBytes) { CopiedBytes = copied };
        }

        long NumberOr(string name, long other)
        {
            var number = Number(name);
            return number > 0 ? number : other;
        }

        long Number(string name) => sizes.Numbers.GetValueOrDefault(sizes.Architecture + "." + name);
    }

    private static GgufSizes ReadSizes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
        return GgufHeader.ReadSizes(stream);
    }
}
