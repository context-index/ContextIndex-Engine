// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>A runtime without native code: one token per word, and an answer the test writes.</summary>
internal sealed class FakeBackend : ILlamaBackend
{
    /// <summary>What the adapter looks for in the chat template of a model that can call tools.</summary>
    public const string ToolTemplate = "<tools></tools><tool_call>{\"name\": , \"arguments\": }</tool_call><tool_response>";

    private int _loads;
    private int _liveWeights;
    private int _liveGenerations;
    private int _mostGenerations;
    private int _projectorLoads;
    private int _liveProjectors;

    /// <summary>The tokens of every answer.</summary>
    public IReadOnlyList<string> Answer { get; set; } = ["Hello", " ", "world"];

    /// <summary>The answers of the next generations; when it is empty, <see cref="Answer"/>.</summary>
    public Queue<IReadOnlyList<string>> Rounds { get; set; } = new();

    /// <summary>The tokens of the processor's free self-test answer (<see cref="ILlamaSelfTestRun.Next"/>), in order.</summary>
    public IReadOnlyList<SelfTestToken> SelfTestAnswer { get; set; } =
        [new(1, "two"), new(2, "four"), new(3, "six"), new(4, "eight"), new(5, "ten")];

    /// <summary>
    /// What a card's self-test predicts for a forced token, by its 0-based position (<see cref="ILlamaSelfTestRun.Force"/>); default: the
    /// forced token itself, a full match.
    /// </summary>
    public Func<int, SelfTestToken, SelfTestToken?> SelfTestPredict { get; set; } = (_, forced) => forced;

    /// <summary>Runs before every token of a self-test, free or forced.</summary>
    public Action<LlamaTarget> OnSelfTestToken { get; set; } = _ => { };

    /// <summary>The threads of every self-test run that was started.</summary>
    public List<int> SelfTestThreads { get; } = [];

    public string? ChatTemplate { get; set; }

    public int TrainedContextTokens { get; set; }

    public bool HasGpu
    {
        get => Gpus.Count > 0;
        set => Gpus = value ? [new GpuAdapter("gpu-1", "A card") { Kind = GpuKind.Discrete }] : [];
    }

    /// <summary>The graphics processors in the order of llama.cpp.</summary>
    public IReadOnlyList<GpuAdapter> Gpus { get; set; } = [];

    /// <summary>All layers of the model.</summary>
    public int Layers { get; set; }

    /// <summary>What the model takes of a graphics processor; null: not known.</summary>
    public LlamaModelMemory? Memory { get; set; }

    /// <summary>How often the model was asked what it takes.</summary>
    public int MemoryCalls { get; private set; }

    /// <summary>The layers of every load that went to a graphics processor, and 0 for the processor.</summary>
    public List<int> LoadedLayers { get; } = [];

    /// <summary>Runs at the beginning of a load, with its device.</summary>
    public Action<LlamaTarget> OnLoadOn { get; set; } = _ => { };

    /// <summary>Runs when an answer begins, with its device.</summary>
    public Action<LlamaTarget> OnStartOn { get; set; } = _ => { };

    /// <summary>Runs before each token, with its device.</summary>
    public Action<LlamaTarget> OnNextOn { get; set; } = _ => { };

    /// <summary>What the runtime reports while it loads.</summary>
    public IReadOnlyList<double> Progress { get; set; } = [];

    /// <summary>The device of every load: the id of a graphics processor, its place, or <c>cpu</c>.</summary>
    public List<string> Targets { get; } = [];

    public IReadOnlyList<string> ControlTokens { get; set; } = [];

    /// <summary>Runs at the beginning of a load.</summary>
    public Action<CancellationToken> OnLoad { get; set; } = _ => { };

    public Action OnStart { get; set; } = () => { };

    /// <summary>Runs before each token.</summary>
    public Action<CancellationToken> OnNext { get; set; } = _ => { };

    /// <summary>The parts of a prompt that can be read before the first token.</summary>
    public int PromptParts { get; set; }

    /// <summary>Runs before each of these parts, with its device.</summary>
    public Action<LlamaTarget> OnPromptPart { get; set; } = _ => { };

    public Func<IReadOnlyList<TemplateMessage>, string>? Template { get; set; }

    public int Loads => _loads;

    public int LiveWeights => _liveWeights;

    public int LiveGenerations => _liveGenerations;

    public int MostGenerations => _mostGenerations;

    public bool VocabularyOpen { get; private set; }

    public string? Prompt => Prompts.LastOrDefault();

    public List<string> Prompts { get; } = [];

    /// <summary>Every change of the grammar; null: free text again.</summary>
    public List<string?> Constraints { get; } = [];

