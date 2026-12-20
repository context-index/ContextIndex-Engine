// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Scheduling;
using ContextIndex.Engine.Storage;
using Microsoft.Extensions.Configuration;

namespace ContextIndex.Engine.Hosting;

/// <summary>
/// Options of <see cref="EngineServiceCollectionExtensions.AddContextIndexEngine"/>. Settings are applied in this order, the last one counts:
/// defaults, <see cref="Configuration"/>, ports registered in the container, <see cref="ConfigureEngine"/> and
/// <see cref="ConfigureScheduler"/>.
/// </summary>
public sealed class EngineHostingOptions
{
    /// <summary>Default of <see cref="StopTimeout"/>: 20 seconds, below the 30 seconds a generic host allows for its whole shutdown.</summary>
    public static readonly TimeSpan DefaultStopTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The configuration section with the numbers and times of the engine (the settings are listed in docs/PACKAGES.md). It is read once,
    /// when the host starts; an unknown or invalid setting fails the start. Null: the defaults.
    /// </summary>
    public IConfiguration? Configuration { get; set; }

    /// <summary>How the registered <see cref="IndexStoreBase"/> is opened. The stores of a store set have their own modes.</summary>
    public StoreOpenMode StoreMode { get; set; } = StoreOpenMode.ReadWrite;

    /// <summary>Whether the host runs a <see cref="RunScheduler"/>. False: the host calls <see cref="IndexEngine.SyncAsync"/> itself.</summary>
    public bool UseScheduler { get; set; } = true;

    /// <summary>
    /// How long stopping the runs and closing the engine may take together, at most a day. Work that has not ended by then is left
    /// behind, so the process can end. Null: the setting <c>StopTimeout</c>, else <see cref="DefaultStopTimeout"/>.
    /// </summary>
    public TimeSpan? StopTimeout { get; set; }

    /// <summary>
    /// Changes the engine options. The embedding model is not one of them: register an <see cref="Embeddings.IEmbeddingProvider"/>. It
    /// replaces <see cref="Searching.HybridSearchOptions.EmbedderFor"/>.
    /// </summary>
    public Func<IServiceProvider, EngineOptions, EngineOptions>? ConfigureEngine { get; set; }

    /// <summary>Changes the scheduler options, for example to set <see cref="SchedulerOptions.Consent"/>.</summary>
    public Func<IServiceProvider, SchedulerOptions, SchedulerOptions>? ConfigureScheduler { get; set; }

    /// <summary>
    /// Called once when the engine is open and before the scheduler runs: set the collections here, and their schedules on the
    /// <see cref="RunScheduler"/> of the container. An exception fails the start of the host.
    /// </summary>
    public Func<IServiceProvider, IndexEngine, CancellationToken, ValueTask>? OnOpened { get; set; }
}
