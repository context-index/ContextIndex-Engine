// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Files;

/// <summary>The document kind of a file, with the names ContextIndex uses (<c>markdown</c>, <c>csharp</c>, <c>pdf</c>, <c>image</c>).</summary>
public static class FileKinds
{
    /// <summary>The kind of files nothing is known about.</summary>
    public const string Unknown = "file";

    /// <summary>
    /// The kind of a '/'-separated path: a known format, else the language of the name or extension, else the extension itself, else
    /// the interpreter a script names in <paramref name="firstLine"/>, else <see cref="Unknown"/>.
    /// </summary>
    public static string ForPath(string path, string? firstLine = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (SourceLanguages.ForPath(path) is { } language)
        {
            return language.Id;
        }
        return extension switch
        {
            ".md" or ".markdown" => DocumentKind.Markdown,
            ".txt" or ".text" => DocumentKind.Text,
            ".html" or ".htm" => DocumentKind.Html,
            ".mmd" or ".mermaid" => "mermaid",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" => "image",
            "" or "." => SourceLanguages.ForShebang(firstLine?.TrimStart('\uFEFF').TrimEnd('\r'))?.Id ?? Unknown,
            _ => extension.Length - 1 <= DocumentKind.MaxLength && DocumentKind.Validate(extension[1..]) is null ? extension[1..] : Unknown,
        };
    }
}
