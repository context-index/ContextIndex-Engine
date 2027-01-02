// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// <see cref="PartialOnnxGraph.Read"/>: input and output declarations read from a graph's first and last bytes alone, the weights between
/// them never fetched. The file has <c>input_ids</c> and <c>attention_mask</c>, a big initializer in between, and the output after it, so
/// that the gap this test leaves out is exactly the initializer's own (never read) raw data.
/// </summary>
public sealed class PartialOnnxGraphTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// A fixed byte, repeated many times, that occurs nowhere else in the file: locating it gives the exact range of the raw data the reader
    /// never has to touch, without hard-coding an offset that would break if the byte layout of a helper changed.
    /// </summary>
    private static (byte[] File, Range Gap) Build()
    {
        var rawData = new byte[200_000];
        Array.Fill(rawData, (byte)0xAB);
        var weight = OnnxBytes.Field(5, OnnxBytes.Tensor("w", OnnxBytes.Float, [50_000], OnnxBytes.Field(9, rawData)));
        var graph = OnnxBytes.Graph(OnnxBytes.Input("input_ids"), OnnxBytes.Input("attention_mask"), weight, OnnxBytes.States());
        var file = OnnxBytes.Model(graph);
        var start = file.AsSpan().IndexOf(rawData);
        Assert.True(start >= 0);
        return (file, start..(start + rawData.Length));
    }

    [Fact]
    public void Head_and_tail_around_the_weights_read_the_whole_graph()
    {
        var (file, gap) = Build();
        var (gapStart, gapEnd) = (gap.Start.Value, gap.End.Value);

        var result = PartialOnnxGraph.Read(file.AsMemory(..gapStart), file.AsMemory(gapEnd..), file.Length, Ct);

        Assert.True(result.Complete);
        Assert.Equal(["input_ids", "attention_mask"], result.Inputs.Select(input => input.Name));
        Assert.Equal(["last_hidden_state"], result.Outputs.Select(output => output.Name));
        Assert.Equal(OnnxGraphFile.Int64Type, result.Inputs[0].ElementType);
        Assert.Equal(OnnxGraphFile.FloatType, result.Outputs[0].ElementType);
    }

    [Fact]
    public void Without_the_tail_the_inputs_before_the_gap_are_still_read()
    {
        var (file, gap) = Build();

        var result = PartialOnnxGraph.Read(file.AsMemory(..gap.Start.Value), ReadOnlyMemory<byte>.Empty, file.Length, Ct);

        Assert.False(result.Complete);
        Assert.Equal(["input_ids", "attention_mask"], result.Inputs.Select(input => input.Name));
        Assert.Empty(result.Outputs);
    }

    [Fact]
    public void A_head_that_covers_the_whole_file_needs_no_tail()
    {
        var (file, _) = Build();

        var result = PartialOnnxGraph.Read(file, ReadOnlyMemory<byte>.Empty, file.Length, Ct);

        Assert.True(result.Complete);
        Assert.Equal(["input_ids", "attention_mask"], result.Inputs.Select(input => input.Name));
        Assert.Equal(["last_hidden_state"], result.Outputs.Select(output => output.Name));
    }

    [Fact]
    public void It_agrees_with_reading_the_whole_file()
    {
        using var files = new RepositoryFolder();
        var (file, gap) = Build();
        var (gapStart, gapEnd) = (gap.Start.Value, gap.End.Value);
        files.Write("model.onnx", file);

        var full = OnnxGraphFile.Read(files.PathOf("model.onnx"), Ct);
        var partial = PartialOnnxGraph.Read(file.AsMemory(..gapStart), file.AsMemory(gapEnd..), file.Length, Ct);

        Assert.Equal(full.Inputs.Select(input => input.Name), partial.Inputs.Select(input => input.Name));
        Assert.Equal(full.Outputs.Select(output => output.Name), partial.Outputs.Select(output => output.Name));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_head_or_tail_longer_than_the_file_is_refused(bool asHead)
    {
        var (file, _) = Build();
        Assert.Throws<ArgumentException>(asHead ? "head" : "tail", () => PartialOnnxGraph.Read(
            asHead ? file : ReadOnlyMemory<byte>.Empty, asHead ? ReadOnlyMemory<byte>.Empty : file, file.Length - 1, Ct));
    }

    [Fact]
    public void A_length_that_is_not_positive_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>("length", () => PartialOnnxGraph.Read(ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, 0, Ct));

    [Fact]
    public void Damaged_bytes_in_the_head_are_refused_like_a_damaged_file()
    {
        // A tag of 0 (field number 0) is invalid and caught from the head alone, not a reason to call it merely incomplete.
        byte[] head = [0x00];
        Assert.Throws<InvalidDataException>(() => PartialOnnxGraph.Read(head, ReadOnlyMemory<byte>.Empty, 10, Ct));
    }
}
