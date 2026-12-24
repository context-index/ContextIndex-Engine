// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using LLama.Abstractions;
using LLama.Native;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>Tells LLamaSharp to try the builds the application chose, and then those for the processor.</summary>
internal sealed class ChosenBuilds(IReadOnlyList<LlamaCppBuild> builds) : INativeLibrarySelectingPolicy
{
    public IEnumerable<INativeLibrary> Apply(
        NativeLibraryConfig.Description description, SystemInfo systemInfo, NativeLogConfig.LLamaLogCallback? logCallback = null) =>
    [
        .. builds.Select(build => new Library(build, description)),
        .. new DefaultNativeLibrarySelectingPolicy().Apply(description with { UseCuda = false, UseVulkan = false }, systemInfo, logCallback),
    ];

    private sealed class Library(LlamaCppBuild build, NativeLibraryConfig.Description description) : INativeLibrary
    {
        /// <summary>LLamaSharp loads the libraries it depends on by this, the part for the processor from the folder of that build.</summary>
        public NativeLibraryMetadata Metadata { get; } = new(
            description.Library, build.Kind == LlamaCppBuildKind.Cuda, build.Kind == LlamaCppBuildKind.Vulkan, description.AvxLevel);

        public IEnumerable<string> Prepare(SystemInfo systemInfo, NativeLogConfig.LLamaLogCallback? logCallback = null) =>
            [Path.Combine(build.Folder, LlamaCppNativeLibrary.FileName(description.Library == NativeLibraryName.Mtmd ? "mtmd" : "llama"))];
    }
}
