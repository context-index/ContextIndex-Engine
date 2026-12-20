// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling;
using ContextIndex.Engine.Scheduling.Watching;
using ContextIndex.Engine.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ContextIndex.Engine.Hosting.Tests;

/// <summary>Settings, ports from the container, and the dependencies of the package.</summary>
public sealed class RegistrationTests
{
    [Fact]
    public async Task Every_setting_is_read()
    {
        await using var provider = Provider(
            """
            {
              "StopTimeout": "00:00:05",
              "Indexing": { "BatchSize": 10, "MaxBufferedBytes": 2048, "JournalWriteTimeout": "00:00:03" },
              "Scheduler": {
                "MaxConcurrentRuns": 4, "Lanes": { "slow": 1, "fast": 3 }, "AgingInterval": "00:01:00", "ChangeQuietPeriod": "00:00:04",
                "ChangeMaxDelay": "00:02:00", "UnwatchedRescanInterval": "00:03:00",
                "FailureRetry": { "Initial": "00:00:06", "Maximum": "1.00:00:00" }, "BusyRetry": { "Initial": "00:00:07" },
                "WatchRetry": { "Maximum": "00:40:00" }, "StopRunsOnCondition": false
              }
            }
            """);
        var indexing = provider.GetRequiredService<EngineOptions>().Indexing;
        Assert.Equal((10, 2048, TimeSpan.FromSeconds(3)), (indexing.BatchSize, indexing.MaxBufferedBytes, indexing.Runner.JournalWriteTimeout));
        var scheduler = provider.GetRequiredService<SchedulerOptions>();
        var defaults = new SchedulerOptions();
        Assert.Equal((4, false), (scheduler.MaxConcurrentRuns, scheduler.StopRunsOnCondition));
        Assert.Equal(new Dictionary<string, int> { ["slow"] = 1, ["fast"] = 3 }, scheduler.Lanes);
        Assert.Equal(TimeSpan.FromMinutes(1), scheduler.AgingInterval);
        Assert.Equal(TimeSpan.FromSeconds(4), scheduler.ChangeQuietPeriod);
        Assert.Equal(TimeSpan.FromMinutes(2), scheduler.ChangeMaxDelay);
        Assert.Equal(TimeSpan.FromMinutes(3), scheduler.UnwatchedRescanInterval);
        Assert.Equal(new RetryDelays(TimeSpan.FromSeconds(6), TimeSpan.FromDays(1)), scheduler.FailureRetry);
        Assert.Equal(defaults.BusyRetry with { Initial = TimeSpan.FromSeconds(7) }, scheduler.BusyRetry);
        Assert.Equal(defaults.WatchRetry with { Maximum = TimeSpan.FromMinutes(40) }, scheduler.WatchRetry);
        Assert.Equal(TimeSpan.FromSeconds(5), EngineSettings.ReadStopTimeout(Json("""{ "StopTimeout": "00:00:05" }""")));
    }

