// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>How an ONNX embedding model is used: its files, vectors and prefixes.</summary>
public sealed record OnnxEmbeddingModel
{
    /// <summary>The id the <see cref="IEmbeddingModelSource"/> knows the model by.</summary>
    public required string Id { get; init; }

    /// <summary>The exact version of the files; part of the <see cref="VectorSpace"/>.</summary>
    public required string Revision { get; init; }

    /// <summary>The length of the vectors the model returns.</summary>
    public required int ModelDimensions { get; init; }

    /// <summary>How token states become a vector.</summary>
    public required EmbeddingPooling Pooling { get; init; }

    /// <summary>What happens to the pooled vector.</summary>
    public EmbeddingNormalization Normalization { get; init; } = EmbeddingNormalization.L2;

    /// <summary>Longer texts are cut to this many tokens, special tokens included. Time and memory grow with its square.</summary>
    public int MaxInputTokens { get; init; } = 512;

    /// <summary>The text put before a query.</summary>
    public string QueryPrefix { get; init; } = "";

    /// <summary>The text put before a passage.</summary>
    public string PassagePrefix { get; init; } = "";

    /// <summary>Shorter vector lengths the model was trained for.</summary>
    public IReadOnlyList<int> ShorterDimensions { get; init; } = [];

    /// <summary>The length vectors are cut to, one of <see cref="ShorterDimensions"/>; null keeps all.</summary>
    public int? CutDimensions { get; init; }

    /// <summary>The name of the model file in the folder of the model.</summary>
    public string ModelFile { get; init; } = "model.onnx";

    /// <summary>
    /// The numeric precision of the graph's weights (<see cref="OnnxGraphFile.Precision"/>): <c>int8</c> or another block size for a
    /// quantized graph, otherwise its floating-point type, for example <c>fp32</c> or <c>fp16</c>. Null: not known (a definition from
    /// before this member existed; <see cref="EmbeddingModelReader"/> sets it when it reads the file). A host that picks a device by the
    /// precision of the graph can read this instead of opening the file first.
    /// </summary>
    public string? Precision { get; init; }

    /// <summary>The name of the tokenizer file (Hugging Face <c>tokenizer.json</c>) in the folder of the model.</summary>
    public string TokenizerFile { get; init; } = "tokenizer.json";

    /// <summary>
    /// Which ids the tokenizer gives where a correction has changed them. By default it is not part of the <see cref="Space"/>: the engine
    /// cannot tell vectors of both kinds apart. Set <see cref="EmbeddingTokenizerIds.Preview4"/> to keep the vectors of an affected model, or
    /// embed the passages again; or set <see cref="DistinguishTokenizerIdsInSpace"/> so the engine never has to guess.
    /// </summary>
    public EmbeddingTokenizerIds TokenizerIds { get; init; } = EmbeddingTokenizerIds.Reference;

    /// <summary>
    /// Opt-in: names <see cref="TokenizerIds"/> in <see cref="Space"/>, so that <see cref="EmbeddingTokenizerIds.Reference"/> and
    /// <see cref="EmbeddingTokenizerIds.Preview4"/> never share a space and a mismatched choice is caught as a stored-vector mismatch instead of
    /// silently comparing vectors made with other ids.
    /// </summary>
    /// <remarks>
    /// False (the default) keeps the <see cref="Space"/> exactly as it was before this member existed: an application that has not opted in keeps
    /// its stored vectors under the same id whichever <see cref="TokenizerIds"/> it chose. Turning it on changes the <see cref="Space"/> of a
    /// definition that used <see cref="EmbeddingTokenizerIds.Preview4"/>, which an application must treat like any other model change: its stored
    /// vectors become pending under the new id, the same as recording a model change against the store that keeps a collection's space.
    /// </remarks>
    public bool DistinguishTokenizerIdsInSpace { get; init; }

