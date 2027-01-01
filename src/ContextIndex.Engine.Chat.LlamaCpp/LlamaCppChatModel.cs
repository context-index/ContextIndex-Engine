// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// A local GGUF model as <see cref="IChatModel"/>, run by llama.cpp. The weights are loaded by the first answer, shared by all answers and
/// released after a time without use; vocabulary and chat template stay open. Tools are supported for models whose chat template writes calls as
/// JSON between <c>&lt;tool_call&gt;</c> and <c>&lt;/tool_call&gt;</c> (<see cref="ChatModelInfo.SupportsTools"/>); a grammar keeps a call to the
/// offered names and their schemas. Models whose chat template writes a reasoning block between <c>&lt;think&gt;</c> and <c>&lt;/think&gt;</c>
/// (<see cref="ChatModelInfo.SupportsReasoning"/>) can answer without reasoning (<see cref="ChatModelRequest.Thinking"/> false): the prompt then
/// ends with an empty block, as the templates of these models write it when reasoning is turned off. With true it ends with the beginning of the
/// block, as the templates of models that always reason do. Qwen 3 still follows a <c>/no_think</c> in the text of a message and closes the block at
/// once, but never a <c>/think</c> against false. The block is left out of the answer and passed on as <see cref="ChatModelReasoning"/> when the
/// request asks for it. A model whose template has no switch (<c>enable_thinking</c>)
/// <see cref="ChatModelInfo.AlwaysReasons"/>; false still ends its reasoning, but it was not trained to answer that way.
/// </summary>
public sealed class LlamaCppChatModel : IChatModel, IAsyncDisposable
{
    private const string ReasoningStart = "<think>";
    private const string ReasoningEnd = "</think>";

    /// <summary>
    /// The fixed prompt of <see cref="SelfTestAsync"/>: always the very same text, so that the processor's answer to it is comparable across
    /// runs and across the graphics processors a host tests one after another.
    /// </summary>
    private const string SelfTestPrompt = "List the first five positive even numbers, one per line, with nothing else before or after them.";

    /// <summary>About how many tokens <see cref="SelfTestAsync"/> asks the processor to answer with.</summary>
    private const int SelfTestTokens = 64;

    private readonly LlamaCppModelOptions _options;
    private readonly ILlamaBackend _backend;
    private readonly ILlamaVocabulary _vocabulary;
    private readonly ILlamaResidency? _residency;
    private readonly SearchValues<string> _controlTokens;
    private readonly string[] _controlTokenTexts;
    private readonly Lock _vocabularyLock = new();
    private readonly SemaphoreSlim _slots;
    private readonly CancellationTokenSource _disposing = new();
    private readonly ITimer _idleTimer;

    // Guards the fields below, also while the weights are loaded.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LoadedModel? _loaded;
    private long _lastUse;

    // IdleUnloadDelay as ticks: it can change while the model is open. Written under the gate.
    private long _idleDelayTicks;

    // Weights whose graphics processor failed, as long as other answers still hold them.
    private int _retired;

    // The graphics processors that failed (LlamaTarget.Key), with the code of the failure.
    private readonly Dictionary<string, string> _failed = new(StringComparer.Ordinal);

    private volatile LlamaCppModelStatus _status = new(false, false, TimeSpan.Zero);
    private int _disposed;

    private LlamaCppChatModel(LlamaCppModelOptions options, ILlamaBackend backend, ILlamaVocabulary vocabulary, ILlamaResidency? residency, ChatModelInfo info)
    {
        _residency = residency;
        _options = options;
        _backend = backend;
        _vocabulary = vocabulary;
        _controlTokenTexts = [.. vocabulary.ControlTokens.Where(token => token.Length > 1 && !string.IsNullOrWhiteSpace(token))];
        _controlTokens = SearchValues.Create(_controlTokenTexts, StringComparison.Ordinal);
        _slots = new SemaphoreSlim(options.MaxParallelGenerations);
        _idleDelayTicks = options.IdleUnloadDelay.Ticks;
        _idleTimer = options.TimeProvider.CreateTimer(_ => _ = UnloadIdleAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Info = info;
    }

    /// <inheritdoc/>
    public ChatModelInfo Info { get; }

    /// <summary>
    /// The chat template of the file cannot be applied, and <see cref="LlamaCppModelOptions.FallbackChatTemplate"/> writes the prompts. Such a
    /// model supports neither tools nor reasoning.
    /// </summary>
    public bool UsesFallbackChatTemplate => _vocabulary is FallbackTemplateVocabulary;

    /// <summary>
    /// How long the model stays in memory after its last answer now: <see cref="LlamaCppModelOptions.IdleUnloadDelay"/> until
    /// <see cref="SetIdleUnloadDelayAsync"/> changes it.
    /// </summary>
    public TimeSpan IdleUnloadDelay => new(Interlocked.Read(ref _idleDelayTicks));

    /// <summary>
    /// Changes <see cref="IdleUnloadDelay"/>, also while the weights are in memory: when no answer uses them, the new delay counts from their last
    /// use at once. <see cref="TimeSpan.Zero"/> unloads them now, <see cref="Timeout.InfiniteTimeSpan"/> keeps them until the model is disposed.
    /// Answers that run now apply it when they end.
    /// </summary>
    /// <param name="delay">The new delay, as for <see cref="LlamaCppModelOptions.IdleUnloadDelay"/>.</param>
    /// <param name="cancellationToken">Ends the wait for the model's gate.</param>
    /// <exception cref="ArgumentOutOfRangeException">The delay is negative (and not infinite) or too long for a timer.</exception>
    public async Task SetIdleUnloadDelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        LlamaCppModelOptions.ValidateIdleUnloadDelay(delay, nameof(delay));
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        var unloaded = false;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Interlocked.Exchange(ref _idleDelayTicks, delay.Ticks);
            if (_loaded is not { Users: 0 })
            {
                return;
            }
            if (delay == Timeout.InfiniteTimeSpan)
            {
                _idleTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
            else if (delay == TimeSpan.Zero)
            {
                unloaded = Unload();
            }
            else
            {
                var rest = delay - _options.TimeProvider.GetElapsedTime(_lastUse);
                if (rest <= TimeSpan.Zero)
                {
                    // The model has been idle for longer than the new delay already.
                    unloaded = Unload();
                }
                else
                {
                    _idleTimer.Change(rest, Timeout.InfiniteTimeSpan);
                }
            }
        }
        finally
        {
            _gate.Release();
            PublishUnloaded(unloaded, ModelUnloadReason.Idle);
        }
    }

    /// <summary>Whether the model is in memory, where it runs, and the limits of its computing time that count now.</summary>
    public LlamaCppModelStatus Status
    {
        get
        {
            var status = _status;
            if (!status.IsLoaded)
            {
                return status;
            }
            var limit = TimeLimit.Of(_options.Budget.GetLimits(WorkKind.Chat), status.GpuLayers, status.ModelLayers, status.Gpu?.Id);
            return limit.IsNone ? status : status with { MaxGpuTimePercent = limit.Gpu, MaxCpuTimePercent = limit.Processor };
        }
    }

