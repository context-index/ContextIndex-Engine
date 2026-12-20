// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// A local GGUF model as <see cref="IChatModel"/>, run by llama.cpp. The weights are loaded by the first answer, shared by all answers and
/// released after a time without use; vocabulary and chat template stay open. The model is not offered tools.
/// </summary>
public sealed class LlamaCppChatModel : IChatModel, IAsyncDisposable
{
    private readonly LlamaCppModelOptions _options;
    private readonly ILlamaBackend _backend;
    private readonly ILlamaVocabulary _vocabulary;
    private readonly SearchValues<string> _controlTokens;
    private readonly Lock _vocabularyLock = new();
    private readonly SemaphoreSlim _slots;
    private readonly CancellationTokenSource _disposing = new();
    private readonly ITimer _idleTimer;

    // Guards the fields below, also while the weights are loaded.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ILlamaWeights? _weights;
    private int _users;
    private long _lastUse;

    private volatile LlamaCppModelStatus _status = new(false, false, TimeSpan.Zero);
    private int _disposed;

    private LlamaCppChatModel(LlamaCppModelOptions options, ILlamaBackend backend, ILlamaVocabulary vocabulary, ChatModelInfo info)
    {
        _options = options;
        _backend = backend;
        _vocabulary = vocabulary;
        _controlTokens = SearchValues.Create(
            [.. vocabulary.ControlTokens.Where(token => token.Length > 1 && !string.IsNullOrWhiteSpace(token))], StringComparison.Ordinal);
        _slots = new SemaphoreSlim(options.MaxParallelGenerations);
        _idleTimer = options.TimeProvider.CreateTimer(_ => _ = UnloadIdleAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Info = info;
    }

    /// <inheritdoc/>
    public ChatModelInfo Info { get; }

    /// <summary>Whether the model is in memory, and where it runs.</summary>
    public LlamaCppModelStatus Status => _status;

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

    internal static async Task<LlamaCppChatModel> OpenAsync(LlamaCppModelOptions options, ILlamaBackend backend, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        return await Task.Run(
            () =>
            {
                var vocabulary = backend.OpenVocabulary(options);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var trained = vocabulary.TrainedContextTokens;
                    var info = new ChatModelInfo(trained > 0 ? Math.Min(trained, options.ContextTokens) : options.ContextTokens)
                    {
                        MessageOverheadTokens = MessageOverhead(vocabulary),
                    };
                    return new LlamaCppChatModel(options, backend, vocabulary, info);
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
    public IAsyncEnumerable<ChatModelUpdate> GenerateAsync(ChatModelRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.MaxOutputTokens, 1);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (request.Tools.Count > 0 || request.Messages.Any(message => message.Role == ChatRole.Tool || message.ToolCalls.Count > 0))
        {
            throw new ArgumentException("The model does not support tools.", nameof(request));
        }
        return GenerateCoreAsync(request, cancellationToken);
    }

    /// <summary>Releases the memory of the weights now, unless an answer is being generated. The next answer loads them again.</summary>
    /// <returns>Whether the weights are out of memory.</returns>
    public async Task<bool> UnloadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_users > 0)
            {
                return false;
            }
            Unload();
            return true;
        }
        finally
        {
            _gate.Release();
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
        await UnloadAsync();
        lock (_vocabularyLock)
        {
            _vocabulary.Dispose();
        }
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
    /// </summary>
    private string WithoutControlTokens(string text)
    {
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
                '<' => result.Append('‹'),
                '[' => result.Append('［'),
                var first => result.Append(first).Append(' '),
            };
            rest = rest[(at + 1)..];
        }
        return result.Append(rest).ToString();
    }

    private static string RoleName(ChatRole role) => role switch
    {
        ChatRole.System => "system",
        ChatRole.Assistant => "assistant",
        _ => "user",
    };

