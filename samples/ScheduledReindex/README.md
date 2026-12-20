<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Sample: scheduled reindex

A `RunScheduler` synchronises a folder when it starts and one hour after every run. The clock is virtual (`VirtualTimeProvider`), so the sample
moves "one hour" in a moment and always prints the same lines.

**What it shows:** `CollectionSchedule` (`RunAtStart`, `RescanInterval`), `EngineRunExecutor`, `SchedulerOptions.Consent` (nothing starts unasked:
the default refuses every run the scheduler proposes), the events of the scheduler (`RunQueued`, `RunEnded`), `GetStatus()`, and stopping the
scheduler before the engine is disposed. In an application leave `TimeProvider` at its default, and give the schedule watched folders
(`CollectionSchedule.Watch`) to run after file changes too.

**Run:**

```
dotnet run --project samples/ScheduledReindex
```

**Expect:**

```
Start: run Completed; found 2 of 3 notes.
After 59 minutes: no run yet, status Idle.
After 61 minutes: run Completed (Rescan); found 3 of 3 notes.
```

The third note is written after the first run; only the rescan finds it. Code: [ScheduledReindexSample.cs](ScheduledReindexSample.cs).