    /// <summary>
    /// Opens a model: checks the file, the native runtime and the chat template, and reads the vocabulary. The weights are not loaded yet.
    /// </summary>
    /// <exception cref="ChatFailureException">
    /// With <see cref="EngineMessageCodes.ChatModelNotFound"/>, <see cref="EngineMessageCodes.ChatModelLoadFailed"/>,
    /// <see cref="EngineMessageCodes.ChatModelOutOfMemory"/>, <see cref="EngineMessageCodes.ChatRuntimeMissing"/> or
    /// <see cref="EngineMessageCodes.ChatTemplateUnsupported"/>.
    /// </exception>
    public static Task<LlamaCppChatModel> OpenAsync(LlamaCppModelOptions options, CancellationToken cancellationToken = default) =>
        OpenAsync(options, new LlamaSharpBackend(), cancellationToken);

    internal static Task<LlamaCppChatModel> OpenAsync(LlamaCppModelOptions options, ILlamaBackend backend, CancellationToken cancellationToken) =>
        OpenAsync(options, backend, null, cancellationToken);

    /// <param name="options">The options.</param>
    /// <param name="backend">The native runtime.</param>
    /// <param name="residency">The pool that finds room for every load; null: the model stands alone.</param>
    /// <param name="cancellationToken">Ends the opening.</param>
    internal static async Task<LlamaCppChatModel> OpenAsync(
        LlamaCppModelOptions options, ILlamaBackend backend, ILlamaResidency? residency, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        return await Task.Run(
            () =>
            {
                var vocabulary = backend.OpenVocabulary(options);
                try
                {
                    vocabulary = FallbackTemplateVocabulary.IfNeeded(vocabulary, options.FallbackChatTemplate);
                    cancellationToken.ThrowIfCancellationRequested();
                    var trained = vocabulary.TrainedContextTokens;
                    var reasoning = ReasoningTemplate.Read(vocabulary.ChatTemplate);
                    var info = new ChatModelInfo(trained > 0 ? Math.Min(trained, options.ContextTokens) : options.ContextTokens)
                    {
                        MessageOverheadTokens = MessageOverhead(vocabulary),
                        SupportsReasoning = reasoning != ReasoningKind.None,
                        AlwaysReasons = reasoning == ReasoningKind.Always,
                        SupportsImages = options.ProjectorPath is not null,
                        ImageTokens = options.ProjectorPath is null ? 0 : options.ImageTokens,
                        SupportedReplyLanguages = options.SupportedReplyLanguages?.ToArray(),
                    };
                    if (ToolPrompt.IsSupported(vocabulary))
                    {
                        info = ToolPrompt.Measure(vocabulary, info with { SupportsTools = true });
                    }
                    return new LlamaCppChatModel(options, backend, vocabulary, residency, info);
                }
                catch
                {
                    vocabulary.Dispose();
                    throw;
                }
            },
            cancellationToken);
    }

    /// <inheritdoc/>
    public int CountTokens(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length == 0 ? 0 : WithVocabulary(vocabulary => vocabulary.Count(WithoutControlTokens(text), wholePrompt: false));
    }

