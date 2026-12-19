// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;
using System.Text.Json;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.Tests;

/// <summary>A deterministic model: every round returns the updates of its script. A token is four code units.</summary>
internal sealed class ScriptedChatModel(params Func<ChatModelRequest, IEnumerable<ChatModelUpdate>>[] rounds) : IChatModel
{
    public List<ChatModelRequest> Requests { get; } = [];

    public ChatModelInfo Info { get; init; } = new(8000) { SupportsTools = true };

    /// <summary>Awaited before every update.</summary>
    public Func<int, CancellationToken, Task> BeforeUpdate { get; init; } = (_, _) => Task.CompletedTask;

    public bool WasDisposed { get; private set; }

    public int CountTokens(string text) => (text.Length + 3) / 4;

    public static ScriptedChatModel Says(params string[] pieces) => new(_ => pieces.Select(piece => new ChatModelText(piece)));

    public static ChatModelUpdate Call(string tool, string arguments, string id = "") => new ChatModelToolCall(new ChatToolCall(id, tool, arguments));

    public async IAsyncEnumerable<ChatModelUpdate> GenerateAsync(
        ChatModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        try
        {
            var index = 0;
            foreach (var update in rounds[Math.Min(Requests.Count, rounds.Length) - 1](request))
            {
                await BeforeUpdate(index++, cancellationToken);
                yield return update;
            }
        }
        finally
        {
            WasDisposed = true;
        }
    }
}

/// <summary>Returns fixed passages.</summary>
internal sealed class FixedRetriever(params string[] texts) : IChatRetriever
{
    public List<string> Searched { get; } = [];

    public string Key { get; init; } = "doc";

    public string? Title { get; init; }

    public IReadOnlyList<EngineMessage> Warnings { get; init; } = [];

    public ValueTask<ChatRetrievalResult> RetrieveAsync(string text, ChatSearchScope scope, CancellationToken cancellationToken = default)
    {
        Searched.Add(text);
        return ValueTask.FromResult(new ChatRetrievalResult([.. texts.Select((passage, i) => new ChatPassage(
            new SearchHit(new Citation(new PassageRef("c", Guid.Empty, Key + i, i, "hash" + i), "text") { Title = Title }, passage)
            {
                DocumentId = 100 + i, ChunkId = 1000 + i, Score = 1, MatchedBy = SearchMode.Keyword,
            }))])
        { Warnings = Warnings });
    }
}

internal sealed class FakeTool(string name, Func<JsonElement, CancellationToken, ValueTask<string>> run, string? schema = null) : IChatTool
{
    public const string CitySchema =
        """{"type":"object","properties":{"city":{"type":"string","maxLength":20}},"required":["city"],"additionalProperties":false}""";

    public List<string> Runs { get; } = [];

    public ChatToolDefinition Definition { get; } = new(name, "Looks something up.", schema ?? CitySchema);

    public ToolEffect Effect { get; init; } = ToolEffect.ReadExternal;

    public static FakeTool Returns(string result) => new("lookup", (_, _) => ValueTask.FromResult(result));

    public ValueTask<string> RunAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        Runs.Add(arguments.GetRawText());
        return run(arguments, cancellationToken);
    }
}

/// <summary>The host's approval, filter and audit in one.</summary>
internal sealed class FakeHost : IToolApproval, IToolResultFilter, IToolAudit
{
    public List<ToolCallProposal> Proposals { get; } = [];

    public List<ToolAuditRecord> Records { get; } = [];

    public Func<ToolCallProposal, CancellationToken, ValueTask<ToolApprovalDecision>> Decide { get; init; } =
        (_, _) => ValueTask.FromResult(ToolApprovalDecision.Approve());

    public Func<string, string> Filter { get; init; } = result => result;

    public Action<ToolAuditRecord> OnRecord { get; init; } = _ => { };

    public ValueTask<ToolApprovalDecision> ApproveAsync(ToolCallProposal proposal, CancellationToken cancellationToken = default)
    {
        Proposals.Add(proposal);
        return Decide(proposal, cancellationToken);
    }

    public ValueTask<string> FilterAsync(ToolCallProposal proposal, string result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Filter(result));

    public ValueTask RecordAsync(ToolAuditRecord record, CancellationToken cancellationToken = default)
    {
        Records.Add(record);
        OnRecord(record);
        return ValueTask.CompletedTask;
    }
}

/// <summary>A clock that moves only when a test moves it.</summary>
internal sealed class ManualTime : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Advance(double seconds) => _ticks += TimeSpan.FromSeconds(seconds).Ticks;

    public override long GetTimestamp() => _ticks;
}

internal static class Chat
{
    public static readonly ChatSearchScope Scope = new(["c"]);

    public static async Task<List<ChatEvent>> ReadAsync(this IAsyncEnumerable<ChatEvent> events)
    {
        var list = new List<ChatEvent>();
        await foreach (var item in events)
        {
            list.Add(item);
        }
        return list;
    }

    public static async Task<ChatAnswer> AskAsync(this ChatOrchestrator chat, ChatTurnRequest request) =>
        Assert.IsType<ChatTurnCompleted>((await chat.AnswerAsync(request, TestContext.Current.CancellationToken).ReadAsync())[^1]).Answer;

    public static string AllText(this ChatModelRequest request) => string.Join("\n", request.Messages.Select(message => message.Content));

    public static ChatOptions WithTool(this FakeHost host, IChatTool tool) =>
        new() { Tools = new ChatToolRegistry().Add(tool), Approval = host, ResultFilter = host, Audit = host };
}
