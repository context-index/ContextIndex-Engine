// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// Loaded weights that can read images through the projector of <see cref="LlamaCppModelOptions.ProjectorPath"/>. The projector is loaded for
/// the first image and released with the weights. Failures arrive as <see cref="ChatFailureException"/>; none of them is a failure of the
/// weights or of their device, so the weights stay usable for text.
/// </summary>
internal interface ILlamaVisionWeights
{
    /// <summary>Whether <see cref="LoadProjector"/> has succeeded. Can be read on any thread.</summary>
    bool HasProjector { get; }

    /// <summary>
    /// Loads the projector. A step of its own, so that the caller can await <see cref="LlamaCppModelOptions.BeforeLoad"/> before it. The caller
    /// makes one call at a time, and none once <see cref="HasProjector"/> is true; after a failure it can be called again.
    /// </summary>
    /// <exception cref="ChatFailureException">
    /// With <see cref="EngineMessageCodes.ChatProjectorNotFound"/>, <see cref="EngineMessageCodes.ChatProjectorLoadFailed"/>,
    /// <see cref="EngineMessageCodes.ChatImageUnsupported"/>, <see cref="EngineMessageCodes.ChatRuntimeMissing"/> or
    /// <see cref="EngineMessageCodes.ChatModelOutOfMemory"/>.
    /// </exception>
    void LoadProjector(CancellationToken cancellationToken);

    /// <summary>
    /// Reads the images and the prompt, whose text has one <see cref="ImagePrompt.Marker"/> per image, in their order. The projector is loaded.
    /// </summary>
    /// <exception cref="ChatFailureException">
    /// With <see cref="EngineMessageCodes.ChatImageUnsupported"/>, <see cref="EngineMessageCodes.ChatImageInvalid"/> or
    /// <see cref="EngineMessageCodes.ChatModelOutOfMemory"/>.
    /// </exception>
    ILlamaImagePrompt Prepare(string prompt, IReadOnlyList<ChatImage> images, CancellationToken cancellationToken);

    /// <summary>Reserves the memory of a generation whose prompt has images. The prompt is read by the first <see cref="ILlamaGeneration.Next"/>.</summary>
    ILlamaGeneration Start(ILlamaImagePrompt prompt, GenerationSettings settings);
}

/// <summary>A prompt with images, ready to be read by one generation.</summary>
internal interface ILlamaImagePrompt : IDisposable
{
    /// <summary>The tokens of the text and the images together.</summary>
    int Tokens { get; }
}

/// <summary>The marks of the images in the text of a prompt.</summary>
internal static class ImagePrompt
{
    /// <summary>Where an image stands in the prompt: the mark of llama.cpp's multimodal library, which is told to use it.</summary>
    public const string Marker = "<__media__>";

    /// <summary>The images of a request, in the order of their messages; only a user message can carry one.</summary>
    /// <exception cref="ArgumentException">An attachment is missing, of another kind, or not on a user message.</exception>
    public static IReadOnlyList<ChatImage> Images(ChatModelRequest request)
    {
        var images = new List<ChatImage>();
        foreach (var message in request.Messages)
        {
            if (message.Attachments is null)
            {
                throw new ArgumentException("The attachments of a message are missing.", nameof(request));
            }
            if (message.Attachments.Count > 0 && message.Role != ChatRole.User)
            {
                throw new ArgumentException("Only a user message can have attachments.", nameof(request));
            }
            foreach (var attachment in message.Attachments)
            {
                images.Add(attachment as ChatImage ?? throw new ArgumentException("An attachment is no image.", nameof(request)));
            }
        }
        return images;
    }

    /// <summary>
    /// A message whose text cannot be taken for the mark of an image, with a mark before its text for each of its images. Only used when the
    /// request has images: a prompt without stays as it is.
    /// </summary>
    public static ChatMessage Mark(ChatMessage message) => message with
    {
        Content = string.Concat(Enumerable.Repeat(Marker + "\n", message.Attachments.Count)) + Neutralize(message.Content),
        ToolCalls = [.. message.ToolCalls.Select(call => call with { ToolName = Neutralize(call.ToolName), Arguments = Neutralize(call.Arguments) })],
    };

    /// <summary>A tool whose texts cannot be taken for the mark of an image.</summary>
    public static ChatToolDefinition Neutralize(ChatToolDefinition tool) =>
        new(Neutralize(tool.Name), Neutralize(tool.Description), Neutralize(tool.ParametersSchema));

    /// <summary>Changes the first character of every mark in a text, as for control tokens.</summary>
    public static string Neutralize(string text) => text.Replace(Marker, "‹" + Marker[1..], StringComparison.Ordinal);
}

/// <summary>The rules of a projector file, checked before llama.cpp sees it.</summary>
internal static class ProjectorFile
{
    /// <summary>The rules of <see cref="LlamaCppModelOptions.ProjectorPath"/> and <see cref="LlamaCppModelOptions.ImageTokens"/>; the file is not opened.</summary>
    /// <exception cref="ArgumentException">The path is empty or names the model itself, or the image tokens are less than 1.</exception>
    public static void Validate(LlamaCppModelOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ImageTokens, 1, nameof(LlamaCppModelOptions.ImageTokens));
        if (options.ProjectorPath is not { } path)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("The projector path is empty.", nameof(LlamaCppModelOptions.ProjectorPath));
        }
        // Linux tells upper and lower case apart; Windows and macOS usually do not.
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(options.ModelPath), comparison))
        {
            throw new ArgumentException("The projector is a file of its own, not the model.", nameof(LlamaCppModelOptions.ProjectorPath));
        }
    }

    /// <summary>Checks the path and the header of the file.</summary>
    /// <exception cref="ChatFailureException">
    /// With <see cref="EngineMessageCodes.ChatProjectorNotFound"/> or <see cref="EngineMessageCodes.ChatProjectorLoadFailed"/>.
    /// </exception>
    public static void Check(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatProjectorNotFound));
        }
        try
        {
            GgufHeader.CheckProjector(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new ChatFailureException(
                EngineMessage.Create(EngineMessageCodes.ChatProjectorLoadFailed, ("Error", exception.GetType().Name)), exception);
        }
    }
}
