// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>A message for the chat template.</summary>
internal readonly record struct TemplateMessage(string Role, string Content);

/// <summary>
/// What one generation needs. <paramref name="ContextTokens"/> has room for the prompt and the longest answer. A sampling value that is null
/// keeps the default of the runtime.
/// </summary>
internal sealed record GenerationSettings(int ContextTokens, int Threads, double Temperature)
{
    public double? TopP { get; init; }

    public int? TopK { get; init; }

    public double? MinP { get; init; }

    public double? RepeatPenalty { get; init; }

    public int? Seed { get; init; }
}

/// <summary>
/// The native runtime, as far as the adapter needs it. Every method blocks; the adapter calls it away from its caller's thread. Failures arrive as
/// <see cref="ChatFailureException"/>, a cancellation as <see cref="OperationCanceledException"/>.
/// </summary>
internal interface ILlamaBackend
{
    /// <summary>Opens the vocabulary and the chat template of the model without its weights.</summary>
    ILlamaVocabulary OpenVocabulary(LlamaCppModelOptions options);

    /// <summary>
    /// The graphics processors the native library can use now, in its order. Empty: none. Null: it can use one, but does not describe it.
    /// </summary>
    IReadOnlyList<GpuAdapter>? Gpus(LlamaCppModelOptions options);

    /// <summary>What the model takes of the memory of a graphics processor. Null: not known.</summary>
    /// <param name="options">The options of the model.</param>
    /// <param name="contextTokens">The context window of an answer.</param>
    LlamaModelMemory? Memory(LlamaCppModelOptions options, int contextTokens);

    /// <summary>
    /// True for a backend that never touches real memory, graphics processor or computer (the test runtime of an application): its own
    /// <see cref="Memory"/> is a number the test chose, not a real model's, so comparing it against the real free memory of the computer
    /// (<see cref="ContextIndex.Engine.Hardware.SystemMemory"/>) would fail a load for a reason that has nothing to do with it - the real free
    /// memory of a busy machine, not a real need for that memory. A backend under test for the check itself (a graphics processor's own
    /// reported free memory, the one case that is not real either way) keeps the default, false.
    /// </summary>
    bool IsMadeUp => false;

    /// <param name="options">The options of the model, with the layers for this load.</param>
    /// <param name="target">Where the weights go. The backend uses no other device.</param>
    /// <param name="progress">Takes the share that is loaded, from 0 to 1, on the thread of the load. It must not throw.</param>
    /// <param name="cancellationToken">Ends the load.</param>
    ILlamaWeights LoadWeights(LlamaCppModelOptions options, LlamaTarget target, Action<double> progress, CancellationToken cancellationToken);
}

/// <summary>Not safe for use from several threads at once.</summary>
internal interface ILlamaVocabulary : IDisposable
{
    /// <summary>The context window the model was trained for; 0: not stated.</summary>
    int TrainedContextTokens { get; }

    /// <summary>The program of the chat template as the file states it, or null. It is only looked at, never run.</summary>
    string? ChatTemplate { get; }

    /// <summary>The texts of the tokens that steer the model: the parts of its chat template, the ends of an answer.</summary>
    IReadOnlyList<string> ControlTokens { get; }

    /// <summary>The tokens of a text; a whole prompt also gets the start token the model expects.</summary>
    int Count(string text, bool wholePrompt);

    /// <summary>Applies the chat template; the result ends where the answer begins.</summary>
    string Render(IReadOnlyList<TemplateMessage> messages);
}

/// <summary>The loaded model. Generations can run at the same time.</summary>
internal interface ILlamaWeights : IDisposable
{
    /// <summary>The layers on the graphics processor; 0: none.</summary>
    int GpuLayers { get; }

    /// <summary>All layers of the model, counted as llama.cpp does: the output counts as one.</summary>
    int Layers { get; }

    /// <summary>What the weights take of the memory of the graphics processor; null: not known.</summary>
    long? GpuMemoryBytes { get; }

    /// <summary>Reserves the memory of a generation. The prompt is read by the first <see cref="ILlamaGeneration.Next"/>.</summary>
    ILlamaGeneration Start(string prompt, GenerationSettings settings);

    /// <summary>
    /// Starts a self-test run on these weights (<see cref="LlamaCppChatModel.SelfTestAsync"/>): a fixed prompt, read with these weights alone,
    /// either generated freely (to measure speed) or scored against tokens from another run by teacher forcing (to measure agreement).
    /// </summary>
    ILlamaSelfTestRun StartSelfTest(string prompt, int threads);
}

/// <summary>
/// One token of a self-test (<see cref="ILlamaSelfTestRun"/>).
/// </summary>
/// <param name="Id">Identifies the token only within the same self-test (<see cref="ILlamaSelfTestRun.Force"/> compares two of them); it
/// means nothing across models, runtimes or ordinary generations.</param>
/// <param name="Text">The text decoded for display; empty when the token completes no character on its own.</param>
internal readonly record struct SelfTestToken(int Id, string Text);

/// <summary>
/// A self-test run (<see cref="ILlamaWeights.StartSelfTest"/>): free generation at temperature 0, or scoring tokens someone else chose by
/// teacher forcing. Not safe for use from several threads at once.
/// </summary>
internal interface ILlamaSelfTestRun : IDisposable
{
    /// <summary>Generates the next token at temperature 0 (greedy) and advances the run with it. Null: the answer ended on its own.</summary>
    SelfTestToken? Next(CancellationToken cancellationToken);

    /// <summary>
    /// The token these weights would generate at the current position, read only and never sampled onward (greedy, as <see cref="Next"/>
    /// samples); the run then advances as if <paramref name="forced"/> had been generated instead, regardless of what was read. Compare the
    /// result with <paramref name="forced"/> to score one position of teacher forcing.
    /// </summary>
    /// <returns>Null when these weights would have ended the answer at this position; the run still continues with <paramref name="forced"/>.</returns>
    SelfTestToken? Force(SelfTestToken forced, CancellationToken cancellationToken);
}

internal interface ILlamaGeneration : IDisposable
{
    /// <summary>How long the device computed in the last step, without the choice of the token; null: not known.</summary>
    TimeSpan? DeviceTime => null;

    /// <summary>Whether the prompt has parts left that <see cref="ReadPromptPart"/> can read before the first <see cref="Next"/>.</summary>
    bool HasPromptParts => false;

    /// <summary>
    /// Reads one part of the prompt and waits until the device has computed it, so that it can rest between the parts. Without it, <see cref="Next"/>
    /// reads all that is left.
    /// </summary>
    void ReadPromptPart(CancellationToken cancellationToken)
    {
    }

    /// <summary>The text of the next token, empty when it completes no character; null at the end of the answer.</summary>
    string? Next(CancellationToken cancellationToken);

    /// <summary>From the next token on the output follows the grammar (GBNF, rule <c>root</c>), from its beginning; null: no grammar.</summary>
    void Constrain(string? grammar);
}
