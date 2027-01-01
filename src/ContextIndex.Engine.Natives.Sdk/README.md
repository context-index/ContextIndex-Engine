<!-- Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026-2027 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# ContextIndex.Engine.Natives.Sdk

An MSBuild SDK for applications that publish with a local model: it adds the native ONNX Runtime (embeddings) and llama.cpp (chat) packages
that fit the platform and the graphics card, and publishes only the files of that one platform. It has no code and no dependency.

## Use

This is an MSBuild SDK, not a library: there is no `dotnet add package` for it (`dotnet add package ContextIndex.Engine.Natives.Sdk` would
reference it as a library and do nothing). Name it in the project file, beside `Microsoft.NET.Sdk`, and set the choice:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="ContextIndex.Engine.Natives.Sdk" Version="{{PackageVersion}}" />
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ContextIndexOnnx>DirectML</ContextIndexOnnx>      <!-- None (default), Cpu, DirectML or Cuda -->
    <ContextIndexLlama>Cpu;Vulkan</ContextIndexLlama>  <!-- None (default) or a list of Cpu, Vulkan, Cuda12, Cuda13 -->
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="ContextIndex.Engine.Embeddings.Onnx" Version="{{PackageVersion}}" />
    <PackageReference Include="ContextIndex.Engine.Chat.LlamaCpp" Version="{{PackageVersion}}" />
  </ItemGroup>
</Project>
```

(The `Version` above is this package's own version, filled in automatically when it is packed, so it never goes stale.)

Use the same version as the engine packages. An application with central package management lists no version for the native packages. Publish
with a platform: `dotnet publish -r win-x64`. The packages come from nuget.org; MSBuild looks for the SDK in the sources of your `nuget.config`.
What each setting adds for each platform, the versions and the limits: [docs/PACKAGES.md](https://github.com/context-index/ContextIndex-Engine/blob/main/docs/PACKAGES.md)
("Native files: choosing them for a platform").

## Licence

The licence of ContextIndex Engine, see [LICENSE.md](https://github.com/context-index/ContextIndex-Engine/blob/main/LICENSE.md). The native packages it
adds have their own licences (MIT), listed in `THIRD-PARTY-NOTICES.md` and `natives.json`.
