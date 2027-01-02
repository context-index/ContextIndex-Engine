// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// A made-up llama.cpp for the tests of an application: <see cref="OpenAsync"/> gives a real <see cref="LlamaCppChatModel"/> without a native library, a
/// model file or a graphics processor. Everything around the native calls is the code an application runs in production: the choice of a
/// device, the fallback after a failure, loading and idle unloading, limits, events, reasoning and tool calls.
/// </summary>
/// <remarks>
/// A token is a word. The chat template is <c>[ role ] text [end]</c>. Images are refused with <see cref="EngineMessageCodes.ChatImageUnsupported"/>. The
/// members can be changed while a model is open, also from another thread.
/// </remarks>
public sealed class LlamaCppTestRuntime
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, string> _lost = new(StringComparer.Ordinal);
    private readonly List<string?> _loads = [];
    private readonly List<string> _prompts = [];

    /// <summary>The graphics processors of the made-up machine, in the order of llama.cpp.</summary>
    public IReadOnlyList<GpuAdapter> Gpus { get; set; } = [];

    /// <summary>All layers of the model, for <see cref="LlamaCppModelStatus.ModelLayers"/>.</summary>
    public int ModelLayers { get; set; } = 25;

    /// <summary>
    /// What each layer takes of the memory of a graphics processor, with its part of the contexts, for the limits of
    /// <see cref="LlamaCppModelOptions.Budget"/> in percent. 0: not known, so that a graphics processor with such a limit is not used. A made-up
    /// graphics processor needs <see cref="GpuAdapter.MemoryBytes"/> for them too. Default: 100 MiB.
    /// </summary>
    public long LayerMemoryBytes { get; set; } = 100L << 20;

    /// <summary>The context window the model was trained for; 0: not stated.</summary>
    public int TrainedContextTokens { get; set; }

    /// <summary>The model can ask for tools. Read by <see cref="OpenAsync"/>.</summary>
    public bool SupportsTools { get; set; }

    /// <summary>The model can reason. Read by <see cref="OpenAsync"/>.</summary>
    public bool SupportsReasoning { get; set; }

    /// <summary>
    /// A model with <see cref="SupportsReasoning"/> has no switch for it (<see cref="ChatModelInfo.AlwaysReasons"/>). Read by <see cref="OpenAsync"/>.
    /// </summary>
    public bool AlwaysReasons { get; set; }

    /// <summary>
    /// Gives the raw output of the model for a prompt, one text per token. It is read token by token on another thread, so it can wait, and an
    /// exception ends the answer like one of the native library: a <see cref="ChatFailureException"/> keeps its code.
    /// </summary>
    public Func<string, IEnumerable<string>> Answer { get; set; } = _ => ["Hello", " ", "world"];

    /// <summary>
    /// Runs at every load, with the graphics processor or null for the processor. It can wait, and fails the load with a
    /// <see cref="ChatFailureException"/>.
    /// </summary>
    public Action<GpuAdapter?, CancellationToken> Load { get; set; } = (_, _) => { };

    /// <summary>Every load so far: the id of the graphics processor, or null for the processor. Also those that failed.</summary>
    public IReadOnlyList<string?> Loads
    {
        get
        {
            lock (_lock)
            {
                return [.. _loads];
            }
        }
    }

    /// <summary>The prompts of the answers so far, as the model got them.</summary>
    public IReadOnlyList<string> Prompts
    {
        get
        {
            lock (_lock)
            {
                return [.. _prompts];
            }
        }
    }

    /// <summary>From now on, loading and computing on the graphics processor fails.</summary>
    /// <param name="gpuId">Its <see cref="GpuAdapter.Id"/>.</param>
    /// <param name="code">The code of the failure.</param>
    public void LoseGpu(string gpuId, string code = EngineMessageCodes.ChatModelFailed)
    {
        ArgumentNullException.ThrowIfNull(gpuId);
        ArgumentNullException.ThrowIfNull(code);
        lock (_lock)
        {
            _lost[gpuId] = code;
        }
    }

    /// <summary>The graphics processor works again.</summary>
    /// <param name="gpuId">Its <see cref="GpuAdapter.Id"/>.</param>
    public void RestoreGpu(string gpuId)
    {
        ArgumentNullException.ThrowIfNull(gpuId);
        lock (_lock)
        {
            _lost.Remove(gpuId);
        }
    }

    /// <summary>As <see cref="LlamaCppChatModel.OpenAsync(LlamaCppModelOptions, CancellationToken)"/>, on this runtime. The file need not exist.</summary>
    /// <param name="options">The options the application uses.</param>
    /// <param name="cancellationToken">Ends the opening.</param>
    public Task<LlamaCppChatModel> OpenAsync(LlamaCppModelOptions options, CancellationToken cancellationToken = default) =>
        LlamaCppChatModel.OpenAsync(options, new Backend(this), cancellationToken);

    /// <summary>
    /// A <see cref="LlamaCppModelPool"/> that loads its models on this runtime, so that an application can test its use of the pool without a
    /// native library, a model file or a graphics processor. <see cref="LlamaCppModelPool.AddAsync"/> needs no file either (a file that exists
    /// counts its size for <see cref="LlamaCppPoolLimits.MaxLoadedBytes"/>, a missing one 0; with <see cref="LayerMemoryBytes"/> the layers on a
    /// made-up card are taken off it). Every model added shares this runtime, with its
    /// <see cref="Gpus"/>, <see cref="Answer"/> and <see cref="Load"/>.
    /// </summary>
    /// <param name="gpuMemory">As for <see cref="LlamaCppModelPool"/>.</param>
    /// <param name="limits">As for <see cref="LlamaCppModelPool"/>; null: none.</param>
    public LlamaCppModelPool CreatePool(GpuMemoryBudget? gpuMemory = null, LlamaCppPoolLimits? limits = null) =>
        new(gpuMemory, limits ?? new LlamaCppPoolLimits(), () => new Backend(this));

    private static int CountWords(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private void Check(LlamaTarget target)
    {
        string? code;
        lock (_lock)
        {
            code = target.IsGpu ? _lost.GetValueOrDefault(target.Key) : null;
        }
        if (code is not null)
        {
            throw new ChatFailureException(EngineMessage.Create(code, ("Error", "lost in a test")));
        }
    }

    private sealed class Backend(LlamaCppTestRuntime runtime) : ILlamaBackend
    {
        public bool IsMadeUp => true;

        public ILlamaVocabulary OpenVocabulary(LlamaCppModelOptions options) => new Vocabulary(runtime);

        public IReadOnlyList<GpuAdapter>? Gpus(LlamaCppModelOptions options) => runtime.Gpus;

        public LlamaModelMemory? Memory(LlamaCppModelOptions options, int contextTokens) => runtime is { LayerMemoryBytes: > 0, ModelLayers: > 0 }
            ? new LlamaModelMemory([.. Enumerable.Repeat(runtime.LayerMemoryBytes, runtime.ModelLayers - 1)], runtime.LayerMemoryBytes, 0, 0) : null;

        public ILlamaWeights LoadWeights(LlamaCppModelOptions options, LlamaTarget target, Action<double> progress, CancellationToken cancellationToken)
        {
            lock (runtime._lock)
            {
                runtime._loads.Add(target.Gpu?.Id);
            }
            progress(0);
            runtime.Load(target.Gpu, cancellationToken);
            runtime.Check(target);
            progress(0.5);
            cancellationToken.ThrowIfCancellationRequested();
            progress(1);
            return new Weights(runtime, target, target.IsGpu ? Math.Min(options.GpuLayers, runtime.ModelLayers) : 0);
        }
    }

    private sealed class Vocabulary(LlamaCppTestRuntime runtime) : ILlamaVocabulary
    {
        public int TrainedContextTokens => runtime.TrainedContextTokens;

        public string? ChatTemplate { get; } =
            (runtime.SupportsTools ? "<tools></tools><tool_call>{\"name\": , \"arguments\": }</tool_call><tool_response>" : "")
            + (runtime.SupportsReasoning ? "<think></think>" : "")
            + (runtime.SupportsReasoning && !runtime.AlwaysReasons ? "{% if enable_thinking %}" : "");

        public IReadOnlyList<string> ControlTokens { get; } = runtime.SupportsTools ? ["<tool_call>", "</tool_call>"] : [];

        public int Count(string text, bool wholePrompt) => CountWords(text) + (wholePrompt ? 1 : 0);

        public string Render(IReadOnlyList<TemplateMessage> messages) =>
            string.Concat(messages.Select(message => $"[ {message.Role} ] {message.Content} [end]\n")) + "[ assistant ] ";

        public void Dispose()
        {
        }
    }

    private sealed class Weights(LlamaCppTestRuntime runtime, LlamaTarget target, int gpuLayers) : ILlamaWeights
    {
        public int GpuLayers => gpuLayers;

        public int Layers { get; } = runtime.ModelLayers;

        public long? GpuMemoryBytes => null;

        public ILlamaGeneration Start(string prompt, GenerationSettings settings)
        {
            runtime.Check(target);
            lock (runtime._lock)
            {
                runtime._prompts.Add(prompt);
            }
            return new Generation(runtime, target, runtime.Answer(prompt).GetEnumerator());
        }

        public ILlamaSelfTestRun StartSelfTest(string prompt, int threads)
        {
            runtime.Check(target);
            lock (runtime._lock)
            {
                runtime._prompts.Add(prompt);
            }
            return new SelfTestRun(runtime, target, [.. runtime.Answer(prompt)]);
        }

        public void Dispose()
        {
        }
    }

    private sealed class Generation(LlamaCppTestRuntime runtime, LlamaTarget target, IEnumerator<string> answer) : ILlamaGeneration
    {
        public string? Next(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            runtime.Check(target);
            return answer.MoveNext() ? answer.Current : null;
        }

        /// <summary>The output is what the test says, so a grammar has no effect.</summary>
        public void Constrain(string? grammar)
        {
        }

        public void Dispose() => answer.Dispose();
    }

    /// <summary>
    /// A self-test (<see cref="ILlamaSelfTestRun"/>) of the made-up runtime: every position is the same word <see cref="Answer"/> gives for
    /// <see cref="ILlamaWeights.Start(string,GenerationSettings)"/>, so a test with the default <see cref="Answer"/> matches itself fully.
    /// </summary>
    private sealed class SelfTestRun(LlamaCppTestRuntime runtime, LlamaTarget target, IReadOnlyList<string> answer) : ILlamaSelfTestRun
    {
        private int _next;

        public SelfTestToken? Next(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            runtime.Check(target);
            return _next < answer.Count ? new SelfTestToken(_next, answer[_next++]) : null;
        }

        public SelfTestToken? Force(SelfTestToken forced, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            runtime.Check(target);
            var predicted = _next < answer.Count ? new SelfTestToken(_next, answer[_next]) as SelfTestToken? : null;
            _next++;
            return predicted;
        }

        public void Dispose()
        {
        }
    }
}
