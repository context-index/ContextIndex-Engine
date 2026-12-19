// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;

namespace ContextIndex.Engine.Chat;

/// <summary>What running a tool does. The host decides by it how to ask for approval.</summary>
public enum ToolEffect
{
    /// <summary>Reads the index.</summary>
    ReadIndex,

    /// <summary>Reads something outside the index.</summary>
    ReadExternal,

    /// <summary>Runs a query on a database.</summary>
    RunQuery,

    /// <summary>Uses the network.</summary>
    Network,

    /// <summary>Changes something.</summary>
    Write,
}

/// <summary>A tool as the model sees it.</summary>
/// <param name="Name">1 to 64 letters, digits, <c>_</c> or <c>-</c>.</param>
/// <param name="Description">When and how to use it. The model reads it as an instruction, so it must not contain foreign text.</param>
/// <param name="ParametersSchema">
/// The JSON schema of the arguments, an object. Checked keywords: <c>type</c>, <c>properties</c>, <c>required</c>,
/// <c>additionalProperties</c> (true or false), <c>items</c>, <c>enum</c>, <c>const</c>, <c>minimum</c>, <c>maximum</c>, <c>minLength</c>,
/// <c>maxLength</c>, <c>minItems</c>, <c>maxItems</c>. <see cref="ChatToolRegistry.Add"/> refuses a schema with a keyword it cannot check.
/// </param>
public sealed record ChatToolDefinition(string Name, string Description, string ParametersSchema);

/// <summary>A tool of the host. It runs only after <see cref="IToolApproval"/> approved the call.</summary>
public interface IChatTool
{
    /// <summary>The tool as the model sees it.</summary>
    ChatToolDefinition Definition { get; }

    /// <summary>What running it does.</summary>
    ToolEffect Effect { get; }

    /// <summary>Runs the tool with arguments that match the schema. The result is untrusted text for the model.</summary>
    ValueTask<string> RunAsync(JsonElement arguments, CancellationToken cancellationToken = default);
}

/// <summary>A tool call that waits for approval.</summary>
/// <param name="TurnId">The turn (<see cref="ChatTurnRequest.TurnId"/>).</param>
/// <param name="CallId">The call within the turn.</param>
/// <param name="ToolName">The tool.</param>
/// <param name="Effect">What running it does.</param>
/// <param name="Arguments">The arguments; they match the schema of the tool. The model wrote them: show them, do not trust them.</param>
public sealed record ToolCallProposal(Guid TurnId, string CallId, string ToolName, ToolEffect Effect, JsonElement Arguments)
{
    /// <summary>The conversation, or null.</summary>
    public string? ConversationId { get; init; }

    /// <summary>The model had read document passages or tool results before it asked: the call may come from a text in them.</summary>
    public bool AfterUntrustedText { get; init; }
}

/// <summary>The answer of the host to a <see cref="ToolCallProposal"/>.</summary>
public sealed record ToolApprovalDecision
{
    private ToolApprovalDecision(bool isApproved, JsonElement? editedArguments)
    {
        IsApproved = isApproved;
        EditedArguments = editedArguments;
    }

    /// <summary>The call may run.</summary>
    public bool IsApproved { get; }

    /// <summary>The arguments to use instead of the proposed ones; null: the proposed ones. They are checked against the schema again.</summary>
    public JsonElement? EditedArguments { get; }

    /// <summary>The call runs as proposed.</summary>
    public static ToolApprovalDecision Approve() => new(true, null);

    /// <summary>The call runs with other arguments.</summary>
    public static ToolApprovalDecision ApproveWith(JsonElement arguments) => new(true, arguments.Clone());

    /// <summary>The call does not run; the model is told that it was not approved.</summary>
    public static ToolApprovalDecision Refuse() => new(false, null);
}

/// <summary>
/// Host port that approves every tool call. It is needed as soon as a tool is registered. An exception, a timeout
/// (<see cref="ChatLimits.ApprovalTimeout"/>) and a null answer are refusals.
/// </summary>
public interface IToolApproval
{
    /// <summary>Decides about one call.</summary>
    ValueTask<ToolApprovalDecision> ApproveAsync(ToolCallProposal proposal, CancellationToken cancellationToken = default);
}

