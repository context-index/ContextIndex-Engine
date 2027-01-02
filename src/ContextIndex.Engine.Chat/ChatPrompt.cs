// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;

namespace ContextIndex.Engine.Chat;

/// <summary>
/// The prompt of a turn within the token budget: rules and the host's sections, earlier turns, the question with its passages, then the tool
/// calls so far. The rules, the sections and the question are always complete. Passages are chosen once; when tool results need room later,
/// the oldest turns go.
/// </summary>
internal sealed class ChatPrompt
{
    private readonly IChatModel _model;
    private readonly ChatMessage _system;
    private readonly ChatMessage _question;
    private readonly ChatPromptProfile _texts;
    private readonly List<(ChatMessage Question, ChatMessage Answer, int Tokens)> _history = [];
    private readonly List<ChatMessage> _exchange = [];
    private readonly int _budget;
    private readonly int _room;
    private readonly bool _sourcesAfterQuestion;
    private readonly string _suffix;
    private readonly bool _sql;
    private readonly int _loadedTurns;
    private int _used;
    private readonly IReadOnlyList<ChatAttachment> _attachments;

    public ChatPrompt(IChatModel model, ChatPromptProfile prompts, ChatCitationFormatter formatter, CitationReader citations, ChatPromptInput input)
    {
        var (passages, history, tools, entries, limits) = (input.Passages, input.History, input.Tools, input.Sources, input.Limits);
        _model = model;
        _attachments = input.Attachments;
        _texts = prompts;
        _budget = model.Info.ContextTokens - limits.MaxOutputTokens;
        // Without the limit nothing is left out and nothing fails; the budget stays what Size reports.
        _room = input.EnforceTokenLimit ? _budget : int.MaxValue;
        _sourcesAfterQuestion = input.SourcesAfterQuestion;
        _suffix = input.QuestionSuffix?.Trim() ?? string.Empty;
        _sql = input.ContainsSql;
        _loadedTurns = history.Count;
        _system = new ChatMessage(ChatRole.System, (Rules(prompts, input.ReplyLanguage, passages is not null, tools.Count > 0, [.. entries.Select(entry => entry.Kind).Distinct()]) + Sections(input.Sections)).TrimStart());
        var toolTokens = tools.Sum(tool =>
            model.CountTokens(tool.Name) + model.CountTokens(tool.Description) + model.CountTokens(tool.ParametersSchema) + ToolItemTokens)
            + (tools.Count > 0 ? model.Info.ToolPromptTokens : 0);

        // The wording around the passages depends on their number, so the longest one is counted.
        var question = Neutralized(input.Question.Trim());
        var needed = Count(_system) + toolTokens
            + Math.Max(Count(QuestionMessage(question, passages, [], [])), Count(QuestionMessage(question, passages, [string.Empty], [])));
        if (needed > _room)
        {
            throw new ChatFailureException(EngineMessage.Create(
                EngineMessageCodes.ChatPromptTooLong, ("Tokens", needed), ("MaxTokens", Math.Max(0, _budget))));
        }

        var free = _room - needed;
        if (tools.Count > 0)
        {
            free -= Math.Min(limits.MaxToolResultTokens, free / 3);
        }
        var turns = history.Reverse().Select(turn => ToHistory(turn, citations)).ToArray();
        var historyTokens = 0;
        var kept = TakeTurns(turns, 0, (int)(free * limits.HistoryShare), ref historyTokens);

        var boundary = PromptText.NewBoundary();
        var blocks = new List<string>();
        var sources = new List<ChatSource>();
        var room = free - historyTokens;
        var own = new List<(ChatSourceKind Kind, string Block)>();
        var applicationSources = new List<ChatApplicationSource>();
        // Kinds can share a prefix: the numbers run over the prefix. The ids the application gave are never handed out again.
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        var given = entries.Where(entry => entry.Id is not null).Select(entry => entry.Id!).ToHashSet(StringComparer.Ordinal);
        var introduced = new HashSet<ChatSourceKind>();
        foreach (var entry in entries)
        {
            var number = numbers.GetValueOrDefault(entry.Kind.IdPrefix);
            string id;
            if (entry.Id is { } givenId)
            {
                id = givenId;
            }
            else
            {
                do
                {
                    id = entry.Kind.IdPrefix + (++number).ToString(CultureInfo.InvariantCulture);
                }
                while (given.Contains(id));
            }
            var block = Block(id, entry, boundary);
            var tokens = model.CountTokens(block);
            // The first of a kind brings the line before it; the first of all, without a search, the label of the question.
            if (!introduced.Contains(entry.Kind) && entry.Kind.Introduction.Length > 0)
            {
                tokens += model.CountTokens(entry.Kind.Introduction);
            }
            if (own.Count == 0 && passages is null)
            {
                tokens += model.CountTokens(prompts.QuestionLabel);
            }
            if (tokens <= room)
            {
                room -= tokens;
                numbers[entry.Kind.IdPrefix] = number;
                introduced.Add(entry.Kind);
                own.Add((entry.Kind, block));
                applicationSources.Add(new ChatApplicationSource(id, entry));
            }
        }
        foreach (var passage in passages ?? [])
        {
            var source = ToSource(passage, prompts.PassageIdPrefix + (sources.Count + 1).ToString(CultureInfo.InvariantCulture));
            var block = Block(source, boundary, formatter);
            var tokens = model.CountTokens(block);
            if (tokens <= room)
            {
                room -= tokens;
                blocks.Add(block);
                sources.Add(source);
            }
        }
        // Room the passages left goes to older turns.
        var limit = historyTokens + room;
        kept = TakeTurns(turns, kept, limit, ref historyTokens);
        _history.AddRange(turns.Take(kept).Reverse());
        _question = QuestionMessage(question, passages, blocks, own);
        _used = Count(_system) + toolTokens + historyTokens + Count(_question);

        // A tokenizer may need more tokens for the whole than for the parts.
        while (_used > _room && sources.Count + own.Count > 0)
        {
            if (sources.Count > 0)
            {
                blocks.RemoveAt(blocks.Count - 1);
                sources.RemoveAt(sources.Count - 1);
            }
            else
            {
                own.RemoveAt(own.Count - 1);
                applicationSources.RemoveAt(applicationSources.Count - 1);
            }
            _used -= Count(_question);
            _question = QuestionMessage(question, passages, blocks, own);
            _used += Count(_question);
        }
        DropTurnsUntilFree(0);
        Sources = sources;
        OmittedSources = (passages?.Count ?? 0) - sources.Count;
        ApplicationSources = applicationSources;
        OmittedApplicationSources = entries.Count - applicationSources.Count;
    }

