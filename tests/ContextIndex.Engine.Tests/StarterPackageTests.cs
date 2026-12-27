// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Text.RegularExpressions;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>The Starter meta-package has no code, and brings exactly its six packages with what they need.</summary>
public sealed partial class StarterPackageTests
{
    private const string Starter = PackageClosure.StarterPackage;

    /// <summary>What a beginner gets (the project references of the Starter project and the list of its README).</summary>
    private static readonly string[] Members =
    [
        "ContextIndex.Engine",
        "ContextIndex.Engine.Analyzers.Code",
        "ContextIndex.Engine.Analyzers.Documents",
        "ContextIndex.Engine.Analyzers.Pdf",
        "ContextIndex.Engine.Hosting",
        "ContextIndex.Engine.Store.Sqlite",
    ];

    /// <summary>Packages that carry large native files or are optional: the README says how to add them, the Starter must not.</summary>
    private static readonly string[] LeftOut =
    [
        "ContextIndex.Engine.Chat",
        "ContextIndex.Engine.Chat.LlamaCpp",
        "ContextIndex.Engine.Chat.OpenAICompatible",
        "ContextIndex.Engine.Embeddings.Onnx",
        "ContextIndex.Engine.Models",
        "ContextIndex.Engine.Store.PostgreSql",
        "ContextIndex.Engine.Testing",
        "ContextIndex.Engine.WebSearch",
    ];

    private static string Folder => Path.Combine(PackageClosure.RepositoryRoot(), "src", Starter);

    [Fact]
    public void The_project_has_only_project_references_to_the_six_packages_and_no_code()
    {
        var project = File.ReadAllText(Path.Combine(Folder, Starter + ".csproj"));
        Assert.Equal(Members, ProjectReference().Matches(project).Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("<PackageReference", project, StringComparison.Ordinal);
        Assert.Contains("<IncludeBuildOutput>false</IncludeBuildOutput>", project, StringComparison.Ordinal);
        var sources = Directory.GetFiles(Folder, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        Assert.False(sources.Any(), "A meta-package has no code.");
    }

    [Fact]
    public void The_closure_is_the_six_packages_what_they_need_and_hosting_s_scheduler()
    {
        var closure = PackageClosure.Closure(Starter);
        // Hosting needs Scheduling and the engine needs Abstractions; nothing else is an engine project.
        string[] expected = [.. Members, "ContextIndex.Engine.Abstractions", "ContextIndex.Engine.Scheduling"];
        Assert.Equal(expected.Order(StringComparer.Ordinal), closure.Projects);
        Assert.All(LeftOut, name => Assert.DoesNotContain(name, closure.Projects));
    }

    [Fact]
    public void The_third_party_packages_are_those_of_the_six_packages_and_none_other()
    {
        var expected = Members.SelectMany(name => PackageClosure.Closure(name).Packages).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(expected, PackageClosure.Closure(Starter).Packages);
        Assert.Equal(["Microsoft.NETCore.App"], PackageClosure.Closure(Starter).FrameworkReferences);
    }

    [Fact]
    public void Only_the_parsers_of_the_code_analyzers_are_banned_packages_in_it() =>
        Assert.Equal(
            ["Microsoft.CodeAnalysis.Analyzers", "Microsoft.CodeAnalysis.Common", "Microsoft.CodeAnalysis.CSharp", "TreeSitter.DotNet"],
            PackageClosure.FindBanned(Starter));

    [Fact]
    public void The_readme_names_every_package_it_brings_and_every_package_it_leaves_out()
    {
        var readme = File.ReadAllText(Path.Combine(Folder, "README.md"));
        Assert.All(Members, name => Assert.Contains($"`{name}`", readme, StringComparison.Ordinal));
        Assert.All(LeftOut, name => Assert.Contains($"dotnet add package {name} --prerelease", readme, StringComparison.Ordinal));
        Assert.Contains("dotnet add package ContextIndex.Engine.Starter --prerelease", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_else_references_the_starter_and_every_package_is_either_a_member_or_left_out()
    {
        Assert.All(PackageClosure.SourceProjects().Where(project => project != Starter), project => Assert.DoesNotContain(Starter, PackageClosure.Closure(project).Projects));
        // The MSBuild SDK of the native files is neither a member nor a package to add: an application names it with an Sdk element.
        var accounted = Members.Concat(LeftOut).Append(Starter).Append("ContextIndex.Engine.Abstractions").Append("ContextIndex.Engine.Scheduling")
            .Append("ContextIndex.Engine.Natives.Sdk");
        Assert.Equal(PackageClosure.SourceProjects(), accounted.Order(StringComparer.Ordinal));
    }

    [GeneratedRegex(@"<ProjectReference Include=""\.\.\\([\w.]+)\\[\w.]+\.csproj""")]
    private static partial Regex ProjectReference();
}
