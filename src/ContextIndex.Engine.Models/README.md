<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Models

Installs the model files of ContextIndex Engine, from a download or from a folder you ship. Every file is checked against a pinned
SHA-256, and a model becomes visible in one step or not at all. The package installs models; it does not run them.

## Install

```
dotnet add package ContextIndex.Engine.Models --prerelease
```

<!-- snippet: params string modelsFolder, IProgress<ModelInstallProgress> progress -->
```csharp
using ContextIndex.Engine.Models;

var installer = await ModelInstaller.OpenAsync(new ModelInstallerOptions { ModelsFolder = modelsFolder });

var status = await installer.GetSearchModelStatusAsync();
if (status.State != ModelState.Usable)
{
    // Asks nobody: call it only after the user agreed to the download.
    var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false });
    await installer.InstallAsync(status.ModelId, new HuggingFaceClient(http), progress, cancellationToken);
}
```

Nothing is downloaded unless you call an install method with a source that downloads. No dependencies and no native files. Details:
[docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md#installing-models).

Models have their own licences. `ModelManifest.Licence` names them; the licence of this package does not cover them.

## What it needs

- A models folder on disk and the user's consent before a download: nothing is downloaded unless you call an install method with a source that downloads.
- Network access to Hugging Face only for such a download; installing from a folder you ship needs none. No native file.

## Related packages

- [`ContextIndex.Engine.Embeddings.Onnx`](https://www.nuget.org/packages/ContextIndex.Engine.Embeddings.Onnx): runs the embedding models this package installs
- [`ContextIndex.Engine.Chat.LlamaCpp`](https://www.nuget.org/packages/ContextIndex.Engine.Chat.LlamaCpp): runs a chat model file

## Status and licence

Preview: the API still changes. Source-available under the
[ContextIndex Engine Source Available License 1.0](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md): use inside any application is allowed, offering the engine itself as a
competing library or service is not. Source, issues and documentation: [github.com/context-index/ContextIndex-Engine](https://github.com/context-index/ContextIndex-Engine).
