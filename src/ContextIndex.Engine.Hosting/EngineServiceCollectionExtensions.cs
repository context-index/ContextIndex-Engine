// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling;
using ContextIndex.Engine.Scheduling.Watching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ContextIndex.Engine.Hosting;

/// <summary>Registration of the engine in a service container.</summary>
public static class EngineServiceCollectionExtensions
{
    /// <summary>
    /// Registers one engine that opens and closes with the generic host. Register its store as a singleton too, before or after this call:
    /// <see cref="Storage.IndexStoreBase"/> or <see cref="Stores.StoreSet"/>.
    /// <list type="bullet">
    /// <item>Available as singletons: <see cref="EngineHost"/>, <see cref="IndexEngine"/> and <see cref="RunScheduler"/> (both from the
    /// start of the host on), <see cref="EngineOptions"/>, <see cref="SchedulerOptions"/>, <see cref="IRunJournal"/>.</item>
    /// <item>Used when they are registered as singletons: <see cref="IRunJournal"/>, <see cref="IWriteLease"/>,
    /// <see cref="IEngineEventSink"/>, <see cref="IRunExecutor"/>, <see cref="IScheduleStore"/>, <see cref="IRunConsent"/>, every
    /// <see cref="IRunCondition"/>, <see cref="IChangeWatcher"/> and <see cref="TimeProvider"/>.</item>
    /// <item>An <see cref="Embeddings.IEmbeddingProvider"/> registered as a singleton turns on search by meaning
    /// (<see cref="EngineBuilder.UseEmbeddings"/>). Without one the engine searches by words only.</item>
    /// </list>
    /// The container disposes what it creates: dispose the host, or the provider with <c>await using</c>, because stores close
    /// asynchronously.
    /// </summary>
    public static IServiceCollection AddContextIndexEngine(this IServiceCollection services, Action<EngineHostingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(service => service.ServiceType == typeof(EngineHost)))
        {
            throw new InvalidOperationException("The engine is already registered. For several stores use one engine with a StoreSet.");
        }
        var options = new EngineHostingOptions();
        configure?.Invoke(options);

        services.TryAddSingleton<IRunJournal, InMemoryRunJournal>();
        services.AddSingleton(provider => CreateEngineOptions(provider, options));
        services.AddSingleton(provider => new EngineHost(provider, options));
        services.AddSingleton(provider => provider.GetRequiredService<EngineHost>().Engine);
        services.AddSingleton(provider =>
            new EngineHostCloser(provider.GetRequiredService<EngineHost>(), provider.GetRequiredService<IndexEngine>()));
        if (options.UseScheduler)
        {
            services.AddSingleton(provider => CreateSchedulerOptions(provider, options));
            services.TryAddSingleton<IRunExecutor>(provider => new EngineRunExecutor(provider.GetRequiredService<IndexEngine>()));
            services.AddSingleton(provider =>
                new RunScheduler(provider.GetRequiredService<IRunExecutor>(), provider.GetRequiredService<SchedulerOptions>()));
        }
        services.AddHostedService<EngineHostedService>();
        return services;
    }

    private static EngineOptions CreateEngineOptions(IServiceProvider provider, EngineHostingOptions hosting)
    {
        var options = EngineSettings.ReadEngine(hosting.Configuration);
        var events = provider.GetService<IEngineEventSink>();
        var time = provider.GetService<TimeProvider>() ?? TimeProvider.System;
        options = options with
        {
            Indexing = options.Indexing with
            {
                WriteLease = provider.GetService<IWriteLease>() ?? options.Indexing.WriteLease,
                Runner = options.Indexing.Runner with { Events = events, TimeProvider = time },
            },
            Search = options.Search with
            {
                Events = events,
                TimeProvider = time,
                VectorIndex = options.Search.VectorIndex with { Events = events, TimeProvider = time },
            },
        };
        return hosting.ConfigureEngine?.Invoke(provider, options) ?? options;
    }

    private static SchedulerOptions CreateSchedulerOptions(IServiceProvider provider, EngineHostingOptions hosting)
    {
        var options = EngineSettings.ReadScheduler(hosting.Configuration);
        options = options with
        {
            Journal = provider.GetRequiredService<IRunJournal>(),
            IsOwnerAlive = provider.GetRequiredService<EngineOptions>().Indexing.Runner.IsOwnerAlive,
            Consent = provider.GetService<IRunConsent>() ?? options.Consent,
            Conditions = [.. provider.GetServices<IRunCondition>()],
            Store = provider.GetService<IScheduleStore>() ?? options.Store,
            Watcher = provider.GetService<IChangeWatcher>() ?? options.Watcher,
            Events = provider.GetService<IEngineEventSink>(),
            TimeProvider = provider.GetService<TimeProvider>() ?? options.TimeProvider,
        };
        return hosting.ConfigureScheduler?.Invoke(provider, options) ?? options;
    }
}