    /// <summary>
    /// The names of the files next to <see cref="ModelFile"/> that hold weights of the graph; empty when it has all of them itself. Each one must
    /// be there, and be covered by the checksums where the source compares them, before the model is loaded. An empty list is not checked:
    /// definitions that applications wrote before this member existed keep working. Plain names of ASCII letters, digits, <c>.</c>, <c>-</c>
    /// and <c>_</c>. It is not part of the <see cref="Space"/>.
    /// </summary>
    public IReadOnlyList<string> WeightFiles { get; init; } = [];

    /// <summary>
    /// Separates vectors that must not meet those of the same model, for example the ones of a device that computes other vectors: a
    /// definition with a variant has a <see cref="Space"/> of its own. Letters, digits, <c>.</c>, <c>-</c> and <c>_</c> (ASCII), at most 64.
    /// Null: the space without a variant.
    /// </summary>
    public string? SpaceVariant { get; init; }

    /// <summary>
    /// The space of the vectors. The passage prefix and the token limit are part of it, because they change the vectors, and so is the
    /// <see cref="SpaceVariant"/>; the <see cref="TokenizerIds"/> only when <see cref="DistinguishTokenizerIdsInSpace"/> opts in.
    /// </summary>
    /// <exception cref="ArgumentException">A name or the <see cref="SpaceVariant"/> is not valid.</exception>
    public VectorSpace Space => new(
        Id, Revision, CutDimensions ?? ModelDimensions, Pooling, Normalization,
        string.Create(CultureInfo.InvariantCulture,
            $"t{MaxInputTokens}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(PassagePrefix)))[..8]}{VariantSuffix()}{TokenizerIdsSuffix()}"));

    /// <summary>
    /// The definition as JSON, for an application that keeps it next to the model of an index: read again from the files of the model, by a later
    /// version of <see cref="EmbeddingModelReader"/>, it could name another <see cref="Space"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The definition is not valid.</exception>
    public string ToJson() => ModelDefinitionFile.Write(this);

    /// <summary>The definition <see cref="ToJson"/> has written. It has the same <see cref="Space"/>.</summary>
    /// <param name="utf8Json">The JSON, at most 1 MB. A value that is missing or not known is an error, not a default.</param>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingModelInvalid"/> with the reason <c>definition</c>: it is damaged, of a newer version or not valid.
    /// </exception>
    public static OnnxEmbeddingModel Parse(ReadOnlySpan<byte> utf8Json) => ModelDefinitionFile.Read(utf8Json);

    /// <summary>What the variant adds to the id. Nothing without one: applications have stored that id.</summary>
    private string VariantSuffix() => SpaceVariant switch
    {
        null => "",
        { Length: > 0 and <= 64 } variant when variant.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') => $"-{variant}",
        _ => throw new ArgumentException("A space variant has 1 to 64 letters, digits, '.', '-' or '_'."),
    };

    /// <summary>
    /// What <see cref="TokenizerIds"/> adds to the id. Nothing unless <see cref="DistinguishTokenizerIdsInSpace"/> opted in: applications that
    /// have not opted in have stored the id without it.
    /// </summary>
    private string TokenizerIdsSuffix() => DistinguishTokenizerIdsInSpace ? $"-ids{(int)TokenizerIds}" : "";

    internal void Validate()
    {
        _ = Space;
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxInputTokens, 8);
        if (!Enum.IsDefined(TokenizerIds))
        {
            throw new ArgumentException("The choice of the token ids is not known.");
        }
        if (CutDimensions is { } cut && !ShorterDimensions.Contains(cut))
        {
            throw new ArgumentException("The model was not trained for the chosen vector length.");
        }
        foreach (var file in new[] { ModelFile, TokenizerFile })
        {
            if (string.IsNullOrWhiteSpace(file) || file is "." or ".." || file.AsSpan().IndexOfAny("/\\:") >= 0)
            {
                throw new ArgumentException("A model file must be a plain file name.");
            }
        }
        if (WeightFiles is null || !WeightFiles.All(PlainFileName.IsValid))
        {
            throw new ArgumentException("A weight file must be a plain file name.");
        }
    }
}

