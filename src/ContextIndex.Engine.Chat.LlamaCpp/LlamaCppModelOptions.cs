// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>How a local model is loaded and run.</summary>
/// <param name="ModelPath">The GGUF file. Of a model in several parts, the first one.</param>
public sealed record LlamaCppModelOptions(string ModelPath)
{
    /// <summary>For <see cref="GpuLayers"/>: the whole model on the graphics processor.</summary>
    public const int AllGpuLayers = int.MaxValue;

    /// <summary>
    /// The context window in tokens, prompt and answer together. A model trained for less gets its own maximum:
    /// see <see cref="LlamaCppChatModel.Info"/>.
    /// </summary>
    public int ContextTokens { get; init; } = 4096;

    /// <summary>
    /// The layers that run on the graphics processor; 0: none. When none is available, the model runs on the processor and
    /// <see cref="LlamaCppModelStatus.Warning"/> says so.
    /// </summary>
    public int GpuLayers { get; init; }

    /// <summary>The graphics processor to use when there are several, counted from 0 in the order of llama.cpp. The model is never split.
    /// The order can change; to store a choice, use <see cref="GpuId"/>.</summary>
    public int GpuIndex { get; init; }

    /// <summary>
    /// The graphics processor to use, by its <see cref="GpuAdapter.Id"/> from <see cref="LlamaCppGpus.List(bool)"/>, instead of
    /// <see cref="GpuIndex"/>. It is looked for at every load of the model. When it is not there, the model runs on the processor, never on
    /// another graphics processor, and <see cref="LlamaCppModelStatus.Warning"/> says so. Without <see cref="GpuLayers"/> it has no effect.
    /// </summary>
    public string? GpuId { get; init; }

    /// <summary>The threads of a generation; 0: half of the logical processors, or all of them up to four.</summary>
    public int Threads { get; init; }

    /// <summary>Texts that end the answer. They are not part of it.</summary>
    public IReadOnlyList<string> StopSequences { get; init; } = [];

    /// <summary>How many answers may be generated at once; others wait. Each one needs memory for its own context.</summary>
    public int MaxParallelGenerations { get; init; } = 1;

    /// <summary>
    /// How long the model stays in memory after its last answer. <see cref="Timeout.InfiniteTimeSpan"/>: until it is disposed;
    /// <see cref="TimeSpan.Zero"/>: not at all.
    /// </summary>
    public TimeSpan IdleUnloadDelay { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The package sets up LLamaSharp when this process uses it for the first time: graphics processors only when <see cref="GpuLayers"/>
    /// asks for them, and the native log kept in memory to recognise a lack of memory. This counts for the whole process, so the first model
    /// decides. Set it to <c>false</c> when the application configures <c>NativeLibraryConfig</c> itself; a lack of memory while loading is then
    /// reported as <see cref="EngineMessageCodes.ChatModelLoadFailed"/>.
    /// For native files in a folder of their own, <see cref="LlamaCppNativeLibrary.UseFolders"/> is enough.
    /// </summary>
    public bool ConfigureNativeLibrary { get; init; } = true;

    /// <summary>
    /// Receives one <see cref="ModelLoadMeasured"/> per load of the weights and one <see cref="ModelUnloaded"/> when they leave the memory
    /// (<see cref="ModelKind.Chat"/>). Null: none.
    /// </summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>The clock.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// The image projector of a vision model (its <c>mmproj</c> GGUF file); null: the model reads no images. It is loaded by the first image,
    /// not with the model, kept with the weights and released with them. A missing or unsuitable file fails only the turns with images
    /// (<see cref="EngineMessageCodes.ChatProjectorNotFound"/>, <see cref="EngineMessageCodes.ChatProjectorLoadFailed"/>); answers to text
    /// stay as they are.
    /// </summary>
    public string? ProjectorPath { get; init; }

    /// <summary>
    /// The tokens one image is expected to take at most (<see cref="ChatModelInfo.ImageTokens"/>), so that a prompt keeps room for its images.
    /// The model counts them exactly before it answers and refuses a prompt that does not fit.
    /// </summary>
    public int ImageTokens { get; init; } = 1024;

    internal int EffectiveThreads =>
        Threads > 0 ? Threads : Math.Clamp(Environment.ProcessorCount > 4 ? Environment.ProcessorCount / 2 : Environment.ProcessorCount, 1, 32);

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ModelPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(ContextTokens, 64);
        ArgumentOutOfRangeException.ThrowIfNegative(GpuLayers);
        ArgumentOutOfRangeException.ThrowIfNegative(GpuIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(Threads);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxParallelGenerations, 1);
        ArgumentNullException.ThrowIfNull(TimeProvider);
        ArgumentNullException.ThrowIfNull(StopSequences);
        if (StopSequences.Any(string.IsNullOrEmpty))
        {
            throw new ArgumentException("A stop sequence is empty.", nameof(StopSequences));
        }
        // The longest time a timer accepts.
        if (IdleUnloadDelay != Timeout.InfiniteTimeSpan && (IdleUnloadDelay < TimeSpan.Zero || IdleUnloadDelay.TotalMilliseconds > uint.MaxValue - 1))
        {
            throw new ArgumentOutOfRangeException(nameof(IdleUnloadDelay));
        }
        ProjectorFile.Validate(this);
    }
}

/// <summary>Whether a local model is in memory, and where it runs.</summary>
/// <param name="IsLoaded">The model is in memory.</param>
/// <param name="UsesGpu">Layers of the loaded model run on a graphics processor.</param>
/// <param name="LoadTime">How long the last load took.</param>
public sealed record LlamaCppModelStatus(bool IsLoaded, bool UsesGpu, TimeSpan LoadTime)
{
    /// <summary><see cref="EngineMessageCodes.ChatGpuUnavailable"/> when a graphics processor was asked for and none is available;
    /// <see cref="EngineMessageCodes.GpuAdapterMissing"/> when the one of <see cref="LlamaCppModelOptions.GpuId"/> is not.</summary>
    public EngineMessage? Warning { get; init; }
}
