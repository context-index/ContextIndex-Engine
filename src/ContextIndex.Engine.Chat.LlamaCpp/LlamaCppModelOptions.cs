// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>What happens when a graphics processor fails while a model is loaded on it or computes.</summary>
public enum LlamaCppGpuFallback
{
    /// <summary>The answer fails with the code of the failure, and the next one tries the same graphics processor again.</summary>
    None,

    /// <summary>The model is loaded again on the processor.</summary>
    Processor,

    /// <summary>
    /// The model is loaded again on the next graphics processor, discrete ones first, and at last on the processor. This also counts when the one
    /// of <see cref="LlamaCppModelOptions.GpuId"/> is missing.
    /// </summary>
    NextGpu,
}

/// <summary>How far a load of the weights is.</summary>
/// <param name="Share">The share that is loaded, from 0 to 1.</param>
public sealed record LlamaCppLoadProgress(double Share)
{
    /// <summary>The graphics processor the model is loaded on; null: the processor, or llama.cpp does not describe it.</summary>
    public GpuAdapter? Gpu { get; init; }
}

/// <summary>What an answer has used so far, before its next token.</summary>
/// <param name="PromptTokens">The tokens of the prompt, with its images.</param>
/// <param name="OutputTokens">The tokens generated so far, also those of reasoning and tool calls.</param>
/// <param name="MaxOutputTokens">The most tokens this answer can have: the maximum of the request, or what the context has left.</param>
/// <param name="Elapsed">The time since the model began with this answer; loading and waiting for a place do not count,
/// pauses and rests of the resource budget do.</param>
public sealed record LlamaCppTokenBudget(int PromptTokens, int OutputTokens, int MaxOutputTokens, TimeSpan Elapsed);

/// <summary>How a local model is loaded and run.</summary>
/// <param name="ModelPath">The GGUF file. Of a model in several parts, the first one.</param>
public sealed record LlamaCppModelOptions(string ModelPath)
{
    /// <summary>For <see cref="GpuLayers"/>: the whole model on the graphics processor.</summary>
    public const int AllGpuLayers = int.MaxValue;

    private readonly int? _gpuIndex;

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

    /// <summary>
    /// The graphics processor to use when there are several, counted from 0 in the order of llama.cpp, which leaves out an integrated one beside
    /// others. The model is never split. The order can change; to store a choice, use <see cref="GpuId"/>. When neither is set, the first
    /// discrete one is used, and an integrated one only when there is no other.
    /// </summary>
    public int GpuIndex
    {
        get => _gpuIndex ?? 0;
        init => _gpuIndex = value;
    }

    /// <summary><see cref="GpuIndex"/> as far as the application has set it.</summary>
    internal int? ChosenGpuIndex => _gpuIndex;

    /// <summary>
    /// Automatic selection (neither <see cref="GpuId"/> nor <see cref="GpuIndex"/> set, also in <see cref="ResourceLimits.GpuId"/>) considers
    /// only discrete graphics processors, never an integrated one. A card that was asked for by <see cref="GpuId"/> or <see cref="GpuIndex"/>
    /// is still used even when it is integrated: this has no effect on it. When the automatic choice fails and <see cref="GpuFallback"/> is
    /// <see cref="LlamaCppGpuFallback.NextGpu"/>, the model falls back to the processor directly, never to another card, integrated or not.
    /// Default <c>false</c>: an integrated one is used automatically too, last among the cards.
    /// </summary>
    public bool DiscreteGpuOnly { get; init; }

    /// <summary>
    /// The graphics processor to use, by its <see cref="GpuAdapter.Id"/> from <see cref="LlamaCppGpus.List(bool)"/>, instead of
    /// <see cref="GpuIndex"/>. It is looked for at every load of the model. When it is not there, the model runs on the processor, on another
    /// graphics processor only with <see cref="LlamaCppGpuFallback.NextGpu"/>, and <see cref="LlamaCppModelStatus.Warning"/> says so. Without
    /// <see cref="GpuLayers"/> it has no effect.
    /// </summary>
    public string? GpuId { get; init; }

