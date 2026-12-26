// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Storage;

/// <summary>
/// What <see cref="ValueProtectingIndexStore"/> protects besides the texts. Everything is off by default: the store then keeps exactly what
/// it kept before these options existed. The first writable open records the choice in the store, and an open with another choice fails
/// with <see cref="EngineMessageCodes.StoreProtectionMismatch"/>. To change it, export the collections into a new store or index them again.
/// </summary>
public sealed record ValueProtectionOptions
{
    /// <summary>The default options: only the texts, hashes and names are protected.</summary>
    public static ValueProtectionOptions Default { get; } = new();

    /// <summary>
    /// Encrypts the vectors. The inner store keeps opaque numbers and cannot rank them, so <see cref="StoreFeature.VectorSearch"/> is
    /// <see cref="CapabilityLevel.NotSupported"/> and the engine ranks the decrypted vectors in memory.
    /// </summary>
    public bool ProtectVectors { get; init; }

    /// <summary>
    /// Encrypts the values of meta (for example the checkpoint of an index run, which has the key of a document). The names of the values stay
    /// plain, and so do the values the engine's own defaults need: <see cref="IndexStoreBase.InstanceIdMetaKey"/> and those that begin with
    /// <see cref="IndexStoreBase.GenerationMetaKeyPrefix"/>.
    /// </summary>
    public bool ProtectMetaValues { get; init; }

    /// <summary>
    /// Encrypts the document keys deterministically: equal keys give equal cipher texts, so the store finds, sweeps and deletes documents
    /// as before. A protected key is longer than <see cref="DocumentKey.MaxLength"/> can be (up to about 4,200 characters).
    /// </summary>
    public bool ProtectDocumentKeys { get; init; }

    /// <summary>
    /// Encrypts titles and the headings of heading paths with a new random nonce per write, so that equal titles or headings give different
    /// cipher texts. The inner store cannot compare them any more: the decorator builds the sections of a document itself, and
    /// <see cref="StoreFeature.Deduplication"/> copies no vector to a passage that has a title or headings, so such a passage is embedded again.
    /// <para>
    /// Equality can still be seen elsewhere: the keyword tokens of a title and of headings, unless the keyword index is in memory
    /// (<see cref="IMemoryKeywordIndexStore"/>), and the names of facts, which the store finds by their value.
    /// </para>
    /// </summary>
    public bool RandomizeTitlesAndHeadings { get; init; }
}
