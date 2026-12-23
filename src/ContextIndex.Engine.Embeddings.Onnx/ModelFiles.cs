// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>The files of a model in a folder that is held.</summary>
internal static class ModelFiles
{
    /// <summary>The paths of the graph and of the tokenizer. They and the weight files are there and, where the source compares checksums, compared.</summary>
    /// <exception cref="EmbeddingException">A file is missing, or its checksum was not compared.</exception>
    public static (string Model, string Tokenizer) Check(OnnxEmbeddingModel model, ModelFolderLease folder)
    {
        var modelPath = Path.Combine(folder.Folder, model.ModelFile);
        var tokenizerPath = Path.Combine(folder.Folder, model.TokenizerFile);
        if (!File.Exists(modelPath) || !File.Exists(tokenizerPath) || !model.WeightFiles.All(file => File.Exists(Path.Combine(folder.Folder, file))))
        {
            throw new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingModelMissing));
        }
        if (folder.CheckedFiles is { } known && !(known.Contains(model.ModelFile) && known.Contains(model.TokenizerFile) && model.WeightFiles.All(known.Contains)))
        {
            throw new EmbeddingException(EngineMessage.Create(EngineMessageCodes.EmbeddingModelInvalid, ("Reason", "checksum")));
        }
        return (modelPath, tokenizerPath);
    }
}
