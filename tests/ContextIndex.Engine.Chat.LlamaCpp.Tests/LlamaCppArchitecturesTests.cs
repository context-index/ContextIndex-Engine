// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>A hand-kept list of GGUF architectures known to load with the pinned llama.cpp build.</summary>
public sealed class LlamaCppArchitecturesTests
{
    [Theory]
    [InlineData("llama")]
    [InlineData("qwen3")]
    [InlineData("QWEN3")]
    [InlineData("gemma3")]
    public void A_known_architecture_is_supported(string architecture) => Assert.True(LlamaCppArchitectures.IsKnownSupported(architecture));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("some-future-architecture")]
    public void An_unknown_architecture_is_not(string? architecture) => Assert.False(LlamaCppArchitectures.IsKnownSupported(architecture));
}
