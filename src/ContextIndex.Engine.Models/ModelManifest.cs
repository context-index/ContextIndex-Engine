// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace ContextIndex.Engine.Models;

/// <summary>The engine formats of models: what the engine must understand to run one.</summary>
public static class ModelFormats
{
    /// <summary>An ONNX embedding model with its <c>tokenizer.json</c>.</summary>
    public const string OnnxEmbedding = "onnx-embedding-1";

    /// <summary>
    /// A chat model in one GGUF file with its own chat template. An installer takes it only when
    /// <see cref="ModelInstallerOptions.SupportedEngineFormats"/> names it.
    /// </summary>
    public const string GgufChat = "gguf-chat-1";
}

/// <summary>What a file of a model is for (<see cref="ModelFile.Role"/>). An application can use other names of its own.</summary>
public static class ModelFileRoles
{
    /// <summary>The file a runtime opens; of a model in several parts the first one.</summary>
    public const string Model = "model";

    /// <summary>The image projector of a chat model that reads images (its <c>mmproj</c> file).</summary>
    public const string Projector = "projector";
}

/// <summary>A file of a model, pinned by its checksum.</summary>
/// <param name="Path">Where the file lies in the folder of the model: relative, with <c>/</c> between the parts.</param>
/// <param name="Sha256">The SHA-256 of the content, 64 hexadecimal digits.</param>
/// <param name="SizeBytes">The exact size.</param>
public sealed record ModelFile(string Path, string Sha256, long SizeBytes)
{
    /// <summary>The path in the repository; null when it is the same as <see cref="Path"/>.</summary>
    public string? RemotePath { get; init; }

    /// <summary>
    /// What the file is for (<see cref="ModelFileRoles"/>): 1 to 32 lower-case letters, digits and <c>-</c>, starting with a letter. Null: not said. It is
    /// no part of what is installed: a manifest with other roles pins the same files.
    /// </summary>
    public string? Role { get; init; }
}

/// <summary>The licence of a model.</summary>
/// <param name="Name">The name, for example <c>Apache-2.0</c>.</param>
public sealed record ModelLicence(string Name)
{
    /// <summary>Where the licence can be read.</summary>
    public string? Url { get; init; }

    /// <summary>
    /// The licence has terms beyond a usual permissive licence: the user must accept it before the model is installed
    /// (<see cref="ModelInstallerOptions.AcceptLicenceAsync"/>).
    /// </summary>
    public bool RequiresAcceptance { get; init; }
}

/// <summary>
/// What a chat model is like, known before its files are there: for the choice of a model and of the options it is opened with. The numbers are
/// those of the header of its GGUF file; null: not known. The installer does not compare them with the file. The sampling values are
/// recommendations of the catalog, not facts of the file.
/// </summary>
public sealed record ChatModelFacts
{
    /// <summary>The largest context window the model was trained for, in tokens. A model is opened with less when memory is short.</summary>
    public int? ContextTokens { get; init; }

    /// <summary>The layers without the output, which llama.cpp counts as one more.</summary>
    public int? Layers { get; init; }

    /// <summary>The heads for keys and values of one layer; when the layers differ, the largest number.</summary>
    public int? KeyValueHeads { get; init; }

    /// <summary>The size of one head.</summary>
    public int? HeadSize { get; init; }

    /// <summary>The attention heads of one layer; when the layers differ, the largest number.</summary>
    public int? AttentionHeads { get; init; }

    /// <summary>The numbers that stand for one token between the layers (the embedding length).</summary>
    public int? EmbeddingLength { get; init; }

    /// <summary>The tokens of the vocabulary.</summary>
    public int? VocabularyTokens { get; init; }

    /// <summary>
    /// The model was trained to reason ("think") before it answers, read from its chat template without opening it. Null: not known. Whether it
    /// can be turned on and off says <see cref="AlwaysReasons"/>.
    /// </summary>
    public bool? SupportsReasoning { get; init; }

    /// <summary>
    /// A model with <see cref="SupportsReasoning"/> true that was trained to reason before every answer, such as DeepSeek-R1: there is no choice
    /// to offer. False: its reasoning can be turned on and off, or it has none. Null: not known.
    /// </summary>
    public bool? AlwaysReasons { get; init; }

