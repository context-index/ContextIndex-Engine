<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Testing

Test support for your own index stores, as abstract xunit.v3 classes. Give them an `IStoreFactory`:

```csharp
public sealed class MyStoreRequiredTests : RequiredStoreContractTests<MyStoreFactory>;

[CollectionDefinition("Memory", DisableParallelization = true)]
public sealed class MemoryTests;

[Collection("Memory")]
public sealed class MyStoreOptionalTests : OptionalStoreContractTests<MyStoreFactory>;
```

The optional tests measure the memory of the whole process when the store writes streams itself. They need a collection that does not run beside
other tests; otherwise the memory of those tests counts too.

## Install

```
dotnet add package ContextIndex.Engine.Testing --prerelease
```

It also contains run-journal contract tests, an in-memory store, fakes and `VirtualTimeProvider`, a clock the test moves. The package brings the xunit.v3 libraries but no test runner.

## Status and licence

Preview: the API and the index format still change. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
All packages, their dependencies and sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md).
