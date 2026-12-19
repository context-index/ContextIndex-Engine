// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.Tests;

public sealed class ChatExceptionTests : EngineExceptionTests
{
    protected override Assembly[] Assemblies => [typeof(ChatOrchestrator).Assembly];
}

/// <summary>The package is managed and brings nothing but the engine.</summary>
public sealed class PackageTests
{
    [Fact]
    public void The_package_brings_only_the_engine_and_no_native_file()
    {
        const string package = "ContextIndex.Engine.Chat";
        var closure = PackageClosure.Closure(package);
        Assert.Empty(closure.Packages);
        Assert.Equal(["ContextIndex.Engine", "ContextIndex.Engine.Abstractions"], closure.Projects);
        Assert.Equal(["Microsoft.NETCore.App"], closure.FrameworkReferences);
        var size = PackageClosure.MeasureDeployment(package, "win-x64");
        Assert.Equal((0L, 0L), (size.PackageAssemblies, size.NativeAssets));
    }
}
