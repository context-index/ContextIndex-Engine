// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Storage;

/// <summary>How a store provides an optional feature.</summary>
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
    /// <summary>Writing a document whose passages are produced while it is written.</summary>
    StreamedWrite,

    /// <summary>Loading all vectors of a model quickly.</summary>
    BulkVectorLoad,

    /// <summary>Ranking vectors inside the store.</summary>
    VectorSearch,

    /// <summary>Building or optimising a native vector index.</summary>
    VectorIndexMaintenance,

    /// <summary>Removing vectors of models that are no longer used.</summary>
    PruneEmbeddings,

    /// <summary>Copying the vector of a passage with the same text.</summary>
    Deduplication,

    /// <summary>The counter that tells whether a collection changed.</summary>
    Generation,

    /// <summary>Removing documents that are gone from a source.</summary>
    Sweep,

    /// <summary>Counts and size of a collection.</summary>
    Statistics,

    /// <summary>Several reads of one state of the store.</summary>
    ReadSnapshot,

    /// <summary>Export and import in the neutral transfer format.</summary>
    Transfer,

    /// <summary>The graph of a collection.</summary>
    Graph,

    /// <summary>Reading the float32 vectors of given chunk ids (the in-memory ranker re-ranks its best candidates with them).</summary>
    VectorRead,

    /// <summary>The random id of the store's content (<see cref="StoreInfo.InstanceId"/>).</summary>
    InstanceId,

    /// <summary>What documents state (<see cref="Facts.DocumentFact"/>), stored and queried with them.</summary>
    Facts,

    /// <summary>Only the documents whose key begins with a text (<see cref="SearchFilter.KeyPrefix"/>).</summary>
    KeyPrefixSearch,

    /// <summary>Listing the collections the store holds content of.</summary>
    CollectionList,

    /// <summary>Removing the vectors of one model from one collection.</summary>
    CollectionEmbeddingPrune,
}

/// <summary>
/// What a store does natively, what is emulated and what is unavailable. Hosts read it to tell the user what is unavailable; the
/// engine branches on it before calling an optional member.
/// </summary>
public sealed record StoreCapabilities
{
    /// <summary>The levels of the engine-shipped defaults of <see cref="IndexStoreBase"/>.</summary>
    public static StoreCapabilities Defaults { get; } = new();

    /// <summary>
    /// Every feature <see cref="CapabilityLevel.Native"/> (the stores of the engine). It grows with every new feature: a store of your own names
    /// its features one by one, or it claims what it does not have.
    /// </summary>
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
        Facts = CapabilityLevel.Native,
        KeyPrefixSearch = CapabilityLevel.Native,
        CollectionList = CapabilityLevel.Native,
        CollectionEmbeddingPrune = CapabilityLevel.Native,
    };

    /// <summary>Writing a document whose chunks are produced while it is written (<see cref="StoreFeature.StreamedWrite"/>).</summary>
    public CapabilityLevel StreamedWrite { get; init; } = CapabilityLevel.Emulated;

    /// <summary>Loading all vectors of a model quickly.</summary>
    public CapabilityLevel BulkVectorLoad { get; init; } = CapabilityLevel.Emulated;

    /// <summary>NotSupported by default: the engine ranks vectors in memory.</summary>
    public CapabilityLevel VectorSearch { get; init; } = CapabilityLevel.NotSupported;

    /// <summary>Building or optimising a native vector index.</summary>
    public CapabilityLevel VectorIndexMaintenance { get; init; } = CapabilityLevel.NoOp;

    /// <summary>Removing vectors of models that are no longer used.</summary>
    public CapabilityLevel PruneEmbeddings { get; init; } = CapabilityLevel.NoOp;

    /// <summary>Copying the vector of a passage with the same text.</summary>
    public CapabilityLevel Deduplication { get; init; } = CapabilityLevel.NotSupported;

    /// <summary>The counter that tells whether a collection changed.</summary>
    public CapabilityLevel Generation { get; init; } = CapabilityLevel.Emulated;

    /// <summary>Removing documents that are gone from a source.</summary>
    public CapabilityLevel Sweep { get; init; } = CapabilityLevel.Emulated;

    /// <summary>Counts and size of a collection.</summary>
    public CapabilityLevel Statistics { get; init; } = CapabilityLevel.Emulated;

    /// <summary>Several reads of one state of the store.</summary>
    public CapabilityLevel ReadSnapshot { get; init; } = CapabilityLevel.Emulated;

    /// <summary>Export and import in the neutral transfer format.</summary>
    public CapabilityLevel Transfer { get; init; } = CapabilityLevel.NotSupported;

    /// <summary>The graph of a collection.</summary>
    public CapabilityLevel Graph { get; init; } = CapabilityLevel.NotSupported;

    /// <summary>Emulated by default: one paged read per chunk id.</summary>
    public CapabilityLevel VectorRead { get; init; } = CapabilityLevel.Emulated;

    /// <summary>Emulated by default: a value in meta.</summary>
    public CapabilityLevel InstanceId { get; init; } = CapabilityLevel.Emulated;

    /// <summary>NotSupported by default: without an index of their keys, every query would read all documents.</summary>
    public CapabilityLevel Facts { get; init; } = CapabilityLevel.NotSupported;

    /// <summary>Emulated by default: the ids are found by reading every document of the collection.</summary>
    public CapabilityLevel KeyPrefixSearch { get; init; } = CapabilityLevel.Emulated;

    /// <summary>NotSupported by default: the required members cannot tell which collections a store holds.</summary>
    public CapabilityLevel CollectionList { get; init; } = CapabilityLevel.NotSupported;

    /// <summary>NotSupported by default: the required members cannot remove a vector without its passage.</summary>
    public CapabilityLevel CollectionEmbeddingPrune { get; init; } = CapabilityLevel.NotSupported;

    /// <summary>The level of a feature.</summary>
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
        StoreFeature.Facts => Facts,
        StoreFeature.KeyPrefixSearch => KeyPrefixSearch,
        StoreFeature.CollectionList => CollectionList,
        StoreFeature.CollectionEmbeddingPrune => CollectionEmbeddingPrune,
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
    /// <summary>The feature the member belongs to.</summary>
    public StoreFeature Feature { get; } = feature;
}
