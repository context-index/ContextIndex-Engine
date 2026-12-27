// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Models;

/// <summary>What <see cref="HuggingFaceClient.SearchModelsAsync"/> looks for.</summary>
public enum HuggingFaceModelKind
{
    /// <summary>Models with GGUF files, for chat.</summary>
    Chat,

    /// <summary>Embedding models (the pipelines <c>feature-extraction</c> and <c>sentence-similarity</c>) and models with ONNX files.</summary>
    Embedding,
}

/// <summary>The order of <see cref="HuggingFaceClient.SearchModelsAsync"/>, the largest or newest first.</summary>
public enum HuggingFaceModelSort
{
    /// <summary>By downloads.</summary>
    Downloads,

    /// <summary>By likes.</summary>
    Likes,

    /// <summary>By the last change.</summary>
    LastModified,

    /// <summary>By the trending score of Hugging Face.</summary>
    Trending,
}

/// <summary>A file a search names.</summary>
/// <param name="Path">The path in the repository.</param>
/// <param name="SizeBytes">
/// The size, or null when the server does not state it. The search of huggingface.co states none:
/// <see cref="HuggingFaceClient.ListFilesAsync"/> does.
/// </param>
public sealed record HuggingFaceModelFile(string Path, long? SizeBytes);

/// <summary>
/// A model a search found. The owner of the repository wrote most of it, and Hugging Face read the rest from the files; nobody checked it.
/// A value that is missing or unusable is null or an empty list.
/// </summary>
public sealed record HuggingFaceModelHit
{
    /// <summary>The repository, <c>owner/name</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The commit the search saw; only of <see cref="HuggingFaceModelKind.Embedding"/>.</summary>
    public string? Revision { get; init; }

    /// <summary>The id of the licence, as in <see cref="HuggingFaceRepository.Licence"/>. Null: none is stated, or more than one.</summary>
    public string? Licence { get; init; }

    /// <summary>The languages of the model card, for example <c>en</c>.</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];

    /// <summary>The repositories the model was made from.</summary>
    public IReadOnlyList<string> BaseModels { get; init; } = [];

    /// <summary>The number of parameters, from the GGUF or safetensors files.</summary>
    public long? ParameterCount { get; init; }

    /// <summary>
    /// The size of the weights Hugging Face read: of one GGUF file (it does not say which one), else of the safetensors files. A model
    /// needs at least this much memory with those weights.
    /// </summary>
    public long? WeightsBytes { get; init; }

    /// <summary>
    /// The quantizations the names of the GGUF and ONNX files state, in capitals, for example <c>Q4_K_M</c> or <c>INT8</c>. Image projectors
    /// are not counted.
    /// </summary>
    public IReadOnlyList<string> Quantizations { get; init; } = [];

    /// <summary>The number types of the safetensors weights, for example <c>BF16</c>, the most frequent first.</summary>
    public IReadOnlyList<string> Precisions { get; init; } = [];

    /// <summary>The files.</summary>
    public IReadOnlyList<HuggingFaceModelFile> Files { get; init; } = [];

    /// <summary>
    /// The repository has an image projector: a <c>.gguf</c> file among <see cref="Files"/> with <c>mmproj</c> in its name, which a GGUF model
    /// needs to read images. False says that the repository has none, not that the model it was made from cannot read images:
    /// <see cref="PipelineTag"/> <c>image-text-to-text</c> says what the owner states. The search answer of huggingface.co has only a part of
    /// <c>config.json</c>, without <c>vision_config</c>, so that is not used.
    /// </summary>
    public bool HasVision { get; init; }

    /// <summary>The architecture the GGUF metadata or <c>config.json</c> names, for example <c>qwen3</c> or <c>bert</c>.</summary>
    public string? Architecture { get; init; }

    /// <summary>The context window the GGUF metadata states, in tokens.</summary>
    public long? ContextTokens { get; init; }

    /// <summary>The files need an account that was let in, as in <see cref="HuggingFaceRepository.RequiresAccess"/>.</summary>
    public bool RequiresAccess { get; init; }

    /// <summary>The task, for example <c>sentence-similarity</c>.</summary>
    public string? PipelineTag { get; init; }

    /// <summary>The library the model is made for; only of <see cref="HuggingFaceModelKind.Embedding"/>.</summary>
    public string? LibraryName { get; init; }

    /// <summary>The downloads of the last 30 days.</summary>
    public long Downloads { get; init; }

    /// <summary>The likes.</summary>
    public long Likes { get; init; }

    /// <summary>The last change of the repository.</summary>
    public DateTimeOffset? LastModified { get; init; }

    /// <summary>The tags of the repository.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
}

