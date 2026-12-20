// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.EditionTool;

/// <summary>Where key files and the password come from. Tests replace it, so that no private key is ever written to a disk by them.</summary>
public class KeyFiles
{
    /// <summary>Reads a key file.</summary>
    public virtual Task<string> ReadAsync(string path, CancellationToken cancellationToken) => File.ReadAllTextAsync(path, cancellationToken);

    /// <summary>Writes a new file that only its owner may read. An existing file is never replaced: a lost private key cannot be made again.</summary>
    public virtual async Task CreateAsync(string path, string content, bool isPrivate, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (isPrivate && !OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        await using var writer = new StreamWriter(path, options);
        await writer.WriteAsync(content.AsMemory(), cancellationToken);
    }

    /// <summary>Reads an environment variable.</summary>
    public virtual string? Environment(string name) => System.Environment.GetEnvironmentVariable(name);
}