    /// <summary>
    /// The languages the model can answer in, as language tags (BCP 47) such as <c>de</c> or <c>pt-BR</c>, each once. The application passes them to the
    /// options the model is opened with, and builds its choice of reply languages from them. Null: there is no such list, and every language is accepted.
    /// </summary>
    public IReadOnlyList<string>? SupportedReplyLanguages { get; init; }

    /// <summary>
    /// The sampling values for answers without thinking, and of a model that cannot think. Null: the catalog says none. Read them with
    /// <see cref="SamplingFor"/>.
    /// </summary>
    public ChatModelSampling? Sampling { get; init; }

    /// <summary>
    /// The sampling values while the model thinks before it answers (<c>ChatModelRequest.Thinking</c>). A value that is null here is taken from
    /// <see cref="Sampling"/>. Null: the catalog says none of its own.
    /// </summary>
    public ChatModelSampling? ThinkingSampling { get; init; }

    /// <summary>
    /// The sampling values of one answer: <see cref="Sampling"/>, and while the model thinks, <see cref="ThinkingSampling"/> in its place value
    /// by value (<see cref="ChatModelSampling.OverriddenBy"/>). The values of the host go on top of the result. Null: the catalog says none.
    /// </summary>
    /// <param name="thinking">Whether the model thinks before this answer.</param>
    public ChatModelSampling? SamplingFor(bool thinking) =>
        !thinking || ThinkingSampling is null ? Sampling : Sampling?.OverriddenBy(ThinkingSampling) ?? ThinkingSampling;

    /// <summary>
    /// The memory of the keys and values of one answer with a context window of this size, stored with 16 bits as
    /// <c>ContextIndex.Engine.Chat.LlamaCpp</c> does; an estimate that comes on top of the weights (<see cref="ModelManifest.TotalBytes"/>). Null: a value is missing.
    /// </summary>
    /// <param name="contextTokens">The context window in tokens.</param>
    public long? CacheBytes(int contextTokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(contextTokens);
        return Layers is { } layers && KeyValueHeads is { } heads && HeadSize is { } size
            ? (long)Int128.Min(long.MaxValue, (Int128)(2 * sizeof(short)) * heads * size * layers * contextTokens)
            : null;
    }
}

/// <summary>A model: its files with checksums, its licence and the engine format it needs.</summary>
public sealed record ModelManifest
{
    /// <summary>
    /// The id, which is also the name of its folder: 1 to 100 lower-case letters, digits, <c>.</c>, <c>_</c> and <c>-</c>, starting with
    /// a letter or digit.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>A name for people.</summary>
    public string? DisplayName { get; init; }

    /// <summary>
    /// The catalog recommends this model as the first choice among those of its kind. It is advice without a look at the computer: whether the
    /// model fits there says <see cref="EstimateChatMemory"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Recommended { get; init; }

    /// <summary>
    /// What the catalog says about the model to people, by language tag (BCP 47) such as <c>en</c> or <c>de</c>. Null: nothing. Read them with
    /// <see cref="TextsFor"/>. Take them from the catalog: the record of an installed model has those of the day it was installed.
    /// </summary>
    public IReadOnlyDictionary<string, ModelTexts>? Texts { get; init; }

    /// <summary>The engine format the model needs (<see cref="ModelFormats"/>).</summary>
    public required string EngineFormat { get; init; }

    /// <summary>The licence.</summary>
    public required ModelLicence Licence { get; init; }

    /// <summary>The repository for downloads, as <c>owner/name</c>; null when the model is only installed from a folder.</summary>
    public string? Repository { get; init; }

    /// <summary>The commit of <see cref="Repository"/> the files come from, 40 hexadecimal digits.</summary>
    public string? Revision { get; init; }

    /// <summary>What a chat model is like; null: not a chat model, or not known.</summary>
    public ChatModelFacts? Chat { get; init; }

    /// <summary>The files.</summary>
    public required IReadOnlyList<ModelFile> Files { get; init; }

    /// <summary>The size of all files.</summary>
    [JsonIgnore]
    public long TotalBytes => Files.Sum(file => file.SizeBytes);

