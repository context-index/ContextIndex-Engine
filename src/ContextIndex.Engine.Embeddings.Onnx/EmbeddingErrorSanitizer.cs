// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// Removes a local path, a UNC share, a machine name or an id from the message of a device failure, for
/// <see cref="EmbeddingDeviceStatus.SanitizedMessage"/>: more to go on than <see cref="EmbeddingDeviceStatus.Error"/> alone, without ever
/// persisting a path.
/// </summary>
/// <remarks>
/// A regex over the shapes that occur (Windows and POSIX paths, UNC shares, a reported host name, GUIDs), not a per-version allowlist of ONNX
/// Runtime's own message templates: cheaper to keep correct across ONNX Runtime, driver and operating system versions, at the cost of
/// sometimes redacting a little too much, which is the side to err on for something that is persisted and exported. A message a pattern below
/// does not recognise as safe keeps the <c>&lt;path&gt;</c> or <c>&lt;id&gt;</c> placeholder, never the original text.
/// </remarks>
internal static partial class EmbeddingErrorSanitizer
{
    /// <summary>
    /// The message with every path, UNC share, host name and id replaced by a placeholder; null for an empty message, or when what is left
    /// after redacting still looks like it has a path the patterns above did not recognise: dropping the whole message is safer than guessing
    /// at redacting it further.
    /// </summary>
    public static string? Sanitize(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }
        var redacted = WindowsOrUncPath().Replace(message, "<path>");
        redacted = PosixPath().Replace(redacted, "<path>");
        redacted = HostName().Replace(redacted, "hostname=<id>");
        redacted = Guid_().Replace(redacted, "<id>");
        redacted = redacted.Trim();
        return redacted.Length == 0 || StillLooksLikeAPath().IsMatch(redacted) ? null : redacted;
    }

    // A drive letter followed by ':\' or ':/', or a UNC share ('\\server\share'); the rest of the token up to white space or quoting.
    [GeneratedRegex(@"(?:[A-Za-z]:[\\/]|\\\\)[^\s""'`;,)]*")]
    private static partial Regex WindowsOrUncPath();

    // An absolute POSIX path: '/' not preceded by a letter or digit (so 'and/or', 'GPU/CPU' are left alone), with at least one more segment.
    [GeneratedRegex(@"(?<![A-Za-z0-9])/(?:[^\s""'`;,)]+/)+[^\s""'`;,)]*")]
    private static partial Regex PosixPath();

    // ONNX Runtime's CUDA messages report the machine's host name literally, for example "hostname=MYPC-DESKTOP".
    [GeneratedRegex(@"(?i)\bhostname=\S+")]
    private static partial Regex HostName();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    private static partial Regex Guid_();

    // A drive letter or a UNC share the patterns above missed, for whatever reason: never persisted, whole message dropped instead.
    [GeneratedRegex(@"[A-Za-z]:[\\/]|\\\\")]
    private static partial Regex StillLooksLikeAPath();
}
