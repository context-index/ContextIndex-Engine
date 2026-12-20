// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Globalization;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling;
using Microsoft.Extensions.Configuration;

namespace ContextIndex.Engine.Hosting;

/// <summary>
/// Reads the settings of the engine from a configuration section. Strict, so a typing error does not silently leave a default in place.
/// The messages name the setting, never the configured value.
/// </summary>
internal sealed class EngineSettings
{
    private static readonly TimeSpan LongestTime = TimeSpan.FromDays(365);

    private readonly IConfiguration? _section;
    private readonly string _name;

    private EngineSettings(IConfiguration? section, string name, params string[] known)
    {
        _section = section;
        _name = name;
        var isValue = name.Length > 0 && section is IConfigurationSection { Value.Length: > 0 };
        if (isValue || (section?.GetChildren().Any(child => !known.Contains(child.Key, StringComparer.OrdinalIgnoreCase)) ?? false))
        {
            throw new InvalidOperationException(
                $"The engine settings{(name.Length > 0 ? " in " + name : "")} contain an unknown entry. Known: {string.Join(", ", known)}.");
        }
    }

    public static TimeSpan? ReadStopTimeout(IConfiguration? configuration)
    {
        var settings = Root(configuration);
        return settings.Text("StopTimeout") is null ? null : settings.Time("StopTimeout", TimeSpan.Zero);
    }

    public static EngineOptions ReadEngine(IConfiguration? configuration)
    {
        var settings = Root(configuration).Section("Indexing", "BatchSize", "MaxBufferedBytes", "JournalWriteTimeout");
        var defaults = new IndexPipelineOptions();
        return new EngineOptions
        {
            Indexing = defaults with
            {
                BatchSize = settings.Number("BatchSize", defaults.BatchSize),
                MaxBufferedBytes = settings.Number("MaxBufferedBytes", defaults.MaxBufferedBytes),
                Runner = new IndexRunnerOptions { JournalWriteTimeout = settings.Time("JournalWriteTimeout", defaults.Runner.JournalWriteTimeout) },
            },
        };
    }

    public static SchedulerOptions ReadScheduler(IConfiguration? configuration)
    {
        var settings = Root(configuration).Section(
            "Scheduler", "MaxConcurrentRuns", "Lanes", "AgingInterval", "ChangeQuietPeriod", "ChangeMaxDelay", "UnwatchedRescanInterval",
            "FailureRetry", "BusyRetry", "WatchRetry", "StopRunsOnCondition");
        var defaults = new SchedulerOptions();
        return defaults with
        {
            MaxConcurrentRuns = settings.Number("MaxConcurrentRuns", defaults.MaxConcurrentRuns),
            Lanes = settings.Lanes(),
            AgingInterval = settings.Time("AgingInterval", defaults.AgingInterval),
            ChangeQuietPeriod = settings.Time("ChangeQuietPeriod", defaults.ChangeQuietPeriod),
            ChangeMaxDelay = settings.Time("ChangeMaxDelay", defaults.ChangeMaxDelay),
            UnwatchedRescanInterval = settings.Time("UnwatchedRescanInterval", defaults.UnwatchedRescanInterval),
            FailureRetry = settings.Delays("FailureRetry", defaults.FailureRetry),
            BusyRetry = settings.Delays("BusyRetry", defaults.BusyRetry),
            WatchRetry = settings.Delays("WatchRetry", defaults.WatchRetry),
            StopRunsOnCondition = settings.Flag("StopRunsOnCondition", defaults.StopRunsOnCondition),
        };
    }

    private static EngineSettings Root(IConfiguration? configuration) => new(configuration, "", "StopTimeout", "Indexing", "Scheduler");

    private EngineSettings Section(string key, params string[] known) => new(_section?.GetSection(key), NameOf(key), known);

    private string NameOf(string key) => _name.Length > 0 ? $"{_name}:{key}" : key;

    private InvalidOperationException Invalid(string key, string expected) => new($"The engine setting {NameOf(key)} must be {expected}.");

    private string? Text(string key)
    {
        var entry = _section?.GetSection(key);
        return entry is null || !entry.GetChildren().Any() ? entry?.Value : throw Invalid(key, "a single value");
    }

    private int Number(string key, int defaultValue) => Text(key) is { } text ? ParseNumber(key, text) : defaultValue;

    private int ParseNumber(string key, string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : throw Invalid(key, "a whole number above 0");

    private bool Flag(string key, bool defaultValue)
    {
        if (Text(key) is not { } text)
        {
            return defaultValue;
        }
        return bool.TryParse(text, out var value) ? value : throw Invalid(key, "true or false");
    }

    private TimeSpan Time(string key, TimeSpan defaultValue)
    {
        if (Text(key) is not { } text)
        {
            return defaultValue;
        }
        // .NET reads a number without a colon as days: "30" must not become a month.
        return text.Contains(':', StringComparison.Ordinal)
            && TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out var value)
            && value >= TimeSpan.Zero && value <= LongestTime
                ? value
                : throw Invalid(key, "a time as hours:minutes:seconds, for example 00:00:30");
    }

    private RetryDelays Delays(string key, RetryDelays defaults)
    {
        var settings = Section(key, "Initial", "Maximum");
        return new RetryDelays(settings.Time("Initial", defaults.Initial), settings.Time("Maximum", defaults.Maximum));
    }

    /// <summary>The names are free, so a message does not repeat them.</summary>
    private Dictionary<string, int> Lanes()
    {
        var lanes = _section?.GetSection("Lanes");
        if (lanes?.Value is { Length: > 0 })
        {
            throw Invalid("Lanes", "a list of lane names with their limits");
        }
        return (lanes?.GetChildren() ?? []).ToDictionary(lane => lane.Key, lane => ParseNumber("Lanes", lane.Value), StringComparer.Ordinal);
    }
}