    /// <inheritdoc/>
    /// <exception cref="ChatFailureException">
    /// With <see cref="EngineMessageCodes.ChatPromptTooLong"/>, <see cref="EngineMessageCodes.ChatModelFailed"/> or one of the codes of
    /// <see cref="OpenAsync(LlamaCppModelOptions, CancellationToken)"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The request offers tools to a model without <see cref="ChatModelInfo.SupportsTools"/>, asks a model without
    /// <see cref="ChatModelInfo.SupportsReasoning"/> to reason, has a sampling value out of its range, or sets top-p, top-k or min-p with a
    /// temperature of 0, where the most likely token is always taken and they could not have any effect.
    /// </exception>
    public IAsyncEnumerable<ChatModelUpdate> GenerateAsync(ChatModelRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.MaxOutputTokens, 1);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        SamplingRules.Check(request);
        if (request.Thinking == true && !Info.SupportsReasoning)
        {
            throw new ArgumentException("The model cannot reason: Thinking must not be true.", nameof(request));
        }
        var usesTools = request.Tools.Count > 0 || request.Messages.Any(message => message.Role == ChatRole.Tool || message.ToolCalls.Count > 0);
        if (usesTools && !Info.SupportsTools)
        {
            throw new ArgumentException("The model does not support tools.", nameof(request));
        }
        foreach (var message in request.Messages.Where(message => message.ApplicationText.Count > 0))
        {
            if (message.Role == ChatRole.Tool || message.ToolCalls.Count > 0)
            {
                throw new ArgumentException("A tool result or a message with tool calls cannot mark text of the application.", nameof(request));
            }
            // Throws for a part outside the text.
            _ = Parts(message);
        }
        var images = ImagePrompt.Images(request);
        if (images.Count > 0 && !Info.SupportsImages)
        {
            throw new ArgumentException("The model reads no images: it has no projector.", nameof(request));
        }
        string? grammar = null;
        try
        {
            grammar = request.Tools.Count > 0 ? ToolGrammar.Create(request.Tools) : null;
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("The schema of a tool is not valid JSON.", nameof(request), exception);
        }
        return GenerateCoreAsync(request, usesTools, grammar, images, cancellationToken);
    }

    /// <summary>
    /// Loads the weights now, so that the first answer does not wait for them; returns at once when they are in memory. They stay for
    /// <see cref="LlamaCppModelOptions.IdleUnloadDelay"/>: with <see cref="TimeSpan.Zero"/> they leave again at once.
    /// </summary>
    /// <param name="cancellationToken">Ends the load.</param>
    /// <exception cref="ChatFailureException">With one of the codes of <see cref="OpenAsync(LlamaCppModelOptions, CancellationToken)"/>.</exception>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposing.Token);
        await UnlessDisposedAsync(_slots.WaitAsync(linked.Token), cancellationToken);
        try
        {
            var limits = await LimitsAsync(cancellationToken, linked.Token);
            await ReleaseAsync(await AcquireAsync(limits, cancellationToken, linked.Token));
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <summary>
    /// Releases the memory of the weights now, unless an answer is being generated. The next answer loads them again, and also tries a graphics
    /// processor again that failed before.
    /// </summary>
    /// <returns>Whether the weights are out of memory.</returns>
    public Task<bool> UnloadAsync(CancellationToken cancellationToken = default) => UnloadAsync(ModelUnloadReason.Requested, cancellationToken);

    private async Task<bool> UnloadAsync(ModelUnloadReason reason, CancellationToken cancellationToken)
    {
        var unloaded = false;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_loaded is { Users: > 0 } || _retired > 0)
            {
                return false;
            }
            unloaded = Unload();
            _failed.Clear();
            return true;
        }
        finally
        {
            _gate.Release();
            PublishUnloaded(unloaded, reason);
        }
    }

    /// <summary>
    /// Releases the weights for another model of the pool, unless an answer uses them or they are being loaded or released right now. It does not
    /// wait: a load that holds the gate can itself wait for the pool.
    /// </summary>
    /// <returns>Whether the weights are out of memory.</returns>
    internal bool TryEvict() => TryEvict(out _);

    /// <inheritdoc cref="TryEvict()"/>
    /// <param name="wasLoaded">Whether weights were in memory and left.</param>
    internal bool TryEvict(out bool wasLoaded) => TryEvict(out wasLoaded, ModelUnloadReason.Evicted);

    /// <inheritdoc cref="TryEvict()"/>
    /// <param name="wasLoaded">Whether weights were in memory and left.</param>
    /// <param name="reason">Why they leave.</param>
    internal bool TryEvict(out bool wasLoaded, ModelUnloadReason reason)
    {
        wasLoaded = false;
        if (!_gate.Wait(0))
        {
            return false;
        }
        var unloaded = false;
        try
        {
            if (_loaded is { Users: > 0 } || _retired > 0)
            {
                return false;
            }
            unloaded = Unload();
            wasLoaded = unloaded;
            return true;
        }
        finally
        {
            _gate.Release();
            PublishUnloaded(unloaded, reason);
        }
    }

    /// <summary>
    /// Cancels running answers, waits until they ended and releases all memory. Do not call it inside a loop over an answer of this model:
    /// it would wait for that loop.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        await _disposing.CancelAsync();
        for (var slot = 0; slot < _options.MaxParallelGenerations; slot++)
        {
            await _slots.WaitAsync();
        }
        await _idleTimer.DisposeAsync();
        await UnloadAsync(ModelUnloadReason.Disposed, CancellationToken.None);
        lock (_vocabularyLock)
        {
            _vocabulary.Dispose();
        }
    }

    /// <summary>
    /// Turns reasoning off by ending the prompt with an empty reasoning block, as the chat templates of reasoning models do, and on by opening the
    /// block; some templates open it themselves. It works for every family with such a block, while <c>/think</c> and <c>/no_think</c> in a message
    /// are known to few, and a model that is told so still writes an empty block. Null leaves the prompt as the template wrote it.
    /// </summary>
    private string WithThinking(string prompt, bool? thinking)
    {
        if (thinking is not { } wanted || !Info.SupportsReasoning)
        {
            return prompt;
        }
        var trimmed = prompt.TrimEnd();
        var isOpen = trimmed.EndsWith(ReasoningStart, StringComparison.Ordinal);
        if (wanted)
        {
            return isOpen ? prompt : prompt + ReasoningStart + "\n";
        }
        return (isOpen ? trimmed : prompt + ReasoningStart) + "\n\n" + ReasoningEnd + "\n\n";
    }

    /// <summary>
    /// The most tokens the template adds per message. Every prompt has at least two messages (rules and question), so the beginning of the
    /// answer is shared out to two.
    /// </summary>
    private static int MessageOverhead(ILlamaVocabulary vocabulary)
    {
        const string text = "a";
        TemplateMessage[] messages = [new("system", text), new("user", text), new("assistant", text), new("user", text)];
        var content = vocabulary.Count(text, wholePrompt: false);
        var two = vocabulary.Count(vocabulary.Render(messages[..2]), wholePrompt: true) - (2 * content);
        var four = vocabulary.Count(vocabulary.Render(messages), wholePrompt: true) - (4 * content);
        var each = Math.Max(0, (four - two + 1) / 2);
        return each + Math.Max(0, (two - (2 * each) + 1) / 2);
    }

    /// <summary>
    /// The runtime reads the control tokens of the whole prompt, so one in the text of a message would count like one of the template: it
    /// could end the message and begin another one. Changing the first character makes it ordinary text.
    /// <para>U+0000 is removed before the search: the chat template takes C strings, so it would cut off the rest of the message, and removed
    /// after the search it could join the parts of a control token. Other control characters stay: no step removes them, and the runtime reads
    /// a token only when its text is unbroken.</para>
    /// </summary>
    private string WithoutControlTokens(string text, IReadOnlyList<(int Start, int End)>? application = null)
    {
        text = text.Replace("\0", string.Empty, StringComparison.Ordinal);
        var rest = text.AsSpan();
        var at = rest.IndexOfAny(_controlTokens);
        if (at < 0)
        {
            return text;
        }
        var result = new StringBuilder(text.Length + 16);
        for (; at >= 0; at = rest.IndexOfAny(_controlTokens))
        {
            result.Append(rest[..at]);
            _ = rest[at] switch
            {
                var first when application is not null && IsApplicationText(text, text.Length - rest.Length + at, application) =>
                    result.Append(first),
                '<' => result.Append('‹'),
                '[' => result.Append('［'),
                var first => result.Append(first).Append(' '),
            };
            rest = rest[(at + 1)..];
        }
        return result.Append(rest).ToString();
    }

    /// <summary>
    /// Whether the control token at this place lies wholly inside one part of the application: of the tokens that begin here the longest one
    /// counts, so that the application's text and foreign text after it cannot form one together.
    /// </summary>
    private bool IsApplicationText(string text, int start, IReadOnlyList<(int Start, int End)> application)
    {
        var length = _controlTokenTexts.Where(token => text.AsSpan(start).StartsWith(token, StringComparison.Ordinal)).Max(token => token.Length);
        return application.Any(part => part.Start <= start && start + length <= part.End);
    }

    private static (int Start, int End)[] Parts(ChatMessage message) =>
    [
        .. message.ApplicationText.Select(range =>
        {
            var (start, length) = range.GetOffsetAndLength(message.Content.Length);
            return (start, start + length);
        }),
    ];

    /// <summary>
    /// Every text of the message that comes from outside, without control tokens. This happens before the frame of the tools is written: its
    /// marks are control tokens of some models and have to stay.
    /// </summary>
    private ChatMessage WithoutControlTokens(ChatMessage message) => message with
    {
        Content = WithoutControlTokens(message.Content, message.ApplicationText.Count > 0 ? Parts(message) : null),
        ToolCalls = [.. message.ToolCalls.Select(call => call with
        {
            ToolName = WithoutControlTokens(call.ToolName), Arguments = WithoutControlTokens(call.Arguments),
        })],
    };

    private ChatToolDefinition WithoutControlTokens(ChatToolDefinition tool) => new(
        WithoutControlTokens(tool.Name), WithoutControlTokens(tool.Description), WithoutControlTokens(tool.ParametersSchema));

    private async IAsyncEnumerable<ChatModelUpdate> GenerateCoreAsync(
        ChatModelRequest request, bool usesTools, string? grammar, IReadOnlyList<ChatImage> images,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposing.Token);
        var token = linked.Token;
        await UnlessDisposedAsync(_slots.WaitAsync(token), cancellationToken);
        try
        {
            // Checked before the weights are loaded: a prompt that does not fit costs nothing.
            var (prompt, promptTokens) = WithVocabulary(vocabulary =>
            {
                // With images every text is also kept from being taken for the mark of an image; without, the prompt is as before.
                var marked = images.Count > 0;
                var rendered = WithThinking(vocabulary.Render(ToolPrompt.Render(
                    [.. request.Messages.Select(WithoutControlTokens).Select(message => marked ? ImagePrompt.Mark(message) : message)],
                    [.. request.Tools.Select(WithoutControlTokens).Select(tool => marked ? ImagePrompt.Neutralize(tool) : tool)])), request.Thinking);
                return (rendered, vocabulary.Count(rendered, wholePrompt: true));
            });
            var maxTokens = Math.Min(request.MaxOutputTokens, Info.ContextTokens - promptTokens);
            if (maxTokens <= 0)
            {
                throw new ChatFailureException(EngineMessage.Create(
                    EngineMessageCodes.ChatPromptTooLong, ("Tokens", promptTokens), ("MaxTokens", Info.ContextTokens - 1)));
            }

            bool again;
            do
            {
                var attempt = new Attempt();
                await foreach (var update in AnswerAsync(attempt, request, prompt, promptTokens, maxTokens, usesTools, grammar, images, token, cancellationToken))
                {
                    attempt.HasOutput = true;
                    yield return update;
                }
                again = attempt.BeginAgain;
            }
            while (again);
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <summary>
    /// One try to answer. When the graphics processor fails before anything was passed on, it ends with <see cref="Attempt.BeginAgain"/>; the
    /// memory is free by then, and the next try gets another device.
    /// </summary>
    private async IAsyncEnumerable<ChatModelUpdate> AnswerAsync(
        Attempt attempt, ChatModelRequest request, string prompt, int promptTokens, int maxTokens, bool usesTools, string? grammar,
        IReadOnlyList<ChatImage> images, CancellationToken token, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var limits = await LimitsAsync(cancellationToken, token);
        var loaded = await AcquireAsync(limits, cancellationToken, token);
        var weights = loaded.Weights;
        try
        {
            // The images are counted once the projector has read them; a failure leaves the weights loaded and usable for text.
            using var imagePrompt = images.Count == 0 ? null : await PrepareAsync(loaded, prompt, images, cancellationToken, token);
            if (imagePrompt is not null)
            {
                promptTokens = imagePrompt.Tokens;
                maxTokens = Math.Min(request.MaxOutputTokens, Info.ContextTokens - promptTokens);
                if (maxTokens <= 0)
                {
                    throw new ChatFailureException(EngineMessage.Create(
                        EngineMessageCodes.ChatPromptTooLong, ("Tokens", promptTokens), ("MaxTokens", Info.ContextTokens - 1)));
                }
            }
            var started = _options.TimeProvider.GetTimestamp();
            var settings = new GenerationSettings(promptTokens + maxTokens, ThreadsWithin(limits, loaded.Target.IsGpu), request.Temperature)
            {
                TopP = request.TopP, TopK = request.TopK, MinP = request.MinP, RepeatPenalty = request.RepeatPenalty,
                Seed = request.Seed,
            };
            using var generation = await UnlessDeviceFailsAsync(
                () => imagePrompt is null ? weights.Start(prompt, settings) : Vision(weights).Start(imagePrompt, settings),
                loaded, attempt, starting: true, cancellationToken, token);
            if (generation is null)
            {
                yield break;
            }
            var reader = new AnswerReader(_options.StopSequences, prompt, usesTools, request.IncludeReasoning);
            var constrained = false;
            var outputTokens = 0;
            while (outputTokens < maxTokens && !reader.Ended)
            {
                await WaitWhilePausedAsync(cancellationToken, token);
                if (_options.BeforeToken is { } beforeToken)
                {
                    var budget = new LlamaCppTokenBudget(promptTokens, outputTokens, maxTokens, _options.TimeProvider.GetElapsedTime(started));
                    var goOn = beforeToken(budget, token).AsTask();
                    await UnlessDisposedAsync(goOn, cancellationToken);
                    if (!await goOn)
                    {
                        break;
                    }
                }
                // With a limit of the computing time, the device also rests between the parts of a long prompt.
                while (outputTokens == 0 && !attempt.BeginAgain && generation.HasPromptParts && !TimeLimitOf(loaded).IsNone)
                {
                    await ComputeAsync(generation, () => { generation.ReadPromptPart(token); return string.Empty; }, loaded, attempt, cancellationToken, token);
                }
                var piece = attempt.BeginAgain
                    ? null
                    : await ComputeAsync(generation, () => generation.Next(token), loaded, attempt, cancellationToken, token);
                if (attempt.BeginAgain)
                {
                    yield break;
                }
                // The card has computed: its start is over.
                loaded.EndStart(start => start.Succeeded());
                if (piece is null)
                {
                    break;
                }
                outputTokens++;
                foreach (var update in reader.Add(piece))
                {
                    yield return update;
                }
                if (grammar is not null && constrained != reader.InCall)
                {
                    constrained = reader.InCall;
                    var next = constrained ? grammar : null;
                    await RunAsync(() => { generation.Constrain(next); return true; }, cancellationToken, token);
                }
            }
            foreach (var update in reader.Finish())
            {
                yield return update;
            }
            yield return new ChatModelUsage(promptTokens, outputTokens);
        }
        finally
        {
            await ReleaseAsync(loaded);
        }
    }

    private TimeLimit TimeLimitOf(LoadedModel loaded) =>
        TimeLimit.Of(_options.Budget.GetLimits(WorkKind.Chat), loaded.Weights.GpuLayers, loaded.Weights.Layers, loaded.Target.Gpu?.Id);

    /// <summary>
    /// One step of an answer. Without a limit of the computing time it runs at once. With one, it waits until it is its turn on the devices of the
    /// weights and until they have rested enough; the time it computes counts for them.
    /// </summary>
    private async Task<T?> ComputeAsync<T>(
        ILlamaGeneration generation, Func<T?> work, LoadedModel loaded, Attempt attempt, CancellationToken caller, CancellationToken token)
        where T : class
    {
        using var turn = await TurnAsync(loaded, caller, token);
        return await UnlessDeviceFailsAsync(
            turn is null ? work : () => turn.Measure(work, () => generation.DeviceTime), loaded, attempt, starting: false, caller, token);
    }

    /// <summary>Waits for the turn of a step; null: nothing is limited. The limits are read again while it waits, so a higher one counts soon.</summary>
    private async Task<BusyTimeTurn?> TurnAsync(LoadedModel loaded, CancellationToken caller, CancellationToken token)
    {
        var limit = TimeLimitOf(loaded);
        if (limit.IsNone)
        {
            return null;
        }
        var turn = new BusyTimeTurn();
        try
        {
            // Always in this order: two answers that need both can then never wait for each other.
            if (limit.Processor is not null)
            {
                await UnlessDisposedAsync(
                    turn.EnterProcessorAsync(_options.Budget, WorkKind.Chat, LlamaTarget.Processor.Key, _options.TimeProvider, maxConcurrent: 1, token), caller);
            }
            if (limit.Gpu is not null)
            {
                await UnlessDisposedAsync(
                    turn.EnterGpuAsync(_options.Budget, WorkKind.Chat, loaded.Target.Key, _options.TimeProvider, maxConcurrent: 1, token), caller);
            }
            while (turn.Rest(TimeLimitOf(loaded)) is { Ticks: > 0 } rest)
            {
                await UnlessDisposedAsync(Task.Delay(rest, _options.TimeProvider, token), caller);
            }
            // The work may have been paused meanwhile.
            await WaitWhilePausedAsync(caller, token);
            return turn;
        }
        catch
        {
            turn.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs work on the device of the weights. When it fails and the options allow another device, the weights are given up. Null with
    /// <see cref="Attempt.BeginAgain"/> then says that the answer can begin again; otherwise the failure is passed on.
    /// </summary>
    private async Task<T?> UnlessDeviceFailsAsync<T>(
        Func<T?> work, LoadedModel loaded, Attempt attempt, bool starting, CancellationToken caller, CancellationToken token)
        where T : class
    {
        try
        {
            return await RunAsync(work, caller, token);
        }
        catch (ChatFailureException failure) when (loaded.Target.IsGpu)
        {
            RememberAbortedStart(loaded, failure, starting);
            if (!MayRunElsewhere(failure) || !await GiveUpAsync(loaded, failure, starting) || attempt.HasOutput)
            {
                throw;
            }
            attempt.BeginAgain = true;
            return null;
        }
    }

    /// <summary>Whether the failure can be one of the device: a missing file or runtime is missing everywhere.</summary>
    private bool MayRunElsewhere(ChatFailureException failure) =>
        _options.GpuFallback != LlamaCppGpuFallback.None && failure.ErrorCode
            is EngineMessageCodes.ChatModelFailed or EngineMessageCodes.ChatModelLoadFailed or EngineMessageCodes.ChatModelOutOfMemory;

    /// <summary>Gives up weights whose graphics processor failed: the next answer loads the model elsewhere. The last user releases them.</summary>
    /// <returns>Whether another device is used from now on.</returns>
    private async Task<bool> GiveUpAsync(LoadedModel loaded, ChatFailureException failure, bool starting)
    {
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            if (loaded.IsRetired)
            {
                return true;
            }
            // Another answer took the memory; the graphics processor is well, and this one can be asked again later.
            if (starting && failure.ErrorCode == EngineMessageCodes.ChatModelOutOfMemory && loaded.Users > 1)
            {
                return false;
            }
            loaded.IsRetired = true;
            _retired++;
            _failed[loaded.Target.Key] = failure.ErrorCode;
            _loaded = null;
            _status = NotLoaded(_status);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Reads the images of a prompt. The first image of loaded weights loads the projector, after the application was asked
    /// (<see cref="LlamaCppModelOptions.BeforeLoad"/>), as before the weights themselves. When the application refuses it or the load fails, the
    /// weights stay loaded for text, and the next image tries again. The caller is a user of the weights, so they are not released meanwhile.
    /// </summary>
    private async Task<ILlamaImagePrompt> PrepareAsync(
        LoadedModel loaded, string prompt, IReadOnlyList<ChatImage> images, CancellationToken caller, CancellationToken token)
    {
        var vision = Vision(loaded.Weights);
        if (!vision.HasProjector)
        {
            // Not under _gate: answers to text go on while the application checks the file.
            await UnlessDisposedAsync(loaded.ProjectorGate.WaitAsync(token), caller);
            try
            {
                // Another answer may have loaded it meanwhile.
                if (!vision.HasProjector)
                {
                    if (_options.BeforeLoad is { } beforeLoad)
                    {
                        await UnlessDisposedAsync(beforeLoad(token).AsTask(), caller);
                    }
                    await RunAsync(() => { vision.LoadProjector(token); return true; }, caller, token);
                }
            }
            finally
            {
                loaded.ProjectorGate.Release();
            }
        }
        return await RunAsync(() => vision.Prepare(prompt, images, token), caller, token);
    }

    private static ILlamaVisionWeights Vision(ILlamaWeights weights) =>
        weights as ILlamaVisionWeights ?? throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatImageUnsupported));

    private T WithVocabulary<T>(Func<ILlamaVocabulary, T> use)
    {
        lock (_vocabularyLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            return use(_vocabulary);
        }
    }

    /// <summary>Waits while the budget pauses the work.</summary>
    private async Task WaitWhilePausedAsync(CancellationToken caller, CancellationToken token)
    {
        var pause = _options.Budget.WaitAsync(WorkKind.Chat, token);
        if (!pause.IsCompletedSuccessfully)
        {
            await UnlessDisposedAsync(pause.AsTask(), caller);
        }
    }

    /// <summary>The limits for the work that begins now, once it is not paused.</summary>
    private async Task<ResourceLimits> LimitsAsync(CancellationToken caller, CancellationToken token)
    {
        await WaitWhilePausedAsync(caller, token);
        return _options.Budget.GetLimits(WorkKind.Chat);
    }

    private int ThreadsWithin(ResourceLimits limits, bool isGpu) => Math.Min(_options.EffectiveThreads(isGpu), limits.MaxThreads ?? int.MaxValue);

    /// <summary>Chooses the devices of a load. Called while <see cref="_gate"/> is held.</summary>
    private Task<GpuPlan> PlanAsync(ResourceLimits limits, CancellationToken caller, CancellationToken token) =>
        RunAsync(() => Plan(limits), caller, token);

    private GpuPlan Plan(ResourceLimits limits)
    {
        var gpus = _options.GpuLayers > 0 && limits.AllowGpu ? _backend.Gpus(_options) : [];
        var memory = _options.GpuLayers > 0 && GpuChoice.NeedsMemory(_options, limits) ? _backend.Memory(_options, Info.ContextTokens) : null;
        var plan = GpuChoice.Plan(_options, gpus, _failed.Keys, limits, memory);
        if (_options.GpuGuard is not { } guard || gpus is null)
        {
            return plan;
        }
        var aborted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var gpu in gpus)
        {
            if (guard.AbortCode(gpu.Id) is { } code)
            {
                aborted[gpu.Id] = code;
            }
        }
        if (aborted.Count == 0)
        {
            return plan;
        }
        // Without a card that was asked for, the best of the others is taken, as LlamaCppGpus.Choose does.
        var asked = limits.GpuId is not null || _options.GpuId is not null || _options.ChosenGpuIndex is not null;
        var without = GpuChoice.Plan(
            _options, asked ? gpus : [.. gpus.Where(gpu => !aborted.ContainsKey(gpu.Id))], [.. _failed.Keys, .. aborted.Keys], limits, memory);
        return without with { AbortedCode = aborted.GetValueOrDefault(plan.Targets[0].Key) };
    }

    /// <summary>
    /// Whether the weights, as the next answer would load them now, stay within <see cref="LlamaCppModelOptions.GpuMemory"/> beside the other resident
    /// models. Ask it before <see cref="LoadAsync"/>: it loads nothing and reserves nothing. When the weights are in memory, the result says whether
    /// what is there now is within the budget (<see cref="GpuMemoryCheck.RequiredBytes"/> 0).
    /// </summary>
    /// <returns>
    /// Null when nothing can be said: there is no budget, the model would run on the processor or on a graphics processor llama.cpp does not describe,
    /// or the file does not say what the model takes.
    /// </returns>
    public async Task<GpuMemoryCheck?> CheckGpuMemoryAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (_options.GpuMemory is not { } budget)
        {
            return null;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposing.Token);
        var token = linked.Token;
        await UnlessDisposedAsync(_gate.WaitAsync(token), cancellationToken);
        try
        {
            if (_loaded is { } loaded)
            {
                return loaded.Target.Gpu is { } used && loaded.Weights.GpuLayers > 0 ? budget.Check(used, 0) : null;
            }
            var limits = _options.Budget.GetLimits(WorkKind.Chat);
            var target = (await PlanAsync(limits, cancellationToken, token)).Targets[0];
            if (target.Gpu is not { } gpu)
            {
                return null;
            }
            var bytes = await RunAsync(() => EstimateFor(target), cancellationToken, token);
            return bytes is { } required ? budget.Check(gpu, required) : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Compares a graphics processor with the processor: a fixed prompt, at temperature 0, is answered freely by the processor
    /// (<see cref="SelfTestTokens"/> tokens); the card is then given the very tokens the processor chose and, at every position, only its own
    /// prediction is read (teacher forcing), never sampled onward. The result carries the measured numbers, not a verdict: the host decides
    /// what counts as wrong or as slower (<see cref="LlamaCppSelfTestResult"/>).
    /// <para>
    /// Loads its own weights on the processor and on <paramref name="gpu"/>, independently of weights the model already has loaded for
    /// answers, and releases them again before it returns; unaffected by <see cref="LoadAsync"/>, <see cref="UnloadAsync(CancellationToken)"/>
    /// or the resource budget.
    /// </para>
    /// </summary>
    /// <param name="gpu">The graphics processor to test.</param>
    /// <param name="cancellationToken">Ends the test.</param>
    /// <exception cref="ChatFailureException">
    /// The model could not be loaded or answered, on the processor or on the card: one of the codes of
    /// <see cref="OpenAsync(LlamaCppModelOptions, CancellationToken)"/>.
    /// </exception>
    public async Task<LlamaCppSelfTestResult> SelfTestAsync(GpuAdapter gpu, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposing.Token);
        var token = linked.Token;
        var (processorTokens, processorRate, _) = await RunSelfTestAsync(LlamaTarget.Processor, forced: null, cancellationToken, token);
        var (_, cardRate, matched) = await RunSelfTestAsync(new LlamaTarget(gpu), processorTokens, cancellationToken, token);
        var matchRate = processorTokens.Count == 0 ? 0.0 : (double)matched / processorTokens.Count;
        return new LlamaCppSelfTestResult(gpu, matchRate, processorRate, cardRate) { TokensCompared = processorTokens.Count };
    }

    /// <summary>
    /// Loads the weights on <paramref name="target"/> and runs one side of a self-test: without <paramref name="forced"/>, generates freely
    /// (<see cref="SelfTestTokens"/> tokens at most); with it, scores every one of its tokens by teacher forcing. Releases the weights again
    /// before it returns.
    /// </summary>
    /// <returns>Its own tokens (equal to <paramref name="forced"/> when given), how many it generated or scored per second, and, with
    /// <paramref name="forced"/>, how many of its own predictions matched one of them.</returns>
    private async Task<(IReadOnlyList<SelfTestToken> Tokens, double TokensPerSecond, int Matched)> RunSelfTestAsync(
        LlamaTarget target, IReadOnlyList<SelfTestToken>? forced, CancellationToken caller, CancellationToken token)
    {
        var weights = await RunAsync(() => _backend.LoadWeights(_options, target, _ => { }, token), caller, token);
        try
        {
            var threads = _options.EffectiveThreads(target.IsGpu);
            var run = await RunAsync(() => weights.StartSelfTest(SelfTestPrompt, threads), caller, token);
            try
            {
                var tokens = new List<SelfTestToken>(forced?.Count ?? SelfTestTokens);
                var matched = 0;
                var started = _options.TimeProvider.GetTimestamp();
                if (forced is null)
                {
                    for (var count = 0; count < SelfTestTokens; count++)
                    {
                        if (await RunAsync(() => run.Next(token), caller, token) is not { } next)
                        {
                            break;
                        }
                        tokens.Add(next);
                    }
                }
                else
                {
                    foreach (var next in forced)
                    {
                        if (await RunAsync(() => run.Force(next, token), caller, token) is { } predicted && predicted.Id == next.Id)
                        {
                            matched++;
                        }
                        tokens.Add(next);
                    }
                }
                var elapsed = _options.TimeProvider.GetElapsedTime(started);
                var rate = tokens.Count == 0 ? 0.0 : tokens.Count / elapsed.TotalSeconds;
                return (tokens, rate, matched);
            }
            finally
            {
                run.Dispose();
            }
        }
        finally
        {
            weights.Dispose();
        }
    }

    /// <summary>What the weights and contexts would take on the graphics processor of a target; null: the file does not say.</summary>
    private long? EstimateFor(LlamaTarget target) => EstimateFor(target, _backend.Memory(_options, Info.ContextTokens));

    private long? EstimateFor(LlamaTarget target, LlamaModelMemory? memory) =>
        memory?.BytesFor(Math.Min(target.MaxLayers ?? _options.GpuLayers, memory.Layers));

    /// <summary>What the whole model and its context would take of the memory of the computer, running on its processor; null: the file
    /// does not say.</summary>
    private long? FullEstimate() => _backend.Memory(_options, Info.ContextTokens) is { } memory ? memory.BytesFor(memory.Layers) : null;

    /// <summary>
    /// What a graphics processor reports as free, kept within what is free of the computer's own memory now when the card is integrated: it has
    /// no memory of its own and a driver that reports its whole shared memory as free does not know what the rest of the computer is using.
    /// </summary>
    private static long UsableFreeMemory(GpuAdapter gpu, long reported) =>
        gpu.Kind == GpuKind.Integrated && SystemMemory.FreeBytes() is { } systemFree ? Math.Min(reported, systemFree) : reported;

    /// <summary>The devices the first try of a plan can go to: the pool chooses when the application asked for none in particular.</summary>
    private IReadOnlyList<LlamaTarget> Choices(GpuPlan plan) => _residency is not null && plan.Choices.Count > 0 ? plan.Choices : [plan.Targets[0]];

    /// <summary>Asks the pool for room; null: there will be none. A device the pool cannot count needs none.</summary>
    private async Task<LlamaRoom?> PlaceAsync(ILlamaResidency residency, GpuPlan plan, int attempt, CancellationToken caller, CancellationToken token)
    {
        var choices = attempt == 0 ? Choices(plan) : [plan.Targets[attempt]];
        // Without a graphics processor nothing of the file has to be read for the pool.
        var candidates = choices.All(target => target.Gpu is null)
            ? [.. choices.Select(target => new LlamaCandidate(target, null))]
            : await RunAsync(
                () =>
                {
                    var memory = _backend.Memory(_options, Info.ContextTokens);
                    return choices.Select(target => new LlamaCandidate(target, EstimateFor(target, memory))
                    {
                        Memory = memory,
                        Layers = memory is null ? 0 : Math.Min(target.MaxLayers ?? _options.GpuLayers, memory.Layers),
                    }).ToArray();
                },
                caller, token);
        var placing = residency.PlaceAsync(candidates, token);
        await UnlessDisposedAsync(placing, caller);
        return await placing;
    }

    /// <summary>Counts the weights of a target in the shared budget; null: there is none, the graphics processor or the size is not known.</summary>
    private IDisposable? Reserve(LlamaTarget target, ILlamaWeights? loaded)
    {
        if (_options.GpuMemory is not { } budget || target.Gpu is not { } gpu)
        {
            return null;
        }
        var bytes = loaded is null ? EstimateFor(target) : loaded.GpuMemoryBytes ?? ShareOfFile(loaded);
        return bytes is not { } known ? null
            : _residency?.Count(gpu, known) ?? budget.Reserve(gpu, ModelKind.Chat, Path.GetFileName(_options.ModelPath), known);
    }

    /// <summary>A rough estimate when the headers do not say enough: the share of the file that belongs to the layers on the graphics processor.</summary>
    private long? ShareOfFile(ILlamaWeights weights)
    {
        var file = new FileInfo(_options.ModelPath);
        return file.Exists && weights.Layers > 0 ? (long)((double)file.Length * weights.GpuLayers / weights.Layers) : null;
    }

    private async Task<LoadedModel> AcquireAsync(ResourceLimits limits, CancellationToken caller, CancellationToken token)
    {
        await UnlessDisposedAsync(_gate.WaitAsync(token), caller);
        var measured = new List<ModelLoadMeasured>();
        var unloaded = false;
        try
        {
            GpuPlan? plan = null;
            var relevant = GpuChoice.Relevant(_options, limits);
            // While another answer uses the weights they stay where they are: a second copy would take more memory than the limits allow.
            if (_loaded is { Users: 0 } ready && ready.Limits != relevant)
            {
                plan = await PlanAsync(limits, caller, token);
                if (Choices(plan).Any(target => target.Key == ready.Target.Key && target.MaxLayers == ready.Target.MaxLayers))
                {
                    ready.Limits = relevant;
                    _status = _status with { Warning = WarningOf(plan) };
                }
                else
                {
                    unloaded = Unload();
                }
            }
            _loaded ??= await LoadWeightsAsync(plan, limits, measured, caller, token);
            _loaded.Users++;
            return _loaded;
        }
        finally
        {
            _gate.Release();
            // The host changed the limits of the budget: it asked for the other place.
            PublishUnloaded(unloaded, ModelUnloadReason.Requested);
            // A load that ended, or failed, no longer holds the room it asked the pool for.
            _residency?.Changed();
            foreach (var load in measured)
            {
                _options.Events?.Publish(load);
            }
        }
    }

    /// <summary>Loads the weights on the first device that takes them. Called while <see cref="_gate"/> is held.</summary>
    private async Task<LoadedModel> LoadWeightsAsync(
        GpuPlan? plan, ResourceLimits limits, List<ModelLoadMeasured> measured, CancellationToken caller, CancellationToken token)
    {
        var failedNow = new List<string>();
        // The application is asked once per load, also when it goes to another device after a failure.
        var asked = false;
        var refused = false;
        // Starts on cards whose load failed: it was the card when another device then takes the model.
        var suspects = new List<(LlamaCppGpuStart Start, string Code)>();
        using var forgotten = new Disposer(() => suspects.ForEach(suspect => suspect.Start.Dispose()));
        for (var attempt = 0; ; attempt++)
        {
            var started = _options.TimeProvider.GetTimestamp();
            try
            {
                plan ??= await PlanAsync(limits, caller, token);
                IDisposable? reservation = null;
                if (_residency is { } residency)
                {
                    if (await PlaceAsync(residency, plan, attempt, caller, token) is not { } room)
                    {
                        if (_options.GpuFallback == LlamaCppGpuFallback.None || attempt + 1 >= plan.Targets.Count)
                        {
                            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelOutOfMemory));
                        }
                        // The device did not fail, so it is not remembered: the next load asks for it again.
                        plan = plan with { Warning = EngineMessageCodes.ChatGpuLimited };
                        continue;
                    }
                    plan = plan.With(attempt, room.Target);
                    reservation = room.Share;
                    // The wait for room is not a part of the load.
                    started = _options.TimeProvider.GetTimestamp();
                }
                if (!asked && _options.BeforeLoad is { } beforeLoad)
                {
                    try
                    {
                        var check = beforeLoad(token).AsTask();
                        await UnlessDisposedAsync(check, caller);
                    }
                    catch
                    {
                        reservation?.Dispose();
                        refused = true;
                        throw;
                    }
                    asked = true;
                    // The application's own work is not a part of the load.
                    started = _options.TimeProvider.GetTimestamp();
                }
                var target = plan.Targets[attempt];
                var progress = new LoadReporter(_options.LoadProgress, target.Gpu);
                progress.Report(0);
                var options = target.MaxLayers is { } layers ? _options with { GpuLayers = layers } : _options;
                ILlamaWeights weights;
                LlamaCppGpuStart? start = null;
                try
                {
                    // Before the load, so that others that ask meanwhile count it too.
                    weights = await RunAsync(
                        () =>
                        {
                            // Without a pool to ask for room, a card whose own free memory (read again now, and for an integrated one kept
                            // within what is free of the computer besides) plainly does not hold the estimate fails here, instead of after
                            // the native allocation itself fails.
                            if (_residency is null && target.Gpu is { FreeMemoryBytes: { } free } && EstimateFor(target) is { } required
                                && required > UsableFreeMemory(target.Gpu, free))
                            {
                                throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelOutOfMemory));
                            }
                            // A target without a graphics processor runs every layer, and the context of every parallel answer, on the
                            // computer itself: the same check, against its free memory, for the whole model instead of only its GPU layers.
                            // Skipped for a made-up backend (the test runtime of an application): its estimate is a number the test chose,
                            // not a real model's, so holding it against the real free memory of the machine running the tests would fail a
                            // load for a reason that has nothing to do with it.
                            if (_residency is null && target.Gpu is null && !_backend.IsMadeUp && FullEstimate() is { } whole
                                && SystemMemory.FreeBytes() is { } systemFree && whole > systemFree)
                            {
                                throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelOutOfMemory));
                            }
                            reservation ??= Reserve(target, null);
                            // Before the native code: it can end the process.
                            start = target.Gpu is { } gpu ? _options.GpuGuard?.Begin(gpu.Id) : null;
                            return _backend.LoadWeights(options, target, progress.Report, token);
                        },
                        caller, token);
                }
                catch (Exception exception)
                {
                    reservation?.Dispose();
                    Suspect(start, exception, suspects);
                    throw;
                }
                suspects.ForEach(suspect => suspect.Start.Aborted(suspect.Code));
                progress.Report(1);
                var usesGpu = weights.GpuLayers > 0;
                if (!usesGpu)
                {
                    reservation?.Dispose();
                    reservation = null;
                    start?.Dispose();
                    start = null;
                }
                else
                {
                    reservation ??= Reserve(target, weights);
                }
                _status = new LlamaCppModelStatus(true, usesGpu, _options.TimeProvider.GetElapsedTime(started))
                {
                    Warning = WarningOf(plan),
                    Gpu = usesGpu ? target.Gpu : null,
                    GpuLayers = weights.GpuLayers,
                    ModelLayers = weights.Layers,
                    GpuMemoryBytes = weights.GpuMemoryBytes,
                };
                measured.Add(new ModelLoadMeasured(ModelKind.Chat, ModelLoadOutcome.Loaded, _status.LoadTime) { Devices = 1, UsesGpu = usesGpu });
                return new LoadedModel(weights, target, start) { Limits = GpuChoice.Relevant(_options, limits), Reservation = reservation };
            }
            catch (Exception exception) when (exception is not LlamaPoolFullException)
            {
                var duration = _options.TimeProvider.GetElapsedTime(started);
                measured.Add(exception is OperationCanceledException
                    ? new ModelLoadMeasured(ModelKind.Chat, ModelLoadOutcome.Cancelled, duration)
                    : new ModelLoadMeasured(ModelKind.Chat, ModelLoadOutcome.Failed, duration)
                    {
                        ErrorCode = exception is IEngineMessageException engine ? engine.ErrorCode : exception.GetType().Name,
                    });
                if (!refused && exception is ChatFailureException failure && MayRunElsewhere(failure) && plan is not null && attempt + 1 < plan.Targets.Count)
                {
                    _failed[plan.Targets[attempt].Key] = failure.ErrorCode;
                    failedNow.Add(plan.Targets[attempt].Key);
                    continue;
                }
                // It loads nowhere, or was cancelled: that says nothing about the graphics processors.
                failedNow.ForEach(key => _failed.Remove(key));
                throw;
            }
        }
    }

    /// <summary>What the failure of a load on a card says about the card.</summary>
    private void Suspect(LlamaCppGpuStart? start, Exception exception, List<(LlamaCppGpuStart, string)> suspects)
    {
        switch ((exception as ChatFailureException)?.ErrorCode)
        {
            case null:
                start?.Dispose();
                break;
            // In a pool the other models can have taken the memory.
            case EngineMessageCodes.ChatModelOutOfMemory when _residency is null:
                start?.Aborted(EngineMessageCodes.ChatModelOutOfMemory);
                break;
            case EngineMessageCodes.ChatModelFailed or EngineMessageCodes.ChatModelLoadFailed when start is not null:
                suspects.Add((start, ((ChatFailureException)exception).ErrorCode));
                break;
            default:
                start?.Dispose();
                break;
        }
    }

    /// <summary>Remembers a card that fails before it has computed the first token.</summary>
    private void RememberAbortedStart(LoadedModel loaded, ChatFailureException failure, bool starting)
    {
        // Not enough memory to begin an answer beside another one, or beside other models of a pool, says nothing about the card.
        if (failure.ErrorCode is EngineMessageCodes.ChatModelFailed or EngineMessageCodes.ChatModelLoadFailed
            || (failure.ErrorCode == EngineMessageCodes.ChatModelOutOfMemory && _residency is null && !(starting && loaded.Users > 1)))
        {
            loaded.EndStart(start => start.Aborted(failure.ErrorCode));
        }
    }

    private EngineMessage? WarningOf(GpuPlan plan) =>
        _failed.Count > 0 && _options.GpuLayers > 0
            ? EngineMessage.Create(EngineMessageCodes.ChatGpuFailed, ("Error", _failed.Values.Last()))
            : plan.AbortedCode is { } aborted ? EngineMessage.Create(EngineMessageCodes.ChatGpuFailed, ("Error", aborted))
            : plan.Warning is { } code ? new EngineMessage(code) : null;

    private async Task ReleaseAsync(LoadedModel loaded)
    {
        ModelUnloadReason? reason = null;
        await _gate.WaitAsync();
        try
        {
            _lastUse = _options.TimeProvider.GetTimestamp();
            loaded.Users--;
            if (loaded.IsRetired)
            {
                if (loaded.Users == 0)
                {
                    _retired--;
                    reason = ModelUnloadReason.DeviceLost;
                    loaded.Release();
                }
                return;
            }
            var delay = IdleUnloadDelay;
            if (loaded.Users > 0 || delay == Timeout.InfiniteTimeSpan)
            {
                return;
            }
            if (delay == TimeSpan.Zero)
            {
                reason = Unload() ? ModelUnloadReason.Idle : null;
            }
            else
            {
                _idleTimer.Change(delay, Timeout.InfiniteTimeSpan);
            }
        }
        finally
        {
            _gate.Release();
            PublishUnloaded(reason is not null, reason ?? ModelUnloadReason.Idle);
        }
    }

    private async Task UnloadIdleAsync()
    {
        var unloaded = false;
        await _gate.WaitAsync();
        try
        {
            // An answer may have ended after this timer fired: it started the timer again.
            if (_loaded is { Users: 0 } && IdleUnloadDelay != Timeout.InfiniteTimeSpan && _options.TimeProvider.GetElapsedTime(_lastUse) >= IdleUnloadDelay)
            {
                unloaded = Unload();
            }
        }
        finally
        {
            _gate.Release();
            PublishUnloaded(unloaded, ModelUnloadReason.Idle);
        }
    }

    /// <summary>Returns whether weights were in memory.</summary>
    private bool Unload()
    {
        var loaded = _loaded;
        _loaded = null;
        _status = NotLoaded(_status);
        loaded?.Release();
        return loaded is not null;
    }

    private static LlamaCppModelStatus NotLoaded(LlamaCppModelStatus status) =>
        status with { IsLoaded = false, UsesGpu = false, Gpu = null, GpuLayers = 0, GpuMemoryBytes = null };

    private void PublishUnloaded(bool unloaded, ModelUnloadReason reason)
    {
        if (unloaded)
        {
            _options.Events?.Publish(new ModelUnloaded(ModelKind.Chat, reason));
            _residency?.Changed();
        }
    }

    /// <summary>
    /// Runs blocking native work on another thread and waits for its end also after a cancellation, so nothing runs on unnoticed. Nothing begins
    /// once the model is disposed: <see cref="DisposeAsync"/> cancels <paramref name="token"/> on another thread, which can come later.
    /// </summary>
    private async Task<T> RunAsync<T>(Func<T> work, CancellationToken caller, CancellationToken token)
    {
        caller.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var task = Task.Run(work, token);
        await UnlessDisposedAsync(task, caller);
        return await task;
    }

    /// <summary>Reports a cancellation by <see cref="DisposeAsync"/> as such, and one of the caller with the caller's own token.</summary>
    private async Task UnlessDisposedAsync(Task task, CancellationToken caller)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            caller.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            throw;
        }
    }

    /// <summary>Weights in memory. The fields that change are guarded by <see cref="_gate"/>.</summary>
    private sealed class LoadedModel(ILlamaWeights weights, LlamaTarget target, LlamaCppGpuStart? start)
    {
        private LlamaCppGpuStart? _start = start;

        public ILlamaWeights Weights => weights;

        /// <summary>Held while the projector of the weights is loaded: one load for all answers that need it.</summary>
        public SemaphoreSlim ProjectorGate { get; } = new(1, 1);

        /// <summary>Says once how the start on the card of the weights ended.</summary>
        public void EndStart(Action<LlamaCppGpuStart> end)
        {
            if (Interlocked.Exchange(ref _start, null) is { } running)
            {
                end(running);
            }
        }

        public LlamaTarget Target => target;

        /// <summary>The limits they were loaded for, as far as they matter for the place (<see cref="GpuChoice.Relevant"/>).</summary>
        public required ResourceLimits Limits { get; set; }

        /// <summary>The answers that use them now.</summary>
        public int Users { get; set; }

        /// <summary>The graphics processor failed: no new answer gets them.</summary>
        public bool IsRetired { get; set; }

        /// <summary>Their place in <see cref="LlamaCppModelOptions.GpuMemory"/>.</summary>
        public IDisposable? Reservation { get; init; }

        /// <summary>Frees the weights and their place in the budget.</summary>
        public void Release()
        {
            // Unloaded before the first token: that says nothing about the card.
            EndStart(running => running.Dispose());
            weights.Dispose();
            Reservation?.Dispose();
        }
    }

    private sealed class Disposer(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    /// <summary>Passes on the progress of one load in steps of a percent. llama.cpp calls it, and no exception may go through native code.</summary>
    private sealed class LoadReporter(IProgress<LlamaCppLoadProgress>? receiver, GpuAdapter? gpu)
    {
        private int _percent = -1;

        public void Report(double share)
        {
            var percent = double.IsNaN(share) ? 0 : (int)(Math.Clamp(share, 0, 1) * 100);
            if (receiver is null || percent <= _percent)
            {
                return;
            }
            _percent = percent;
            try
            {
                receiver.Report(new LlamaCppLoadProgress(percent / 100.0) { Gpu = gpu });
            }
            catch (Exception)
            {
                // A display that fails does not end the load.
            }
        }
    }

    /// <summary>One try to generate an answer.</summary>
    private sealed class Attempt
    {
        /// <summary>Something was passed on, so the answer cannot begin again.</summary>
        public bool HasOutput { get; set; }

        /// <summary>The device failed before that; another one is used now.</summary>
        public bool BeginAgain { get; set; }
    }
}
