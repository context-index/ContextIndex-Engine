// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Threading.Channels;
using ContextIndex.Engine;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Scheduling;
using ContextIndex.Engine.Store.Sqlite;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Samples.ScheduledReindex;

/// <summary>
/// A <see cref="RunScheduler"/> that synchronises a folder when it starts and then every hour. The clock is virtual: the sample moves
/// it by hand, so a day of scheduling takes a moment and nothing depends on the real time.
/// </summary>
public static class ScheduledReindexSample
{
    private static readonly Guid SourceId = Guid.Parse("a3f0b2c1-77d4-4e0a-8c55-1f2d3b4a5c6d");

    /// <summary>Runs the sample. It makes its own folder with two notes and adds a third one later.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken cancellationToken = default)
    {
        var work = Path.Combine(Path.GetTempPath(), "contextindex-sample-" + Guid.NewGuid().ToString("N"));
        var notes = Directory.CreateDirectory(Path.Combine(work, "notes")).FullName;
        await File.WriteAllTextAsync(Path.Combine(notes, "monday.md"), "Monday: plan the release.", cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(notes, "tuesday.md"), "Tuesday: review the documentation.", cancellationToken);
        try
        {
            await using var engine = await EngineBuilder.Create()
                .UseStore(new SqliteIndexStore(Path.Combine(work, "index.db")))
                .OpenAsync(cancellationToken);
            var collection = new CollectionSpec("notes", [FileSource.Create(SourceId, notes, ScanPolicy.Documents)]);
            engine.SetCollection(collection);

            // The virtual clock. Every delay of the scheduler counts on it, so the sample decides when an hour has passed.
            var clock = new VirtualTimeProvider();
            var ends = new RunEndSink();
            var scheduler = new RunScheduler(new EngineRunExecutor(engine), new SchedulerOptions
            {
                TimeProvider = clock,
                Events = ends,
                // Nothing starts unasked: the host says yes to the runs the scheduler proposes. The default says no to all of them.
                Consent = RunConsent.Approve,
            });
            // Rescan one hour after the end of the last run, and once when the scheduler starts. No folder is watched here.
            scheduler.SetSchedule(new CollectionSchedule(new CollectionRef("notes")) { RunAtStart = true, RescanInterval = TimeSpan.FromHours(1) });

            using var stop = new CancellationTokenSource();
            var running = scheduler.RunAsync(stop.Token);
            try
            {
                var first = await ends.NextAsync(cancellationToken);
                await output.WriteLineAsync($"Start: run {first.Outcome}; found {await CountAsync(engine, cancellationToken)} of 3 notes.");

                await File.WriteAllTextAsync(Path.Combine(notes, "wednesday.md"), "Wednesday: ship the release.", cancellationToken);
                clock.Advance(TimeSpan.FromMinutes(59));
                await output.WriteLineAsync($"After 59 minutes: no run yet, status {scheduler.GetStatus().Collections[0].Activity}.");

                clock.Advance(TimeSpan.FromMinutes(2));
                var second = await ends.NextAsync(cancellationToken);
                await output.WriteLineAsync($"After 61 minutes: run {second.Outcome} ({second.Trigger}); found {await CountAsync(engine, cancellationToken)} of 3 notes.");
            }
            finally
            {
                // Stop the scheduler before the engine is disposed.
                await stop.CancelAsync();
                await running;
            }
            return 0;
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // How many of the three notes a keyword search finds.
    private static async Task<int> CountAsync(IndexEngine engine, CancellationToken cancellationToken)
    {
        var found = 0;
        foreach (var word in new[] { "Monday", "Tuesday", "Wednesday" })
        {
            var result = await engine.SearchAsync(new SearchQuery(word, ["notes"], SearchMode.Keyword), cancellationToken);
            found += result.Hits.Count > 0 ? 1 : 0;
        }
        return found;
    }
}

/// <summary>Receives the events of the scheduler and hands out the end of every run.</summary>
internal sealed class RunEndSink : IEngineEventSink
{
    private readonly Channel<RunEnded> _ends = Channel.CreateUnbounded<RunEnded>();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, RunTrigger> _triggers = [];

    public void Publish(EngineEvent engineEvent)
    {
        switch (engineEvent)
        {
            case RunQueued queued:
                _triggers[queued.Ticket] = queued.Trigger;
                break;
            case RunEnded ended:
                _ends.Writer.TryWrite(ended);
                break;
        }
    }

    public async Task<RunEndInfo> NextAsync(CancellationToken cancellationToken)
    {
        // Real time limit of the sample, so that a mistake ends it instead of hanging.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        var ended = await _ends.Reader.ReadAsync(limit.Token);
        return new RunEndInfo(ended.Outcome, _triggers.GetValueOrDefault(ended.Ticket));
    }
}

internal sealed record RunEndInfo(RunOutcome Outcome, RunTrigger Trigger);