    /// <summary>The first file with this role (<see cref="ModelFile.Role"/>); null: no file says it has it.</summary>
    /// <param name="role">For example <see cref="ModelFileRoles.Projector"/>.</param>
    public ModelFile? FileOf(string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        return Files.FirstOrDefault(file => file.Role == role);
    }

    /// <summary>
    /// The texts in this language, value by value: from the tag itself, else from its shorter forms (<c>de-CH</c>, then <c>de</c>), else from
    /// English (<c>en</c>). Null: none of them has a value.
    /// </summary>
    /// <param name="language">A language tag such as <c>ar</c> or <c>de-CH</c>; upper and lower case do not matter.</param>
    public ModelTexts? TextsFor(string language)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        if (Texts is not { } texts)
        {
            return null;
        }
        var found = new ModelTexts();
        for (var tag = language; tag.Length > 0; tag = tag[..Math.Max(0, tag.LastIndexOf('-'))])
        {
            Add(tag);
        }
        Add("en");
        return found == new ModelTexts() ? null : found;

        void Add(string tag)
        {
            foreach (var (key, value) in texts)
            {
                if (string.Equals(key, tag, StringComparison.OrdinalIgnoreCase))
                {
                    found = new ModelTexts
                    {
                        Description = found.Description ?? value.Description,
                        Notes = found.Notes ?? value.Notes,
                        Languages = found.Languages ?? value.Languages,
                    };
                }
            }
        }
    }

    /// <summary>
    /// What a chat model needs in memory when <c>ContextIndex.Engine.Chat.LlamaCpp</c> runs it whole on one device, estimated without its files.
    /// <para>
    /// <b>Parallel sequences:</b> the estimate counts exactly <paramref name="parallelAnswers"/> sequences, by default ONE. Each has the whole
    /// context window of <paramref name="contextTokens"/> to itself, so keys, values and buffers to compute in grow with their number; the weights
    /// and the projector count once. A host that lets several answers run at once (<c>LlamaCppModelOptions.MaxParallelGenerations</c>) passes that
    /// number, or the estimate is too low.
    /// </para>
    /// <para>
    /// <b>Without facts:</b> a chat model in a GGUF file (<see cref="ModelFormats.GgufChat"/>) gets an estimate also when facts of
    /// <see cref="Chat"/> are missing, and <see cref="ChatModelMemory.UsesAssumedValues"/> is true. Each missing fact is replaced by one that is
    /// rather too large: without <see cref="ChatModelFacts.Layers"/>, <see cref="ChatModelFacts.KeyValueHeads"/> or
    /// <see cref="ChatModelFacts.HeadSize"/> the keys and values take the larger of 160 KiB and a 65,536th of the weights for each token;
    /// a vocabulary of 262,144 tokens, 40 attention heads and an embedding length of 8,192 stand for the others. Without
    /// <see cref="ChatModelFacts.ContextTokens"/> the context window is taken as asked.
    /// </para>
    /// Null: this is no chat model, that is, another engine format without all facts but <see cref="ChatModelFacts.ContextTokens"/>.
    /// </summary>
    /// <param name="contextTokens">The context window of an answer. A model trained for less is counted with its own maximum.</param>
    /// <param name="parallelAnswers">The answers at the same time, each with a context of its own.</param>
    public ChatModelMemory? EstimateChatMemory(int contextTokens, int parallelAnswers = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(contextTokens, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(parallelAnswers, 1);
        var complete = Chat is
        {
            Layers: not null, KeyValueHeads: not null, HeadSize: not null, AttentionHeads: not null, EmbeddingLength: not null, VocabularyTokens: not null,
        };
        if (!complete && EngineFormat != ModelFormats.GgufChat)
        {
            return null;
        }
        var projector = FileOf(ModelFileRoles.Projector)?.SizeBytes ?? 0;
        var weights = TotalBytes - projector;
        var cells = ChatMemoryEstimate.Cells(Math.Min(contextTokens, Chat?.ContextTokens ?? int.MaxValue));
        var perToken = Chat is { Layers: { } layers, KeyValueHeads: { } pairs, HeadSize: { } size }
            ? (Int128)(2 * sizeof(short)) * pairs * size * layers
            : ChatMemoryEstimate.AssumedCacheBytesPerToken(weights);
        var overhead = ChatMemoryEstimate.RuntimeBytes + ChatMemoryEstimate.ComputeBytes(
            cells,
            Chat?.VocabularyTokens ?? ChatMemoryEstimate.AssumedVocabularyTokens,
            Chat?.AttentionHeads ?? ChatMemoryEstimate.AssumedAttentionHeads,
            Chat?.EmbeddingLength ?? ChatMemoryEstimate.AssumedEmbeddingLength,
            parallelAnswers);
        return new ChatModelMemory(weights, ChatModelMemory.Limited(perToken * cells * parallelAnswers), ChatModelMemory.Limited(overhead), projector)
        {
            UsesAssumedValues = !complete,
        };
    }

    /// <summary>Reads a manifest from JSON (camelCase names) and checks it.</summary>
    /// <exception cref="ModelException">The manifest is invalid (<see cref="EngineMessageCodes.ModelManifestInvalid"/>).</exception>
    public static ModelManifest Parse(ReadOnlySpan<byte> utf8Json)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize(utf8Json, ModelJson.Default.ModelManifest)
                ?? throw ModelException.InvalidManifest("it is empty");
            ManifestRules.Check(manifest);
            return manifest;
        }
        catch (JsonException exception)
        {
            throw ModelException.InvalidManifest("it is not a manifest in JSON", exception);
        }
    }
}