/// <summary>The embedding models of ContextIndex. The ids are those of its model catalog.</summary>
public static class OnnxEmbeddingModels
{
    private const string GemmaRevision = "5090578d9565bb06545b4552f76e6bc2c93e4a66";
    private const string E5Revision = "761b726dd34fb83930e26aab4e9ac3899aa1fa78";

    /// <summary>All models, the small default model first.</summary>
    public static IReadOnlyList<OnnxEmbeddingModel> All { get; } =
    [
        E5("multilingual-e5-small", "int8"),
        E5("multilingual-e5-small-fp16", "float16"),
        Gemma("embeddinggemma-300m", "int4"),
        Gemma("embeddinggemma-300m-fp32", "float32"),
        new()
        {
            Id = "qwen3-embedding-0.6b",
            Revision = "c25a394dd583836952667c12f008335071b3f43d",
            ModelDimensions = 1024,
            MaxInputTokens = 1024,
            Pooling = EmbeddingPooling.LastToken,
            QueryPrefix = "Instruct: Given a search query, retrieve relevant passages that answer the query\nQuery:",
            ShorterDimensions = [768, 512, 256, 128],
        },
        new()
        {
            Id = "bge-m3",
            Revision = "5617a9f61b028005a4858fdac845db406aefb181",
            ModelDimensions = 1024,
            MaxInputTokens = 1024,
            Pooling = EmbeddingPooling.Cls,
        },
        new()
        {
            Id = "snowflake-arctic-embed-l-v2.0",
            Revision = "ac6544c8a46e00af67e330e85a9028c66b8cfd9a",
            ModelDimensions = 1024,
            MaxInputTokens = 1024,
            Pooling = EmbeddingPooling.Cls,
            QueryPrefix = "query: ",
            ShorterDimensions = [256],
        },
    ];

    /// <summary>The model with this id, or null.</summary>
    public static OnnxEmbeddingModel? Find(string id) => All.FirstOrDefault(model => model.Id == id);

    private static OnnxEmbeddingModel E5(string id, string? precision = null) => new()
    {
        Id = id,
        Revision = E5Revision,
        ModelDimensions = 384,
        Pooling = EmbeddingPooling.Mean,
        QueryPrefix = "query: ",
        PassagePrefix = "passage: ",
        Precision = precision,
    };

    private static OnnxEmbeddingModel Gemma(string id, string? precision = null) => new()
    {
        Id = id,
        Revision = GemmaRevision,
        ModelDimensions = 768,
        MaxInputTokens = 1024,
        Pooling = EmbeddingPooling.Model,
        QueryPrefix = "task: search result | query: ",
        PassagePrefix = "title: none | text: ",
        ShorterDimensions = [512, 256, 128],
        Precision = precision,
    };
}

/// <summary>
/// Models in one folder each below a root folder: <c>&lt;root&gt;/&lt;model id&gt;/</c>. Other applications may use the root at the same time:
/// <see cref="OpenModelAsync"/> compares the files with the checksums in the <c>model.json</c> of the installer before every load, and keeps
/// them unchanged while the model is loaded. A folder without that record has no known checksums; its files are only kept unchanged. The
/// record of another installer comes from <see cref="IModelFileRecords"/>.
/// </summary>
public sealed class FolderModelSource : IEmbeddingModelSource
{
    private const string RecordFile = "model.json";

    private readonly string _root;
    private readonly IModelFileRecords? _records;

    /// <summary>Creates a source over a root folder, which need not exist yet.</summary>
    public FolderModelSource(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
    }

    /// <summary>
    /// Creates a source over a root folder whose models another installer recorded. A model without a record there is checked against its
    /// <c>model.json</c>, as with the other constructor.
    /// </summary>
    public FolderModelSource(string root, IModelFileRecords records) : this(root)
    {
        ArgumentNullException.ThrowIfNull(records);
        _records = records;
    }

