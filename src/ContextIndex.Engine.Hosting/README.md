<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Hosting

Runs ContextIndex Engine in a .NET generic host (`Microsoft.Extensions.Hosting`): the engine opens and closes with the host, and the
scheduler runs as a hosted service. Applications without a service container do not need it; they use `EngineBuilder`.

## Install

```
dotnet add package ContextIndex.Engine.Hosting --prerelease
```

<!-- snippet: params Guid sourceId, string notesFolder -->
```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Hosting;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// "sourceId" is a Guid you keep, "notesFolder" the full path of a folder.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton<IndexStoreBase>(_ => new SqliteIndexStore("notes.db"));
builder.Services.AddSingleton<IRunJournal>(_ => new SqliteRunJournal("runs.db"));
builder.Services.AddSingleton(RunConsent.Approve);   // default: only runs you ask for start
builder.Services.AddContextIndexEngine(options =>
{
    options.Configuration = builder.Configuration.GetSection("ContextIndexEngine");
    options.OnOpened = (services, engine, cancellationToken) =>
    {
        var notes = new CollectionSpec("notes", [FileSource.Create(sourceId, notesFolder, ScanPolicy.Documents)]);
        engine.SetCollection(notes);
        services.GetRequiredService<RunScheduler>().SetSchedule(CollectionSchedule.Watch(notes));
        return ValueTask.CompletedTask;
    };
});
await builder.Build().RunAsync();
```

For search by meaning, register an `IEmbeddingProvider` as a singleton too, for example the `OnnxEmbeddingProvider` of
`ContextIndex.Engine.Embeddings.Onnx`: every run then gives its new passages vectors, and the search uses them.

Inject `IndexEngine` to search and `RunScheduler` to ask for runs. Another hosted service injects `EngineHost` and reads `Engine` in its
`StartAsync`, because it is created before the engine opens. `EngineHost.GetStatus()` is the source for a health check.

Settings, the order of starting and stopping, and what happens when a run does not stop:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#running-in-a-generic-host).

## What it needs

- A .NET generic host. The package uses only the Microsoft.Extensions abstractions that are part of .NET 11 and does not bring `Host` itself: a console
  application adds it with `dotnet add package Microsoft.Extensions.Hosting` (a Worker Service or ASP.NET Core project has it already).
- A store registered as a singleton (`IndexStoreBase`), for example `SqliteIndexStore`. No native file, no model, no network access.

## Related packages

- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): the engine that the host opens and closes
- [`ContextIndex.Engine.Scheduling`](https://www.nuget.org/packages/ContextIndex.Engine.Scheduling): the scheduler the host runs as a hosted service
- [`ContextIndex.Engine.Store.Sqlite`](https://www.nuget.org/packages/ContextIndex.Engine.Store.Sqlite): a store to register
- [`ContextIndex.Engine.Starter`](https://www.nuget.org/packages/ContextIndex.Engine.Starter): this package and the others of a first setup

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
