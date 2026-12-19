// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>Every package tracks its public API (design 4.3): both PublicAPI files exist and the analyzer is wired for all of src.</summary>
public sealed class PublicApiFileTests
{
    public static TheoryData<string> Projects() => [.. ProjectNames()];

    private static string[] ProjectNames() =>
    [
        .. Directory.GetFiles(Path.Combine(PackageClosure.RepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.Ordinal)!,
    ];

    [Theory]
    [MemberData(nameof(Projects))]
    public void Every_package_has_both_public_api_files_with_nullable_annotations(string project)
    {
        foreach (var name in new[] { "PublicAPI.Shipped.txt", "PublicAPI.Unshipped.txt" })
        {
            var path = Path.Combine(PackageClosure.RepositoryRoot(), "src", project, name);
            Assert.True(File.Exists(path), $"{project} has no {name}.");
            Assert.Equal("#nullable enable", File.ReadLines(path).First());
        }
    }

    [Fact]
    public void The_public_api_analyzer_is_referenced_for_every_package_and_its_rules_are_errors()
    {
        var root = PackageClosure.RepositoryRoot();
        var props = File.ReadAllText(Path.Combine(root, "src", "Directory.Build.props"));
        Assert.Contains("Microsoft.CodeAnalysis.PublicApiAnalyzers", props, StringComparison.Ordinal);
        var editorConfig = File.ReadAllLines(Path.Combine(root, ".editorconfig"));
        foreach (var rule in new[] { "RS0016", "RS0017", "RS0036", "RS0037" })
        {
            Assert.Contains($"dotnet_diagnostic.{rule}.severity = error", editorConfig);
        }
        Assert.Equal(4, ProjectNames().Length);
        foreach (var project in ProjectNames())
        {
            Assert.Equal("All", PackageClosure.DirectDependencies(project)["Microsoft.CodeAnalysis.PublicApiAnalyzers"]);
        }
    }
}
