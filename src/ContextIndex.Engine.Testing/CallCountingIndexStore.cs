// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ContextIndex.Engine;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// A decorator that counts the calls of a few <c>…Core</c> members before forwarding them (a fake for decorator tests and an example
/// of <see cref="DelegatingIndexStore"/>).
/// </summary>
public sealed class CallCountingIndexStore(IndexStoreBase inner, bool leaveInnerOpen = false) : DelegatingIndexStore(inner, leaveInnerOpen)
{
    private readonly ConcurrentDictionary<string, int> _calls = new(StringComparer.Ordinal);

    /// <summary>How often the named <c>…Core</c> member was called (0 when never).</summary>
    public int CallsOf(string memberName) => _calls.TryGetValue(memberName, out var count) ? count : 0;

    protected override ValueTask UpsertDocumentsCoreAsync(IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken)
    {
        Count();
        return base.UpsertDocumentsCoreAsync(documents, cancellationToken);
    }

    protected override ValueTask<int> DeleteDocumentsCoreAsync(
        string collectionId, Guid sourceId, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        Count();
        return base.DeleteDocumentsCoreAsync(collectionId, sourceId, keys, cancellationToken);
    }

    protected override ValueTask SetMetaCoreAsync(string key, string? value, CancellationToken cancellationToken)
    {
        Count();
        return base.SetMetaCoreAsync(key, value, cancellationToken);
    }

    protected override ValueTask<StoredDocument?> FindDocumentCoreAsync(
        string collectionId, Guid sourceId, string key, CancellationToken cancellationToken)
    {
        Count();
        return base.FindDocumentCoreAsync(collectionId, sourceId, key, cancellationToken);
    }

    protected override ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchCoreAsync(KeywordQuery query, CancellationToken cancellationToken)
    {
        Count();
        return base.KeywordSearchCoreAsync(query, cancellationToken);
    }

    private void Count([CallerMemberName] string member = "") => _calls.AddOrUpdate(member, 1, (_, count) => count + 1);
}
