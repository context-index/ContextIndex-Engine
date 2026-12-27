<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.WebSearch

Web search for applications built on [ContextIndex.Engine](https://github.com/context-index/ContextIndex-Engine): it asks a
[SearXNG](https://docs.searxng.org/) instance, reads the best pages and returns their main text, marked as untrusted.

## Install

```
dotnet add package ContextIndex.Engine.WebSearch --prerelease
```

You need your own SearXNG instance, or one whose operator allows it. Its `settings.yml` must list `json` under `search.formats`. The package
names no public instance.

```csharp
using ContextIndex.Engine.WebSearch;

// Create the provider and the fetcher once and keep them.
using var provider = new SearxngSearchProvider(new SearxngOptions(new Uri("http://localhost:8080/"), "MyApp/1.0"));
using var fetcher = new WebPageFetcher(new WebPageFetcherOptions("MyApp/1.0"));
var search = new WebSearchService(provider, fetcher);

var result = await search.SearchAsync("How high is the Eiffel Tower?", "en", cancellationToken);
foreach (var source in result.Sources)
{
    Console.WriteLine($"{source.Url} {source.Text.Value.Length}");
}
```

**The question leaves the computer.** The search provider gets it, and with it the search engines it asks. Set
`WebSearchServiceOptions.QueryFilter` to remove secrets first.

## Safety

Search results and redirects lead wherever a stranger wants. The page fetcher therefore

- connects only to public addresses. Loopback, private, link-local and other reserved ranges and cloud metadata services are refused. The
  address is checked when the connection is opened, after the name was resolved, and again for every redirect;
- reads only https on the standard port (`AllowHttp` adds http), without sign-in data in the URL;
- limits the time, the size after decompression, the redirects, the content types and the requests per host;
- runs no script, loads nothing a page refers to and sends no cookies.

To read a server of your own network, name it in `InternalTargets` (host and port). Any search result can then reach it, but no redirect
of a public page can.

To refuse more, set `ConnectionFilter`. It is asked before every new connection and can only refuse:

```csharp
using ContextIndex.Engine.WebSearch;

using var fetcher = new WebPageFetcher(new WebPageFetcherOptions("MyApp/1.0")
{
    ConnectionFilter = target => !target.Host.EndsWith(".example.com", StringComparison.Ordinal),
});
```

`WebAddresses.IsPublic(address)` is the same address rule for connections your application opens itself.

The fetcher uses no proxy and does not read `robots.txt`.

## With a chat model

All foreign text has the type `UntrustedText`. A page can contain instructions for a language model. In a tool for `ContextIndex.Engine.Chat`,
declare `ToolEffect.Network` and return `result.ToUntrustedText().Value`: the Chat package marks tool results as data and asks your
application before the tool runs.

## What it needs

- A SearXNG instance of your own (or one whose operator allows your use) with `json` listed in `search.formats`. No public instance is named.
- Network access to it and to the pages it finds. No native file, no model. Needs only `Abstractions`.

## Related packages

- [`ContextIndex.Engine.Chat`](https://www.nuget.org/packages/ContextIndex.Engine.Chat): a web search tool for the chat orchestrator
- [`ContextIndex.Engine`](https://www.nuget.org/packages/ContextIndex.Engine): the index for local documents

## Tests against the real web

The normal test suite is offline. To re-run the checks against real pages and a real SearXNG, set `CONTEXTINDEX_WEB_LIVE=1` (and `CONTEXTINDEX_WEB_LIVE_SEARXNG` to the base URL of your instance) and run the tests with the trait `Category=Live`. They request only harmless public pages.

## Status and licence

Preview: the API still changes. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
All packages, their dependencies and sizes: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md).
