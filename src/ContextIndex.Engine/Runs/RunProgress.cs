// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Runs;

/// <summary>
/// Keeps the monitor of a run open while the engine embeds after it: for the journal the run has ended, for somebody who watches it has not. Disposing
/// it ends the run in the monitor, whatever happened in between.
/// </summary>
internal sealed class EmbeddingAfterRun : IDisposable
{
    /// <summary>Null when nobody watches, or the run did not start.</summary>
    public IndexRunReporter? Progress { get; private set; }

    /// <summary>How the run ended in the journal; the embedding does not change it.</summary>
    public RunProgressState State { get; set; } = RunProgressState.Failed;

    public void Begin(IndexRunReporter? progress)
    {
        Progress = progress;
        progress?.Expect(EngineStage.Embed);
    }

    public void Dispose() => Progress?.End(State);
}

/// <summary>Shows in the progress of a run that its budget makes it wait.</summary>
internal static class ResourceBudgetProgress
{
    /// <summary>
    /// As <see cref="IResourceBudget.WaitAsync"/>. A wait that is over at once is given back as it is, so that a run without a pause pays nothing.
    /// </summary>
    public static ValueTask WaitAsync(this IResourceBudget budget, WorkKind kind, IndexRunReporter? progress, CancellationToken cancellationToken)
    {
        var wait = budget.WaitAsync(kind, cancellationToken);
        return progress is null || wait.IsCompleted ? wait : ShowAsync(wait, progress);
    }

    private static async ValueTask ShowAsync(ValueTask wait, IndexRunReporter progress)
    {
        progress.SetPaused(true);
        try
        {
            await wait;
        }
        finally
        {
            progress.SetPaused(false);
        }
    }
}