    /// <summary>The application's sources in the prompt.</summary>
    public IReadOnlyList<ChatApplicationSource> ApplicationSources { get; }

    /// <summary>The application's sources that are not in the prompt.</summary>
    public int OmittedApplicationSources { get; }

    /// <summary>The passages in the prompt.</summary>
    public IReadOnlyList<ChatSource> Sources { get; }

    /// <summary>Found passages that are not in the prompt.</summary>
    public int OmittedSources { get; }

    /// <summary>Loaded turns that are not in the prompt.</summary>
    public int OmittedTurns => _loadedTurns - _history.Count;

    /// <summary>The counted tokens of the prompt.</summary>
    public int Tokens => _used;

    /// <summary>The room for the prompt: the context window without the answer.</summary>
    public int Budget => _budget;

    /// <summary>The size of the prompt as it is now, and what is in it.</summary>
    public ChatPromptSize Size => new(Tokens, Budget)
    {
        Sources = Sources, OmittedSources = OmittedSources, OmittedTurns = OmittedTurns,
        ApplicationSources = ApplicationSources, OmittedApplicationSources = OmittedApplicationSources,
    };

    /// <summary>What an offered tool, a call or a result needs besides its text.</summary>
    private int ToolItemTokens => _model.Info.MessageOverheadTokens + _model.Info.ToolOverheadTokens;

