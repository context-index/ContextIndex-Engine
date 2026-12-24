// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Storage;

/// <summary>
/// A store that can keep its keyword index in memory only and builds it from the texts it reads. <see cref="ValueProtectingIndexStore"/> finds
/// it below itself, gives it a reader that decrypts the texts, and then writes no keyword tokens. A store of your own implements it to offer
/// the same.
/// </summary>
public interface IMemoryKeywordIndexStore
{
    /// <summary>Whether this store keeps its keyword index in memory only. It does not change after the store was created.</summary>
    bool KeepsKeywordIndexInMemory { get; }

    /// <summary>
    /// Sets how the words of a passage are read from its stored values. It is called before the store is opened. The store then does not build
    /// the index when it opens, but when <see cref="LoadKeywordIndexAsync"/> is called.
    /// </summary>
    /// <param name="readText">
    /// Gets the stored text and the stored keyword text (or null) of a passage and returns the text to index. It may be called on any thread.
    /// </param>
    void UseKeywordTextReader(Func<string, string?, string> readText);

    /// <summary>Builds the index from the passages of the open store. An exception of the reader ends the call.</summary>
    /// <param name="cancellationToken">Cancels the build.</param>
    ValueTask LoadKeywordIndexAsync(CancellationToken cancellationToken);
}
