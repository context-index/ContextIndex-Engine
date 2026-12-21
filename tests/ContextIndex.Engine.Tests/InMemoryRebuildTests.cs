// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>Builder and rebuild over the in-memory store: every optional store feature is emulated.</summary>
public sealed class InMemoryRebuildTests : RebuildTests<InMemoryStoreFactory>
{
    // TEMPORARY stress loop (removed before the branch is finished): measures how often the search sees a deleted version.
    public static TheoryData<int> StressRounds => [.. Enumerable.Range(1, 250)];

    [Theory]
    [MemberData(nameof(StressRounds))]
    public Task Stress_searches_never_see_anything_but_one_complete_version(int round) =>
        round > 0 ? Searches_never_see_anything_but_one_complete_version() : Task.CompletedTask;
}
