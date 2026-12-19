// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Text.RegularExpressions;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>What every package needs before it can be published.</summary>
public sealed partial class PackagingTests
{
    public static TheoryData<string> Projects() => [.. PackageClosure.SourceProjects()];

    [Theory]
    [MemberData(nameof(Projects))]
    public void Every_package_has_a_readme_and_a_description(string project)
    {
        var folder = Path.Combine(PackageClosure.RepositoryRoot(), "src", project);
        Assert.Contains($"# {project}", File.ReadAllLines(Path.Combine(folder, "README.md")));
        Assert.Contains("<Description>", File.ReadAllText(Path.Combine(folder, project + ".csproj")), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Projects))]
    public void Every_third_party_package_of_the_closure_is_in_the_notices(string project)
    {
        var notices = File.ReadAllText(Path.Combine(PackageClosure.RepositoryRoot(), "THIRD-PARTY-NOTICES.md"));
        var listed = PackageId().Matches(notices).Select(match => match.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(PackageClosure.Closure(project).Packages,
            package => Assert.True(listed.Contains(package), $"{package} is missing in THIRD-PARTY-NOTICES.md."));
    }

    [GeneratedRegex(@"[A-Za-z][\w.]*\w")]
    private static partial Regex PackageId();
}
