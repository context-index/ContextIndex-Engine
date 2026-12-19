// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>Calls host code with a time limit. Host code that ignores its token is left behind; its result is never used.</summary>
internal static class PortCall
{
    public static async Task<T> RunAsync<T>(
        Func<CancellationToken, ValueTask<T>> work, TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<T>? task = null;
        try
        {
            task = work(stop.Token).AsTask();
            return await task.WaitAsync(timeout, time, cancellationToken);
        }
        finally
        {
            if (task is { IsCompleted: false })
            {
                _ = AbandonAsync(task, stop);
            }
            else
            {
                stop.Dispose();
            }
        }
    }

    private static async Task AbandonAsync(Task task, CancellationTokenSource stop)
    {
        try
        {
            await stop.CancelAsync();
            await task;
        }
        catch (Exception)
        {
            // Nobody waits for the result any more.
        }
        finally
        {
            stop.Dispose();
        }
    }
}
