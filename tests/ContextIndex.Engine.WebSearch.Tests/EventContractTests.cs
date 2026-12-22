// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.WebSearch.Tests;

/// <summary>The events of the package keep the shape that cannot carry content (<see cref="EngineEventContract"/>).</summary>
public sealed class EventContractTests
{
    [Fact]
    public void The_events_of_the_package_carry_no_free_text()
    {
        Assert.NotEmpty(EngineEventContract.EventTypes(typeof(WebOperationMeasured).Assembly));
        Assert.Empty(EngineEventContract.FindViolations(typeof(WebOperationMeasured).Assembly));
    }
}