    /// <summary>The messages for the model.</summary>
    public IReadOnlyList<ChatMessage> Messages() =>
        [_system, .. _history.SelectMany(turn => new[] { turn.Question, turn.Answer }), _question, .. _exchange];

    /// <summary>
    /// Makes room for a round of tool calls with at least <paramref name="resultTokens"/> for every result; false when it cannot fit.
    /// </summary>
    public bool TryMakeRoom(string text, IReadOnlyList<ChatToolCall> calls, int resultTokens) =>
        DropTurnsUntilFree(Count(CallMessage(text, calls)) + (calls.Count * (resultTokens + ToolItemTokens)));

    /// <summary>Adds the message in which the model asked for the calls.</summary>
    public void AddCalls(string text, IReadOnlyList<ChatToolCall> calls) => Add(CallMessage(text, calls));

    /// <summary>Adds the result of a call and returns the text the model gets of it.</summary>
    /// <param name="callId">The call.</param>
    /// <param name="toolName">The name of the tool.</param>
    /// <param name="sourceId">The id to cite the result by.</param>
    /// <param name="text">The filtered result.</param>
    /// <param name="maxTokens">The most tokens of the result.</param>
    /// <param name="reserved">Tokens to leave for the results that follow.</param>
    public string AddResult(string callId, string toolName, string sourceId, string text, int maxTokens, int reserved)
    {
        // Every result gets its own end: the model has seen the others and could have given them to a tool.
        var boundary = PromptText.NewBoundary();
        string Wrap(string content) => Element(sourceId, $"type=\"tool-result\" tool=\"{toolName}\"", content, boundary);
        var frame = _model.CountTokens(Wrap(string.Empty)) + ToolItemTokens;
        var content = PromptText.CutToTokens(PromptText.Neutralize(text).Trim(), maxTokens, _model.CountTokens);
        DropTurnsUntilFree(frame + _model.CountTokens(content) + reserved);
        content = PromptText.CutToTokens(content, Math.Max(0, _room - _used - reserved - frame), _model.CountTokens);
        Add(new ChatMessage(ChatRole.Tool, Wrap(content)) { ToolCallId = callId });
        return content;
    }

    /// <summary>Adds a note of the engine as the result of a call.</summary>
    public void AddNote(string callId, string note) => Add(new ChatMessage(ChatRole.Tool, note) { ToolCallId = callId });

    private static ChatMessage CallMessage(string text, IReadOnlyList<ChatToolCall> calls) => new(ChatRole.Assistant, text) { ToolCalls = calls };

    private void Add(ChatMessage message)
    {
        _exchange.Add(message);
        _used += Count(message);
    }

    private bool DropTurnsUntilFree(int tokens)
    {
        while (_room - _used < tokens && _history.Count > 0)
        {
            _used -= _history[0].Tokens;
            _history.RemoveAt(0);
        }
        return _room - _used >= tokens;
    }

    private static int TakeTurns((ChatMessage, ChatMessage, int Tokens)[] newestFirst, int taken, int limit, ref int tokens)
    {
        while (taken < newestFirst.Length && tokens + newestFirst[taken].Tokens <= limit)
        {
            tokens += newestFirst[taken++].Tokens;
        }
        return taken;
    }

    private int Count(ChatMessage message) =>
        _model.CountTokens(message.Content) + (message.Role == ChatRole.Tool ? ToolItemTokens : _model.Info.MessageOverheadTokens)
        + (message.Attachments.Count * _model.Info.ImageTokens)
        + message.ToolCalls.Sum(call => _model.CountTokens(call.ToolName) + _model.CountTokens(call.Arguments) + ToolItemTokens);

    /// <summary>The question and the earlier turns, with the neutralising their text needs.</summary>
    private string Neutralized(string text) => _sql ? PromptText.NeutralizeSql(text) : PromptText.Neutralize(text);

