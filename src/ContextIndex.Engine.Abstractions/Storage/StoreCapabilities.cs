// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Storage;

/// <summary>How a store provides an optional feature (design 3.3).</summary>
public enum CapabilityLevel
{
    /// <summary>The feature is not available: its members throw <see cref="StoreFeatureNotSupportedException"/>.</summary>
    NotSupported = 0,

    /// <summary>The call succeeds and changes nothing.</summary>
    NoOp = 1,

    /// <summary>The engine-shipped default implements the feature through the required members.</summary>
    Emulated = 2,

    /// <summary>The store implements the feature itself.</summary>
    Native = 3,
}

/// <summary>The optional features of <see cref="IndexStoreBase"/>.</summary>
public enum StoreFeature
{
    StreamedWrite,
    BulkVectorLoad,
    VectorSearch,
    VectorIndexMaintenance,
    PruneEmbeddings,
    Deduplication,
    Generation,
    Sweep,
    Statistics,
    ReadSnapshot,
    Transfer,
    Graph,

    /// <summary>Reading the float32 vectors of given chunk ids (the in-memory ranker re-ranks its best candidates with them).</summary>
    VectorRead,

    /// <summary>The random id of the store's content (<see cref="StoreInfo.InstanceId"/>).</summary>
    InstanceId,
}

/// <summary>
/// What a store does natively, what is emulated and what is unavailable. Hosts read it to tell the user what is unavailable; the
/// engine branches on it before calling an optional member.
/// </summary>
public sealed record StoreCapabilities
{
    /// <summary>The levels of the engine-shipped defaults of <see cref="IndexStoreBase"/>.</summary>
    public static StoreCapabilities Defaults { get; } = new();

    /// <summary>Every feature <see cref="CapabilityLevel.Native"/> (the reference SQLite store).</summary>
    public static StoreCapabilities AllNative { get; } = new()
    {
        StreamedWrite = CapabilityLevel.Native,
        BulkVectorLoad = CapabilityLevel.Native,
        VectorSearch = CapabilityLevel.Native,
        VectorIndexMaintenance = CapabilityLevel.Native,
        PruneEmbeddings = CapabilityLevel.Native,
        Deduplication = CapabilityLevel.Native,
        Generation = CapabilityLevel.Native,
        Sweep = CapabilityLevel.Native,
        Statistics = CapabilityLevel.Native,
        ReadSnapshot = CapabilityLevel.Native,
        Transfer = CapabilityLevel.Native,
        Graph = CapabilityLevel.Native,
        VectorRead = CapabilityLevel.Native,
        InstanceId = CapabilityLevel.Native,
    };

    public CapabilityLevel StreamedWrite { get; init; } = CapabilityLevel.Emulated;

    public CapabilityLevel BulkVectorLoad { get; init; } = CapabilityLevel.Emulated;

    /// <summary>NotSupported by default: the engine ranks vectors in memory (design 3.4).</summary>
    public CapabilityLevel VectorSearch { get; init; } = CapabilityLevel.NotSupported;

    public CapabilityLevel VectorIndexMaintenance { get; init; } = CapabilityLevel.NoOp;

    public CapabilityLevel PruneEmbeddings { get; init; } = CapabilityLevel.NoOp;

    public CapabilityLevel Deduplication { get; init; } = CapabilityLevel.NotSupported;

    public CapabilityLevel Generation { get; init; } = CapabilityLevel.Emulated;

    public CapabilityLevel Sweep { get; init; } = CapabilityLevel.Emulated;

    public CapabilityLevel Statistics { get; init; } = CapabilityLevel.Emulated;

    public CapabilityLevel ReadSnapshot { get; init; } = CapabilityLevel.Emulated;

    public CapabilityLevel Transfer { get; init; } = CapabilityLevel.NotSupported;

    public CapabilityLevel Graph { get; init; } = CapabilityLevel.NotSupported;

    /// <summary>Emulated by default: one paged read per chunk id.</summary>
    public CapabilityLevel VectorRead { get; init; } = CapabilityLevel.Emulated;

    /// <summary>Emulated by default: a value in meta.</summary>
    public CapabilityLevel InstanceId { get; init; } = CapabilityLevel.Emulated;

    public CapabilityLevel Get(StoreFeature feature) => feature switch
    {
        StoreFeature.StreamedWrite => StreamedWrite,
        StoreFeature.BulkVectorLoad => BulkVectorLoad,
        StoreFeature.VectorSearch => VectorSearch,
        StoreFeature.VectorIndexMaintenance => VectorIndexMaintenance,
        StoreFeature.PruneEmbeddings => PruneEmbeddings,
        StoreFeature.Deduplication => Deduplication,
        StoreFeature.Generation => Generation,
        StoreFeature.Sweep => Sweep,
        StoreFeature.Statistics => Statistics,
        StoreFeature.ReadSnapshot => ReadSnapshot,
        StoreFeature.Transfer => Transfer,
        StoreFeature.Graph => Graph,
        StoreFeature.VectorRead => VectorRead,
        StoreFeature.InstanceId => InstanceId,
        _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, null),
    };

    /// <summary>True when the member of <paramref name="feature"/> may be called (Native, Emulated or NoOp).</summary>
    public bool IsCallable(StoreFeature feature) => Get(feature) != CapabilityLevel.NotSupported;
}

/// <summary>
/// Marks an optional (virtual) <c>…Core</c> member of <see cref="IndexStoreBase"/> with its feature. The capability consistency
/// check uses it: a store that overrides the member may not declare the feature NotSupported, and a store that declares it Native
/// must override every member of the feature.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class StoreFeatureMemberAttribute(StoreFeature feature) : Attribute
{
    public StoreFeature Feature { get; } = feature;
}