    /// <summary>
    /// What happens when the graphics processor fails: its driver was reset, it was removed, or its memory is not enough. An answer that has not
    /// passed on anything yet begins again on the other device; one that has fails with its code, and the next answer runs there. A failed graphics
    /// processor is not tried again until <see cref="LlamaCppChatModel.UnloadAsync(CancellationToken)"/> or a new
    /// <see cref="LlamaCppChatModel"/>. A driver that ends the process cannot be caught: <see cref="GpuGuard"/> remembers that for the next start.
    /// </summary>
    public LlamaCppGpuFallback GpuFallback { get; init; }

    /// <summary>
    /// Remembers across restarts the graphics processors on which the start of the model did not end well, and does not use them again: a driver
    /// that lost the device or had not enough memory, or a process that ended before the model computed its first token there. Without a card
    /// that was asked for, the best of the others is taken, as <see cref="LlamaCppGpus.Choose(long, LlamaCppGpuGuard?, bool)"/> does. A card that was asked for is passed over
    /// also with <see cref="LlamaCppGpuFallback.None"/>: the model then runs on the processor, or on another card with
    /// <see cref="LlamaCppGpuFallback.NextGpu"/>. <see cref="LlamaCppModelStatus.Warning"/> then has <see cref="EngineMessageCodes.ChatGpuFailed"/>.
    /// <list type="bullet">
    /// <item>A failed load counts when another device then loads the model, so that a damaged file does not count; not enough memory counts by
    /// itself, except in a <see cref="LlamaCppModelPool"/>, where the other models can have taken it.</item>
    /// <item>A failure after the first token is one of this run only (<see cref="GpuFallback"/>).</item>
    /// <item>A graphics processor llama.cpp does not describe is not guarded.</item>
    /// </list>
    /// Null, the default: nothing is remembered.
    /// </summary>
    public LlamaCppGpuGuard? GpuGuard { get; init; }

    /// <summary>
    /// The threads of a generation while at least one layer runs on a graphics processor; 0: half of the logical processors, or all of
    /// them up to four. With <see cref="ThreadsOnProcessor"/> null, this also counts once the model runs on the processor alone: at the
    /// start, or after a graphics processor failed (<see cref="GpuFallback"/>) and none is tried again.
    /// </summary>
    public int Threads { get; init; }

    /// <summary>
    /// The threads of a generation once the model runs on the processor alone, when that differs from <see cref="Threads"/>: a thread
    /// count chosen to leave room for a graphics processor does not fit once there is none left to help. Null, the default: the same as
    /// <see cref="Threads"/>, with its own default of 0.
    /// </summary>
    public int? ThreadsOnProcessor { get; init; }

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
    /// For native files in a folder of their own, <see cref="LlamaCppNativeLibrary.UseFolders"/> or
    /// <see cref="LlamaCppNativeLibrary.UseLibrary"/> is enough.
    /// </summary>
    public bool ConfigureNativeLibrary { get; init; } = true;

    /// <summary>
    /// Turns off 16-bit floating-point numbers of the Vulkan backend (the native library's own <c>GGML_VK_DISABLE_F16</c>), for a card
    /// whose compute in 16 bits is wrong or far slower than in 32 bits (<c>docs/GPU-VULKAN-ORDER.md</c>). As <see cref="ConfigureNativeLibrary"/>
    /// it has an effect only before anything else loaded the native library for this process: the first model that asks for a graphics
    /// processor decides, also for a later one that leaves this false. With <see cref="ConfigureNativeLibrary"/> false, or an application that
    /// starts llama.cpp itself instead of through this package, call <see cref="LlamaCppNativeLibrary.DisableVulkanF16"/> yourself before that:
    /// this setting then has no effect.
    /// </summary>
    public bool DisableVulkanF16 { get; init; }

    /// <summary>
    /// Receives one <see cref="ModelLoadMeasured"/> per load of the weights and one <see cref="ModelUnloaded"/> when they leave the memory
    /// (<see cref="ModelKind.Chat"/>). Null: none.
    /// </summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>
    /// Receives the progress of every load of the weights, also of one that an answer starts: 0 at its start, then at most one report per
    /// percent, 1 when the model is loaded. After a failure of a graphics processor (<see cref="GpuFallback"/>) it begins again at 0 for the next
    /// device. Called on the thread of the load, which waits for it: return at once. What it throws is ignored. Null: none.
    /// </summary>
    public IProgress<LlamaCppLoadProgress>? LoadProgress { get; init; }

