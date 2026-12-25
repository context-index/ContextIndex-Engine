// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.Tests;

public sealed class InMemoryConversationStoreContractTests : ManagedConversationStoreContractTests
{
    protected override IManagedConversationStore CreateManagedStore() => new InMemoryConversationStore();
}

/// <summary>The conversation contracts moved to Abstractions: applications compiled against preview.4 still find them.</summary>
public sealed class ForwardedTypeTests
{
    [Theory]
    [InlineData("ChatSource")]
    [InlineData("ChatTurn")]
    [InlineData("IConversationStore")]
    public void The_chat_assembly_forwards_the_conversation_types(string name)
    {
        var type = Type.GetType($"ContextIndex.Engine.Chat.{name}, ContextIndex.Engine.Chat", throwOnError: true)!;
        Assert.Equal("ContextIndex.Engine.Abstractions", type.Assembly.GetName().Name);
    }
}
