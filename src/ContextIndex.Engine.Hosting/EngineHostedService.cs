// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using Microsoft.Extensions.Hosting;

namespace ContextIndex.Engine.Hosting;

/// <summary>
/// Ties the <see cref="EngineHost"/> to the generic host. The engine is open before the first <c>StartAsync</c> of any service and closes
/// after the last <c>StopAsync</c>, whatever the order of registration.
/// </summary>
internal sealed class EngineHostedService(EngineHost host) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken) => host.OpenAsync(cancellationToken);

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken)
    {
        host.Run();
        return Task.CompletedTask;
    }

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => host.StopRunsAsync(cancellationToken);

    public Task StoppedAsync(CancellationToken cancellationToken) => host.CloseAsync(cancellationToken);
}

/// <summary>
/// Closes the engine when the container is disposed without a regular stop. It is created after the engine, so the container disposes it
/// first: <see cref="IndexEngine.DisposeAsync"/> alone waits without a limit, and the scheduler would take it for failing runs.
/// </summary>
internal sealed class EngineHostCloser(EngineHost host, IndexEngine engine) : IAsyncDisposable
{
    public IndexEngine Engine => engine;

    public async ValueTask DisposeAsync()
    {
        await host.StopRunsAsync(CancellationToken.None).ConfigureAwait(false);
        await host.CloseAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
