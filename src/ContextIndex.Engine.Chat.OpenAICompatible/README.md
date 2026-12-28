<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Chat.OpenAICompatible

Chat models on a server for [ContextIndex.Engine.Chat](https://github.com/context-index/ContextIndex-Engine): any server with the
OpenAI-compatible chat completions interface (OpenAI and other providers, vLLM, the server of llama.cpp, LM Studio), and
[Ollama](https://ollama.com/).

## Install

```
dotnet add package ContextIndex.Engine.Chat.OpenAICompatible --prerelease
```

**The prompt leaves your application.** The server gets the question, the passages of the index, earlier turns and the results of tools. Name
only a server that may read them.

A provider on the internet:

<!-- snippet: params IndexEngine engine -->
```csharp
using ContextIndex.Engine;
using ContextIndex.Engine.Chat;
using ContextIndex.Engine.Chat.OpenAICompatible;

// Create the model once and keep it.
using var model = new OpenAICompatibleChatModel(new OpenAICompatibleChatOptions(new Uri("https://llm.example/v1"), "model-name", ContextTokens: 32_000)
{
    GetApiKeyAsync = _ => new(Environment.GetEnvironmentVariable("LLM_API_KEY")),
    SupportsTools = true,
});
var chat = new ChatOrchestrator(model, new ChatOptions { Retriever = new EngineChatRetriever(engine) });
```

Ollama on this computer:

```csharp
using ContextIndex.Engine.Chat.OpenAICompatible;

using var model = new OllamaChatModel(new OllamaChatOptions(new Uri("http://localhost:11434"), "qwen3:8b", ContextTokens: 16_384)
{
    AllowInternalAddress = true,
    SupportsTools = true,
    SupportsReasoning = true,
});
```

Whether the model can think, the server can often say. `OpenAsync` asks it, and `ChatServerModels.ListAsync` lists the models of a server:

```csharp
using ContextIndex.Engine.Chat.OpenAICompatible;

using var model = await OpenAICompatibleChatModel.OpenAsync(
    new OpenAICompatibleChatOptions(new Uri("http://localhost:8080/v1"), "qwen3-8b", ContextTokens: 16_384) { AllowInternalAddress = true });
bool showThinkButton = model.Info.CanSwitchReasoning;      // then set ChatTurnRequest.Thinking or ChatModelRequest.Thinking
```

The reasoning never is in the text of the answer; it arrives on its own when you ask for it (`IncludeReasoning`). Which servers say what:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md), "Chat models on a server".

Beyond that the package does not ask the server what a model can do. `ContextTokens`, `SupportsTools`, `SupportsReasoning`, `SupportsImages` and `SupportedReplyLanguages` come from you; a
request that needs more is refused with `ArgumentException` before anything is sent.

## Safety

- Without `AllowInternalAddress` only public addresses are reached, and only with https. With it, the server may also be on this computer or in
  the own network, there also with http. Link-local addresses and cloud metadata services are always refused. The address is checked when the
  connection is opened, after the name was resolved.
- The API key is asked for with every answer and sent to the base address only. No redirect is followed and no proxy is used.
- No message and no exception contains the key or what the server wrote about an error, because some servers repeat parts of the key or the prompt.

## Errors

Failures are a `ChatFailureException` with a code:

| Code | When |
|---|---|
| `ChatServerKeyRefused` | status 401 or 403, or a key with characters that cannot be sent |
| `ChatServerModelNotFound` | status 404: the model or the address is wrong |
| `ChatServerAnswerInvalid` | the answer is not of the protocol, for example a web page |
| `ChatPromptTooLong` | the server says that the prompt does not fit into the context window |
| `ChatImageUnsupported` | the server says that it cannot read an image |
| `ChatModelFailed` | the server reported an error inside an answer, or ended it because of its content |
| `WebAddressBlocked`, `WebUrlNotAllowed` | the address is not public and not allowed, or public without https |
| `WebRateLimited`, `WebHttpError`, `WebRequestFailed`, `WebTimeout`, `WebResponseTooLarge` | the request failed |

A request is sent again (`MaxRetries`, 2) when no connection was possible or the server was busy, never after an answer has begun.

## What it needs

- A server with the model. The package starts none and installs no model.
- `ContextIndex.Engine.Chat`. No third-party package, no native file.

Time limits, sampling, reasoning and what differs between servers:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md), section "Chat models on a server".

## Related packages

- [`ContextIndex.Engine.Chat`](https://www.nuget.org/packages/ContextIndex.Engine.Chat): the orchestrator this package plugs into
- [`ContextIndex.Engine.Chat.LlamaCpp`](https://www.nuget.org/packages/ContextIndex.Engine.Chat.LlamaCpp): a GGUF model inside your application, without a server
- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): the index

## Status and licence

Preview: the API still changes. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
