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

```csharp
using ContextIndex.Engine;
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

What starts first, what is retried and what survives a restart:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#scheduling-index-runs).

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
