// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// The stored form of a definition. Every value is written, also a default one: a default that changes later must not change what an
/// application has stored. Reading is strict, because a value that is overlooked could give the vectors another space.
/// </summary>
internal sealed record ModelDefinitionFile
{
    private const int CurrentFormat = 1;
    private const int MaxBytes = 1_000_000;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        WriteIndented = true,
        NewLine = "\n",
    };

    public required int Format { get; init; }
    public required string Id { get; init; }
    public required string Revision { get; init; }
    public required int ModelDimensions { get; init; }
    public required string Pooling { get; init; }
    public required string Normalization { get; init; }
    public required int MaxInputTokens { get; init; }
    public required string QueryPrefix { get; init; }
    public required string PassagePrefix { get; init; }
    public required int[] ShorterDimensions { get; init; }
    public required int? CutDimensions { get; init; }
    public required string ModelFile { get; init; }
    public required string TokenizerFile { get; init; }
    public required string TokenizerIds { get; init; }
    public required string[] WeightFiles { get; init; }
    public required string? SpaceVariant { get; init; }
    // Not required: a definition written before this member existed has none, and that is Precision null, not an error.
    public string? Precision { get; init; }
    // Not required: a definition written before this member existed has none, and that is false, the same space as before it existed.
    public bool DistinguishTokenizerIdsInSpace { get; init; }

    public static string Write(OnnxEmbeddingModel model)
    {
        model.Validate();
        return JsonSerializer.Serialize(
            new ModelDefinitionFile
            {
                Format = CurrentFormat, Id = model.Id, Revision = model.Revision, ModelDimensions = model.ModelDimensions, Pooling = Name(model.Pooling),
                Normalization = Name(model.Normalization), MaxInputTokens = model.MaxInputTokens, QueryPrefix = model.QueryPrefix,
                PassagePrefix = model.PassagePrefix, ShorterDimensions = [.. model.ShorterDimensions], CutDimensions = model.CutDimensions,
                ModelFile = model.ModelFile, TokenizerFile = model.TokenizerFile, TokenizerIds = Name(model.TokenizerIds),
                WeightFiles = [.. model.WeightFiles], SpaceVariant = model.SpaceVariant, Precision = model.Precision,
                DistinguishTokenizerIdsInSpace = model.DistinguishTokenizerIdsInSpace,
            },
            Json);
    }

    public static OnnxEmbeddingModel Read(ReadOnlySpan<byte> utf8Json)
    {
        try
        {
            var file = utf8Json.Length <= MaxBytes ? JsonSerializer.Deserialize<ModelDefinitionFile>(utf8Json, Json) : null;
            if (file is not { Format: CurrentFormat, ModelDimensions: > 0 })
            {
                throw new InvalidDataException("The definition is empty, too long, of another version or has no vector length.");
            }
            var model = new OnnxEmbeddingModel
            {
                Id = file.Id, Revision = file.Revision, ModelDimensions = file.ModelDimensions, Pooling = Value<EmbeddingPooling>(file.Pooling),
                Normalization = Value<EmbeddingNormalization>(file.Normalization),
                MaxInputTokens = file.MaxInputTokens, QueryPrefix = file.QueryPrefix, PassagePrefix = file.PassagePrefix,
                // The empty list of the default, so that a definition without lists equals the one it was written from.
                ShorterDimensions = file.ShorterDimensions.Length == 0 ? [] : file.ShorterDimensions, CutDimensions = file.CutDimensions,
                ModelFile = file.ModelFile, TokenizerFile = file.TokenizerFile, TokenizerIds = Value<EmbeddingTokenizerIds>(file.TokenizerIds),
                WeightFiles = file.WeightFiles.Length == 0 ? [] : file.WeightFiles,
                SpaceVariant = file.SpaceVariant, Precision = file.Precision,
                DistinguishTokenizerIdsInSpace = file.DistinguishTokenizerIdsInSpace,
            };
            model.Validate();
            return model;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidDataException or InvalidOperationException)
        {
            throw new EmbeddingException(EngineMessage.Create(EngineMessageCodes.EmbeddingModelInvalid, ("Reason", "definition")), exception);
        }
    }

    private static string Name<T>(T value) where T : struct, Enum =>
        Enum.GetName(value) ?? throw new ArgumentException("The definition has a value that does not exist.");

    /// <summary>Only the exact name: the readers of the framework also take "Cls, LastToken" and add up the numbers behind the names.</summary>
    private static T Value<T>(string name) where T : struct, Enum =>
        Enum.GetNames<T>().Contains(name, StringComparer.Ordinal) ? Enum.Parse<T>(name) : throw new InvalidDataException("The definition has a value that does not exist.");
}
