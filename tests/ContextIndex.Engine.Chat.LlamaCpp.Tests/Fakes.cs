// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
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

    public string? ChatTemplate { get; set; }

    public int TrainedContextTokens { get; set; }

    public bool HasGpu { get; set; }

    public IReadOnlyList<string> ControlTokens { get; set; } = [];

    /// <summary>Runs at the beginning of a load.</summary>
    public Action<CancellationToken> OnLoad { get; set; } = _ => { };

    public Action OnStart { get; set; } = () => { };

    /// <summary>Runs before each token.</summary>
    public Action<CancellationToken> OnNext { get; set; } = _ => { };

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

    public ILlamaWeights LoadWeights(LlamaCppModelOptions options, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _loads);
        OnLoad(cancellationToken);
        Interlocked.Increment(ref _liveWeights);
        return new Weights(this, options.GpuLayers > 0 && HasGpu);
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

    private sealed class Weights(FakeBackend backend, bool usesGpu) : ILlamaWeights, ILlamaVisionWeights
    {
        private bool _projector;

        public bool UsesGpu => usesGpu;

        public ILlamaImagePrompt Prepare(string prompt, IReadOnlyList<ChatImage> images, CancellationToken cancellationToken)
        {
            lock (this)
            {
                if (!_projector)
                {
                    Interlocked.Increment(ref backend._projectorLoads);
                    backend.OnProjectorLoad();
                    _projector = true;
                    Interlocked.Increment(ref backend._liveProjectors);
                }
            }
            backend.OnPrepare(images);
            backend.PreparedImages.Add(images);
            var words = prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length + 1;
            return new ImagePromptOf(prompt, words + (images.Count * backend.TokensPerImage));
        }

        public ILlamaGeneration Start(ILlamaImagePrompt prompt, GenerationSettings settings) => Start(((ImagePromptOf)prompt).Prompt, settings);

        public ILlamaGeneration Start(string prompt, GenerationSettings settings)
        {
            backend.OnStart();
            backend.Prompts.Add(prompt);
            backend.Settings = settings;
            var live = Interlocked.Increment(ref backend._liveGenerations);
            InterlockedMax(ref backend._mostGenerations, live);
            return new Generation(backend, backend.Rounds.Count > 0 ? backend.Rounds.Dequeue() : backend.Answer);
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

    private sealed class Generation(FakeBackend backend, IReadOnlyList<string> answer) : ILlamaGeneration
    {
        private int _next;

        public string? Next(CancellationToken cancellationToken)
        {
            backend.OnNext(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return _next < answer.Count ? answer[_next++] : null;
        }

        public void Constrain(string? grammar) => backend.Constraints.Add(grammar);

        public void Dispose() => Interlocked.Decrement(ref backend._liveGenerations);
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
