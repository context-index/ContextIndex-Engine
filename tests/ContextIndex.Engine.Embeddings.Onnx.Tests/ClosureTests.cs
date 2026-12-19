// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>What the package brings to an application.</summary>
public sealed class ClosureTests
{
    private const string Package = "ContextIndex.Engine.Embeddings.Onnx";

    [Fact]
    public void The_package_brings_only_the_managed_part_of_onnx_runtime()
    {
        var closure = PackageClosure.Closure(Package);
        Assert.Empty(PackageClosure.FindBanned(closure));
        Assert.Equal(["ContextIndex.Engine.Abstractions"], closure.Projects);
        Assert.Equal(["Microsoft.NETCore.App"], closure.FrameworkReferences);
        Assert.Contains("Microsoft.ML.OnnxRuntime.Managed", closure.Packages, StringComparer.OrdinalIgnoreCase);
        Assert.All(closure.Packages, package => Assert.True(
            package.Equals("Microsoft.ML.OnnxRuntime.Managed", StringComparison.OrdinalIgnoreCase)
            || package.StartsWith("System.", StringComparison.OrdinalIgnoreCase), $"Unexpected package: {package}"));
        Assert.Empty(PackageClosure.MeasureDeployment(Package, "win-x64").NativeFiles);
    }

    [Fact]
    public void No_other_package_references_it()
    {
        foreach (var project in PackageClosure.SourceProjects().Where(project => project != Package))
        {
            Assert.DoesNotContain(Package, PackageClosure.Closure(project).Projects);
        }
    }
}
