// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Indexing;

/// <summary>What to do with a document after its text was extracted.</summary>
public enum ContentDecision
{
    /// <summary>Same content, same analyzer, same change token: nothing to write.</summary>
    Unchanged,

    /// <summary>Same content and analyzer, other change token: update only the token, no re-chunking, no embeddings.</summary>
    UpdateRevision,

    /// <summary>New document, other content or other analyzer: write the document and its chunks.</summary>
    Reindex,
}

/// <summary>
/// The skip rules for unchanged documents. Per document:
/// <list type="number">
/// <item>change token present and equal to the stored token, same analyzer fingerprint: skip without reading or extracting;</item>
/// <item>otherwise read and extract, compute the content hash; equal to the stored hash (same analyzer): update only the token;</item>
/// <item>otherwise re-index.</item>
/// </list>
/// A connector without tokens (null) gets step 2 only; <c>IgnoreChangeTokens</c> forces step 2 for every document (repair runs).
/// Tokens are compared ordinal.
/// </summary>
public static class DocumentChangeDetector
{
    /// <summary>Step 1: true when the document can be skipped without reading or extracting it.</summary>
    public static bool CanSkipWithoutReading(
        DocumentState? stored, string? incomingChangeToken, string? analyzerFingerprint, bool ignoreChangeTokens = false) =>
        !ignoreChangeTokens
        && stored is not null
        && incomingChangeToken is not null
        && stored.ChangeToken is not null
        && string.Equals(stored.ChangeToken, incomingChangeToken, StringComparison.Ordinal)
        && string.Equals(stored.AnalyzerFingerprint, analyzerFingerprint, StringComparison.Ordinal);

    /// <summary>Steps 2 and 3: the decision after extraction, from the new content hash.</summary>
    public static ContentDecision DecideAfterExtraction(
        DocumentState? stored, string? incomingChangeToken, string contentHash, string? analyzerFingerprint)
    {
        ArgumentException.ThrowIfNullOrEmpty(contentHash);
        if (stored is null
            || !string.Equals(stored.ContentHash, contentHash, StringComparison.Ordinal)
            || !string.Equals(stored.AnalyzerFingerprint, analyzerFingerprint, StringComparison.Ordinal))
        {
            return ContentDecision.Reindex;
        }
        return string.Equals(stored.ChangeToken, incomingChangeToken, StringComparison.Ordinal)
            ? ContentDecision.Unchanged
            : ContentDecision.UpdateRevision;
    }
}
