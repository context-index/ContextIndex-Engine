// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using LLama;
using LLama.Common;
using LLama.Exceptions;
using LLama.Extensions;
using LLama.Native;
using LLama.Sampling;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>The real native runtime.</summary>
internal sealed class LlamaSharpBackend : ILlamaBackend
{
    /// <summary>The prompt is read in parts of this size.</summary>
    private const int BatchTokens = LlamaModelMemory.BatchTokens;

    /// <summary>Only read: the values LLamaSharp uses when a request sets none. It never samples, so it holds no native memory.</summary>
    private static readonly DefaultSamplingPipeline SamplerDefaults = new();

    public ILlamaVocabulary OpenVocabulary(LlamaCppModelOptions options) =>
        new Vocabulary(Load(options, target: null, _ => { }, CancellationToken.None).Model);

    public IReadOnlyList<GpuAdapter>? Gpus(LlamaCppModelOptions options)
    {
        LlamaNative.EnsureLoaded(gpu: true, options.ConfigureNativeLibrary);
        if (!NativeApi.llama_supports_gpu_offload())
        {
            return [];
        }
        var gpus = LlamaNative.Run(() => LlamaCppGpus.List(options.ConfigureNativeLibrary), EngineMessageCodes.ChatModelLoadFailed);
        // The library can compute on one: without a description it is still used.
        return gpus.Count > 0 ? gpus : null;
    }

    public LlamaModelMemory? Memory(LlamaCppModelOptions options, int contextTokens) => LlamaModelMemory.Read(options, contextTokens);

    /// <summary>llama.cpp asks it during a computation; not 0 ends the computation.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte AbortCallback(IntPtr data);

    public ILlamaWeights LoadWeights(LlamaCppModelOptions options, LlamaTarget target, Action<double> progress, CancellationToken cancellationToken)
    {
        var (model, bytes) = Load(options, target, progress, cancellationToken);
        return new Weights(model, target.IsGpu, bytes, options);
    }

    /// <summary>
    /// The sampler of a generation. Without a sampling value the samplers are those of before: greedy for a temperature of 0, otherwise
    /// LLamaSharp's default chain with its defaults. A value replaces only its own default. A repeat penalty with a temperature of 0 runs the same chain: llama.cpp's temperature sampler keeps only the most
    /// likely token at 0, so the choice stays greedy, after the penalty.
    /// </summary>
    internal static ISamplingPipeline CreateSampler(GenerationSettings settings, Grammar? grammar)
    {
        if (settings.Temperature <= 0 && settings.RepeatPenalty is null)
        {
            return new GreedySamplingPipeline { Grammar = grammar };
        }
        return new DefaultSamplingPipeline
        {
            Temperature = (float)Math.Max(0, settings.Temperature),
            Seed = settings.Seed is { } seed ? (uint)seed : (uint)Random.Shared.NextInt64(uint.MaxValue),
            Grammar = grammar,
            TopP = settings.TopP is { } topP ? (float)topP : SamplerDefaults.TopP,
            TopK = settings.TopK ?? SamplerDefaults.TopK,
            MinP = settings.MinP is { } minP ? (float)minP : SamplerDefaults.MinP,
            RepeatPenalty = settings.RepeatPenalty is { } penalty ? (float)penalty : SamplerDefaults.RepeatPenalty,
        };
    }

