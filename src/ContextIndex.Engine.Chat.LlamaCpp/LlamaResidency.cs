// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>A place the weights of a model could go to.</summary>
/// <param name="Target">The device.</param>
/// <param name="Bytes">What they would take of its memory, by estimate; null: not known.</param>
internal sealed record LlamaCandidate(LlamaTarget Target, long? Bytes)
{
    /// <summary>The sizes of the layers; null: not known, or not read because no graphics processor is asked for.</summary>
    public LlamaModelMemory? Memory { get; init; }

    /// <summary>The layers <see cref="Bytes"/> counts; 0 without <see cref="Memory"/>.</summary>
    public int Layers { get; init; }
}

/// <summary>The place a pool gave to weights.</summary>
/// <param name="Target">The device.</param>
/// <param name="Share">The counted memory, given back by disposing it; null: nothing to count.</param>
internal sealed record LlamaRoom(LlamaTarget Target, IDisposable? Share);

/// <summary>Decides where a model loads its weights and counts them. Without one, the model decides alone.</summary>
internal interface ILlamaResidency
{
    /// <summary>
    /// Finds room and counts it at once. It may unload others and wait for them. Called before every load, while the model holds its own gate.
    /// </summary>
    /// <param name="candidates">The graphics processors that are allowed, best first.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>Null: there will be no room.</returns>
    /// <exception cref="LlamaPoolFullException">There is no room now, and another replica of the model is in memory.</exception>
    Task<LlamaRoom?> PlaceAsync(IReadOnlyList<LlamaCandidate> candidates, CancellationToken cancellationToken);

    /// <summary>Says that a load ended or failed, or that weights left memory: what waits for room looks again.</summary>
    void Changed();

    /// <summary>Counts weights whose size was not known before they were loaded.</summary>
    IDisposable Count(GpuAdapter gpu, long bytes);
}

/// <summary>There is no room for one more replica now. It never leaves the pool: the answer goes to a replica that is in memory.</summary>
internal sealed class LlamaPoolFullException : Exception, IEngineMessageException
{
    /// <inheritdoc/>
    public EngineMessage EngineMessage { get; } = new(EngineMessageCodes.ChatModelOutOfMemory);
}
