// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>A message for <see cref="LlamaCppModelOptions.FallbackChatTemplate"/>.</summary>
/// <param name="Role"><c>system</c>, <c>user</c> or <c>assistant</c>.</param>
/// <param name="Content">The text, without control tokens except those the application marked as its own.</param>
public sealed record LlamaCppTemplateMessage(string Role, string Content);

/// <summary>
/// The vocabulary of a file whose template cannot be applied, with the template of the application. The template of the file is hidden: the
/// marks for tools and reasoning in it say nothing about prompts written here.
/// </summary>
internal sealed class FallbackTemplateVocabulary(ILlamaVocabulary file, Func<IReadOnlyList<LlamaCppTemplateMessage>, string> template) : ILlamaVocabulary
{
    public static ILlamaVocabulary IfNeeded(ILlamaVocabulary file, Func<IReadOnlyList<LlamaCppTemplateMessage>, string>? template)
    {
        if (template is null)
        {
            return file;
        }
        try
        {
            _ = file.Render([new("system", "a"), new("user", "a")]);
            return file;
        }
        catch (ChatFailureException failure) when (failure.ErrorCode == EngineMessageCodes.ChatTemplateUnsupported)
        {
            return new FallbackTemplateVocabulary(file, template);
        }
    }

    public int TrainedContextTokens => file.TrainedContextTokens;

    public string? ChatTemplate => null;

    public IReadOnlyList<string> ControlTokens => file.ControlTokens;

    public int Count(string text, bool wholePrompt) => file.Count(text, wholePrompt);

    public string Render(IReadOnlyList<TemplateMessage> messages) =>
        template([.. messages.Select(message => new LlamaCppTemplateMessage(message.Role, message.Content))]);

    public void Dispose() => file.Dispose();
}
