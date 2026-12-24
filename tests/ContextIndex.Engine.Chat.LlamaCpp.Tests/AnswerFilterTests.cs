// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

public sealed class AnswerFilterTests
{
    [Theory]
    [InlineData("Hello world", "Hello world")]
    [InlineData("One. STOP Two.", "One. ")]
    [InlineData("STOP", "")]
    [InlineData("One. STO", "One. STO")]
    [InlineData("SSTOP", "S")]
    [InlineData("a###b STOP", "a")]
    [InlineData("<think>Hm. STOP</think>\n\nYes.", "Yes.")]
    [InlineData("\n<think></think>Yes.", "Yes.")]
    [InlineData("<think>never ends", "")]
    [InlineData("<thin", "<thin")]
    [InlineData("<thing> is a tag", "<thing> is a tag")]
    [InlineData("The tag <think> opens it </think>.", "The tag <think> opens it </think>.")]
    [InlineData("  indented", "  indented")]
    [InlineData("", "")]
    public void The_answer_does_not_depend_on_how_the_output_is_cut(string output, string answer)
    {
        for (var size = 1; size <= Math.Max(1, output.Length); size++)
        {
            Assert.Equal(answer, Read(new AnswerFilter(["STOP", "###"], "prompt"), output.Chunk(size).Select(part => new string(part))));
        }
    }

    [Fact]
    public void A_reasoning_block_the_template_opened_is_left_out()
    {
        Assert.Equal("Yes.", Read(new AnswerFilter([], "[ assistant ] <think>\n"), ["Hm", ".</th", "ink>", "\n", "\nYes", "."]));
    }

    [Fact]
    public void Text_is_passed_on_as_soon_as_it_cannot_be_a_stop_sequence()
    {
        var filter = new AnswerFilter(["STOP"], "prompt");
        Assert.Equal("One ", filter.Add("One ST"));
        Assert.Equal("STAR ", filter.Add("AR "));
        Assert.False(filter.Stopped);
        Assert.Equal("two", filter.Add("twoSTOPthree"));
        Assert.True(filter.Stopped);
        Assert.Empty(filter.Add("four"));
        Assert.Empty(filter.Finish());
    }

    [Theory]
    [InlineData("<think>\nHm. STOP </thin\n</think>\n\nYes.", "Hm. STOP </thin")]
    [InlineData("<think>never ends ", "never ends")]
    [InlineData("<think>almost </thi", "almost </thi")]
    [InlineData("<think>\n\n</think>Yes.", "")]
    [InlineData("Yes, <think>no</think>.", "")]
    public void The_reasoning_is_complete_however_the_output_is_cut(string output, string reasoning)
    {
        for (var size = 1; size <= output.Length; size++)
        {
            var filter = new AnswerFilter(["STOP"], "prompt");
            var read = "";
            foreach (var part in output.Chunk(size))
            {
                filter.Add(new string(part));
                read += filter.TakeReasoning();
            }
            filter.Finish();
            Assert.Equal(reasoning, read + filter.TakeReasoning());
        }
    }

    private static string Read(AnswerFilter filter, IEnumerable<string> pieces) => string.Concat(pieces.Select(filter.Add)) + filter.Finish();
}
