// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace ContextIndex.Engine.Chat;

/// <summary>
/// Answers questions: search, prompt within the token budget, streamed answer, tool calls the host approved, citation check. It keeps no state
/// between turns and can run several at once. The model and the ports stay the caller's: nothing is disposed.
/// </summary>
public sealed class ChatOrchestrator
{
    /// <summary>Room every tool result of a round gets at least, with its frame.</summary>
    private const int MinResultTokens = 200;

    private readonly IChatModel _model;
    private readonly ChatOptions _options;
    private readonly ChatPromptBuilder _prompts;
    private readonly CitationReader _citations;

    /// <summary>Creates an orchestrator. Tools without <see cref="ChatOptions.Approval"/> are refused.</summary>
    public ChatOrchestrator(IChatModel model, ChatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        _options = options ?? new ChatOptions();
        _model = model;
        if (_options.Tools is { Definitions.Count: > 0 } && _options.Approval is null)
        {
            throw new ArgumentException("Tools need an approval port.", nameof(options));
        }
        var limits = _options.Limits;
        if (!limits.IsValidForPrompt || limits.MaxHistoryTurns < 0 || limits.MaxToolRounds < 0
            || limits.MaxToolCallsPerRound <= 0 || limits.MaxToolArgumentLength <= 0
            || limits.ApprovalTimeout <= TimeSpan.Zero || limits.ToolTimeout <= TimeSpan.Zero || limits.MaxImages < 0 || limits.MaxReasoningTokens < 0)
        {
            throw new ArgumentException("A limit is out of range.", nameof(options));
        }
        if (_options.Sampling is { IsValid: false })
        {
            throw new ArgumentException(
                "A sampling value is out of range, or top-p, top-k or min-p is set with a temperature of 0, where nothing is drawn.", nameof(options));
        }
        if (_options.ReplyLanguage is { } language && !ChatPromptBuilder.IsLanguage(language))
        {
            throw new ArgumentException("The reply language is neither a language tag nor an English language name.", nameof(options));
        }
        if (_options.CitationFormatter is null)
        {
            throw new ArgumentException("The citation formatter is missing.", nameof(options));
        }
        if (_options.SourceKinds is null)
        {
            throw new ArgumentException("The source kinds are missing.", nameof(options));
        }
        _prompts = new ChatPromptBuilder(_options.Prompts, _options.SourceKinds) { CitationFormatter = _options.CitationFormatter };
        if (_options.Sources is not null && _options.SourceKinds.Count == 0)
        {
            throw new ArgumentException("Sources of the application need their kinds.", nameof(options));
        }
        _citations = _prompts.Citations;
    }

    /// <summary>
    /// The text of an answer of this orchestrator with every citation mark replaced by <see cref="ChatCitationFormatter.FormatMark"/> of
    /// <see cref="ChatOptions.CitationFormatter"/>. With the default formatter it is <see cref="ChatAnswer.Text"/>. The answer itself, what is
    /// streamed and what is stored in the conversation keep the marks of the model.
    /// </summary>
    public string FormatAnswer(ChatAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return _citations.Replace(answer.Text, (mark, ids) => _options.CitationFormatter.FormatMark(mark, ids, answer));
    }

    /// <summary>
    /// Answers a question. The turn runs while the events are read; it ends when the last one was read, the token is cancelled or the caller
    /// stops reading. Only a finished turn is added to the conversation.
    /// </summary>
    /// <exception cref="ChatFailureException">The question does not fit into the prompt, the search or the model failed, or the model does not support
    /// the language of the answer (<see cref="EngineMessageCodes.ChatLanguageUnsupported"/>).</exception>
    public IAsyncEnumerable<ChatEvent> AnswerAsync(ChatTurnRequest request, CancellationToken cancellationToken = default)
    {
        Check(request);
        return MeasureAsync(request, cancellationToken);
    }

