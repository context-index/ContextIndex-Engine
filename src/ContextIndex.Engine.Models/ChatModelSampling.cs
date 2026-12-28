// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Models;

/// <summary>
/// The sampling values a chat model is best run with (<see cref="ChatModelFacts.Sampling"/>, <see cref="ChatModelFacts.ThinkingSampling"/>). They
/// are defaults of the catalog: nothing applies them by itself, and the host may replace every one of them (<see cref="OverriddenBy"/>, or a
/// <c>with</c> expression). The application copies them into <c>ChatSamplingOptions</c> or <c>ChatModelRequest</c>. A value that is null is not
/// said, and the model implementation takes its own default.
/// </summary>
public sealed record ChatModelSampling
{
    /// <summary>The temperature, 0 or more; 0: always the most likely token. Null: not said.</summary>
    public double? Temperature { get; init; }

    /// <summary>Nucleus sampling, above 0 and at most 1; not together with a temperature of 0. Null: not said.</summary>
    public double? TopP { get; init; }

    /// <summary>Only this many of the most likely tokens are drawn from, at least 1; not together with a temperature of 0. Null: not said.</summary>
    public int? TopK { get; init; }

    /// <summary>Only tokens at least this share as likely as the most likely one, 0 (off) to 1; not together with a temperature of 0. Null: not said.</summary>
    public double? MinP { get; init; }

    /// <summary>Makes recent tokens less likely: 1 is off, above 1 repeats less; above 0. Null: not said.</summary>
    public double? RepeatPenalty { get; init; }

    /// <summary>
    /// These values with those of the host in their place: every value the host says counts, every other one stays. When the temperature then is 0,
    /// the <see cref="TopP"/>, <see cref="TopK"/> and <see cref="MinP"/> of these values are left out, because every chat model refuses them there;
    /// those the host says stay, so that its mistake is reported and not hidden.
    /// </summary>
    /// <param name="host">The values of the host; null: none.</param>
    public ChatModelSampling OverriddenBy(ChatModelSampling? host)
    {
        if (host is null)
        {
            return this;
        }
        var temperature = host.Temperature ?? Temperature;
        var greedy = temperature <= 0;
        return new ChatModelSampling
        {
            Temperature = temperature,
            TopP = host.TopP ?? (greedy ? null : TopP),
            TopK = host.TopK ?? (greedy ? null : TopK),
            MinP = host.MinP ?? (greedy ? null : MinP),
            RepeatPenalty = host.RepeatPenalty ?? RepeatPenalty,
        };
    }

    /// <summary>The same ranges as a request to a chat model, so that the values of a catalog are never refused there.</summary>
    internal bool IsValid =>
        (Temperature is not { } temperature || (double.IsFinite(temperature) && temperature >= 0))
        && TopP is null or (> 0 and <= 1)
        && TopK is null or >= 1
        && MinP is null or (>= 0 and <= 1)
        && (RepeatPenalty is not { } penalty || (double.IsFinite(penalty) && penalty > 0))
        && !(Temperature <= 0 && (TopP is not null || TopK is not null || MinP is not null));
}
