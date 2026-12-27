// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// A model of a <see cref="LlamaCppModelPool"/>, from <see cref="LlamaCppModelPool.AddAsync"/>. Each answer goes to the replica with the fewest
/// answers and loads its weights when needed. Its replicas otherwise work like a <see cref="LlamaCppChatModel"/>.
/// </summary>
public sealed class LlamaCppPooledModel : IChatModel, IAsyncDisposable
{
    private readonly LlamaCppModelPool _pool;

    internal LlamaCppPooledModel(LlamaCppModelPool pool, IReadOnlyList<LlamaReplica> members, int answersPerReplica)
    {
        _pool = pool;
        Members = members;
        AnswersPerReplica = answersPerReplica;
        foreach (var member in members)
        {
            member.Owner = this;
        }
    }

    /// <inheritdoc/>
    public ChatModelInfo Info => Members[0].Model.Info;

    /// <summary>Whether each replica is in memory, and where it runs.</summary>
    public IReadOnlyList<LlamaCppModelStatus> Replicas => [.. Members.Select(replica => replica.Model.Status)];

    internal IReadOnlyList<LlamaReplica> Members { get; }

    internal int AnswersPerReplica { get; }

    /// <inheritdoc/>
    public int CountTokens(string text) => Members[0].Model.CountTokens(text);

    /// <inheritdoc cref="LlamaCppChatModel.GenerateAsync"/>
    public IAsyncEnumerable<ChatModelUpdate> GenerateAsync(ChatModelRequest request, CancellationToken cancellationToken = default)
    {
        // Only checks the request: nothing runs until the result is read, and it never is.
        _ = Members[0].Model.GenerateAsync(request, cancellationToken);
        return GenerateCoreAsync(request, cancellationToken);
    }

    /// <summary>
    /// Loads one replica now, unless one is in memory, so that the first answer does not wait for it. It makes room as an answer does. Further
    /// replicas are loaded when answers need them.
    /// </summary>
    /// <param name="cancellationToken">Ends the load.</param>
    /// <exception cref="ChatFailureException">As for <see cref="LlamaCppChatModel.LoadAsync"/>.</exception>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (Members.Any(replica => replica.Model.Status.IsLoaded))
        {
            return;
        }
        var replica = _pool.Enter(this, mayGrow: false);
        try
        {
            await replica.Model.LoadAsync(cancellationToken);
        }
        catch (LlamaPoolFullException)
        {
            // Another replica came first.
        }
        finally
        {
            _pool.Leave(replica);
        }
    }

    /// <summary>Releases the memory of all replicas now, except those an answer uses.</summary>
    /// <returns>Whether all weights are out of memory.</returns>
    public async Task<bool> UnloadAsync(CancellationToken cancellationToken = default)
    {
        var all = true;
        foreach (var replica in Members)
        {
            all &= await replica.Model.UnloadAsync(cancellationToken);
        }
        return all;
    }

    /// <summary>
    /// Takes the model out of the pool: cancels its answers, waits until they ended and releases all memory. Do not call it inside a loop over an
    /// answer of this model: it would wait for that loop.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(Members.Select(replica => replica.Model.DisposeAsync().AsTask()));
        _pool.Remove(this);
    }

    private async IAsyncEnumerable<ChatModelUpdate> GenerateCoreAsync(
        ChatModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var mayGrow = true; ;)
        {
            var replica = _pool.Enter(this, mayGrow);
            try
            {
                await using var updates = replica.Model.GenerateAsync(request, cancellationToken).GetAsyncEnumerator(cancellationToken);
                bool more;
                try
                {
                    more = await updates.MoveNextAsync();
                }
                catch (LlamaPoolFullException)
                {
                    // No room for one more replica: this answer waits for its turn at one that is in memory.
                    mayGrow = false;
                    continue;
                }
                while (more)
                {
                    yield return updates.Current;
                    more = await updates.MoveNextAsync();
                }
                yield break;
            }
            finally
            {
                _pool.Leave(replica);
            }
        }
    }
}