    /// <summary>
    /// Awaited before every load of the weights: the first one, and every later one after an idle unload, an eviction, an
    /// <see cref="LlamaCppChatModel.UnloadAsync(CancellationToken)"/>, a change of the limits or a failed graphics processor, for example to check
    /// the file again. When it throws, nothing is loaded and the exception reaches the caller of the answer or of
    /// <see cref="LlamaCppChatModel.LoadAsync"/>; the next load asks again. It is called once per load, also when that goes on to another device
    /// after a failure, after a <see cref="LlamaCppModelPool"/> has found room, and for every replica by itself.
    /// <list type="bullet">
    /// <item>The model waits for it: do not call the model from it, and end when the token is cancelled.</item>
    /// <item>The image projector (<see cref="ProjectorPath"/>) is a load of its own, for the first image after a load of the weights: it is
    /// awaited again before that. When it throws then, the answer with the image fails, the weights stay loaded for text, and the next image
    /// asks again. Answers to text do not wait for it.</item>
    /// <item>Opening the model reads its vocabulary and does not call it.</item>
    /// </list>
    /// Null: nothing.
    /// </summary>
    public Func<CancellationToken, ValueTask>? BeforeLoad { get; init; }

    /// <summary>
    /// Called before every token of an answer, the first one too. <c>true</c>: go on; <c>false</c>: the answer ends here as if it had reached its
    /// maximum, and its usage is reported. It may wait, to slow an answer down or to pause it; the model stays in memory and other answers wait for
    /// the place meanwhile. The token is cancelled with the answer. An exception ends the answer and reaches its caller. Answers at the same time
    /// call it at the same time. Null: only the maximum counts.
    /// </summary>
    public Func<LlamaCppTokenBudget, CancellationToken, ValueTask<bool>>? BeforeToken { get; init; }

    /// <summary>
    /// Limits and pauses the model (<see cref="WorkKind.Chat"/>). The limits are read at the start of every answer and by
    /// <see cref="LlamaCppChatModel.LoadAsync"/>. Default: nothing is limited.
    /// <list type="bullet">
    /// <item><see cref="ResourceLimits.AllowGpu"/> false: the model runs on the processor.</item>
    /// <item><see cref="ResourceLimits.GpuId"/>: the graphics processor to use, instead of <see cref="GpuId"/> and <see cref="GpuIndex"/>.</item>
    /// <item><see cref="ResourceLimits.GpuLimits"/> and <see cref="ResourceLimits.MaxGpuMemoryPercent"/>: only as many layers run on a graphics
    /// processor, at most <see cref="GpuLayers"/>, as its share of memory holds with the contexts of <see cref="MaxParallelGenerations"/> answers;
    /// the others run on the processor. The sizes of the weights come from the file, the rest is an estimate. When not even one layer fits, or the
    /// memory of the graphics processor or the sizes are not known, it is not used. <see cref="LlamaCppModelStatus.Warning"/> then has
    /// <see cref="EngineMessageCodes.ChatGpuLimited"/>.</item>
    /// <item><see cref="ResourceLimits.MaxThreads"/>: at most this many threads of <see cref="Threads"/>.</item>
    /// <item><see cref="ResourceLimits.MaxGpuTimePercent"/>: the graphics processor computes for at most this share of the time, and rests before the
    /// next token when it computed longer. It counts while layers of the model run there.</item>
    /// <item><see cref="ResourceLimits.MaxCpuTimePercent"/>: the same for the threads of an answer. It counts while the processor computes layers of the
    /// model. When both devices do, the lower share counts for both. On Windows, set it before the first model of the process is opened, or the variable
    /// <c>OMP_WAIT_POLICY</c> to <c>PASSIVE</c>: otherwise the threads of llama.cpp do not sleep while they rest.</item>
    /// <item>With such a share, answers at the same time take turns on the device, token by token, and share it; so do all models with the same
    /// budget object. These two limits are read before every token.</item>
    /// <item>While the work is paused, no answer begins, no weights are loaded and running answers wait before their next token.</item>
    /// <item>The other limits have no effect, and neither has any on the threads of an image projector.</item>
    /// </list>
    /// When changed limits ask for another place, the next answer loads the model again, unless another answer is using it: then the first one that
    /// finds it free does.
    /// </summary>
    public IResourceBudget Budget { get; init; } = UnlimitedResourceBudget.Instance;