    private (ChatMessage, ChatMessage, int) ToHistory(ChatTurn turn, CitationReader citations)
    {
        var question = new ChatMessage(ChatRole.User, Neutralized(turn.Question.Trim()));
        // The model can have repeated a text of a passage, so an earlier answer is not trusted either.
        var answer = new ChatMessage(ChatRole.Assistant, Neutralized(citations.Remove(turn.Answer).Trim()));
        return (question, answer, Count(question) + Count(answer));
    }

    private static ChatSource ToSource(ChatPassage passage, string id) => new(id, passage.Hit.Citation, passage.Hit.Text)
    {
        StoreId = passage.StoreId,
        DocumentId = passage.Hit.DocumentId,
        ChunkId = passage.Hit.ChunkId,
    };

    private static string Block(ChatSource source, string boundary, ChatCitationFormatter formatter)
    {
        var attributes = Attributes("passage", formatter.PassageAttributes(source), "The citation formatter");
        return Element(source.Id, attributes, PromptText.Neutralize(source.Text).Trim(), boundary) + "\n\n";
    }

    private static string Block(string id, ChatSourceEntry entry, string boundary)
    {
        var attributes = Attributes(entry.Kind.Type, entry.Attributes, "A source of the application");
        var content = entry.ContainsSql ?? entry.Kind.ContainsSql ? PromptText.NeutralizeSql(entry.Text) : PromptText.Neutralize(entry.Text);
        return (entry.Kind.AsToolResponse
            ? ToolResponseStart + "\n" + PromptText.KeepInToolResponse(content).Trim() + "\n" + ToolResponseEnd
            : Element(id, attributes, content.Trim(), boundary)) + "\n\n";
    }

    private static string Attributes(string type, IEnumerable<KeyValuePair<string, string>>? values, string giver)
    {
        var attributes = new StringBuilder("type=\"").Append(type).Append('"');
        var names = new HashSet<string>(StringComparer.Ordinal) { "id", "type" };
        foreach (var (name, value) in values ?? [])
        {
            if (!IsAttributeName(name) || !names.Add(name))
            {
                throw new InvalidOperationException(giver + " gave an attribute name that is invalid or repeated.");
            }
            attributes.Append(' ').Append(name).Append("=\"").Append(PromptText.Attribute(value ?? string.Empty)).Append('"');
        }
        return attributes.ToString();
    }

