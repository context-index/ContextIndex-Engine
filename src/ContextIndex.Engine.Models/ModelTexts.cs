// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Models;

/// <summary>
/// What a catalog says about a model to people, in one language (<see cref="ModelManifest.Texts"/>). Plain text without markup; an application
/// shows it as text. Each value is optional.
/// </summary>
public sealed record ModelTexts
{
    /// <summary>What the model is good for.</summary>
    public string? Description { get; init; }

    /// <summary>What a user should know besides, for example a limit of its quality.</summary>
    public string? Notes { get; init; }

    /// <summary>
    /// The languages the model supports, as a text for people, for example <c>over 140 languages</c>. It restricts nothing; a list that the chat
    /// enforces is <see cref="ChatModelFacts.SupportedReplyLanguages"/>.
    /// </summary>
    public string? Languages { get; init; }
}
