// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;

namespace ContextIndex.Engine.Tests.Embeddings;

public sealed class VectorSpaceTests
{
    [Fact]
    public void An_id_is_read_back_into_the_same_space()
    {
        var space = new VectorSpace("BAAI/bge-m3", "5617a9f6", 1024, EmbeddingPooling.Cls, EmbeddingNormalization.None, "t512-abcd", "txt3");
        Assert.True(VectorSpace.TryParse(space.Id, out var read));
        Assert.Equal(space, read);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("model")]
    [InlineData("m|1|4|Mean|L2|default")]
    [InlineData("m|1|4|Mean|L2|default|t|more")]
    [InlineData("m|1|0|Mean|L2|default|t")]
    [InlineData("m|1|04|Mean|L2|default|t")]
    [InlineData("m|1|4|0|L2|default|t")]
    [InlineData("m|1|4|9|L2|default|t")]
    [InlineData("m|1|4|Mean|l2|default|t")]
    [InlineData("m| |4|Mean|L2|default|t")]
    public void Anything_else_is_no_space(string? id)
    {
        Assert.False(VectorSpace.TryParse(id, out var space));
        Assert.Null(space);
    }
}
