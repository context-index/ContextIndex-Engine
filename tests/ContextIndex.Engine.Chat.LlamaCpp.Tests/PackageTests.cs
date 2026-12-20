// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

public sealed class LlamaCppExceptionTests : EngineExceptionTests
{
    // The package throws the exception of the chat package.
    protected override Assembly[] Assemblies => [typeof(LlamaCppChatModel).Assembly, typeof(ChatFailureException).Assembly];
}

/// <summary>The application chooses the native backend; the package must not bring one.</summary>
public sealed class PackageTests
{
    private const string Package = "ContextIndex.Engine.Chat.LlamaCpp";

    [Fact]
    public void The_package_brings_LLamaSharp_but_no_native_backend()
    {
        var closure = PackageClosure.Closure(Package);
        Assert.Contains("LLamaSharp", closure.Packages);
        Assert.DoesNotContain(closure.Packages, package => package.StartsWith("LLamaSharp.", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(PackageClosure.FindBanned(closure));
        Assert.Equal(["ContextIndex.Engine", "ContextIndex.Engine.Abstractions", "ContextIndex.Engine.Chat"], closure.Projects);
        Assert.Equal(["Microsoft.NETCore.App"], closure.FrameworkReferences);
        foreach (var runtime in new[] { "win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-arm64" })
        {
            var size = PackageClosure.MeasureDeployment(Package, runtime);
            Assert.Equal(0L, size.NativeAssets);
            TestContext.Current.TestOutputHelper?.WriteLine($"{runtime}: engine {size.EngineAssemblies} B, packages {size.PackageAssemblies} B");
        }
    }
}
