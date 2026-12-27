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

    private volatile bool _keep;
    private volatile LlamaCppGpuShortage _gpuShortage;

    internal LlamaCppPooledModel(LlamaCppModelPool pool, IReadOnlyList<LlamaReplica> members, int answersPerReplica, LlamaCppPooledModelOptions options)
    {
        _pool = pool;
        Members = members;
        AnswersPerReplica = answersPerReplica;
        Options = options;
        foreach (var member in members)
        {
            member.Owner = this;
        }
    }

    /// <inheritdoc/>
    public ChatModelInfo Info => Members[0].Model.Info;

    /// <summary>The options the model was added with.</summary>
    public LlamaCppPooledModelOptions Options { get; }

    /// <summary>
    /// True: the pool never unloads the weights of this model for another model (<see cref="LlamaCppPooledModelOptions.Keep"/>). It can be
    /// changed at any time; the next load of another model counts it.
    /// </summary>
    public bool Keep
    {
        get => _keep;
        set => _keep = value;
    }

    /// <summary>
    /// What the next load does when the free memory of the graphics processors is too little (<see cref="LlamaCppPooledModelOptions.GpuShortage"/>).
    /// It can be changed at any time, for example before <see cref="LoadAsync"/>; weights in memory stay as they are.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Not a value of <see cref="LlamaCppGpuShortage"/>.</exception>
    public LlamaCppGpuShortage GpuShortage
    {
        get => _gpuShortage;
        set => _gpuShortage = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Whether a load without room waits for it (<see cref="LlamaCppPooledModelOptions.WaitForRoom"/>).</summary>
    public bool WaitForRoom => Options.WaitForRoom;

    /// <summary>
    /// The chat template of the file cannot be applied, and <see cref="LlamaCppModelOptions.FallbackChatTemplate"/> writes the prompts instead.
    /// Such a model supports neither tools nor reasoning. The host can warn or log with it.
    /// </summary>
    public bool UsesFallbackChatTemplate => Members[0].Model.UsesFallbackChatTemplate;

    /// <summary>Whether each replica is in memory, and where it runs.</summary>
    public IReadOnlyList<LlamaCppModelStatus> Replicas => [.. Members.Select(replica => replica.Model.Status)];

    /// <summary>Each replica with its graphics processor and the memory counted for it.</summary>
    public IReadOnlyList<LlamaCppReplicaInfo> ReplicaInfos =>
        [
            .. Members.Select(replica => new LlamaCppReplicaInfo(replica.Index, replica.Model.Status, _pool.CountedGpuBytes(replica), replica.FileBytes)
            {
                RamBytes = _pool.CountedRamBytes(replica),
            }),
        ];

    /// <summary>How long a replica stays in memory after its last answer now; see <see cref="SetIdleUnloadDelayAsync"/>.</summary>
    public TimeSpan IdleUnloadDelay => Members[0].Model.IdleUnloadDelay;

    /// <summary>
    /// Changes <see cref="IdleUnloadDelay"/> of every replica, also while they are in memory, as
    /// <see cref="LlamaCppChatModel.SetIdleUnloadDelayAsync"/> does.
    /// </summary>
    /// <param name="delay">The new delay.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <exception cref="ArgumentOutOfRangeException">The delay is negative (and not infinite) or too long for a timer.</exception>
    public async Task SetIdleUnloadDelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        LlamaCppModelOptions.ValidateIdleUnloadDelay(delay, nameof(delay));
        foreach (var replica in Members)
        {
            await replica.Model.SetIdleUnloadDelayAsync(delay, cancellationToken);
        }
    }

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
