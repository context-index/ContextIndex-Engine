// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>The size of one inference on a device that needs it in advance (<see cref="IExecutionProviderModule.Shapes"/>).</summary>
/// <param name="Texts">The texts of one inference, at least 1. Free places are filled, and their results thrown away.</param>
/// <param name="Tokens">The tokens per text, at least 1. Shorter texts are padded.</param>
/// <exception cref="ArgumentOutOfRangeException">A value is below 1.</exception>
public sealed record EmbeddingInputShape(int Texts, int Tokens)
{
    /// <summary>The texts of one inference.</summary>
    public int Texts { get; init => field = AtLeastOne(value, nameof(Texts)); } = AtLeastOne(Texts, nameof(Texts));

    /// <summary>The tokens per text.</summary>
    public int Tokens { get; init => field = AtLeastOne(value, nameof(Tokens)); } = AtLeastOne(Tokens, nameof(Tokens));

    private static int AtLeastOne(int value, string name) =>
        value < 1 ? throw new ArgumentOutOfRangeException(name, value, "The value must be at least 1.") : value;
}

/// <summary>Shapes for devices that need them in advance.</summary>
public static class EmbeddingInputShapes
{
    private static readonly EmbeddingInputShape[] Usual = [new(8, 128), new(4, 256), new(2, 512)];

    /// <summary>
    /// 128, 256 and 512 tokens with 8, 4 and 2 texts, up to the limit of the model: the last shape has exactly
    /// <paramref name="maxInputTokens"/> tokens. Empty when the limit is above 512: such a model needs shapes the application chooses, and a
    /// device with the empty list is refused (<see cref="EngineMessageCodes.EmbeddingDeviceShapesTooShort"/>).
    /// </summary>
    /// <param name="maxInputTokens"><see cref="OnnxEmbeddingModel.MaxInputTokens"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">The limit is below 1.</exception>
    public static IReadOnlyList<EmbeddingInputShape> For(int maxInputTokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxInputTokens);
        var last = Array.FindIndex(Usual, shape => shape.Tokens >= maxInputTokens);
        // Not longer than the limit: a model can have no positions beyond it.
        return Array.AsReadOnly<EmbeddingInputShape>(last < 0 ? [] : [.. Usual[..last], Usual[last] with { Tokens = maxInputTokens }]);
    }
}