/// <summary>What <c>model.json</c> in the folder of an installed model contains.</summary>
internal sealed record InstalledModel(ModelManifest Model, bool LicenceAccepted)
{
    /// <summary>The application that installed the files (<see cref="ModelInstallerOptions.Application"/>).</summary>
    public string? InstalledBy { get; init; }

    /// <summary>The files were already there and complete; no installer put them there.</summary>
    public bool Found { get; init; }

    /// <summary>The identity of each file when its checksum was last compared (<see cref="FileIdentity"/>), by its path.</summary>
    public IReadOnlyDictionary<string, string>? Verified { get; init; }

    /// <summary>
    /// The number of the last change of each file in the change journal of NTFS (<see cref="ChangeJournal"/>), taken with its identity in
    /// <see cref="Verified"/>; only files that have one. Apart from the identity, so that an earlier version still knows the files again.
    /// </summary>
    public IReadOnlyDictionary<string, long>? VerifiedUsns { get; init; }

    /// <summary>Only in the record of a referenced model: where its files lie.</summary>
    public string? Folder { get; init; }

    /// <summary>What was recorded of a file when its checksum was last compared; null: nothing.</summary>
    public FileStamp? StampOf(string path) =>
        Verified?.GetValueOrDefault(path) is { } identity
            ? new FileStamp(identity, VerifiedUsns is { } usns && usns.TryGetValue(path, out var usn) ? usn : null) : null;

    /// <summary>The record with these stamps in place of all earlier ones.</summary>
    public InstalledModel WithStamps(IReadOnlyDictionary<string, FileStamp> stamps)
    {
        var usns = stamps.Where(file => file.Value.Usn is not null).ToDictionary(file => file.Key, file => file.Value.Usn!.Value, StringComparer.Ordinal);
        return this with
        {
            Verified = stamps.ToDictionary(file => file.Key, file => file.Value.Identity, StringComparer.Ordinal),
            VerifiedUsns = usns.Count > 0 ? usns : null,
        };
    }
}

/// <summary>What the system says about a file at one moment: if it says the same later, the file was not changed.</summary>
/// <param name="Identity">See <see cref="FileIdentity"/>.</param>
/// <param name="Usn">See <see cref="ChangeJournal"/>; null: the file has none.</param>
internal sealed record FileStamp(string Identity, long? Usn);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    WriteIndented = true)]
[JsonSerializable(typeof(ModelManifest))]
[JsonSerializable(typeof(ModelManifest[]))]
[JsonSerializable(typeof(InstalledModel))]
[JsonSerializable(typeof(SignedModelManifest))]
[JsonSerializable(typeof(ModelManifestSeal))]
internal sealed partial class ModelJson : JsonSerializerContext;
