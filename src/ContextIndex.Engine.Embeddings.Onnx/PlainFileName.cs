// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>Names of files and folders that come from the files of a model.</summary>
internal static class PlainFileName
{
    private const int MaxLength = 200;

    /// <summary>
    /// A name that is the same plain file in the folder of the model on every system: letters, digits, <c>.</c>, <c>-</c> and <c>_</c> (ASCII),
    /// no dot at an end, and none of the names that Windows keeps for devices.
    /// </summary>
    public static bool IsValid(string? name) =>
        name is { Length: > 0 and <= MaxLength }
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
        && name[0] != '.' && name[^1] != '.'
        && !IsDevice(name.Split('.')[0].ToUpperInvariant());

    private static bool IsDevice(string name) =>
        name is "CON" or "PRN" or "AUX" or "NUL"
        || (name.Length == 4 && char.IsAsciiDigit(name[3]) && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal)));
}