/// <summary>Host port that masks a tool result before the model sees it (optional). When it fails, the model gets no result.</summary>
public interface IToolResultFilter
{
    /// <summary>Returns the text the model may see. It gets the complete result; the engine shortens it afterwards.</summary>
    ValueTask<string> FilterAsync(ToolCallProposal proposal, string result, CancellationToken cancellationToken = default);
}

/// <summary>How a tool call ended.</summary>
public enum ToolCallOutcome
{
    /// <summary>It ran and the model got the result.</summary>
    Completed,

    /// <summary>It was not approved and did not run.</summary>
    Refused,

    /// <summary>No tool has the name; nothing ran.</summary>
    UnknownTool,

    /// <summary>The arguments do not match the schema; nothing ran.</summary>
    InvalidArguments,

    /// <summary>The tool, the result filter or the audit failed; the model got no result.</summary>
    Failed,

    /// <summary>The tool or the result filter took too long; the model got no result. A tool that ignores its token may still be running.</summary>
    TimedOut,

    /// <summary>The turn was cancelled while the call waited or ran.</summary>
    Cancelled,
}

/// <summary>One tool call for the audit of the host.</summary>
/// <param name="TurnId">The turn.</param>
/// <param name="CallId">The call within the turn.</param>
/// <param name="ToolName">The name the model used. Of an unknown tool it is text of the model.</param>
/// <param name="Outcome">How it ended.</param>
public sealed record ToolAuditRecord(Guid TurnId, string CallId, string ToolName, ToolCallOutcome Outcome)
{
    /// <summary>The conversation, or null.</summary>
    public string? ConversationId { get; init; }

    /// <summary>What the tool does; null for an unknown tool.</summary>
    public ToolEffect? Effect { get; init; }

    /// <summary>The arguments the model proposed, as it wrote them, cut to <see cref="ChatLimits.MaxToolArgumentLength"/>.</summary>
    public required string ProposedArguments { get; init; }

    /// <summary>The arguments the tool ran with; null when it did not run.</summary>
    public string? UsedArguments { get; init; }

    /// <summary>The host approved the call.</summary>
    public bool WasApproved { get; init; }

    /// <summary>SHA-256 of the filtered result (lower-case hexadecimal); null without one.</summary>
    public string? ResultDigest { get; init; }

    /// <summary>The time the tool and the filter took; zero when the tool did not run.</summary>
    public TimeSpan Duration { get; init; }
}

/// <summary>
/// Host port that records tool calls (optional): one record per call, also for refused and invalid ones. When recording a call that ran fails,
/// the model gets no result.
/// </summary>
public interface IToolAudit
{
    /// <summary>Records one call. The token ends after <see cref="ChatLimits.ToolTimeout"/>, not with the turn.</summary>
    ValueTask RecordAsync(ToolAuditRecord record, CancellationToken cancellationToken = default);
}

/// <summary>The tools a model may ask for. Fill it before it is used; it is read without locks.</summary>
public sealed class ChatToolRegistry
{
    private readonly Dictionary<string, (IChatTool Tool, ToolSchema Schema)> _tools = new(StringComparer.Ordinal);
    private readonly List<ChatToolDefinition> _definitions = [];

    /// <summary>The registered tools, in the order they were added.</summary>
    public IReadOnlyList<ChatToolDefinition> Definitions => _definitions;

    /// <summary>Adds a tool. A wrong name, a name that is taken and a schema that cannot be checked are refused.</summary>
    public ChatToolRegistry Add(IChatTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var definition = tool.Definition;
        if (!IsName(definition.Name))
        {
            throw new ArgumentException("A tool name has 1 to 64 letters, digits, '_' or '-'.", nameof(tool));
        }
        if (!_tools.TryAdd(definition.Name, (tool, ToolSchema.Parse(definition.ParametersSchema))))
        {
            throw new ArgumentException("The tool name is taken.", nameof(tool));
        }
        _definitions.Add(definition);
        return this;
    }

    internal static bool IsName(string name) =>
        name.Length is > 0 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    internal bool TryGet(string name, out IChatTool tool, out ToolSchema schema)
    {
        var found = _tools.TryGetValue(name, out var entry);
        (tool, schema) = entry;
        return found;
    }
}
