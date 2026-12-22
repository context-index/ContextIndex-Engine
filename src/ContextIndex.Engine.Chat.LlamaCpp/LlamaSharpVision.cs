// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using LLama;
using LLama.Native;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// The image projector of loaded weights, through llama.cpp's multimodal library (mtmd). Its native state reads one image at a time, so
/// preparing a prompt and reading its images into a context take turns.
/// </summary>
internal sealed class LlamaSharpProjector : IDisposable
{
    /// <summary>
    /// LLamaSharp binds a projector to an <see cref="LLamaWeights"/>, which it creates only by loading the file itself; the adapter loads it
    /// on its own (progress, cancellation, paths with letters other than ASCII). The constructor only keeps the handle and reads the metadata.
    /// LLamaSharp is pinned to one version, and a test checks that the constructor is there.
    /// </summary>
    internal static readonly ConstructorInfo? WeightsConstructor =
        typeof(LLamaWeights).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, [typeof(SafeLlamaModelHandle)]);

    private readonly SafeMtmdModelHandle _handle;
    private readonly Lock _gate = new();

    private LlamaSharpProjector(SafeMtmdModelHandle handle) => _handle = handle;

    /// <summary>Checks and loads the projector of <see cref="LlamaCppModelOptions.ProjectorPath"/> for the weights.</summary>
    public static LlamaSharpProjector Load(SafeLlamaModelHandle model, LlamaCppModelOptions options, bool usesGpu, CancellationToken cancellationToken)
    {
        var path = options.ProjectorPath!;
        ProjectorFile.Check(path, cancellationToken);
        if (WeightsConstructor is null)
        {
            throw new ChatFailureException(
                EngineMessage.Create(EngineMessageCodes.ChatProjectorLoadFailed, ("Error", "this LLamaSharp version is not supported")));
        }
        SafeMtmdModelHandle handle;
        try
        {
            handle = LlamaNative.Run(
                () =>
                {
                    var parameters = MtmdContextParams.Default();
                    parameters.UseGpu = usesGpu;
                    parameters.NThreads = options.EffectiveThreads;
                    parameters.MediaMarker = ImagePrompt.Marker;
                    parameters.PrintTimings = false;
                    return SafeMtmdModelHandle.LoadFromFile(path, (LLamaWeights)WeightsConstructor.Invoke([model]), parameters);
                },
                EngineMessageCodes.ChatProjectorLoadFailed,
                cancellationToken);
        }
        catch (ChatFailureException failure) when (failure.InnerException is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatRuntimeMissing), failure.InnerException);
        }
        if (!handle.SupportVision())
        {
            // A projector for sound only.
            handle.Dispose();
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatImageUnsupported));
        }
        return new LlamaSharpProjector(handle);
    }

    /// <summary>Decodes the images and reads them with the text of the prompt into chunks.</summary>
    public LlamaSharpImagePrompt Prepare(string prompt, IReadOnlyList<ChatImage> images, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var embeds = new List<SafeMtmdEmbed>(images.Count);
            try
            {
                foreach (var image in images)
                {
                    var embed = Native(() => SafeMtmdEmbed.FromMediaBuffer(_handle, image.Data.Span), EngineMessageCodes.ChatImageInvalid, cancellationToken);
                    embeds.Add(embed ?? throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatImageInvalid)));
                }
                SafeMtmdInputChunks? chunks = null;
                var status = Native(
                    () => _handle.Tokenize(prompt, true, true, embeds.ToArray(), out chunks), EngineMessageCodes.ChatImageUnsupported, cancellationToken);
                if (status != 0 || chunks is null)
                {
                    // 1: the marks and the images do not match, 2: the projector cannot prepare an image.
                    chunks?.Dispose();
                    throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatImageUnsupported));
                }
                return new LlamaSharpImagePrompt(this, chunks);
            }
            finally
            {
                foreach (var embed in embeds)
                {
                    embed.Dispose();
                }
            }
        }
    }

    public void Dispose() => _handle.Dispose();

    /// <summary>Reads the chunks into the context: the images are encoded, then everything is decoded.</summary>
    internal void Evaluate(SafeMtmdInputChunks chunks, SafeLLamaContextHandle context, ref int position, int batchTokens, CancellationToken cancellationToken)
    {
        var past = position;
        _ = Native(
            () =>
            {
                lock (_gate)
                {
                    // Not 0 when an image cannot be encoded, or the text around it cannot be read; a lack of memory is reported as such.
                    return _handle.EvaluateChunks(chunks, context, ref past, 0, batchTokens, true) == 0
                        ? true
                        : throw new InvalidOperationException("The projector failed.");
                }
            },
            EngineMessageCodes.ChatImageUnsupported,
            cancellationToken);
        position = past;
    }

    /// <summary>A native call whose failure is a fault of the image, not of the model or its device: its message carries no arguments.</summary>
    private static T Native<T>(Func<T> call, string code, CancellationToken cancellationToken)
    {
        try
        {
            return LlamaNative.Run(call, code, cancellationToken);
        }
        catch (ChatFailureException failure) when (failure.ErrorCode == code)
        {
            throw new ChatFailureException(new EngineMessage(code), failure.InnerException);
        }
    }
}

/// <summary>A prompt with images, read into chunks by the projector.</summary>
internal sealed class LlamaSharpImagePrompt(LlamaSharpProjector projector, SafeMtmdInputChunks chunks) : ILlamaImagePrompt
{
    public int Tokens { get; } = checked((int)chunks.CountTokens());

    public void Evaluate(SafeLLamaContextHandle context, ref int position, int batchTokens, CancellationToken cancellationToken) =>
        projector.Evaluate(chunks, context, ref position, batchTokens, cancellationToken);

    public void Dispose() => chunks.Dispose();
}
