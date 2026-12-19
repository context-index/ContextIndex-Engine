// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Chat;

/// <summary>What became of a tool call; <see cref="Text"/> is the filtered result, null when the model gets none.</summary>
internal sealed record ToolRun(ToolCallOutcome Outcome, string Arguments, string? Text);

/// <summary>
/// The only place that runs tools: check, approval, run, filter, audit. Every failure on the way ends without a result for the model.
/// </summary>
internal sealed class ToolRunner(ChatOptions options, ChatTurnRequest request, TurnMeter meter, List<EngineMessage> warnings)
{
    private readonly ChatLimits _limits = options.Limits;

    public async Task<ToolRun> RunAsync(string callId, ChatToolCall call, bool afterUntrustedText, CancellationToken cancellationToken)
    {
        var record = new ToolAuditRecord(request.TurnId, callId, PromptText.Cut(call.ToolName, 64), ToolCallOutcome.UnknownTool)
        {
            ConversationId = request.ConversationId,
            ProposedArguments = PromptText.Cut(call.Arguments, _limits.MaxToolArgumentLength),
        };
        if (!options.Tools!.TryGet(call.ToolName, out var tool, out var schema))
        {
            return await FinishAsync(record, null);
        }
        record = record with { Effect = tool.Effect, Outcome = ToolCallOutcome.InvalidArguments };
        if (!TryRead(schema, call.Arguments, out var arguments))
        {
            return await FinishAsync(record, null);
        }

        var proposal = new ToolCallProposal(request.TurnId, callId, call.ToolName, tool.Effect, arguments)
        {
            ConversationId = request.ConversationId,
            AfterUntrustedText = afterUntrustedText,
        };
        var started = options.TimeProvider.GetTimestamp();
        ToolApprovalDecision? decision;
        try
        {
            decision = await PortCall.RunAsync(
                token => options.Approval!.ApproveAsync(proposal, token), _limits.ApprovalTimeout, options.TimeProvider, cancellationToken);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            await FinishAsync(record with { Outcome = ToolCallOutcome.Cancelled }, null);
            throw;
        }
        catch (Exception)
        {
            decision = null;
        }
        finally
        {
            meter.Approval += options.TimeProvider.GetElapsedTime(started);
        }
        if (decision is not { IsApproved: true })
        {
            return await FinishAsync(record with { Outcome = ToolCallOutcome.Refused }, null);
        }
        record = record with { WasApproved = true };
        if (decision.EditedArguments is { } edited)
        {
            if (edited.ValueKind == JsonValueKind.Undefined || !TryRead(schema, edited.GetRawText(), out arguments))
            {
                return await FinishAsync(record, null);
            }
            proposal = proposal with { Arguments = arguments };
        }
        if (cancellationToken.IsCancellationRequested)
        {
            await FinishAsync(record with { Outcome = ToolCallOutcome.Cancelled }, null);
            cancellationToken.ThrowIfCancellationRequested();
        }

        record = record with { UsedArguments = arguments.GetRawText() };
        started = options.TimeProvider.GetTimestamp();
        string? text = null;
        Exception? failure = null;
        try
        {
            text = await PortCall.RunAsync(
                token => tool.RunAsync(arguments, token), _limits.ToolTimeout, options.TimeProvider, cancellationToken) ?? string.Empty;
            if (options.ResultFilter is { } filter)
            {
                var result = text;
                // The unfiltered text must not survive a failing filter.
                text = null;
                text = await PortCall.RunAsync(
                    token => filter.FilterAsync(proposal, result, token), _limits.ToolTimeout, options.TimeProvider, cancellationToken);
            }
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        var duration = options.TimeProvider.GetElapsedTime(started);
        meter.Tools += duration;
        record = record with
        {
            Duration = duration,
            ResultDigest = text is null ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))),
            Outcome = failure is not null && cancellationToken.IsCancellationRequested ? ToolCallOutcome.Cancelled
                : failure is TimeoutException ? ToolCallOutcome.TimedOut
                : text is null ? ToolCallOutcome.Failed
                : ToolCallOutcome.Completed,
        };
        var run = await FinishAsync(record, text);
        cancellationToken.ThrowIfCancellationRequested();
        return run;
    }

    private bool TryRead(ToolSchema schema, string text, out JsonElement arguments)
    {
        arguments = default;
        return text.Length <= _limits.MaxToolArgumentLength && schema.TryRead(text, out arguments);
    }

    private async Task<ToolRun> FinishAsync(ToolAuditRecord record, string? text)
    {
        var outcome = record.Outcome;
        if (options.Audit is { } audit)
        {
            try
            {
                await PortCall.RunAsync(
                    async token =>
                    {
                        await audit.RecordAsync(record, token);
                        return true;
                    },
                    _limits.ToolTimeout, options.TimeProvider, CancellationToken.None);
            }
            catch (Exception exception)
            {
                warnings.Add(EngineMessage.Create(EngineMessageCodes.ChatToolAuditFailed, ("Error", exception.GetType().Name)));
                if (outcome == ToolCallOutcome.Completed)
                {
                    (outcome, text) = (ToolCallOutcome.Failed, null);
                }
            }
        }
        return new ToolRun(outcome, record.UsedArguments ?? "{}", text);
    }
}