    private async IAsyncEnumerable<ChatModelUpdate> GenerateCoreAsync(
        ChatModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposing.Token);
        var token = linked.Token;
        await UnlessDisposedAsync(_slots.WaitAsync(token), cancellationToken);
        try
        {
            // Checked before the weights are loaded: a prompt that does not fit costs nothing.
            var (prompt, promptTokens) = WithVocabulary(vocabulary =>
            {
                var rendered = vocabulary.Render([.. request.Messages.Select(message => new TemplateMessage(RoleName(message.Role), WithoutControlTokens(message.Content)))]);
                return (rendered, vocabulary.Count(rendered, wholePrompt: true));
            });
            var maxTokens = Math.Min(request.MaxOutputTokens, Info.ContextTokens - promptTokens);
            if (maxTokens <= 0)
            {
                throw new ChatFailureException(EngineMessage.Create(
                    EngineMessageCodes.ChatPromptTooLong, ("Tokens", promptTokens), ("MaxTokens", Info.ContextTokens - 1)));
            }

            var weights = await AcquireAsync(cancellationToken, token);
            try
            {
                var settings = new GenerationSettings(promptTokens + maxTokens, _options.EffectiveThreads, request.Temperature);
                using var generation = await RunAsync(() => weights.Start(prompt, settings), cancellationToken, token);
                var filter = new AnswerFilter(_options.StopSequences, prompt);
                var outputTokens = 0;
                while (outputTokens < maxTokens && !filter.Stopped)
                {
                    var piece = await RunAsync(() => generation.Next(token), cancellationToken, token);
                    if (piece is null)
                    {
                        break;
                    }
                    outputTokens++;
                    if (filter.Add(piece) is { Length: > 0 } text)
                    {
                        yield return new ChatModelText(text);
                    }
                }
                if (filter.Finish() is { Length: > 0 } rest)
                {
                    yield return new ChatModelText(rest);
                }
                yield return new ChatModelUsage(promptTokens, outputTokens);
            }
            finally
            {
                await ReleaseAsync();
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    private T WithVocabulary<T>(Func<ILlamaVocabulary, T> use)
    {
        lock (_vocabularyLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            return use(_vocabulary);
        }
    }

    private async Task<ILlamaWeights> AcquireAsync(CancellationToken caller, CancellationToken token)
    {
        await UnlessDisposedAsync(_gate.WaitAsync(token), caller);
        try
        {
            if (_weights is null)
            {
                var started = _options.TimeProvider.GetTimestamp();
                _weights = await RunAsync(() => _backend.LoadWeights(_options, token), caller, token);
                _status = new LlamaCppModelStatus(true, _weights.UsesGpu, _options.TimeProvider.GetElapsedTime(started))
                {
                    Warning = _options.GpuLayers > 0 && !_weights.UsesGpu ? new EngineMessage(EngineMessageCodes.ChatGpuUnavailable) : null,
                };
            }
            _users++;
            return _weights;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReleaseAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _lastUse = _options.TimeProvider.GetTimestamp();
            if (--_users > 0 || _options.IdleUnloadDelay == Timeout.InfiniteTimeSpan)
            {
                return;
            }
            if (_options.IdleUnloadDelay == TimeSpan.Zero)
            {
                Unload();
            }
            else
            {
                _idleTimer.Change(_options.IdleUnloadDelay, Timeout.InfiniteTimeSpan);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task UnloadIdleAsync()
    {
        await _gate.WaitAsync();
        try
        {
            // An answer may have ended after this timer fired: it started the timer again.
            if (_users == 0 && _options.TimeProvider.GetElapsedTime(_lastUse) >= _options.IdleUnloadDelay)
            {
                Unload();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Unload()
    {
        _weights?.Dispose();
        _weights = null;
        _status = _status with { IsLoaded = false, UsesGpu = false };
    }

    /// <summary>Runs blocking native work on another thread and waits for its end also after a cancellation, so nothing runs on unnoticed.</summary>
    private async Task<T> RunAsync<T>(Func<T> work, CancellationToken caller, CancellationToken token)
    {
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
}