    /// <param name="options">The options of the model.</param>
    /// <param name="target">Where the weights go; null: only the vocabulary is opened.</param>
    /// <param name="progress">See <see cref="ILlamaBackend.LoadWeights"/>.</param>
    /// <param name="cancellationToken">Ends the load.</param>
    private static (SafeLlamaModelHandle Model, long? GpuBytes) Load(
        LlamaCppModelOptions options, LlamaTarget? target, Action<double> progress, CancellationToken cancellationToken)
    {
        if (!File.Exists(options.ModelPath))
        {
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelNotFound));
        }
        // Before llama.cpp sees the file: some damage makes it end the process instead of reporting a failure.
        LlamaNative.Run(() => GgufHeader.Check(options.ModelPath), EngineMessageCodes.ChatModelLoadFailed, cancellationToken);
        LlamaNative.EnsureLoaded(
            options.GpuLayers > 0, options.ConfigureNativeLibrary, options.Budget.GetLimits(WorkKind.Chat).MaxCpuTimePercent is < 100,
            options.DisableVulkanF16);
        var usesGpu = target is { IsGpu: true };
        var device = target is { Gpu: { } gpu }
            ? LlamaNative.Run(() => LlamaCppGpus.DeviceName(gpu.Id, options.ConfigureNativeLibrary), EngineMessageCodes.ChatModelLoadFailed, cancellationToken)
                ?? throw new ChatFailureException(EngineMessage.Create(EngineMessageCodes.ChatModelLoadFailed, ("Error", "the graphics adapter is gone")))
            : null;
        var parameters = new ModelParams(options.ModelPath)
        {
            VocabOnly = target is null,
            GpuLayerCount = usesGpu ? options.GpuLayers : 0,
            // Without it llama.cpp shares the layers out to every graphics processor, also to a slow integrated one.
            SplitMode = GPUSplitMode.None,
            // -1: none at all. Without it llama.cpp keeps its buffers in memory of the first one, also for a model on the processor.
            MainGpu = !usesGpu ? -1 : target?.Index ?? 0,
        };
        // An index is counted by llama.cpp itself.
        if (device is not null && target?.Index is null)
        {
            parameters.Devices.Add(device);
        }
        return LlamaNative.MeasureBuffers(() => LlamaNative.Run(
            () =>
            {
                using var pin = parameters.ToLlamaModelParams(out var native);
                // Asked between two tensors; false ends the load.
                LlamaProgressCallback callback = (share, _) =>
                {
                    progress(share);
                    return !cancellationToken.IsCancellationRequested;
                };
                native.progress_callback = callback;
                var model = LlamaNative.LoadModel(options.ModelPath, native);
                GC.KeepAlive(callback);
                return model;
            },
            EngineMessageCodes.ChatModelLoadFailed,
            cancellationToken), device);
    }

    private static SafeLLamaContextHandle CreateContext(SafeLlamaModelHandle model, bool usesGpu, GenerationSettings settings, AbortCallback abort)
    {
        var parameters = new ModelParams(string.Empty)
        {
            ContextSize = (uint)settings.ContextTokens,
            BatchSize = BatchTokens,
            UBatchSize = BatchTokens,
            Threads = settings.Threads,
            BatchThreads = settings.Threads,
            NoKqvOffload = !usesGpu,
            OpOffload = usesGpu,
        };
        parameters.ToLlamaContextParams(out var native);
        native.abort_callback = Marshal.GetFunctionPointerForDelegate(abort);
        var context = SafeLLamaContextHandle.Create(model, native);
        if (context.IsInvalid)
        {
            // LLamaSharp does not notice the failure, and an invalid handle never gives back its reference to the model.
            model.DangerousRelease();
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelOutOfMemory));
        }
        return context;
    }

    /// <summary>Decodes tokens at <paramref name="position"/> on, with logits only for the last one.</summary>
    private static void Decode(
        SafeLLamaContextHandle context, LLamaBatch batch, ref int position, ReadOnlySpan<LLamaToken> tokens, CancellationToken running)
    {
        running.ThrowIfCancellationRequested();
        batch.Clear();
        for (var index = 0; index < tokens.Length; index++)
        {
            batch.Add(tokens[index], position++, LLamaSeqId.Zero, logits: index == tokens.Length - 1);
        }
        var result = context.Decode(batch);
        running.ThrowIfCancellationRequested();
        if (result != DecodeResult.Ok)
        {
            Fail(result);
        }
    }

    private static void Fail(DecodeResult result)
    {
        var error = new LLamaDecodeError(result);
        throw new ChatFailureException(LlamaNative.Describe(error, allocationFailed: false, EngineMessageCodes.ChatModelFailed), error);
    }

    private sealed class Vocabulary(SafeLlamaModelHandle model) : ILlamaVocabulary
    {
        public int TrainedContextTokens { get; } = ReadTrainedContext(model);

        public string? ChatTemplate { get; } = Read(model, "tokenizer.chat_template");

        public IReadOnlyList<string> ControlTokens { get; } = LlamaNative.Run(() => ReadControlTokens(model), EngineMessageCodes.ChatModelLoadFailed);

        public int Count(string text, bool wholePrompt) =>
            LlamaNative.Run(() => model.Tokenize(text, wholePrompt, special: true, Encoding.UTF8).Length, EngineMessageCodes.ChatModelFailed);

        public string Render(IReadOnlyList<TemplateMessage> messages) => LlamaNative.Run(
            () =>
            {
                var template = new LLamaTemplate(model) { AddAssistant = true };
                foreach (var message in messages)
                {
                    template.Add(message.Role, message.Content);
                }
                return Encoding.UTF8.GetString(template.Apply());
            },
            EngineMessageCodes.ChatTemplateUnsupported);

        public void Dispose() => model.Dispose();

        private static List<string> ReadControlTokens(SafeLlamaModelHandle model)
        {
            var texts = new List<string>();
            var buffer = new byte[256];
            for (var id = 0; id < model.Vocab.Count; id++)
            {
                LLamaToken token = id;
                if (!token.IsControl(model) && !token.IsEndOfGeneration(model))
                {
                    continue;
                }
                // The length is negative or larger than the buffer when the text does not fit.
                var length = (int)model.TokenToSpan(token, buffer, special: true);
                if (length > 0 && length <= buffer.Length)
                {
                    texts.Add(Encoding.UTF8.GetString(buffer, 0, length));
                }
            }
            return texts;
        }

        private static int ReadTrainedContext(SafeLlamaModelHandle model)
        {
            // The handle itself does not know it as long as only the vocabulary is loaded.
            return Read(model, "general.architecture") is { } architecture
                && int.TryParse(Read(model, architecture + ".context_length"), NumberStyles.None, CultureInfo.InvariantCulture, out var tokens) ? tokens : 0;
        }

        /// <summary>LLamaSharp hands the key over without the zero that ends it, so that now and then an existing key is not found.</summary>
        private static string? Read(SafeLlamaModelHandle model, string key) =>
            model.MetadataValueByKey(key + "\0") is { } value ? Encoding.UTF8.GetString(value.Span) : null;
    }

    private sealed class Weights(SafeLlamaModelHandle model, bool usesGpu, long? gpuBytes, LlamaCppModelOptions options)
        : ILlamaWeights, ILlamaVisionWeights
    {
        private readonly Lock _projectorLock = new();
        private LlamaSharpProjector? _projector;

        public int GpuLayers => usesGpu ? Math.Min(options.GpuLayers, Layers) : 0;

        public int Layers { get; } = model.LayerCount + 1;

        public long? GpuMemoryBytes => gpuBytes;

        public ILlamaGeneration Start(string prompt, GenerationSettings settings) => new Generation(model, usesGpu, prompt, settings);

        public ILlamaSelfTestRun StartSelfTest(string prompt, int threads) => new SelfTestRun(model, usesGpu, prompt, threads);

        /// <summary>The projector is loaded by the first image and kept with the weights; a failed load is tried again by the next image.</summary>
        public ILlamaImagePrompt Prepare(string prompt, IReadOnlyList<ChatImage> images, CancellationToken cancellationToken)
        {
            LlamaSharpProjector projector;
            lock (_projectorLock)
            {
                projector = _projector ??= LlamaSharpProjector.Load(model, options, usesGpu, cancellationToken);
            }
            return projector.Prepare(prompt, images, cancellationToken);
        }

        public ILlamaGeneration Start(ILlamaImagePrompt prompt, GenerationSettings settings) =>
            new Generation(model, usesGpu, string.Empty, settings) { Images = (LlamaSharpImagePrompt)prompt };

        public void Dispose()
        {
            // The projector was bound to the model: it goes first.
            _projector?.Dispose();
            model.Dispose();
        }
    }

    private sealed class Generation : ILlamaGeneration
    {
        private readonly SafeLlamaModelHandle _model;
        private readonly SafeLLamaContextHandle _context;
        private readonly AbortCallback _abort;
        private readonly GenerationSettings _settings;
        private readonly ISamplingPipeline _sampler;
        private readonly StreamingTokenDecoder _decoder;
        private readonly LLamaBatch _batch = new();
        private readonly LLamaToken[] _prompt;
        private CancellationToken _running;
        private int _position;
        private LLamaToken? _last;
        private ISamplingPipeline? _constrained;

        private bool _afterImage;

        /// <summary>The tokens of the prompt that were read part by part.</summary>
        private int _promptRead;

        /// <summary>A prompt with images, read instead of the text prompt.</summary>
        public LlamaSharpImagePrompt? Images { get; init; }

        public Generation(SafeLlamaModelHandle model, bool usesGpu, string prompt, GenerationSettings settings)
        {
            _model = model;
            _prompt = LlamaNative.Run(() => model.Tokenize(prompt, addBos: true, special: true, Encoding.UTF8), EngineMessageCodes.ChatModelFailed);
            _abort = _ => _running.IsCancellationRequested ? (byte)1 : (byte)0;
            _context = LlamaNative.Run(() => CreateContext(model, usesGpu, settings, _abort), EngineMessageCodes.ChatModelFailed);
            _decoder = new StreamingTokenDecoder(Encoding.UTF8, model);
            _settings = settings;
            _sampler = CreateSampler(settings, null);
        }

        public TimeSpan? DeviceTime { get; private set; }

        /// <summary>The last part stays for <see cref="Next"/>, which needs its result. A prompt with images is read as a whole.</summary>
        public bool HasPromptParts => Images is null && _last is null && _prompt.Length - _promptRead > BatchTokens;

        public void ReadPromptPart(CancellationToken cancellationToken)
        {
            _running = cancellationToken;
            LlamaNative.Run(
                () =>
                {
                    var started = Stopwatch.GetTimestamp();
                    Decode(_context, _batch, ref _position, _prompt.AsSpan(_promptRead, BatchTokens), _running);
                    EndOfComputing(started);
                    _promptRead += BatchTokens;
                    return true;
                },
                EngineMessageCodes.ChatModelFailed,
                cancellationToken);
        }

        public string? Next(CancellationToken cancellationToken)
        {
            _running = cancellationToken;
            return LlamaNative.Run(
                () =>
                {
                    var started = Stopwatch.GetTimestamp();
                    if (_last is { } last)
                    {
                        Decode(_context, _batch, ref _position, [last], _running);
                    }
                    else if (Images is not null)
                    {
                        _afterImage = Images.Evaluate(
                            _context, () => _position, position => _position = position,
                            tokens =>
                            {
                                foreach (var part in tokens.Chunk(BatchTokens))
                                {
                                    Decode(_context, _batch, ref _position, part, _running);
                                }
                            },
                            BatchTokens, cancellationToken);
                    }
                    else
                    {
                        foreach (var part in _prompt.Skip(_promptRead).Chunk(BatchTokens))
                        {
                            Decode(_context, _batch, ref _position, part, _running);
                        }
                    }
                    EndOfComputing(started);
                    // After a prompt that ends with an image, the logits of the projector's last batch: the last ones of the context.
                    var token = (_constrained ?? _sampler).Sample(_context, _afterImage ? -1 : _batch.TokenCount - 1);
                    _afterImage = false;
                    if (token.IsEndOfGeneration(_model))
                    {
                        return null;
                    }
                    _last = token;
                    _decoder.Add(token);
                    return _decoder.Read();
                },
                EngineMessageCodes.ChatModelFailed,
                cancellationToken);
        }

        /// <summary>A graphics processor can still be computing when llama.cpp returns; reading the result would wait for it as well.</summary>
        private void EndOfComputing(long started)
        {
            _context.Synchronize();
            DeviceTime = Stopwatch.GetElapsedTime(started);
        }

        public void Constrain(string? grammar)
        {
            // A sampler reads its grammar from the beginning, so every call gets a new one.
            _constrained?.Dispose();
            _constrained = grammar is null ? null : CreateSampler(_settings, new Grammar(grammar, "root"));
        }

        public void Dispose()
        {
            _constrained?.Dispose();
            _sampler.Dispose();
            _context.Dispose();
            GC.KeepAlive(_abort);
        }
    }

    /// <summary>A self-test run (<see cref="ILlamaSelfTestRun"/>): free generation or teacher forcing, both at temperature 0.</summary>
    private sealed class SelfTestRun : ILlamaSelfTestRun
    {
        private readonly SafeLlamaModelHandle _model;
        private readonly SafeLLamaContextHandle _context;
        private readonly AbortCallback _abort;
        private readonly ISamplingPipeline _sampler = new GreedySamplingPipeline();
        private readonly StreamingTokenDecoder _decoder;
        private readonly LLamaBatch _batch = new();
        private readonly LLamaToken[] _prompt;
        private CancellationToken _running;
        private int _position;
        private int _promptRead;

        /// <summary>The token to decode at the beginning of the next step; null while the prompt itself is still to be read.</summary>
        private LLamaToken? _pending;

        public SelfTestRun(SafeLlamaModelHandle model, bool usesGpu, string prompt, int threads)
        {
            _model = model;
            _prompt = LlamaNative.Run(() => model.Tokenize(prompt, addBos: true, special: true, Encoding.UTF8), EngineMessageCodes.ChatModelFailed);
            // At least 64 tokens, the smallest context the runtime allows; the prompt plus a margin over the 64 tokens of a self-test.
            var settings = new GenerationSettings(Math.Max(64, _prompt.Length + 65), threads, Temperature: 0);
            _abort = _ => _running.IsCancellationRequested ? (byte)1 : (byte)0;
            _context = LlamaNative.Run(() => CreateContext(model, usesGpu, settings, _abort), EngineMessageCodes.ChatModelFailed);
            _decoder = new StreamingTokenDecoder(Encoding.UTF8, model);
        }

        public SelfTestToken? Next(CancellationToken cancellationToken)
        {
            var (token, text, isEnd) = Predict(cancellationToken);
            if (isEnd)
            {
                return null;
            }
            _pending = token;
            return new SelfTestToken((int)token, text);
        }

        public SelfTestToken? Force(SelfTestToken forced, CancellationToken cancellationToken)
        {
            var (token, text, isEnd) = Predict(cancellationToken);
            _pending = (LLamaToken)forced.Id;
            return isEnd ? null : new SelfTestToken((int)token, text);
        }

        /// <summary>Decodes what is pending (the rest of the prompt, or the last token fed by <see cref="Next"/> or <see cref="Force"/>), then
        /// reads the token these weights would generate next, without feeding it anywhere.</summary>
        private (LLamaToken Token, string Text, bool IsEnd) Predict(CancellationToken cancellationToken)
        {
            _running = cancellationToken;
            return LlamaNative.Run(
                () =>
                {
                    if (_pending is { } last)
                    {
                        Decode(_context, _batch, ref _position, [last], _running);
                    }
                    else
                    {
                        foreach (var part in _prompt.Skip(_promptRead).Chunk(BatchTokens))
                        {
                            Decode(_context, _batch, ref _position, part, _running);
                        }
                        _promptRead = _prompt.Length;
                    }
                    var token = _sampler.Sample(_context, _batch.TokenCount - 1);
                    if (token.IsEndOfGeneration(_model))
                    {
                        return (token, string.Empty, true);
                    }
                    _decoder.Add(token);
                    return (token, _decoder.Read(), false);
                },
                EngineMessageCodes.ChatModelFailed,
                cancellationToken);
        }

        public void Dispose()
        {
            _sampler.Dispose();
            _context.Dispose();
            GC.KeepAlive(_abort);
        }
    }
}
