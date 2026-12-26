<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Scheduling

Decides when the collections of a ContextIndex Engine index are synchronised: on request, after file changes, periodically, and again after
failures and crashes.

## Install

```
dotnet add package ContextIndex.Engine.Scheduling --prerelease
```

<!-- snippet: params IndexEngine engine, CollectionSpec collection, IRunJournal journal, CancellationToken stopToken -->
```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling;

// "engine" is an open IndexEngine, "collection" one of its collections, "journal" the run journal it uses.
var battery = new RunSwitch("OnBattery");
var scheduler = new RunScheduler(new EngineRunExecutor(engine), new SchedulerOptions
{
    Consent = RunConsent.Approve,   // default: only runs you ask for start
    Conditions = [battery],
    Journal = journal,
});
scheduler.SetSchedule(CollectionSchedule.Watch(collection, rescanInterval: TimeSpan.FromHours(6)));

var running = scheduler.RunAsync(stopToken);   // until stopToken is cancelled

scheduler.RequestRun(CollectionRef.Of(collection));
battery.Set(allowsRuns: false);                // the run stops and continues when it is allowed again
```

Stop the scheduler and await `running` before you dispose the engine.

For a source that is not a folder, such as a database, say that something changed (`NotifyChanged`) or give the schedule a `ChangeProbe`.

What starts first, what is retried and what survives a restart:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#scheduling-index-runs).

## What it needs

- `ContextIndex.Engine` and an open `IndexEngine` to run. Nothing native, no model, no network access.
- A consent port (`IRunConsent`): by default every run the scheduler proposes is refused, so write `RunConsent.Approve` or your own rule.
- Optionally a run journal (`IRunJournal`, for example the `SqliteRunJournal`) to continue runs that a crash interrupted, and an `IScheduleStore` to keep what is waiting over a restart (default: in memory).

## Related packages

- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): the engine whose collections it synchronises
- [`ContextIndex.Engine.Hosting`](https://www.nuget.org/packages/ContextIndex.Engine.Hosting): runs the scheduler as a hosted service of a .NET host
- [`ContextIndex.Engine.Store.Sqlite`](https://www.nuget.org/packages/ContextIndex.Engine.Store.Sqlite): also has the `SqliteRunJournal`

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
