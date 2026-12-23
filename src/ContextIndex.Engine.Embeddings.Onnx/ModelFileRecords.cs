// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>One file of an installed model, as its installer recorded it. It says nothing about where the file came from.</summary>
/// <param name="Path">The path in the folder of the model, with <c>/</c> between its parts. It cannot lead out of the folder.</param>
/// <param name="Sha256">The SHA-256 of the content: 64 hexadecimal digits, upper or lower case.</param>
/// <param name="SizeBytes">The size of the file.</param>
public sealed record ModelFileRecord(string Path, string Sha256, long SizeBytes);

/// <summary>
/// The records of an installer other than <c>ContextIndex.Engine.Models</c>, for <see cref="FolderModelSource"/>. A model with such a record
/// is checked and held like one with a <c>model.json</c>. The files are on the disk already: nothing is downloaded.
/// </summary>
public interface IModelFileRecords
{
    /// <summary>
    /// The files of an installed model, or null when this application has no record of it; then the <c>model.json</c> in the folder counts.
    /// Asked at every load, while the folder is locked against an installation: do not install the model here. List every file the model is
    /// loaded from, also one with external weights. An exception ends the load; <see cref="IOException"/> and
    /// <see cref="UnauthorizedAccessException"/> are reported as <see cref="EngineMessageCodes.EmbeddingModelInvalid"/>. Do not return null
    /// for a record that is damaged: the model would be loaded without the check.
    /// </summary>
    /// <param name="modelId">The id of the model.</param>
    /// <param name="folder">The full path of its folder, which exists.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    ValueTask<IReadOnlyList<ModelFileRecord>?> ReadAsync(string modelId, string folder, CancellationToken cancellationToken = default);
}