    /// <summary>
    /// The GPU memory this model shares with others: its estimate is counted there while the weights are in memory
    /// (<see cref="LlamaCppChatModel.CheckGpuMemoryAsync"/> asks before a load). Nothing is refused or unloaded because of it. The estimate is the
    /// weights of the layers on the GPU, the contexts of all <see cref="MaxParallelGenerations"/> answers, the projector and the buffers, rather too
    /// high. Null, the default: not counted. A graphics processor llama.cpp does not describe is not counted either.
    /// </summary>
    public GpuMemoryBudget? GpuMemory { get; init; }

    /// <summary>
    /// The most memory of a graphics processor this model may take, by estimate, with its contexts and buffers. Only as many layers of
    /// <see cref="GpuLayers"/> as fit run there, the others on the processor; <see cref="LlamaCppModelStatus.Warning"/> then has
    /// <see cref="EngineMessageCodes.ChatGpuLimited"/>. Null, the default: as much as the model needs.
    /// <see cref="LlamaCppModelPool"/> sets this from <see cref="LlamaCppPooledModelOptions.MaxGpuMemoryBytes"/> of its own accord; set it
    /// directly only when opening a model without a pool.
    /// </summary>
    public long? MaxGpuMemoryBytes { get; init; }

    /// <summary>
    /// Writes the prompt for a file whose own chat template cannot be applied: it has none, or one llama.cpp does not know. It is not called for
    /// other files (<see cref="LlamaCppChatModel.UsesFallbackChatTemplate"/>). It gets the messages with the roles <c>system</c>, <c>user</c> and
    /// <c>assistant</c>, already without control tokens in their texts, and returns the whole prompt up to the place where the answer begins,
    /// with the turn marks of the model and without its start token, which is added. It must depend on the messages only: it is also called to
    /// measure the tokens of a message. With <see cref="StopSequences"/> name the end of a turn when the model does not end with its own end
    /// token. Null: such a file is refused with <see cref="EngineMessageCodes.ChatTemplateUnsupported"/>.
    /// </summary>
    public Func<IReadOnlyList<LlamaCppTemplateMessage>, string>? FallbackChatTemplate { get; init; }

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

    /// <summary>
    /// The languages the model can answer in (<see cref="ChatModelInfo.SupportedReplyLanguages"/>), as language tags such as <c>de</c> or <c>pt-BR</c>,
    /// for example those of the catalog the model comes from. The file is not asked. Null: every language is accepted.
    /// </summary>
    public IReadOnlyList<string>? SupportedReplyLanguages { get; init; }

    /// <param name="isGpu">Whether the model has at least one layer on a graphics processor now.</param>
    internal int EffectiveThreads(bool isGpu)
    {
        var threads = isGpu ? Threads : ThreadsOnProcessor ?? Threads;
        return threads > 0 ? threads : Math.Clamp(Environment.ProcessorCount > 4 ? Environment.ProcessorCount / 2 : Environment.ProcessorCount, 1, 32);
    }

