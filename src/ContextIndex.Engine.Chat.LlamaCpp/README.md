<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Chat.LlamaCpp

Runs a local GGUF chat model for [ContextIndex.Engine.Chat](https://github.com/context-index/ContextIndex-Engine) with llama.cpp, through
[LLamaSharp](https://github.com/SciSharp/LLamaSharp). Nothing leaves the machine.

## Install

```
dotnet add package ContextIndex.Engine.Chat.LlamaCpp --prerelease
```

**The package contains no native library and no model.** Your application adds the LLamaSharp backend it wants, in exactly the version
0.30.0:

```
dotnet add package LLamaSharp.Backend.Cpu --version 0.30.0
```

On Linux the backend also needs the OpenMP runtime of the system, which the .NET container images do not have
(`apt-get install libgomp1` on Debian and Ubuntu). Without it `OpenAsync` fails with `ChatRuntimeMissing`.

```csharp
using ContextIndex.Engine.Chat;
using ContextIndex.Engine.Chat.LlamaCpp;

await using var model = await LlamaCppChatModel.OpenAsync(new LlamaCppModelOptions("model.gguf")
{
    ContextTokens = 8192,
});
var chat = new ChatOrchestrator(model, new ChatOptions { Retriever = new EngineChatRetriever(engine) });
```

The first answer loads the model; after ten minutes without use its memory is released (`IdleUnloadDelay`).

Models whose chat template writes tool calls as JSON between `<tool_call>` marks (Qwen 2.5, Qwen 3, Granite 4.0) can ask for the tools of your
application: `model.Info.SupportsTools`. A grammar keeps their calls to the offered names and argument types, and `ChatOrchestrator` runs none without
your approval.

Which backends exist for which platform, graphics processors, error codes and limits:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md), section "Local chat models".

## Status and licence

Preview: the API still changes. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
