// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Events;

/// <summary>
/// The version of everything that shapes stored content (chunker, keyword text, extraction).
/// It is versioned apart from the packages; a change means old indexes are rebuilt from their documents (it is not a schema version, which
/// the store converts in place). The embedded text has its own version
/// (<see cref="Embeddings.EmbeddingText.Format"/>): a change of it needs new vectors, not a rebuild.
/// </summary>
public static class EngineFormat
{
    /// <summary>The format this version of the engine writes.</summary>
    public const string Current = "contextindex-engine-format-1";
}

/// <summary>How <see cref="EngineStoreOpener"/> opens a store.</summary>
public sealed record EngineStoreOpenOptions
{
    /// <summary>How the store is opened.</summary>
    public StoreOpenMode Mode { get; init; } = StoreOpenMode.ReadWrite;

    /// <summary>Whether the store may create or reset its schema.</summary>
    public StoreUpgradePolicy Policy { get; init; } = StoreUpgradePolicy.AllowUpgrades;

    /// <summary>The format the engine writes; a store with another stored format needs a rebuild.</summary>
    public string EngineFormat { get; init; } = global::ContextIndex.Engine.Events.EngineFormat.Current;
}

/// <summary>What opening a store found. <see cref="RebuildRequired"/> is true when the store's content needs a rebuild.</summary>
/// <param name="Info">What the store reported when it opened.</param>
/// <param name="RebuildRequired">True when the content is of another engine format and has to be rebuilt.</param>
public sealed record EngineStoreOpenResult(StoreInfo Info, bool RebuildRequired);

/// <summary>
/// Opens a store the way the engine does: a converted one raises <see cref="StoreUpgraded"/>, a reset one <see cref="IndexReset"/>; a stored format different
/// from the engine's raises <see cref="RebuildRequired"/> and changes nothing; a store without a format (new or just reset) gets the
/// engine's format when it is writable.
/// </summary>
public static class EngineStoreOpener
{
    /// <summary>Opens <paramref name="store"/> and reports what was found.</summary>
    public static async ValueTask<EngineStoreOpenResult> OpenAsync(
        IndexStoreBase store,
        EngineStoreOpenOptions? options = null,
        IEngineEventSink? events = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        options ??= new EngineStoreOpenOptions();
        ArgumentException.ThrowIfNullOrEmpty(options.EngineFormat, nameof(options));
        var info = await store.OpenAsync(options.Mode, options.Policy, cancellationToken);
        if (info.UpgradedFromSchemaVersion is { } from)
        {
            events?.Publish(new StoreUpgraded(from, info.SchemaVersion) { InstanceId = info.InstanceId });
        }
        if (info.WasReset)
        {
            events?.Publish(new IndexReset(info.SchemaVersion)
            {
                InstanceId = info.InstanceId,
                PreviousInstanceId = info.PreviousInstanceId,
            });
        }
        var stored = info.FormatFingerprint;
        if (stored is null && options.Mode == StoreOpenMode.ReadWrite)
        {
            await store.SetFormatFingerprintAsync(options.EngineFormat, cancellationToken);
            return new EngineStoreOpenResult(info with { FormatFingerprint = options.EngineFormat }, RebuildRequired: false);
        }
        if (string.Equals(stored, options.EngineFormat, StringComparison.Ordinal))
        {
            return new EngineStoreOpenResult(info, RebuildRequired: false);
        }
        events?.Publish(new RebuildRequired(options.EngineFormat, HasStoredFormat: stored is not null) { InstanceId = info.InstanceId });
        return new EngineStoreOpenResult(info, RebuildRequired: true);
    }
}

/// <summary>Publishes <see cref="StoreFeatureUnavailable"/> once per store, sink and feature.</summary>
internal static class StoreFeatureNotices
{
    private static readonly ConditionalWeakTable<IndexStoreBase, ConcurrentDictionary<(IEngineEventSink Sink, StoreFeature Feature), byte>> Reported = [];

    /// <param name="store">The store.</param>
    /// <param name="feature">The feature that is off.</param>
    /// <param name="sink">Receives the event; null: nobody.</param>
    /// <param name="level">What the store offers in fact, when it is less than it declares.</param>
    public static void ReportOnce(IndexStoreBase store, StoreFeature feature, IEngineEventSink? sink, CapabilityLevel? level = null)
    {
        if (sink is null)
        {
            return;
        }
        var reported = Reported.GetValue(store, static _ => new());
        if (reported.TryAdd((sink, feature), 0))
        {
            sink.Publish(new StoreFeatureUnavailable(feature, level ?? store.Capabilities.Get(feature)));
        }
    }
}
