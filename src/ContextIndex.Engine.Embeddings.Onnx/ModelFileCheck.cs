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
/// Checks of a model file for an application that takes over a model in its own way. <see cref="CheckAsync"/> is the check
/// <see cref="FolderModelSource"/> makes of every recorded file before a model is loaded; it does not look into the file.
/// <see cref="IsOnnxGraphAsync"/> does, but whether a model loads is found out only by loading it.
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

    /// <summary>
    /// Whether a file reads as an ONNX model: a protocol buffer with a graph that has an output, whose parts all end inside the file. So it
    /// tells a file of another format that was renamed to <c>.onnx</c>, such as a web page or a pointer of Git LFS, and most truncated or
    /// damaged files. The weights are skipped, not read, and ONNX Runtime is not used.
    /// <para>It does not say that the model is the right one or that it loads: it compares no checksum (<see cref="CheckAsync"/>), does not
    /// look for files with external weights and does not know whether a runtime has its operators.</para>
    /// </summary>
    /// <param name="path">The <c>.onnx</c> file. A file with external weights is checked without them.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <returns>False also for a file that is larger than 2 GiB or goes beyond the limits the engine reads a graph with.</returns>
    /// <exception cref="IOException">The file cannot be read; <see cref="FileNotFoundException"/> when there is none.</exception>
    /// <exception cref="UnauthorizedAccessException">The file may not be read.</exception>
    public static async ValueTask<bool> IsOnnxGraphAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            return await Task.Run(() => OnnxGraphFile.Read(path, cancellationToken).Outputs.Count > 0, cancellationToken);
        }
        catch (InvalidDataException)
        {
            return false;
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
