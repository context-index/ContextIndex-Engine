// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Hardware;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// <see cref="MetalAdapters.List"/>: empty and harmless on a system that is not macOS. Not run against a real Metal device: there is none
/// where the tests of this repository run.
/// </summary>
public sealed class MetalAdaptersTests
{
    [Fact]
    public void It_is_empty_on_a_system_that_is_not_macOS()
    {
        if (OperatingSystem.IsMacOS())
        {
            return;
        }
        Assert.Empty(MetalAdapters.List());
    }
}
