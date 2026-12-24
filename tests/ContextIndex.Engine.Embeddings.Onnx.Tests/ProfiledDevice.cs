// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// A device on the processor whose sessions write the profile of ONNX Runtime: when each inference started and ended. A profile is complete
/// only when its session was freed, so it also shows that.
/// </summary>
internal sealed class ProfiledDevice(string folder, bool concurrent, bool batches = true) : IExecutionProviderModule
{
    private int _sessions;

    public string DeviceId => concurrent ? "profiled:many" : "profiled:one";

    public bool UsesBatches => batches;

    public bool AllowsConcurrentRuns => concurrent;

    /// <summary>The sessions that were asked for.</summary>
    public int Sessions => Volatile.Read(ref _sessions);

    public void Configure(SessionOptions options) => WriteProfile(options, folder, Interlocked.Increment(ref _sessions));

    public static void WriteProfile(SessionOptions options, string folder, int session)
    {
        options.ProfileOutputPathPrefix = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"profile-{session}-"));
        options.EnableProfiling = true;
    }

    /// <summary>The inferences of each session that was freed, in microseconds.</summary>
    public List<List<(long Start, long End)>> FreedSessions() => FreedSessions(folder);

    public static List<List<(long Start, long End)>> FreedSessions(string folder)
    {
        var sessions = new List<List<(long, long)>>();
        foreach (var file in Directory.GetFiles(folder, "profile-*.json"))
        {
            try
            {
                using var profile = JsonDocument.Parse(File.ReadAllBytes(file));
                sessions.Add([.. profile.RootElement.EnumerateArray()
                    .Where(entry => entry.GetProperty("name").GetString() == "model_run")
                    .Select(entry => (Start: entry.GetProperty("ts").GetInt64(), Duration: entry.GetProperty("dur").GetInt64()))
                    .OrderBy(run => run.Start)
                    .Select(run => (run.Start, run.Start + run.Duration))]);
            }
            catch (Exception exception) when (exception is JsonException or IOException)
            {
                // Still open: the end of the file is written when the session is freed.
            }
        }
        return sessions;
    }

    /// <summary>Whether an inference started before an earlier one of the same session had ended.</summary>
    public static bool Overlaps(IReadOnlyList<(long Start, long End)> runs)
    {
        var end = long.MinValue;
        foreach (var run in runs)
        {
            if (run.Start < end)
            {
                return true;
            }
            end = Math.Max(end, run.End);
        }
        return false;
    }
}