    public GenerationSettings? Settings { get; private set; }

    /// <summary>Runs when the projector is loaded, by the first image of loaded weights.</summary>
    public Action OnProjectorLoad { get; set; } = () => { };

    /// <summary>Runs for every prompt with images, after the projector was loaded.</summary>
    public Action<IReadOnlyList<ChatImage>> OnPrepare { get; set; } = _ => { };

    /// <summary>The tokens of one image.</summary>
    public int TokensPerImage { get; set; } = 50;

    public int ProjectorLoads => _projectorLoads;

    public int LiveProjectors => _liveProjectors;

    /// <summary>The images of every prompt with images.</summary>
    public List<IReadOnlyList<ChatImage>> PreparedImages { get; } = [];

    public ILlamaVocabulary OpenVocabulary(LlamaCppModelOptions options)
    {
        VocabularyOpen = true;
        return new Vocabulary(this);
    }

    IReadOnlyList<GpuAdapter>? ILlamaBackend.Gpus(LlamaCppModelOptions options) => Gpus;

    LlamaModelMemory? ILlamaBackend.Memory(LlamaCppModelOptions options, int contextTokens)
    {
        MemoryCalls++;
        return Memory;
    }

    public ILlamaWeights LoadWeights(LlamaCppModelOptions options, LlamaTarget target, Action<double> progress, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _loads);
        Targets.Add(target.IsGpu ? target.Key : "cpu");
        LoadedLayers.Add(target.IsGpu ? Math.Min(options.GpuLayers, Math.Max(1, Layers)) : 0);
        OnLoad(cancellationToken);
        OnLoadOn(target);
        foreach (var share in Progress)
        {
            progress(share);
        }
        Interlocked.Increment(ref _liveWeights);
        return new Weights(this, target, target.IsGpu ? Math.Min(options.GpuLayers, Math.Max(1, Layers)) : 0);
    }

    private sealed class Vocabulary(FakeBackend backend) : ILlamaVocabulary
    {
        public int TrainedContextTokens => backend.TrainedContextTokens;

        public string? ChatTemplate => backend.ChatTemplate;

        public IReadOnlyList<string> ControlTokens => backend.ControlTokens;

        public int Count(string text, bool wholePrompt) =>
            text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length + (wholePrompt ? 1 : 0);

        public string Render(IReadOnlyList<TemplateMessage> messages) =>
            backend.Template?.Invoke(messages)
            ?? string.Concat(messages.Select(message => $"[ {message.Role} ] {message.Content} [end]\n")) + "[ assistant ] ";

        public void Dispose() => backend.VocabularyOpen = false;
    }

    private sealed class Weights(FakeBackend backend, LlamaTarget target, int gpuLayers) : ILlamaWeights, ILlamaVisionWeights
    {
        private volatile bool _projector;

        public int GpuLayers => gpuLayers;

        public int Layers => backend.Layers;

        public long? GpuMemoryBytes => gpuLayers > 0 ? gpuLayers * 100L : null;

        public bool HasProjector => _projector;

        public void LoadProjector(CancellationToken cancellationToken)
        {
            Assert.False(_projector);
            Interlocked.Increment(ref backend._projectorLoads);
            backend.OnProjectorLoad();
            _projector = true;
            Interlocked.Increment(ref backend._liveProjectors);
        }

        public ILlamaImagePrompt Prepare(string prompt, IReadOnlyList<ChatImage> images, CancellationToken cancellationToken)
        {
            Assert.True(_projector);
            backend.OnPrepare(images);
            lock (backend.PreparedImages)
            {
                backend.PreparedImages.Add(images);
            }
            var words = prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length + 1;
            return new ImagePromptOf(prompt, words + (images.Count * backend.TokensPerImage));
        }

        public ILlamaGeneration Start(ILlamaImagePrompt prompt, GenerationSettings settings) => Start(((ImagePromptOf)prompt).Prompt, settings);

        public ILlamaGeneration Start(string prompt, GenerationSettings settings)
        {
            // Counted before OnStart: a test that blocks several threads inside OnStart (for example on a Barrier) must see the
            // peak concurrency reach its true value while they are still blocked there, not racing each other afterwards.
            var live = Interlocked.Increment(ref backend._liveGenerations);
            InterlockedMax(ref backend._mostGenerations, live);
            try
            {
                backend.OnStart();
            }
            catch
            {
                Interlocked.Decrement(ref backend._liveGenerations);
                throw;
            }
            backend.OnStartOn(target);
            lock (backend.Prompts)
            {
                backend.Prompts.Add(prompt);
            }
            backend.Settings = settings;
            return new Generation(backend, target, backend.Rounds.Count > 0 ? backend.Rounds.Dequeue() : backend.Answer);
        }

        public ILlamaSelfTestRun StartSelfTest(string prompt, int threads)
        {
            backend.SelfTestThreads.Add(threads);
            return new SelfTestRun(backend, target);
        }

        public void Dispose()
        {
            if (_projector)
            {
                Interlocked.Decrement(ref backend._liveProjectors);
            }
            Interlocked.Decrement(ref backend._liveWeights);
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
            {
            }
        }
    }

    private sealed record ImagePromptOf(string Prompt, int Tokens) : ILlamaImagePrompt
    {
        public void Dispose()
        {
        }
    }

    private sealed class Generation(FakeBackend backend, LlamaTarget target, IReadOnlyList<string> answer) : ILlamaGeneration
    {
        private int _next;
        private int _parts = backend.PromptParts;

        public bool HasPromptParts => _parts > 0;

        public void ReadPromptPart(CancellationToken cancellationToken)
        {
            backend.OnPromptPart(target);
            _parts--;
        }

        public string? Next(CancellationToken cancellationToken)
        {
            backend.OnNext(cancellationToken);
            backend.OnNextOn(target);
            cancellationToken.ThrowIfCancellationRequested();
            return _next < answer.Count ? answer[_next++] : null;
        }

        public void Constrain(string? grammar) => backend.Constraints.Add(grammar);

        public void Dispose() => Interlocked.Decrement(ref backend._liveGenerations);
    }

    private sealed class SelfTestRun(FakeBackend backend, LlamaTarget target) : ILlamaSelfTestRun
    {
        private int _position;

        public SelfTestToken? Next(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            backend.OnSelfTestToken(target);
            return _position < backend.SelfTestAnswer.Count ? backend.SelfTestAnswer[_position++] : null;
        }

        public SelfTestToken? Force(SelfTestToken forced, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            backend.OnSelfTestToken(target);
            return backend.SelfTestPredict(_position++, forced);
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>A clock that moves only when a test moves it.</summary>
internal sealed class ManualTime : TimeProvider
{
    private readonly List<Timer> _timers = [];
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, () => callback(state));
        timer.Change(dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan time)
    {
        _ticks += time.Ticks;
        foreach (var timer in _timers.Where(timer => timer.Due <= _ticks))
        {
            timer.Due = long.MaxValue;
            timer.Fire();
        }
    }

    private sealed class Timer(ManualTime time, Action fire) : ITimer
    {
        public long Due { get; set; } = long.MaxValue;

        public void Fire() => fire();

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : time._ticks + dueTime.Ticks;
            return true;
        }

        public void Dispose() => Due = long.MaxValue;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// A clock that jumps: a wait is over at once, and the clock then shows a later time. Computing takes the time a test says (<see cref="Spend"/>).
/// Timers that are only set later, as the one that unloads an idle model, never fire.
/// </summary>
internal sealed class JumpingTime : TimeProvider
{
    private long _ticks;
    private int _waits;

    /// <summary>How much later than asked a wait ends.</summary>
    public TimeSpan Late { get; set; }

    /// <summary>Runs at the end of every wait, with its number, from 1.</summary>
    public Action<int> OnWait { get; set; } = _ => { };

    public TimeSpan Now => new(Interlocked.Read(ref _ticks));

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public void Spend(TimeSpan time) => Interlocked.Add(ref _ticks, time.Ticks);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime != Timeout.InfiniteTimeSpan)
        {
            Spend(dueTime + Late);
            OnWait(Interlocked.Increment(ref _waits));
            ThreadPool.QueueUserWorkItem(_ => callback(state));
        }
        return new Timer();
    }

    private sealed class Timer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal static class Model
{
    public static readonly LlamaCppModelOptions Options = new("model.gguf");

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static ChatModelRequest Question { get; } =
        new([new ChatMessage(ChatRole.System, "Be brief."), new ChatMessage(ChatRole.User, "Who is there?")]);

    public static Task<LlamaCppChatModel> OpenAsync(this FakeBackend backend, LlamaCppModelOptions? options = null) =>
        LlamaCppChatModel.OpenAsync(options ?? Options, backend, Ct);

    public static async Task<(string Text, ChatModelUsage? Usage)> AskAsync(
        this LlamaCppChatModel model, ChatModelRequest? request = null, CancellationToken? cancellationToken = null)
    {
        var text = string.Empty;
        ChatModelUsage? usage = null;
        await foreach (var update in model.GenerateAsync(request ?? Question, cancellationToken ?? Ct))
        {
            text += (update as ChatModelText)?.Text;
            usage ??= update as ChatModelUsage;
        }
        return (text, usage);
    }
}
