<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Testing

Test support for applications and for your own index stores. The store contracts come as abstract xunit.v3 classes. Give them an `IStoreFactory`:

<!-- snippet: skip MyStoreFactory is the factory of the reader's own store -->
```csharp
public sealed class MyStoreRequiredTests : RequiredStoreContractTests<MyStoreFactory>;

[CollectionDefinition("Memory", DisableParallelization = true)]
public sealed class MemoryTests;

[Collection("Memory")]
public sealed class MyStoreOptionalTests : OptionalStoreContractTests<MyStoreFactory>;

public sealed class MyStoreFactTests : FactStoreContractTests<MyStoreFactory>; // does nothing without StoreFeature.Facts
```

The optional tests measure the memory of the whole process when the store writes streams itself. They need a collection that does not run beside
other tests; otherwise the memory of those tests counts too.

For the tests of an application with chat, `FakeChatModel` is an `IChatModel` with a script instead of a model file:

```csharp
using ContextIndex.Engine.Chat;
using ContextIndex.Engine.Testing;

var model = new FakeChatModel(
    FakeChatReply.Text("The tower ", "is 93 metres high."),
    new FakeChatReply(new ChatModelText("half an ans")) { Error = new TimeoutException() });
var chat = new ChatOrchestrator(model);
await foreach (var item in chat.AnswerAsync(new ChatTurnRequest("How high is the tower?")))
{
    Console.WriteLine(item);
}
Console.WriteLine(model.Requests[0].Messages[^1].Content);
```

`FakeChatReply.ToolCall` asks for a tool, and `WaitsForCancellation` lets the model hang until the turn is cancelled.

## Install

```
dotnet add package ContextIndex.Engine.Testing --prerelease
```

It also contains contract tests for run journals and conversation stores, an in-memory store, fakes and `VirtualTimeProvider`, a clock the test moves. For hosts that pass engine events on: `ContentScanningEventSink` looks for marker texts in every event it receives, and `EngineEventContract.FindViolations` checks that an event type can carry no free text. The package brings the xunit.v3 libraries but no test runner.

## What it needs

- xunit.v3 (the package brings its libraries, but no test runner: your test project adds `xunit.v3` itself).
- An `IStoreFactory` for your store; for a journal an `IRunJournalFactory`. Nothing native, no model.

## Related packages

- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): the engine and its stores
- [`ContextIndex.Engine.Chat`](https://www.nuget.org/packages/ContextIndex.Engine.Chat): the chat that `FakeChatModel` is for
- [`ContextIndex.Engine.Store.Sqlite`](https://www.nuget.org/packages/ContextIndex.Engine.Store.Sqlite): an example: its test project derives one class per suite
- [`ContextIndex.Engine.Abstractions`](https://www.nuget.org/packages/ContextIndex.Engine.Abstractions): the contracts you implement

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
All packages, their dependencies and sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md).
