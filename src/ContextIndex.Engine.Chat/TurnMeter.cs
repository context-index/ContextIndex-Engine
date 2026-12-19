// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat;

/// <summary>Collects the measurements of one turn.</summary>
internal sealed class TurnMeter(TimeProvider time, IChatModel model)
{
    private readonly long _started = time.GetTimestamp();

    public ChatTurnOutcome Outcome { get; set; } = ChatTurnOutcome.Cancelled;

    public TimeSpan Retrieval { get; set; }

    public TimeSpan? FirstToken { get; private set; }

    public TimeSpan PromptProcessing { get; set; }

    public TimeSpan Generation { get; set; }

    public TimeSpan Approval { get; set; }

    public TimeSpan Tools { get; set; }

    public int PromptTokens { get; set; }

    public int OutputTokens { get; set; }

    public int ToolCalls { get; set; }

    /// <summary>Output of the running round that is not counted yet.</summary>
    public StringBuilder Uncounted { get; } = new();

    public void TextArrived() => FirstToken ??= time.GetElapsedTime(_started);

    /// <summary>Counts the output of a round, or of the part that arrived before the turn ended.</summary>
    public void EndRound(ChatModelUsage? usage, int promptTokens)
    {
        PromptTokens += usage?.PromptTokens ?? promptTokens;
        OutputTokens += usage?.OutputTokens ?? (Uncounted.Length == 0 ? 0 : model.CountTokens(Uncounted.ToString()));
        Uncounted.Clear();
    }

    public ChatTurnMeasured Measured(Guid turnId) => new(turnId, Outcome)
    {
        Total = time.GetElapsedTime(_started),
        Retrieval = Retrieval,
        FirstToken = FirstToken,
        PromptProcessing = PromptProcessing,
        Generation = Generation,
        Approval = Approval,
        Tools = Tools,
        PromptTokens = PromptTokens,
        OutputTokens = OutputTokens,
        ToolCalls = ToolCalls,
    };
}
