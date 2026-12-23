// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// The speed of a device, from <see cref="OnnxEmbeddingSession.Measure"/>. An application keeps it in a store of its own, together with the
/// <see cref="EmbeddingDeviceTuning"/> it measured. Compare only measurements with the same model and the same texts.
/// </summary>
/// <param name="DeviceId">The device, from <see cref="IExecutionProviderModule.DeviceId"/>.</param>
/// <param name="Texts">The texts that were computed, each one once per pass.</param>
/// <param name="Tokens">Their tokens, without padding.</param>
/// <param name="Duration">The time for them.</param>
public sealed record EmbeddingDeviceMeasurement(string DeviceId, int Texts, long Tokens, TimeSpan Duration)
{
    /// <summary>The texts per second; 0 without a duration.</summary>
    public double TextsPerSecond => Duration > TimeSpan.Zero ? Texts / Duration.TotalSeconds : 0;
}