    /// <summary>The rule of <see cref="IdleUnloadDelay"/>: the longest time a timer accepts.</summary>
    internal static void ValidateIdleUnloadDelay(TimeSpan delay, string name)
    {
        if (delay != Timeout.InfiniteTimeSpan && (delay < TimeSpan.Zero || delay.TotalMilliseconds > uint.MaxValue - 1))
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ModelPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(ContextTokens, 64);
        ArgumentOutOfRangeException.ThrowIfNegative(GpuLayers);
        ArgumentOutOfRangeException.ThrowIfNegative(GpuIndex);
        if (!Enum.IsDefined(GpuFallback))
        {
            throw new ArgumentOutOfRangeException(nameof(GpuFallback));
        }
        ArgumentOutOfRangeException.ThrowIfNegative(Threads);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxParallelGenerations, 1);
        if (MaxGpuMemoryBytes is { } maxGpuMemoryBytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maxGpuMemoryBytes, nameof(MaxGpuMemoryBytes));
        }
        ArgumentNullException.ThrowIfNull(Budget);
        ArgumentNullException.ThrowIfNull(TimeProvider);
        ArgumentNullException.ThrowIfNull(StopSequences);
        if (StopSequences.Any(string.IsNullOrEmpty))
        {
            throw new ArgumentException("A stop sequence is empty.", nameof(StopSequences));
        }
        // The longest time a timer accepts.
        ValidateIdleUnloadDelay(IdleUnloadDelay, nameof(IdleUnloadDelay));
        LanguageTags.CheckList(SupportedReplyLanguages, nameof(SupportedReplyLanguages));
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
    /// <see cref="EngineMessageCodes.GpuAdapterMissing"/> when the one of <see cref="LlamaCppModelOptions.GpuId"/> is not;
    /// <see cref="EngineMessageCodes.ChatGpuFailed"/> when one failed and <see cref="LlamaCppModelOptions.GpuFallback"/> chose another
    /// device; <see cref="EngineMessageCodes.ChatGpuLimited"/> when <see cref="LlamaCppModelOptions.Budget"/> or a
    /// <see cref="LlamaCppModelPool"/> leaves it fewer layers than asked for, or none.</summary>
    public EngineMessage? Warning { get; init; }

    /// <summary>The graphics processor of the loaded model; null: none, or llama.cpp does not describe it.</summary>
    public GpuAdapter? Gpu { get; init; }

    /// <summary>The layers of the loaded model on the graphics processor, at most <see cref="ModelLayers"/>.</summary>
    public int GpuLayers { get; init; }

    /// <summary>All layers of the loaded model, counted as llama.cpp does: the output counts as one. 0: not known.</summary>
    public int ModelLayers { get; init; }

    /// <summary>
    /// What the weights take of the memory of the graphics processor, as llama.cpp reports it; null: nothing, or not known. Every running answer
    /// needs memory for its context besides. For an integrated GPU this is memory of the computer.
    /// </summary>
    public long? GpuMemoryBytes { get; init; }

    /// <summary>
    /// The share of the time the graphics processor may compute for the loaded model now, in percent
    /// (<see cref="ResourceLimits.MaxGpuTimePercent"/> of <see cref="LlamaCppModelOptions.Budget"/>); null: no limit, or no layer runs there.
    /// </summary>
    public int? MaxGpuTimePercent { get; init; }

    /// <summary>
    /// The share of the time the processor may compute for the loaded model now, in percent (<see cref="ResourceLimits.MaxCpuTimePercent"/>); null: no
    /// limit, or all layers run on the graphics processor.
    /// </summary>
    public int? MaxCpuTimePercent { get; init; }
}

/// <summary>
/// What <see cref="LlamaCppChatModel.SelfTestAsync"/> measured, comparing a graphics processor with the processor. These are the raw
/// numbers, not a verdict: the derived properties are the self-evident reading of them, but what counts as acceptable for an application is
/// its own decision.
/// </summary>
/// <param name="Gpu">The graphics processor that was tested.</param>
/// <param name="MatchRate">
/// The share of positions, from 0 to 1, where the card's own prediction (teacher forcing, read only, never sampled onward) was the token the
/// processor had chosen there. 0, not undefined, when the processor generated no token at all (<see cref="TokensCompared"/> 0).
/// </param>
/// <param name="ProcessorTokensPerSecond">How many tokens a second the processor generated its own answer with.</param>
/// <param name="GpuTokensPerSecond">How many tokens a second the card scored the processor's tokens with.</param>
public sealed record LlamaCppSelfTestResult(GpuAdapter Gpu, double MatchRate, double ProcessorTokensPerSecond, double GpuTokensPerSecond)
{
    /// <summary>The tokens <see cref="MatchRate"/> was measured over; 0 only when the processor generated no token at all.</summary>
    public int TokensCompared { get; init; }

    /// <summary>
    /// True when any of the numbers is not finite (the load or the run came back with nothing to measure) or <see cref="MatchRate"/> is below
    /// 0.95.
    /// </summary>
    public bool IsWrong =>
        !double.IsFinite(MatchRate) || !double.IsFinite(ProcessorTokensPerSecond) || !double.IsFinite(GpuTokensPerSecond) || MatchRate < 0.95;

    /// <summary>The card generated more slowly than the processor.</summary>
    public bool IsSlower => GpuTokensPerSecond < ProcessorTokensPerSecond;
}
