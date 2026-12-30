// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>Reading a graph's inputs, outputs and operators from byte ranges fetched before the whole file is downloaded.</summary>
public sealed class OnnxGraphInspectorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A graph with a large field between its inputs and its outputs, so that a reader that only has the two ends still finds both.</summary>
    private static (byte[] Bytes, byte[] Tail) BuildGraph()
    {
        var filler = OnnxBytes.Field(50, new byte[200_000]);
        var tail = OnnxBytes.Graph(OnnxBytes.Input("input_ids"), OnnxBytes.Input("attention_mask"), OnnxBytes.States());
        var graph = OnnxBytes.Graph(filler, tail);
        byte[] bytes = [.. OnnxBytes.Number(1, 7), .. OnnxBytes.Field(7, graph)];
        return (bytes, tail);
    }

    [Fact]
    public void A_whole_file_given_as_one_range_is_complete()
    {
        var (bytes, _) = BuildGraph();

        var inspection = OnnxGraphInspector.Inspect(bytes.Length, [new OnnxByteRange(0, bytes)], Ct);

        Assert.True(inspection.IsComplete);
        Assert.Equal(["input_ids", "attention_mask"], inspection.Inputs);
        Assert.Equal(["last_hidden_state"], inspection.Outputs);
        Assert.Empty(inspection.Operators);
    }

    [Fact]
    public void The_head_and_the_tail_together_find_everything_without_the_gap_between_them()
    {
        var (bytes, tail) = BuildGraph();
        var headLength = bytes.Length - tail.Length - 100_000;
        OnnxByteRange[] ranges =
        [
            new(0, bytes.AsMemory(0, headLength)),
            new(bytes.Length - tail.Length, bytes.AsMemory(bytes.Length - tail.Length)),
        ];

        var inspection = OnnxGraphInspector.Inspect(bytes.Length, ranges, Ct);

        Assert.True(inspection.IsComplete);
        Assert.Equal(["input_ids", "attention_mask"], inspection.Inputs);
        Assert.Equal(["last_hidden_state"], inspection.Outputs);
    }

    [Fact]
    public void The_head_alone_says_it_is_incomplete_and_finds_no_input_that_is_only_past_the_gap()
    {
        var (bytes, tail) = BuildGraph();
        var headLength = bytes.Length - tail.Length - 100_000;

        var inspection = OnnxGraphInspector.Inspect(bytes.Length, [new OnnxByteRange(0, bytes.AsMemory(0, headLength))], Ct);

        Assert.False(inspection.IsComplete);
        Assert.Empty(inspection.Inputs);
        Assert.Empty(inspection.Outputs);
    }

    [Fact]
    public void There_must_be_at_least_one_range_and_none_past_the_files_length()
    {
        var (bytes, _) = BuildGraph();

        Assert.Throws<ArgumentException>("ranges", () => OnnxGraphInspector.Inspect(bytes.Length, [], Ct));
        Assert.Throws<ArgumentException>("ranges", () => OnnxGraphInspector.Inspect(bytes.Length, [new OnnxByteRange(bytes.Length - 1, new byte[2])], Ct));
    }
}