public sealed partial class HuggingFaceClient
{
    private const int MaxSearchLength = 100;
    private const int SearchLimit = 100;

    // A hundred models with their model cards and chat templates were 6.5 MiB in 2026-12.
    private const int MaxSearchBytes = 32 * 1024 * 1024;

    private const string BaseModelTag = "base_model:";

    private static readonly string[] ChatFields =
        ["downloads", "likes", "lastModified", "gguf", "cardData", "tags", "gated", "pipeline_tag", "siblings", "config"];

    private static readonly string[] EmbeddingFields =
        ["sha", "downloads", "likes", "lastModified", "tags", "gated", "pipeline_tag", "library_name", "siblings", "config", "safetensors", "cardData"];

    /// <summary>
    /// Searches models. It follows the rules of this client for the address, redirects and the access token. A chat search is one request,
    /// an embedding search three (one per embedding pipeline and one for ONNX files), each with at most 100 models; a model found twice is
    /// returned once. To filter by size, licence, quantization and so on, filter the result.
    /// </summary>
    /// <param name="text">What to look for, at most 100 characters; empty: every model of the kind.</param>
    /// <param name="kind">Chat or embedding models.</param>
    /// <param name="language">Only models tagged with the language of this tag, for example <c>de</c> (of <c>de-CH</c> too); null: all.</param>
    /// <param name="sort">The order.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The models. One whose id is not <c>owner/name</c> is left out.</returns>
    /// <exception cref="ModelException">The server refuses the request, does not answer or answers with something else.</exception>
    public async Task<IReadOnlyList<HuggingFaceModelHit>> SearchModelsAsync(
        string text, HuggingFaceModelKind kind, string? language = null, HuggingFaceModelSort sort = HuggingFaceModelSort.Downloads,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxSearchLength)
        {
            throw new ArgumentException("A search has at most 100 characters.", nameof(text));
        }
        if (language is not null && !LanguageTags.IsTag(language))
        {
            throw new ArgumentException("A language is a tag such as de or pt-BR.", nameof(language));
        }
        var order = sort switch
        {
            HuggingFaceModelSort.Downloads => "downloads",
            HuggingFaceModelSort.Likes => "likes",
            HuggingFaceModelSort.LastModified => "lastModified",
            HuggingFaceModelSort.Trending => "trendingScore",
            _ => throw new ArgumentOutOfRangeException(nameof(sort)),
        };
        // Hugging Face answers two pipeline_tag values in one request with nothing.
        string[] restrictions = kind switch
        {
            HuggingFaceModelKind.Chat => ["filter=gguf"],
            HuggingFaceModelKind.Embedding => ["pipeline_tag=feature-extraction", "pipeline_tag=sentence-similarity", "filter=onnx"],
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var common = (text.Length > 0 ? $"&search={Uri.EscapeDataString(text)}" : string.Empty)
            + (language is null ? string.Empty : $"&filter={language.Split('-')[0].ToLowerInvariant()}")
            + $"&sort={order}&direction=-1&limit={SearchLimit}"
            + string.Concat((kind == HuggingFaceModelKind.Chat ? ChatFields : EmbeddingFields).Select(field => "&expand=" + field));

        var found = new Dictionary<string, (HuggingFaceModelHit Hit, double Trending)>(StringComparer.Ordinal);
        foreach (var restriction in restrictions)
        {
            var address = new Uri(_base, $"api/models?{restriction}{common}");
            var (content, _) = await GetAsync(address, MaxSearchBytes, null, paged: false, cancellationToken);
            using var answer = Parse(content);
            if (answer.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw Failed("invalid answer");
            }
            foreach (var model in answer.RootElement.EnumerateArray())
            {
                if (Read(() => ReadHit(model)) is { } hit)
                {
                    found.TryAdd(hit.Id, (hit, Number(model, "trendingScore")));
                }
            }
        }
        // The answers of several requests are one list; each is already in this order.
        var models = restrictions.Length == 1 ? found.Values : sort switch
        {
            HuggingFaceModelSort.Downloads => found.Values.OrderByDescending(model => model.Hit.Downloads),
            HuggingFaceModelSort.Likes => found.Values.OrderByDescending(model => model.Hit.Likes),
            HuggingFaceModelSort.LastModified => found.Values.OrderByDescending(model => model.Hit.LastModified),
            _ => found.Values.OrderByDescending(model => model.Trending).AsEnumerable(),
        };
        return [.. models.Select(model => model.Hit)];
    }

