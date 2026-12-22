// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>The event sink receives no content over the in-memory store.</summary>
public sealed class InMemoryEventContentTests : EventContentTests<InMemoryStoreFactory>;

/// <summary>Every event of the core packages keeps the shape that cannot carry content; one that does not is found.</summary>
public sealed class EventContractTests
{
    [Fact]
    public void The_events_of_the_contracts_and_the_engine_carry_no_free_text()
    {
        var assemblies = new[] { typeof(EngineEvent).Assembly, typeof(IndexRunner).Assembly };
        Assert.Contains(typeof(IndexRunFinished), EngineEventContract.EventTypes(assemblies));
        Assert.Contains(typeof(ModelLoadMeasured), EngineEventContract.EventTypes(assemblies));
        Assert.Empty(EngineEventContract.FindViolations(assemblies));
    }

    [Fact]
    public void An_event_with_a_text_an_exception_or_an_object_breaks_the_contract()
    {
        Assert.Equal(
            [
                "LeakyEvent.Cause: the type Exception can carry content",
                "LeakyEvent.Hits: the type Object can carry content",
                "LeakyEvent.Lines: text that is not listed in EngineEventContract.TextProperties",
                "LeakyEvent.Text: text that is not listed in EngineEventContract.TextProperties",
                "LeakyPart.Name: text that is not listed in EngineEventContract.TextProperties",
            ],
            EngineEventContract.FindViolations(typeof(LeakyEvent).Assembly).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_listed_text_property_exists_on_an_event_or_on_a_record_inside_one()
    {
        // The names of the other packages are checked by their own tests; here only those whose type is in the core packages.
        var core = new[] { typeof(EngineEvent).Assembly, typeof(IndexRunner).Assembly }
            .SelectMany(assembly => assembly.GetExportedTypes()).ToLookup(type => type.Name);
        foreach (var name in EngineEventContract.TextProperties.Keys)
        {
            var (type, property) = (name[..name.IndexOf('.')], name[(name.IndexOf('.') + 1)..]);
            foreach (var candidate in core[type])
            {
                Assert.True(candidate.GetProperty(property) is not null, name);
            }
        }
    }

    [Fact]
    public async Task A_run_ends_with_one_IndexRunFinished_after_its_stages()
    {
        var events = new RecordingEventSink();
        var runner = new IndexRunner(new InMemoryRunJournal(), new IndexRunnerOptions { Events = events });
        var outcome = await runner.RunAsync(
            "c", null, (_, _) => throw new InvalidOperationException("secret text"), TestContext.Current.CancellationToken);
        var end = Assert.IsType<IndexRunFinished>(events.Events[^1]);
        Assert.Equal(
            new IndexRunFinished(outcome.Run.Id, IndexRunState.Failed, outcome.Run.Duration!.Value)
            {
                Counts = outcome.Run.Counts,
                ReasonCode = nameof(InvalidOperationException),
            },
            end);
    }
}

/// <summary>An event that breaks the contract in every way (public, so that the contract finds it).</summary>
public sealed record LeakyEvent(string Text, Exception Cause) : EngineEvent
{
    public IReadOnlyList<string> Lines { get; init; } = [];

    public object? Hits { get; init; }

    public int Count { get; init; }

    /// <summary>A record inside an event is checked as well, also when it is nullable.</summary>
    public LeakyPart? Part { get; init; }
}

/// <summary>A record struct with free text, inside <see cref="LeakyEvent"/>.</summary>
public readonly record struct LeakyPart(string Name, long Size);
