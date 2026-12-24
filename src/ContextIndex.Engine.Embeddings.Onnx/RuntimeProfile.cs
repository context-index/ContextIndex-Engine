// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>A profile ONNX Runtime writes: how long each operator ran, and which provider ran it.</summary>
internal static class RuntimeProfile
{
    private const string KernelTime = "_kernel_time";
    private const string ProviderSuffix = "ExecutionProvider";

    /// <summary>The part of the computing time that belongs to a provider, 0 to 1; null when the profile has no operator with a time.</summary>
    /// <param name="profile">The file.</param>
    /// <param name="provider">The name of the provider, also in the short form that ONNX Runtime takes for its own providers.</param>
    public static double? ShareOf(Stream profile, string provider)
    {
        double all = 0, ofProvider = 0;
        using var document = JsonDocument.Parse(profile);
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            if (Text(entry, "cat") != "Node" || Text(entry, "name")?.EndsWith(KernelTime, StringComparison.Ordinal) != true
                || !entry.TryGetProperty("dur", out var duration) || !entry.TryGetProperty("args", out var args) || Text(args, "provider") is not { } name)
            {
                continue;
            }
            var time = duration.GetDouble();
            all += time;
            if (name.Equals(provider, StringComparison.OrdinalIgnoreCase) || name.Equals(provider + ProviderSuffix, StringComparison.OrdinalIgnoreCase))
            {
                ofProvider += time;
            }
        }
        // Every operator can be faster than the clock, a microsecond.
        return all > 0 ? ofProvider / all : null;
    }

    private static string? Text(JsonElement entry, string name) =>
        entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
