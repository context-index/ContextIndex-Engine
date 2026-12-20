// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>Text of strangers on its way to the server. These parts need no server.</summary>
[Collection(nameof(Robustness))]
public sealed class PostgreSqlRobustnessTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData("a")]
    [InlineData("a ")]
    [InlineData("\0")]
    [InlineData("\uD800")]
    [InlineData("\uDC00\uD800")]
    [InlineData("\uFFFF")]
    [InlineData("\u0301")]
    [InlineData("' : \\ ")]
    [InlineData("\u001B0")]
    public async Task Text_of_any_shape_becomes_valid_values(string piece)
    {
        var text = HostileInput.Repeat(piece, 5_000_000);
        var name = string.Concat(piece.Select(c => char.IsAsciiLetterOrDigit(c) ? c.ToString() : $"[{(int)c:X4}]"));
        var result = await HostileInput.MeasureAsync($"postgresql, 5 million characters of '{name}'", _ =>
        {
            var encoded = Sql.Encode(text);
            Assert.False(encoded.Contains('\0'));
            Assert.Equal(text, Sql.Decode(encoded));
            var words = FullText.Words(text);
            var vector = FullText.Vector(words, new Dictionary<string, string>());
            // The server refuses a tsvector above 1 MB; the literal has the numbers as text.
            Assert.InRange(vector.Length, 0, 8_000_000);
            Assert.DoesNotContain('\0', vector);
            return Task.CompletedTask;
        }, Limit);
        Assert.Null(result.Failure);
    }

    [Fact]
    public async Task Countless_different_words_stay_below_the_limit_of_the_server()
    {
        var text = string.Join(' ', Enumerable.Range(0, 800_000).Select(i => "w" + i));
        var result = await HostileInput.MeasureAsync("postgresql, 800 000 different words", _ =>
        {
            Assert.InRange(FullText.Vector(FullText.Words(text), new Dictionary<string, string>()).Length, 1, 2_000_000);
            return Task.CompletedTask;
        }, Limit);
        Assert.Null(result.Failure);
    }
}
