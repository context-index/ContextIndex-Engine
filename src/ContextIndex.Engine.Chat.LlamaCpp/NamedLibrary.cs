// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using LLama.Abstractions;
using LLama.Native;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>Tells LLamaSharp to load the library the application named (<see cref="LlamaCppNativeLibrary.UseLibrary"/>), and nothing else.</summary>
internal sealed class NamedLibrary(string library) : INativeLibrarySelectingPolicy
{
    /// <summary>
    /// What <c>ggml</c> may need, each after what it needs itself. LLamaSharp loads only <c>ggml-base</c>, <c>ggml</c> and the library for such a file,
    /// and Linux does not look for the others beside them unless the build says so.
    /// </summary>
    private static readonly string[] Parts = ["ggml-base", "ggml-cpu", "ggml-blas", "ggml-metal", "ggml-cuda", "ggml-vulkan"];

    public IEnumerable<INativeLibrary> Apply(
        NativeLibraryConfig.Description description, SystemInfo systemInfo, NativeLogConfig.LLamaLogCallback? logCallback = null) =>
        [new Named(library, description.Library)];

    private sealed class Named(string library, NativeLibraryName name) : INativeLibrary
    {
        /// <summary>None: LLamaSharp would load the part for the processor from the folder of the application.</summary>
        public NativeLibraryMetadata? Metadata => null;

        public IEnumerable<string> Prepare(SystemInfo systemInfo, NativeLogConfig.LLamaLogCallback? logCallback = null)
        {
            var folder = Path.GetDirectoryName(library)!;
            foreach (var part in Parts)
            {
                // One that is missing or cannot be loaded matters only when ggml needs it; then ggml itself fails.
                var file = Path.Combine(folder, LlamaCppNativeLibrary.FileName(part));
                if (File.Exists(file))
                {
                    NativeLibrary.TryLoad(file, out _);
                }
            }
            return [name == NativeLibraryName.Mtmd ? Path.Combine(folder, LlamaCppNativeLibrary.FileName("mtmd")) : library];
        }
    }
}