    private static HuggingFaceModelHit? ReadHit(JsonElement model)
    {
        if (Text(model, "id") is not { } id || !ManifestRules.IsValidRepository(id))
        {
            return null;
        }
        var card = Member(model, "cardData");
        var gguf = Member(model, "gguf");
        var safetensors = Member(model, "safetensors");
        var tags = Texts(Member(model, "tags"));
        var files = ReadFiles(Member(model, "siblings"));

        var baseModels = Texts(Member(card, "base_model")).Where(ManifestRules.IsValidRepository).ToList();
        if (baseModels.Count == 0)
        {
            // "base_model:owner/name" and "base_model:quantized:owner/name".
            baseModels = [.. tags.Where(tag => tag.StartsWith(BaseModelTag, StringComparison.Ordinal))
                .Select(tag => tag[(tag.LastIndexOf(':') + 1)..]).Where(ManifestRules.IsValidRepository)];
        }
        var precisions = Member(safetensors, "parameters") is { ValueKind: JsonValueKind.Object } parameters
            ? parameters.EnumerateObject().OrderByDescending(type => Number(type.Value)).Select(type => type.Name).ToList()
            : [];

        return new HuggingFaceModelHit
        {
            Id = id,
            Revision = Text(model, "sha") is { } sha && ManifestRules.IsCommit(sha) ? sha : null,
            Licence = ReadLicence(model),
            Languages = [.. Texts(Member(card, "language")).Where(LanguageTags.IsTag).Distinct(StringComparer.OrdinalIgnoreCase)],
            BaseModels = [.. baseModels.Distinct(StringComparer.Ordinal)],
            ParameterCount = Count(gguf, "total") ?? Count(safetensors, "total"),
            WeightsBytes = Count(gguf, "totalFileSize") ?? Count(safetensors, "totalFileSize"),
            Quantizations = [.. files.Select(file => ReadQuantization(file.Path)).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            Precisions = precisions,
            Files = files,
            HasVision = files.Any(file => IsImageProjector(file.Path)),
            Architecture = Text(gguf, "architecture") ?? Text(Member(model, "config"), "model_type"),
            ContextTokens = Count(gguf, "context_length"),
            RequiresAccess = NeedsAccess(model),
            PipelineTag = Text(model, "pipeline_tag"),
            LibraryName = Text(model, "library_name"),
            Downloads = Count(model, "downloads") ?? 0,
            Likes = Count(model, "likes") ?? 0,
            LastModified = DateTimeOffset.TryParse(Text(model, "lastModified"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var changed)
                ? changed
                : null,
            Tags = tags,
        };
    }

    /// <summary>The files with a path every platform can store.</summary>
    private static List<HuggingFaceModelFile> ReadFiles(JsonElement siblings) => siblings.ValueKind != JsonValueKind.Array
        ? []
        : [.. siblings.EnumerateArray()
            .Select(entry => Text(entry, "rfilename") is { } path && ManifestRules.IsValidPath(path)
                ? new HuggingFaceModelFile(path, Count(entry, "size"))
                : null)
            .OfType<HuggingFaceModelFile>()];

    // The name of llama.cpp for a projector, "mmproj-model-f16.gguf" or "model.mmproj-Q8_0.gguf"; a folder of that name does not count.
    private static bool IsImageProjector(string path) =>
        path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
        && path[(path.LastIndexOf('/') + 1)..].Contains("mmproj", StringComparison.OrdinalIgnoreCase);

    private static string? ReadQuantization(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        var match = name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
            ? IsImageProjector(name) ? Match.Empty : GgufQuantization().Match(name)
            : name.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase) ? OnnxQuantization().Match(name) : Match.Empty;
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>A member of an object; <see cref="JsonValueKind.Undefined"/> when there is none.</summary>
    private static JsonElement Member(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    /// <summary>A whole number that is not negative.</summary>
    private static long? Count(JsonElement element, string name) =>
        Member(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) && number >= 0 ? number : null;

    private static double Number(JsonElement element, string name) => Number(Member(element, name));

    private static double Number(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : 0;

    // The last part of the name that states a quantization, before ".gguf" or the number of a split file.
    [GeneratedRegex(@"[-._:](I?Q[1-8](?:_[A-Z0-9]{1,4}){0,3}|TQ[1-3]_[0-9]|BF16|F16|F32)(?=(?:-[0-9]{5}-of-[0-9]{5})?\.gguf\z|[-.])",
        RegexOptions.IgnoreCase | RegexOptions.RightToLeft | RegexOptions.CultureInvariant)]
    private static partial Regex GgufQuantization();

    [GeneratedRegex(@"[-._](q4f16|q2f16|q2|q4|q8|bnb4|int4|int8|uint8|qint8|quint8|fp16|quantized)(?=[-._])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnnxQuantization();
}