    [Theory]
    [InlineData("""{ "Indexing": { "BatchSize": "many" } }""", "Indexing:BatchSize")]
    [InlineData("""{ "Indexing": { "BatchSize": 0 } }""", "Indexing:BatchSize")]
    [InlineData("""{ "Indexing": { "BatchSize": "" } }""", "Indexing:BatchSize")]
    [InlineData("""{ "Indexing": { "BatchSize": { "a": 1 } } }""", "Indexing:BatchSize")]
    [InlineData("""{ "Indexing": { "BatchSise": 5 } }""", "in Indexing")]
    [InlineData("""{ "Indexing": 5 }""", "in Indexing")]
    [InlineData("""{ "Indexer": { } , "Other": 1 }""", "unknown entry")]
    [InlineData("""{ "StopTimeout": "30" }""", "StopTimeout")]
    [InlineData("""{ "Indexing": { "JournalWriteTimeout": "30" } }""", "Indexing:JournalWriteTimeout")]
    [InlineData("""{ "StopTimeout": "00:00:00" }""", "StopTimeout")]
    [InlineData("""{ "StopTimeout": "2.00:00:00" }""", "StopTimeout")]
    [InlineData("""{ "Scheduler": { "AgingInterval": "-00:01:00" } }""", "Scheduler:AgingInterval")]
    [InlineData("""{ "Scheduler": { "FailureRetry": { "Initial": "soon" } } }""", "Scheduler:FailureRetry:Initial")]
    [InlineData("""{ "Scheduler": { "FailureRetry": { "First": "00:00:01" } } }""", "in Scheduler:FailureRetry")]
    [InlineData("""{ "Scheduler": { "StopRunsOnCondition": "maybe" } }""", "Scheduler:StopRunsOnCondition")]
    [InlineData("""{ "Scheduler": { "Lanes": { "slow": 0 } } }""", "Scheduler:Lanes")]
    [InlineData("""{ "Scheduler": { "Lanes": 2 } }""", "Scheduler:Lanes")]
    public async Task A_wrong_setting_is_named_and_its_value_is_not(string json, string named)
    {
        await using var provider = Provider(json);
        var message = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<EngineHost>()).Message;
        Assert.Contains(named, message, StringComparison.Ordinal);
        Assert.DoesNotContain("BatchSise", message, StringComparison.Ordinal);
        Assert.DoesNotContain("soon", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_added_after_the_registration_count()
    {
        var configuration = new ConfigurationManager();
        var services = new ServiceCollection();
        services.AddContextIndexEngine(options => options.Configuration = configuration.GetSection("Engine"));
        configuration.AddInMemoryCollection([new("Engine:Indexing:BatchSize", "7")]);
        await using var provider = services.BuildServiceProvider();
        Assert.Equal(7, provider.GetRequiredService<EngineOptions>().Indexing.BatchSize);
    }

    [Fact]
    public async Task The_engine_and_the_scheduler_use_the_ports_of_the_container()
    {
        var events = new RecordingEventSink();
        var clock = new VirtualTimeProvider();
        var lease = new OtherLease();
        var schedules = new InMemoryScheduleStore();
        var watcher = new FileSystemChangeWatcher();
        var conditions = new[] { new RunSwitch("OnBattery"), new RunSwitch("Metered") };
        var services = new ServiceCollection();
        services.AddSingleton<IEngineEventSink>(events).AddSingleton<TimeProvider>(clock).AddSingleton<IWriteLease>(lease)
            .AddSingleton<IScheduleStore>(schedules).AddSingleton<IChangeWatcher>(watcher).AddSingleton(RunConsent.Approve)
            .AddSingleton<IRunCondition>(conditions[0]).AddSingleton<IRunCondition>(conditions[1]);
        services.AddContextIndexEngine(options =>
        {
            options.ConfigureEngine = (_, engine) => engine with
            {
                Indexing = engine.Indexing with { Runner = engine.Indexing.Runner with { IsOwnerAlive = _ => false } },
            };
            options.ConfigureScheduler = (_, scheduler) => scheduler with { MaxConcurrentRuns = 9 };
        });
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var engine = provider.GetRequiredService<EngineOptions>();
        Assert.Same(events, engine.Indexing.Runner.Events);
        Assert.Same(events, engine.Search.Events);
        Assert.Same(events, engine.Search.VectorIndex.Events);
        Assert.Same(clock, engine.Indexing.Runner.TimeProvider);
        Assert.Same(clock, engine.Search.TimeProvider);
        Assert.Same(clock, engine.Search.VectorIndex.TimeProvider);
        Assert.Same(lease, engine.Indexing.WriteLease);
        var scheduler = provider.GetRequiredService<SchedulerOptions>();
        Assert.Same(events, scheduler.Events);
        Assert.Same(clock, scheduler.TimeProvider);
        Assert.Same(schedules, scheduler.Store);
        Assert.Same(watcher, scheduler.Watcher);
        Assert.Same(RunConsent.Approve, scheduler.Consent);
        Assert.Equal(conditions, scheduler.Conditions);
        Assert.Same(provider.GetRequiredService<IRunJournal>(), scheduler.Journal);
        Assert.Same(engine.Indexing.Runner.IsOwnerAlive, scheduler.IsOwnerAlive);
        Assert.Equal(9, scheduler.MaxConcurrentRuns);
    }

    [Fact]
    public async Task By_default_nothing_starts_that_the_host_did_not_ask_for()
    {
        await using var provider = Provider("{}");
        Assert.Same(RunConsent.Refuse, provider.GetRequiredService<SchedulerOptions>().Consent);
    }

    [Fact]
    public void The_package_brings_no_other_package()
    {
        var closure = PackageClosure.Closure("ContextIndex.Engine.Hosting");
        Assert.Empty(closure.Packages);
        Assert.Equal(["ContextIndex.Engine", "ContextIndex.Engine.Abstractions", "ContextIndex.Engine.Scheduling"], closure.Projects);
        Assert.Equal(["Microsoft.NETCore.App"], closure.FrameworkReferences);
    }

    /// <summary>The abstractions are part of .NET, so a package closure does not show who uses them; the assemblies do.</summary>
    [Fact]
    public void Only_the_hosting_package_uses_the_abstractions_of_the_host_and_nothing_but_abstractions()
    {
        Assert.Equal(
            [
                "Microsoft.Extensions.Configuration.Abstractions", "Microsoft.Extensions.DependencyInjection.Abstractions",
                "Microsoft.Extensions.Hosting.Abstractions", "Microsoft.Extensions.Logging.Abstractions",
            ],
            ExtensionsOf(typeof(EngineHost)));
        Assert.Empty(ExtensionsOf(typeof(IRunJournal)));
        Assert.Empty(ExtensionsOf(typeof(IndexEngine)));
        Assert.Empty(ExtensionsOf(typeof(RunScheduler)));
        Assert.Empty(ExtensionsOf(typeof(Store.Sqlite.SqliteIndexStore)));
        Assert.Empty(ExtensionsOf(typeof(InMemoryIndexStore)));

        static string[] ExtensionsOf(Type type) =>
        [
            .. type.Assembly.GetReferencedAssemblies().Select(reference => reference.Name!)
                .Where(name => name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)).Order(StringComparer.Ordinal),
        ];
    }

    private static IConfiguration Json(string json) =>
        new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build();

    private static ServiceProvider Provider(string json)
    {
        var services = new ServiceCollection();
        services.AddContextIndexEngine(options => options.Configuration = Json(json));
        return services.BuildServiceProvider();
    }

    private sealed class OtherLease : IWriteLease
    {
        public ValueTask<WriteLeaseResult> TryAcquireAsync(
            string storeId, string collectionId, CancellationToken cancellationToken = default) =>
            InProcessWriteLease.Instance.TryAcquireAsync(storeId, collectionId, cancellationToken);
    }
}
