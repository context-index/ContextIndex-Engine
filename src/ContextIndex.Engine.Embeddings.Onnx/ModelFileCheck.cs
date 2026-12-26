// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>What <see cref="ModelFileCheck.CheckAsync"/> found.</summary>
public enum ModelFileCheckResult
{
    /// <summary>The file has the recorded size and checksum.</summary>
    Valid,

    /// <summary>
    /// The record has the wrong format: its path can lead out of the folder, its checksum is not 64 hexadecimal digits or its size is negative.
    /// No file was opened.
    /// </summary>
    InvalidRecord,

    /// <summary>There is no such file.</summary>
    Missing,

    /// <summary>The file has another size; its content was not read.</summary>
    WrongSize,

    /// <summary>The file has the recorded size and another content.</summary>
    WrongChecksum,
}

/// <summary>
/// The check <see cref="FolderModelSource"/> makes of every recorded file before a model is loaded, for an application that takes over a model
/// file in its own way. It does not look into the file: whether it is a model that loads is found out by loading it.
/// </summary>
public static class ModelFileCheck
{
    /// <summary>
    /// Compares one file with its record. The file is open only during the call, so it can change afterwards; <see cref="FolderModelSource"/>
    /// keeps it open while the model is loaded.
    /// </summary>
    /// <param name="folder">The folder of the model.</param>
    /// <param name="record">The path in that folder, the SHA-256 and the size.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file may not be read.</exception>
    public static async ValueTask<ModelFileCheckResult> CheckAsync(
        string folder, ModelFileRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(record);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValid(record))
        {
            return ModelFileCheckResult.InvalidRecord;
        }
        FileStream file;
        try
        {
            file = ModelFolderUse.Open(Path.Combine(Path.GetFullPath(folder), record.Path));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return ModelFileCheckResult.Missing;
        }
        await using (file)
        {
            return await ModelFolderUse.CompareAsync(file, record.Sha256, record.SizeBytes, cancellationToken) switch
            {
                FileMatch.Same => ModelFileCheckResult.Valid,
                FileMatch.OtherSize => ModelFileCheckResult.WrongSize,
                _ => ModelFileCheckResult.WrongChecksum,
            };
        }
    }

    internal static bool IsValid(ModelFileRecord? file) =>
        file is { Path: not null, Sha256.Length: 64, SizeBytes: >= 0 }
        && file.Sha256.All(char.IsAsciiHexDigit)
        && file.Path.Split('/').All(IsPlainPart);

    // No "..", no drive, no absolute path: no file is outside the folder of the model. Windows drops a dot or a space at the end of a name.
    private static bool IsPlainPart(string part) =>
        part.Length > 0 && part[^1] is not ('.' or ' ') && !part.Any(c => c is '\\' or ':' || char.IsControl(c));
}
