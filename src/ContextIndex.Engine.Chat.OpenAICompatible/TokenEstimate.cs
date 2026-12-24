// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>
/// The tokens of a text for a model whose tokenizer is not known. Made to be too high rather than too low for the common tokenizers: English
/// text comes out about half too high.
/// </summary>
internal static class TokenEstimate
{
    /// <summary>Letters of a word one token covers; in English it is more, in long German or Finnish words about this.</summary>
    private const int LettersPerToken = 3;

    public static int Count(string text)
    {
        long tokens = 0;
        var letters = 0;
        var spaces = 0;
        var previousUpper = false;
        foreach (var rune in text.EnumerateRunes())
        {
            var value = rune.Value;
            if (value is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z'))
            {
                var upper = value <= 'Z';
                if (upper && !previousUpper)
                {
                    // A capital letter inside a word starts another token (camelCase, keys, Base64).
                    tokens += Words(letters);
                    letters = 0;
                }
                previousUpper = upper;
                letters++;
                spaces = 0;
                continue;
            }
            tokens += Words(letters);
            letters = 0;
            previousUpper = false;
            if (value == ' ')
            {
                // One space belongs to the word after it; of an indentation two spaces count as one token.
                spaces++;
                tokens += spaces % 2 == 0 ? 1 : 0;
                continue;
            }
            spaces = 0;
            tokens += value switch
            {
                < 0x80 => 1,
                < 0x800 => 1, // Latin with accents, Greek, Cyrillic, Hebrew, Arabic
                >= 0x2000 and < 0x2070 => 1, // dashes, quotation marks
                (>= 0x3000 and < 0xA000) or (>= 0xAC00 and < 0xD7B0) or (>= 0xFF00 and < 0xFFF0) => 2, // Chinese, Japanese, Korean
                < 0x10000 => 3, // one token per byte at worst
                _ => 4,
            };
        }
        return (int)Math.Min(int.MaxValue, tokens + Words(letters));
    }

    /// <summary>The tokens of a whole prompt as the engine counts them.</summary>
    public static int Prompt(ChatModelRequest request, IChatModel model)
    {
        long tokens = 0;
        foreach (var message in request.Messages)
        {
            tokens += model.CountTokens(message.Content) + model.Info.MessageOverheadTokens + ((long)message.Attachments.Count * model.Info.ImageTokens);
            tokens += message.ToolCalls.Sum(call => (long)model.CountTokens(call.ToolName + call.Arguments) + model.Info.ToolOverheadTokens);
        }
        tokens += request.Tools.Sum(tool =>
            (long)model.CountTokens(tool.Name + tool.Description + tool.ParametersSchema) + model.Info.ToolOverheadTokens);
        return (int)Math.Min(int.MaxValue, tokens + (request.Tools.Count > 0 ? model.Info.ToolPromptTokens : 0));
    }

    private static int Words(int letters) => (letters + LettersPerToken - 1) / LettersPerToken;
}