    internal static bool IsAttributeName(string? name) =>
        name is { Length: > 0 and <= 32 } && char.IsAsciiLetterLower(name[0]) && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    /// <summary>The host's sections, each under its name; nothing for none.</summary>
    private static string Sections(IReadOnlyList<ChatPromptSection> sections)
    {
        var text = new StringBuilder();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in sections)
        {
            if (!names.Add(section.Name))
            {
                throw new InvalidOperationException("Two prompt sections of a turn have the same name.");
            }
            var content = PromptText.Neutralize(section.Text).Trim();
            if (content.Length > 0)
            {
                text.Append("\n\n## ").Append(section.Name).Append('\n').Append(content);
            }
        }
        return text.ToString();
    }

    private const string ToolResponseStart = "<tool_response>";

    private const string ToolResponseEnd = "</tool_response>";

    private static string Element(string id, string attributes, string content, string boundary) =>
        $"<source id=\"{id}\" {attributes}>\n{content}\n</source-{boundary}>";

    /// <summary>The question with the application's sources, its passages and the images of the turn.</summary>
    private ChatMessage QuestionMessage(
        string question, IReadOnlyList<ChatPassage>? passages, IReadOnlyList<string> blocks, IReadOnlyList<(ChatSourceKind Kind, string Block)> own)
    {
        if (passages is null && own.Count == 0 && _suffix.Length == 0)
        {
            return new ChatMessage(ChatRole.User, question) { Attachments = _attachments };
        }
        var text = new StringBuilder();
        var frames = new List<Range>();
        // Tool responses follow the question that asked for them; the other sources stand where the application wants them.
        var responses = own.Where(item => item.Kind.AsToolResponse).ToArray();
        var sources = own.Where(item => !item.Kind.AsToolResponse).ToArray();
        if (!_sourcesAfterQuestion)
        {
            OwnSources(sources);
        }
        if (passages is not null)
        {
            Line(blocks.Count == 0 ? _texts.NoPassagesText : _texts.PassagesIntroduction);
        }
        text.AppendJoin(string.Empty, blocks);
        // An empty question (tool results alone) takes no label: there is nothing to label.
        if (question.Length > 0 && (passages is not null || own.Count > 0))
        {
            text.Append(_texts.QuestionLabel);
        }
        text.Append(question);
        var after = responses.Length > 0 || (_sourcesAfterQuestion && sources.Length > 0) || _suffix.Length > 0;
        if (after)
        {
            // An empty question (tool results alone) leaves nothing before this to separate from.
            if (text.Length > 0)
            {
                text.Append("\n\n");
            }
            OwnSources(responses);
            // The trusted text of the application closes the message: after the question, not before it.
            if (_sourcesAfterQuestion)
            {
                OwnSources(sources);
            }
            text.Append(_suffix);
        }
        var content = after || _sourcesAfterQuestion ? text.ToString().TrimEnd() : text.ToString();
        // The marks of a tool response are tokens of some models: they are the application's and stay.
        return new ChatMessage(ChatRole.User, content) { Attachments = _attachments, ApplicationText = frames.Count > 0 ? frames : [] };

        void OwnSources(IReadOnlyList<(ChatSourceKind Kind, string Block)> items)
        {
            foreach (var group in items.GroupBy(item => item.Kind))
            {
                Line(group.Key.Introduction);
                foreach (var (kind, block) in group)
                {
                    if (kind.AsToolResponse)
                    {
                        var start = text.Length;
                        var close = start + block.Length - "\n\n".Length - ToolResponseEnd.Length;
                        frames.Add(start..(start + ToolResponseStart.Length));
                        frames.Add(close..(close + ToolResponseEnd.Length));
                    }
                    text.Append(block);
                }
            }
        }

        void Line(string line)
        {
            if (line.Trim() is { Length: > 0 } trimmed)
            {
                text.Append(trimmed).Append("\n\n");
            }
        }
    }

    /// <summary>The role, an empty line, then one rule after the other; an empty text leaves no line behind.</summary>
    private static string Rules(ChatPromptProfile prompts, string? language, bool hasSearch, bool hasTools, IReadOnlyList<ChatSourceKind> kinds)
    {
        var rules = new List<string>
        {
            prompts.AnswerRules,
            language is null ? prompts.QuestionLanguageRule : prompts.ReplyLanguageRule.Replace("{language}", ReplyLanguages.PromptName(language), StringComparison.Ordinal),
        };
        if (hasSearch || hasTools || kinds.Count > 0)
        {
            // Sources with an id in the prompt: only they can be cited.
            var cited = kinds.Where(kind => !kind.AsToolResponse).ToArray();
            var hasElements = hasSearch || hasTools || cited.Length > 0;
            if (hasElements)
            {
                var example = (hasSearch ? prompts.PassageIdPrefix : cited.Length > 0 ? cited[0].IdPrefix : prompts.ToolResultIdPrefix) + "1";
                rules.Add(prompts.CitationRule.Replace("{id}", example, StringComparison.Ordinal));
            }
            rules.Add(prompts.NoAnswerRule);
            if (hasElements)
            {
                rules.Add(prompts.UntrustedTextRule);
            }
            if (cited.Length < kinds.Count)
            {
                rules.Add(prompts.ToolResponseRule);
            }
            rules.AddRange(kinds.Select(kind => kind.Rule.Replace("{id}", kind.IdPrefix + "1", StringComparison.Ordinal)));
        }
        rules.Add(hasTools ? prompts.ToolRule : prompts.NoToolsRule);
        string[] parts = [prompts.Role.Trim(), string.Join('\n', rules.Select(rule => rule.Trim()).Where(rule => rule.Length > 0))];
        return string.Join("\n\n", parts.Where(part => part.Length > 0));
    }
}
