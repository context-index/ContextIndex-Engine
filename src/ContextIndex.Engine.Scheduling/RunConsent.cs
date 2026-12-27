// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
namespace ContextIndex.Engine.Scheduling;

/// <summary>What the journal tells about a run before it starts; null: unknown.</summary>
public sealed record RunEstimate
{
    /// <summary>Documents of the last completed run.</summary>
    public long? Documents { get; init; }

    /// <summary>Duration of the last completed run.</summary>
    public TimeSpan? Duration { get; init; }
}

/// <summary>A run the scheduler wants to start.</summary>
/// <param name="Collection">The collection.</param>
/// <param name="Ticket">The run (<see cref="RunQueued"/>).</param>
/// <param name="Trigger">Why it is wanted.</param>
/// <param name="Estimate">How large it may be. Downloads and paid calls are known only to the host.</param>
public sealed record RunProposal(CollectionRef Collection, long Ticket, RunTrigger Trigger, RunEstimate Estimate)
{
    /// <summary>
    /// When the reason for the run first arose; for a probed stamp, when the probe was asked. It can be long before the proposal, for example
    /// when the run had to wait for one the host asked for. After a restart it is the time of the restart.
    /// </summary>
    public DateTimeOffset WantedAt { get; init; }

    /// <summary>
    /// When a run of the collection last completed; null: none is known. Later than <see cref="WantedAt"/>: a run completed since this one was
    /// wanted, so it may have done the work already.
    /// </summary>
    public DateTimeOffset? LastCompletedAt { get; init; }

    /// <summary>
    /// The stamp of the last completed run (<see cref="CollectionSchedule.ChangeProbe"/>, <see cref="CollectionSchedule.ReadStampAfterRun"/>);
    /// null: no probe or no stamp.
    /// </summary>
    public ChangeStamp? CompletedStamp { get; init; }

    /// <summary>
    /// The stamp the probe returned last; null: no probe or no stamp. The probe is not asked again for the proposal. Equal to
    /// <see cref="CompletedStamp"/>: the probe has seen no change since the last completed run.
    /// </summary>
    public ChangeStamp? LatestStamp { get; init; }
}

/// <summary>The answer to a <see cref="RunProposal"/>.</summary>
public sealed record ConsentDecision
{
    private ConsentDecision(bool isApproved, TimeSpan? askAgainAfter)
    {
        IsApproved = isApproved;
        AskAgainAfter = askAgainAfter;
    }

    /// <summary>The run may start. The approval covers its further attempts, until the scheduler stops.</summary>
    public static ConsentDecision Approved { get; } = new(true, null);

    /// <summary>Whether the run may start.</summary>
    public bool IsApproved { get; }

    /// <summary>When the same run is proposed again; null: it is given up, and the next change or rescan proposes a new one.</summary>
    public TimeSpan? AskAgainAfter { get; }

    /// <summary>The run may not start.</summary>
    public static ConsentDecision Declined(TimeSpan? askAgainAfter = null)
    {
        if (askAgainAfter is { } delay)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(delay, TimeSpan.Zero, nameof(askAgainAfter));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(delay, TimeSpan.FromDays(365), nameof(askAgainAfter));
        }
        return new ConsentDecision(false, askAgainAfter);
    }
}

/// <summary>
/// Host port that approves the runs the scheduler wants to start by itself. A run the host asked for (<see cref="RunTrigger.Manual"/>) is
/// not proposed. An open question takes no place of a run.
/// </summary>
public interface IRunConsent
{
    /// <summary>Answers a proposal; may wait for the user. An exception counts as declined, and the run is proposed again later.</summary>
    ValueTask<ConsentDecision> RequestAsync(RunProposal proposal, CancellationToken cancellationToken = default);
}

/// <summary>Ready-made answers.</summary>
public static class RunConsent
{
    /// <summary>Approves every run.</summary>
    public static IRunConsent Approve { get; } = new Fixed(ConsentDecision.Approved);

    /// <summary>Declines every run: only runs the host asks for start.</summary>
    public static IRunConsent Refuse { get; } = new Fixed(ConsentDecision.Declined());

    private sealed class Fixed(ConsentDecision decision) : IRunConsent
    {
        public ValueTask<ConsentDecision> RequestAsync(RunProposal proposal, CancellationToken cancellationToken = default) => new(decision);
    }
}
