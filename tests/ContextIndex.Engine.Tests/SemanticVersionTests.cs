// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Tests;

/// <summary>Versions as Semantic Versioning 2.0.0 reads and orders them.</summary>
public sealed class SemanticVersionTests
{
    [Fact]
    public void Versions_are_ordered_as_the_specification_orders_them()
    {
        // The example of section 11 of the specification, and numbers that compare as numbers, not as text.
        string[] ordered =
        [
            "0.9.9", "1.0.0-0", "1.0.0-2", "1.0.0-10", "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2",
            "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.2.0", "1.10.0", "2.0.0-1", "2.0.0", "10.0.0",
            "11.0.0-99999999999999999999999999", "11.0.0-100000000000000000000000000", "11.0.0",
        ];
        var versions = ordered.Select(SemanticVersion.Parse).ToArray();
        for (var i = 0; i < versions.Length; i++)
        {
            for (var j = 0; j < versions.Length; j++)
            {
                Assert.Equal(Math.Sign(i.CompareTo(j)), versions[i].CompareTo(versions[j]));
                Assert.Equal(i < j, versions[i] < versions[j]);
                Assert.Equal(i <= j, versions[i] <= versions[j]);
                Assert.Equal(i > j, versions[i] > versions[j]);
                Assert.Equal(i >= j, versions[i] >= versions[j]);
                Assert.Equal(i == j, versions[i] == versions[j]);
            }
        }
        Assert.Equal(ordered, Enumerable.Reverse(versions).Order().Select(version => version.ToString()));
    }

    [Fact]
    public void Build_metadata_is_kept_but_takes_no_part_in_order_and_equality()
    {
        var version = SemanticVersion.Parse("1.2.3-rc.1+build.5.sha-0a1");
        Assert.Equal((1, 2, 3), (version.Major, version.Minor, version.Patch));
        Assert.Equal(["rc", "1"], version.PreReleaseIdentifiers);
        Assert.Equal(("rc.1", "build.5.sha-0a1", true), (version.PreRelease, version.BuildMetadata, version.IsPreRelease));
        Assert.Equal("1.2.3-rc.1+build.5.sha-0a1", version.ToString());
        var other = SemanticVersion.Parse("1.2.3-rc.1+other");
        Assert.Equal(version, other);
        Assert.Equal(version.GetHashCode(), other.GetHashCode());
        Assert.Equal(0, version.CompareTo(other));
        Assert.False(SemanticVersion.Parse("1.0.0").IsPreRelease);
        Assert.Equal("0.1.0-preview.1", new SemanticVersion(0, 1, 0, "preview.1").ToString());
        Assert.Equal("4.5.6+b", new SemanticVersion(4, 5, 6, buildMetadata: "b").ToString());
        Assert.Equal(1, version.CompareTo(null));
        Assert.True(null < version);
        Assert.False(version.Equals(null));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" 1.0.0")]
    [InlineData("1.0.0 ")]
    [InlineData("v1.0.0")]
    [InlineData("1.0")]
    [InlineData("1.0.0.0")]
    [InlineData("01.0.0")]
    [InlineData("1.00.0")]
    [InlineData("1.0.-1")]
    [InlineData("1.0.0-")]
    [InlineData("1.0.0+")]
    [InlineData("1.0.0-01")]
    [InlineData("1.0.0-a..b")]
    [InlineData("1.0.0-a_b")]
    [InlineData("1.0.0+a+b")]
    [InlineData("1.0.0-ä")]
    [InlineData("2147483648.0.0")]
    [InlineData("１.0.0")]
    public void Anything_else_is_refused(string text)
    {
        Assert.False(SemanticVersion.TryParse(text, out var version));
        Assert.Null(version);
        Assert.Throws<ArgumentException>(() => SemanticVersion.Parse(text));
    }

    [Fact]
    public void Parts_are_checked_when_a_version_is_made_from_them()
    {
        Assert.False(SemanticVersion.TryParse(null, out _));
        Assert.True(SemanticVersion.TryParse("1.0.0-0a.01a+001", out var leadingZeros));
        Assert.Equal("1.0.0-0a.01a+001", leadingZeros.ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemanticVersion(-1, 0, 0));
        Assert.Throws<ArgumentException>(() => new SemanticVersion(1, 0, 0, "01"));
        Assert.Throws<ArgumentException>(() => new SemanticVersion(1, 0, 0, "a b"));
        Assert.Throws<ArgumentException>(() => new SemanticVersion(1, 0, 0, buildMetadata: "a..b"));
        Assert.Equal(SemanticVersion.Parse("1.0.0"), new SemanticVersion(1, 0, 0, "", ""));
    }
}