    /// <summary>
    /// Builds the prompt a turn would begin with and counts its tokens; the model generates nothing. It loads the conversation, runs the search
    /// and asks for the host's sections as <see cref="AnswerAsync"/> does, and stores and publishes nothing. The number holds as long as the
    /// conversation, the index and the sections stay the same. Tool calls make the prompts of later rounds longer.
    /// </summary>
    /// <exception cref="ChatFailureException">As for <see cref="AnswerAsync"/>: the question does not fit into the prompt
    /// (<see cref="EngineMessageCodes.ChatPromptTooLong"/> names both numbers), the search failed, or the model does not support the language.</exception>
    public async Task<ChatPromptSize> MeasurePromptAsync(ChatTurnRequest request, CancellationToken cancellationToken = default)
    {
        Check(request);
        var (prompt, _, _, _) = await PrepareAsync(request, new TurnMeter(_options.TimeProvider, _model), cancellationToken);
        return prompt.Size;
    }

    private void Check(ChatTurnRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Question))
        {
            throw new ArgumentException("The question is empty.", nameof(request));
        }
        if (request.Attachments is null || request.Attachments.Any(attachment => attachment is null))
        {
            throw new ArgumentException("An attachment is missing.", nameof(request));
        }
        if (request.Search is not null && _options.Retriever is null)
        {
            throw new ArgumentException("A search needs a retriever.", nameof(request));
        }
        if (request.ConversationId is not null && _options.Conversations is null)
        {
            throw new ArgumentException("A conversation needs a conversation store.", nameof(request));
        }
        // The name goes into the rules of the prompt.
        if (request.ReplyLanguage is { } language && !ChatPromptBuilder.IsLanguage(language))
        {
            throw new ArgumentException("The reply language is neither a language tag nor an English language name.", nameof(request));
        }
    }

    /// <summary>Refuses a turn whose answer would have to be in a language the model does not support.</summary>
    private void CheckReplyLanguage(ChatTurnRequest request)
    {
        var info = _model.Info;
        if (info.SupportedReplyLanguages is null)
        {
            return;
        }
        // A fixed language counts alone. Without one the question decides; an unclear one is left to the model.
        IReadOnlyList<string> languages = (request.ReplyLanguage ?? _options.ReplyLanguage) is { } language
            ? [language]
            : QuestionLanguage.Recognize(request.Question);
        if (languages.Count > 0 && !languages.Any(info.SupportsReplyLanguage))
        {
            throw new ChatFailureException(EngineMessage.Create(
                EngineMessageCodes.ChatLanguageUnsupported, ("Language", ReplyLanguages.TagOf(languages[0]) ?? languages[0])));
        }
    }

    private async IAsyncEnumerable<ChatEvent> MeasureAsync(
        ChatTurnRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var meter = new TurnMeter(_options.TimeProvider, _model);
        try
        {
            await using var events = RunAsync(request, meter, cancellationToken).GetAsyncEnumerator(CancellationToken.None);
            while (true)
            {
                try
                {
                    if (!await events.MoveNextAsync())
                    {
                        break;
                    }
                }
                catch (Exception exception) when (!IsCancelled(exception, cancellationToken))
                {
                    meter.Outcome = ChatTurnOutcome.Failed;
                    throw;
                }
                yield return events.Current;
            }
            meter.Outcome = ChatTurnOutcome.Completed;
        }
        finally
        {
            _options.Events?.Publish(meter.Measured(request.TurnId));
        }
    }

    /// <summary>Whether this turn reasons; null: the model has no choice, or nobody chose.</summary>
    private bool? ThinkingOf(ChatTurnRequest request) => _model.Info.CanSwitchReasoning ? request.Thinking ?? _options.Thinking : null;

    /// <summary>The limits of this turn: reasoning that was turned on, or that the model always does, gets tokens of its own.</summary>
    private ChatLimits LimitsOf(ChatTurnRequest request) => ThinkingOf(request) == true || _model.Info.AlwaysReasons
        ? _options.Limits with
        {
            MaxOutputTokens = _options.Limits.MaxOutputTokens + Math.Min(_options.Limits.MaxReasoningTokens, _model.Info.ContextTokens / 4),
        }
        : _options.Limits;

    /// <summary>Everything before the first generation: earlier turns, search, sections, prompt.</summary>
    private async Task<(ChatPrompt Prompt, ChatRetrievalResult? Retrieved, IReadOnlyList<ChatToolDefinition> Tools, bool HasHistory)> PrepareAsync(
        ChatTurnRequest request, TurnMeter meter, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CheckReplyLanguage(request);
        var limits = LimitsOf(request);
        if (request.Attachments.Count > 0)
        {
            // Before the search: a turn the model cannot answer costs nothing.
            if (!_model.Info.SupportsImages)
            {
                throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatImageUnsupported));
            }
            if (request.Attachments.Count > limits.MaxImages)
            {
                throw new ChatFailureException(EngineMessage.Create(EngineMessageCodes.ChatTooManyImages, ("MaxImages", limits.MaxImages)));
            }
        }
        IReadOnlyList<ChatTurn> history = request.ConversationId is { } conversationId && limits.MaxHistoryTurns > 0
            ? await _options.Conversations!.LoadAsync(conversationId, limits.MaxHistoryTurns, cancellationToken)
            : [];
        var retrieved = request.Search is null ? null : await RetrieveAsync(request, request.Search, meter, cancellationToken);
        IReadOnlyList<ChatToolDefinition> tools =
            request.AllowTools && _model.Info.SupportsTools && limits.MaxToolRounds > 0 ? [.. _options.Tools?.Definitions ?? []] : [];
        IReadOnlyList<ChatPromptSection> sections = _options.PromptSections is { } provider
            ? [.. (await provider.GetSectionsAsync(request, cancellationToken) ?? []).Where(section => section is not null)]
            : [];
        ChatSourceEntry[] entries = _options.Sources is { } sources
            ? [.. (await sources.GetSourcesAsync(request, cancellationToken) ?? []).Where(entry => entry is not null)]
            : [];
        if (!entries.All(_prompts.Accepts) || ChatPromptBuilder.HasRepeatedId(entries))
        {
            throw new InvalidOperationException(
                "A source of the application has no text, a kind that is not registered, or an id that is invalid or given twice.");
        }
        var prompt = _prompts.Create(_model, new ChatPromptInput(request.Question)
        {
            Sources = entries, Passages = retrieved?.Passages, History = history, Sections = sections, Tools = tools,
            Attachments = request.Attachments, ReplyLanguage = request.ReplyLanguage ?? _options.ReplyLanguage, Limits = limits,
        });
        return (prompt, retrieved, tools, history.Count > 0);
    }

    private async IAsyncEnumerable<ChatEvent> RunAsync(
        ChatTurnRequest request, TurnMeter meter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var limits = LimitsOf(request);
        var (prompt, retrieved, tools, hasHistory) = await PrepareAsync(request, meter, cancellationToken);
        var warnings = new List<EngineMessage>(retrieved?.Warnings ?? []);
        if (retrieved is not null || prompt.ApplicationSources.Count > 0)
        {
            yield return new ChatSourcesFound(prompt.Sources, retrieved?.Warnings ?? []) { ApplicationSources = prompt.ApplicationSources };
        }

        var runner = new ToolRunner(_options, request, meter, warnings);
        var answer = new StringBuilder();
        var reasoned = new ReasoningCollector(_options.TimeProvider);
        var results = new List<ChatToolResult>();
        var refusedCalls = 0;
        var untrusted = prompt.Sources.Count > 0 || prompt.ApplicationSources.Count > 0 || hasHistory;
        for (var round = 0; ; round++)
        {
            var offered = round < limits.MaxToolRounds ? tools : [];
            var generation = new ChatModelRequest(prompt.Messages()) 
            {
                Tools = offered, MaxOutputTokens = limits.MaxOutputTokens, Thinking = ThinkingOf(request), IncludeReasoning = _options.IncludeReasoning,
            };
            generation = _options.Sampling?.ApplyTo(generation) ?? generation;
            var calls = new List<ChatToolCall>();
            var text = new StringBuilder();
            await foreach (var update in GenerateAsync(generation, prompt.Tokens, meter, cancellationToken))
            {
                if (update is not ChatModelReasoning)
                {
                    reasoned.EndBlock();
                }
                if (update is ChatModelToolCall { Call: { } call })
                {
                    calls.Add(call);
                }
                else if (update is ChatModelReasoning { Text: { Length: > 0 } reasoning } && _options.IncludeReasoning)
                {
                    reasoned.Add(reasoning);
                    yield return new ChatReasoningDelta(reasoning);
                }
                else if (update is ChatModelText { Text: { Length: > 0 } delta })
                {
                    if (text.Length == 0 && answer.Length > 0 && answer[^1] != '\n')
                    {
                        answer.Append("\n\n");
                        yield return new ChatTextDelta("\n\n");
                    }
                    text.Append(delta);
                    answer.Append(delta);
                    yield return new ChatTextDelta(delta);
                }
            }
            reasoned.EndBlock();
            if (calls.Count == 0)
            {
                break;
            }
            if (offered.Count == 0)
            {
                refusedCalls += calls.Count;
                break;
            }

            var accepted = calls.Take(limits.MaxToolCallsPerRound).ToArray();
            refusedCalls += calls.Count - accepted.Length;
            var said = PromptText.Neutralize(text.ToString());
            if (!prompt.TryMakeRoom(said, accepted, MinResultTokens))
            {
                // Nothing runs whose result would not fit. The model answers from what it has.
                refusedCalls += accepted.Length;
                round = limits.MaxToolRounds - 1;
                continue;
            }
            var runs = new List<(ChatToolCall Call, ToolRun Run)>();
            foreach (var call in accepted)
            {
                // The ids of the model can be empty or repeat.
                var id = "call-" + (++meter.ToolCalls).ToString(CultureInfo.InvariantCulture);
                var run = await runner.RunAsync(id, call, untrusted, cancellationToken);
                var name = run.Outcome == ToolCallOutcome.UnknownTool ? "unknown" : call.ToolName;
                runs.Add((new ChatToolCall(id, name, PromptText.Neutralize(run.Arguments)), run));
            }
            prompt.AddCalls(said, [.. runs.Select(item => item.Call)]);
            for (var i = 0; i < runs.Count; i++)
            {
                var (call, run) = runs[i];
                var result = new ChatToolResult(call.Id, PromptText.Cut(accepted[i].ToolName, 64), run.Outcome);
                if (run.Text is null)
                {
                    prompt.AddNote(call.Id, Note(run.Outcome));
                }
                else
                {
                    var number = results.Count(earlier => earlier.SourceId is not null) + 1;
                    var sourceId = _options.Prompts.ToolResultIdPrefix + number.ToString(CultureInfo.InvariantCulture);
                    var shown = prompt.AddResult(
                        call.Id, call.ToolName, sourceId, run.Text, limits.MaxToolResultTokens, (runs.Count - i - 1) * MinResultTokens);
                    result = result with { SourceId = sourceId, Text = shown };
                    untrusted = true;
                }
                results.Add(result);
                yield return new ChatToolCallFinished(result);
            }
        }

        if (refusedCalls > 0)
        {
            meter.ToolCalls += refusedCalls;
            warnings.Add(EngineMessage.Create(EngineMessageCodes.ChatToolLimitReached, ("Count", refusedCalls)));
        }
        var finished = Finish(request, answer.ToString(), prompt, results, warnings) with { Reasoning = reasoned.Text, ReasoningTime = reasoned.Time };
        if (request.ConversationId is { } conversation)
        {
            await _options.Conversations!.AppendAsync(
                conversation,
                new ChatTurn(request.Question, finished.Text)
                {
                    Citations = finished.Citations,
                    FinishedAt = _options.TimeProvider.GetUtcNow(),
                    Reasoning = finished.Reasoning,
                    ReasoningTime = finished.ReasoningTime,
                },
                cancellationToken);
        }
        yield return new ChatTurnCompleted(finished);
    }

    private async Task<ChatRetrievalResult> RetrieveAsync(
        ChatTurnRequest request, ChatSearchScope scope, TurnMeter meter, CancellationToken cancellationToken)
    {
        var started = _options.TimeProvider.GetTimestamp();
        try
        {
            return await _options.Retriever!.RetrieveAsync(request.SearchText ?? request.Question, scope, cancellationToken);
        }
        catch (Exception exception) when (exception is not ArgumentException && IsForeign(exception, cancellationToken))
        {
            throw Failure(EngineMessageCodes.ChatRetrievalFailed, exception);
        }
        finally
        {
            meter.Retrieval = _options.TimeProvider.GetElapsedTime(started);
        }
    }

    /// <summary>One generation. Only the time spent waiting for the model is measured, not the time the caller takes between updates.</summary>
    private async IAsyncEnumerable<ChatModelUpdate> GenerateAsync(
        ChatModelRequest request, int promptTokens, TurnMeter meter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ChatModelUsage? usage = null;
        IAsyncEnumerator<ChatModelUpdate> updates;
        try
        {
            updates = _model.GenerateAsync(request, cancellationToken).GetAsyncEnumerator(cancellationToken);
        }
        catch (Exception exception) when (IsForeign(exception, cancellationToken))
        {
            throw Failure(EngineMessageCodes.ChatModelFailed, exception);
        }
        try
        {
            var hasOutput = false;
            while (true)
            {
                bool more;
                var started = _options.TimeProvider.GetTimestamp();
                try
                {
                    more = await updates.MoveNextAsync();
                }
                catch (Exception exception) when (IsForeign(exception, cancellationToken))
                {
                    throw Failure(EngineMessageCodes.ChatModelFailed, exception);
                }
                finally
                {
                    var waited = _options.TimeProvider.GetElapsedTime(started);
                    if (hasOutput)
                    {
                        meter.Generation += waited;
                    }
                    else
                    {
                        meter.PromptProcessing += waited;
                    }
                }
                // Also for a model that does not look at the token: nothing is passed on after a cancellation.
                cancellationToken.ThrowIfCancellationRequested();
                if (!more)
                {
                    break;
                }
                switch (updates.Current)
                {
                    case ChatModelUsage counted:
                        usage = counted;
                        continue;
                    case ChatModelText { Text.Length: > 0 } text:
                        meter.TextArrived();
                        meter.Uncounted.Append(text.Text);
                        break;
                    case ChatModelReasoning { Text.Length: > 0 } reasoning:
                        meter.Uncounted.Append(reasoning.Text);
                        break;
                    case ChatModelToolCall { Call: { } call }:
                        meter.Uncounted.Append(call.ToolName).Append(call.Arguments);
                        break;
                }
                hasOutput = true;
                yield return updates.Current;
            }
        }
        finally
        {
            meter.EndRound(usage, promptTokens);
            await updates.DisposeAsync();
        }
    }

    private ChatAnswer Finish(
        ChatTurnRequest request, string text, ChatPrompt prompt, IReadOnlyList<ChatToolResult> results, IReadOnlyList<EngineMessage> warnings)
    {
        var cited = _citations.Read(text);
        var sources = prompt.Sources.ToDictionary(source => source.Id, StringComparer.Ordinal);
        // The id of a tool response is not in the prompt, so an answer cannot cite it.
        var own = prompt.ApplicationSources.Where(source => !source.Entry.Kind.AsToolResponse).ToDictionary(source => source.Id, StringComparer.Ordinal);
        var toolResults = results.Where(result => result.SourceId is not null).ToDictionary(result => result.SourceId!, StringComparer.Ordinal);
        return new ChatAnswer(request.TurnId, text)
        {
            Sources = prompt.Sources,
            Citations = [.. cited.Where(sources.ContainsKey).Select(id => sources[id])],
            CitedToolResults = [.. cited.Where(toolResults.ContainsKey).Select(id => toolResults[id])],
            UnknownCitations = [.. cited.Where(id => !sources.ContainsKey(id) && !own.ContainsKey(id) && !toolResults.ContainsKey(id))],
            ApplicationSources = prompt.ApplicationSources,
            CitedApplicationSources = [.. cited.Where(own.ContainsKey).Select(id => own[id])],
            OmittedApplicationSources = prompt.OmittedApplicationSources,
            ToolCalls = results,
            OmittedSources = prompt.OmittedSources,
            OmittedTurns = prompt.OmittedTurns,
            Warnings = warnings,
        };
    }

    private static string Note(ToolCallOutcome outcome) => outcome switch
    {
        ToolCallOutcome.Refused => "The user did not approve this call, so it did not run. Do not ask for it again; answer without it.",
        ToolCallOutcome.UnknownTool => "There is no tool with this name.",
        ToolCallOutcome.InvalidArguments => "The arguments do not match the schema of the tool, so it did not run.",
        ToolCallOutcome.TimedOut => "The tool took too long. There is no result.",
        _ => "The tool failed. There is no result.",
    };

    private static bool IsCancelled(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException && cancellationToken.IsCancellationRequested;

    /// <summary>An exception of host code that gets a code of the engine.</summary>
    private static bool IsForeign(Exception exception, CancellationToken cancellationToken) =>
        exception is not IEngineMessageException && !IsCancelled(exception, cancellationToken);

    private static ChatFailureException Failure(string code, Exception exception) =>
        new(EngineMessage.Create(code, ("Error", exception.GetType().Name)), exception);
}