    /// <inheritdoc/>
    public ValueTask<string?> FindModelFolderAsync(string modelId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsPlainName(modelId))
        {
            return ValueTask.FromResult<string?>(null);
        }
        var folder = Path.Combine(_root, modelId);
        if (!Directory.Exists(folder) && Directory.Exists(_root))
        {
            // A folder copied by hand can differ in capitals, which counts on Linux and on some macOS volumes.
            folder = Directory.EnumerateDirectories(_root)
                .Where(path => string.Equals(Path.GetFileName(path), modelId, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .FirstOrDefault() ?? folder;
        }
        return ValueTask.FromResult(Directory.Exists(folder) ? folder : null);
    }

    /// <summary>Opens the model for loading; reads all its files to compare the checksums.</summary>
    /// <exception cref="EmbeddingException">
    /// A file is missing, changed or not readable, or the record has a path outside the folder, no SHA-256 or no size
    /// (<see cref="EngineMessageCodes.EmbeddingModelInvalid"/>). Installing the model again repairs it.
    /// </exception>
    public async ValueTask<ModelFolderLease?> OpenModelAsync(string modelId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        if (!IsPlainName(modelId))
        {
            return null;
        }
        // The installer names its locks by the id, which has no capitals.
        var use = await ModelFolderUse.BeginAsync(_root, modelId.ToLowerInvariant(), cancellationToken);
        var opened = false;
        try
        {
            if (await FindModelFolderAsync(modelId, cancellationToken) is not { } folder)
            {
                return null;
            }
            var files = await ReadRecordAsync(modelId, folder, cancellationToken);
            if (files is null)
            {
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    use.TryAdd(file);
                }
            }
            else
            {
                foreach (var (path, sha256, sizeBytes) in files)
                {
                    if (!await use.AddAsync(Path.Combine(folder, path), sha256, sizeBytes, cancellationToken))
                    {
                        throw Invalid("checksum");
                    }
                }
            }
            opened = true;
            return new ModelFolderLease(folder, files?.Select(file => file.Path).ToHashSet(StringComparer.Ordinal), use);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Invalid("not readable", exception);
        }
        finally
        {
            if (!opened)
            {
                use.Dispose();
            }
        }
    }

    // Only plain names: an id can never lead out of the root folder.
    private static bool IsPlainName(string id) =>
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') && !id.StartsWith('.') && !id.EndsWith('.');

    /// <summary>The recorded files, all of them valid; null when nobody recorded the model.</summary>
    private async ValueTask<IReadOnlyList<ModelFileRecord>?> ReadRecordAsync(string modelId, string folder, CancellationToken cancellationToken)
    {
        var files = (_records is null ? null : await _records.ReadAsync(modelId, folder, cancellationToken))
            ?? await ReadInstallerRecordAsync(Path.Combine(folder, RecordFile), cancellationToken);
        // A copy: what is checked here is what is opened, whatever the application does with its list.
        ModelFileRecord[]? copy = files is null ? null : [.. files];
        return copy is null || copy.All(ModelFileCheck.IsValid) ? copy : throw Invalid("record");
    }

    /// <summary>The files in a <c>model.json</c>; null when there is none or it is the file of another application.</summary>
    private static async ValueTask<IReadOnlyList<ModelFileRecord>?> ReadInstallerRecordAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            using var record = JsonDocument.Parse(await File.ReadAllBytesAsync(path, cancellationToken));
            if (record.RootElement.ValueKind != JsonValueKind.Object || !record.RootElement.TryGetProperty("model", out var model))
            {
                return null;
            }
            return [.. model.GetProperty("files").EnumerateArray().Select(file => new ModelFileRecord(
                file.GetProperty("path").GetString() ?? "", file.GetProperty("sha256").GetString() ?? "", file.GetProperty("sizeBytes").GetInt64()))];
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw Invalid("record", exception);
        }
    }

    private static EmbeddingException Invalid(string reason, Exception? innerException = null) =>
        new(EngineMessage.Create(EngineMessageCodes.EmbeddingModelInvalid, ("Reason", reason)), innerException);
}
