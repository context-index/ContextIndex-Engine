// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.OpenAICompatible.Tests;

public sealed class ChatServerExceptionTests : EngineExceptionTests
{
    // The package throws the exception of the chat package.
    protected override Assembly[] Assemblies => [typeof(OpenAICompatibleChatModel).Assembly, typeof(ChatFailureException).Assembly];
}

public sealed class PackageTests
{
    [Fact]
    public void The_package_brings_no_third_party_package()
    {
        var closure = PackageClosure.Closure("ContextIndex.Engine.Chat.OpenAICompatible");
        Assert.Empty(closure.Packages);
        Assert.Equal(["ContextIndex.Engine", "ContextIndex.Engine.Abstractions", "ContextIndex.Engine.Chat"], closure.Projects);
        Assert.Equal(["Microsoft.NETCore.App"], closure.FrameworkReferences);
    }
}
