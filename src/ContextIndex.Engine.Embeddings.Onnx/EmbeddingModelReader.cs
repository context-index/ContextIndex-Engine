// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ContextIndex.Engine.Embeddings.Onnx.Tokenizers;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>What an application knows better than the files of a model. A value here wins over what they say.</summary>
public sealed record EmbeddingModelReaderOptions
{
    /// <summary>The name of the graph file in the folder.</summary>
    public string ModelFile { get; init; } = "model.onnx";

    /// <summary>The length of the vectors.</summary>
    public int? Dimensions { get; init; }

    /// <summary>How token states become a vector.</summary>
    public EmbeddingPooling? Pooling { get; init; }

    /// <summary>
    /// The token limit, at least 8. Models can state thousands of tokens; a lower limit saves time and memory, which grow with its square.
    /// </summary>
    public int? MaxInputTokens { get; init; }

    /// <summary>The text put before a query.</summary>
    public string? QueryPrefix { get; init; }

    /// <summary>The text put before a passage.</summary>
    public string? PassagePrefix { get; init; }

    /// <summary>
    /// The <see cref="OnnxEmbeddingModel.SpaceVariant"/>. Null: the name of <see cref="ModelFile"/> without its ending, and none for
    /// <c>model.onnx</c>, because two files of one repository have the same revision but other vectors. An installer that renames the file to
    /// <c>model.onnx</c> hides that difference, so its application sets a variant here.
    /// </summary>
    public string? SpaceVariant { get; init; }
}

/// <summary>What <see cref="EmbeddingModelReader"/> found out about a model.</summary>
/// <param name="Model">The definition, or null when a finding is <see cref="EmbeddingFindingLevel.Blocked"/>: the model cannot work.</param>
/// <param name="Findings">Where each part of the definition comes from, and what is in the way.</param>
public sealed record EmbeddingModelReading(OnnxEmbeddingModel? Model, IReadOnlyList<EmbeddingModelFinding> Findings);

/// <summary>One thing that was found out about a model.</summary>
/// <param name="Aspect">What it is about.</param>
/// <param name="Level">Whether it was read, assumed or is in the way.</param>
/// <param name="Value">
/// What was read or assumed, or what is in the way, in English or as the files name it; null when there is nothing to say. For people, not for
/// code: the wording can change. It can hold text of a stranger, at most about 200 characters without control characters.
/// </param>
public sealed record EmbeddingModelFinding(EmbeddingModelAspect Aspect, EmbeddingFindingLevel Level, string? Value);

/// <summary>How sure a finding is.</summary>
public enum EmbeddingFindingLevel
{
    /// <summary>The files or the options say it.</summary>
    Read = 0,

    /// <summary>
    /// The files do not say it, and the usual value was taken, or the engine leaves out a small step they ask for. The model runs, but its
    /// results can be poor without any error. Show it before an index is built.
    /// </summary>
    Assumed = 1,

    /// <summary>The model cannot work with it.</summary>
    Blocked = 2,
}

/// <summary>What a finding is about.</summary>
public enum EmbeddingModelAspect
{
    /// <summary>What the graph wants to be fed.</summary>
    Inputs = 0,

    /// <summary>The output the vectors come from.</summary>
    Outputs = 1,

    /// <summary>The operators of the graph.</summary>
    Operators = 2,

    /// <summary>The files next to the graph that hold its weights.</summary>
    WeightFiles = 3,

    /// <summary>The tokenizer.</summary>
    Tokenizer = 4,

    /// <summary>How token states become a vector.</summary>
    Pooling = 5,

    /// <summary>A layer between the pooling and the finished vector.</summary>
    Projection = 6,

    /// <summary>The length of the vectors.</summary>
    Dimensions = 7,

    /// <summary>The token limit.</summary>
    TokenLimit = 8,

    /// <summary>The texts before queries and passages.</summary>
    Prefixes = 9,

    /// <summary>What happens to the pooled vector.</summary>
    Normalization = 10,

    /// <summary>The number format of the weights.</summary>
    Precision = 11,
}

/// <summary>
/// Reads the definition of an embedding model from its own files: the ONNX graph, <c>tokenizer.json</c> and the small JSON files that
/// repositories in the layout of Sentence Transformers have.
/// </summary>
/// <remarks>
/// The files come from strangers. They are read as data only: no code of a repository is run, no weights are loaded, and size, depth and
/// count are limited. Whether the model really works is shown by <see cref="OnnxEmbeddingSession.OpenAsync(OnnxEmbeddingModel, ModelFolderLease, IExecutionProviderModule, IEmbeddingTokenizer, CancellationToken)"/>
/// and <see cref="OnnxEmbeddingSession.ComputeProbes"/>. Store the definition with <see cref="OnnxEmbeddingModel.ToJson"/> and do not read it
/// again for an index that exists: a later version may read a file better, which gives another <see cref="VectorSpace"/>.
/// </remarks>
public static class EmbeddingModelReader
{
    /// <summary>Reads the files of one model. Nothing is downloaded, and no native library is needed.</summary>
    /// <param name="folder">
    /// The folder with the graph and <c>tokenizer.json</c>, and, where the repository has them, <c>config.json</c>, <c>modules.json</c>,
    /// <c>sentence_bert_config.json</c>, <c>config_sentence_transformers.json</c>, <c>tokenizer_config.json</c> and <c>1_Pooling/config.json</c>.
    /// One that is missing leads to an assumption. The weight files need not be there yet: <see cref="OnnxEmbeddingModel.WeightFiles"/> says
    /// which ones the graph needs.
    /// </param>
    /// <param name="modelId">The <see cref="OnnxEmbeddingModel.Id"/>: the name your <see cref="IEmbeddingModelSource"/> knows the model by.</param>
    /// <param name="revision">The exact version of the files, for example the commit of the repository.</param>
    /// <param name="options">What the application knows better.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <exception cref="ArgumentException">The id, the revision or an option is not valid.</exception>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingModelMissing"/>: the graph file does not exist.
    /// <see cref="EngineMessageCodes.EmbeddingModelInvalid"/>: a file is damaged, too large or not readable, so nothing can be said about the
    /// model. The reason is <c>model</c> for the graph, <c>text</c> for a text with half a character, and otherwise names the file.
    /// </exception>
    public static Task<EmbeddingModelReading> ReadAsync(
        string folder, string modelId, string revision, EmbeddingModelReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(modelId);
        ArgumentNullException.ThrowIfNull(revision);
        options ??= new EmbeddingModelReaderOptions();
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ModelFile, nameof(options));
        if (options.Pooling is { } pooling && !Enum.IsDefined(pooling))
        {
            throw new ArgumentOutOfRangeException(nameof(options), pooling, "Unknown pooling.");
        }
        // With placeholders for what the files say, so that the names and the options are checked before anything is read.
        var draft = new OnnxEmbeddingModel
        {
            Id = modelId, Revision = revision, ModelDimensions = options.Dimensions ?? 1, Pooling = options.Pooling ?? EmbeddingPooling.Mean,
            MaxInputTokens = options.MaxInputTokens ?? ModelFacts.UsualTokenLimit, QueryPrefix = options.QueryPrefix ?? "",
            PassagePrefix = options.PassagePrefix ?? "", ModelFile = options.ModelFile, SpaceVariant = options.SpaceVariant ?? VariantOf(options.ModelFile),
        };
        draft.Validate();
        return Task.Run(() => new ModelFacts(Path.GetFullPath(folder), draft, options).Read(cancellationToken), cancellationToken);
    }

    /// <summary>The name of the graph file without its ending; with a checksum when it has characters a variant cannot have.</summary>
    private static string? VariantOf(string modelFile)
    {
        if (modelFile.Equals("model.onnx", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var name = modelFile.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase) ? modelFile[..^5] : modelFile;
        string plain = new([.. name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_').Take(55)]);
        return plain.Length > 0 && plain == name ? name : $"{plain}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(modelFile)))[..8]}";
    }
}

/// <summary>One reading: the files of a model, what they say, and the findings so far.</summary>
internal sealed class ModelFacts(string folder, OnnxEmbeddingModel draft, EmbeddingModelReaderOptions options)
{
    public const int UsualTokenLimit = 512;

    private const int MaxJsonBytes = 1_000_000;

    /// <summary>It can repeat all added tokens: that of Gemma has more than 1 MB.</summary>
    private const int MaxTokenizerConfigBytes = 8_000_000;

    /// <summary>Twice the largest known one (Gemma, 33 MB).</summary>
    private const int MaxTokenizerBytes = 64 * 1024 * 1024;
    private const int MaxVocabulary = 2_000_000;

    /// <summary>Each of them is looked for in every text. Known models have some thousands.</summary>
    private const int MaxAddedTokens = 100_000;
    private const int MaxWeightFiles = 1000;
    private const int MaxPrefixLength = 4_000;
    private const int MaxDimensions = 65_536;
    private const int MaxTokenLimit = 1_000_000;
    private const int MaxValueLength = 200;
    private const int MaxListed = 10;

    private const string TokenizerFile = "tokenizer.json";
    private const string ModulesFile = "modules.json";

    private readonly List<EmbeddingModelFinding> _findings = [];

    public EmbeddingModelReading Read(CancellationToken cancellationToken)
    {
        try
        {
            return ReadFiles(cancellationToken);
        }
        catch (InvalidOperationException exception)
        {
            // Half a character in a text: valid JSON that has no value.
            throw Invalid("text", exception);
        }
    }

    private EmbeddingModelReading ReadFiles(CancellationToken cancellationToken)
    {
        var graph = ReadGraph(cancellationToken);
        var config = ReadJson("config.json");
        var sentence = ReadJson("sentence_bert_config.json");
        var modules = Modules();
        var pooling = ReadJson("config.json", modules.PoolingFolder);
        cancellationToken.ThrowIfCancellationRequested();

        CheckInputs(graph);
        Add(EmbeddingModelAspect.Operators, graph.ForeignOperators.Count == 0 ? EmbeddingFindingLevel.Read : EmbeddingFindingLevel.Blocked,
            graph.ForeignOperators.Count == 0 ? null : List(graph.ForeignOperators));
        CheckWeightFiles(graph);
        CheckTokenizer(Flag(sentence, "do_lower_case"));
        cancellationToken.ThrowIfCancellationRequested();

        var (query, passage) = Prefixes();
        var (chosen, output) = ChoosePooling(graph, modules, pooling, hasPrefix: query.Length + passage.Length > 0);
        var dimensions = Dimensions(output, modules, pooling, config, chosen);
        var limit = TokenLimit(sentence, config);
        Add(EmbeddingModelAspect.Normalization, modules.Normalizes ? EmbeddingFindingLevel.Read : EmbeddingFindingLevel.Assumed, nameof(EmbeddingNormalization.L2));
        if (graph.Precision is { } precision)
        {
            Add(EmbeddingModelAspect.Precision, EmbeddingFindingLevel.Read, precision);
        }

        IReadOnlyList<EmbeddingModelFinding> findings = [.. _findings.OrderBy(finding => finding.Aspect)];
        if (findings.Any(finding => finding.Level == EmbeddingFindingLevel.Blocked))
        {
            return new EmbeddingModelReading(null, findings);
        }
        var model = draft with
        {
            ModelDimensions = dimensions, Pooling = chosen, MaxInputTokens = limit, QueryPrefix = query, PassagePrefix = passage,
            WeightFiles = graph.WeightFiles.Count == 0 ? [] : [.. graph.WeightFiles], Precision = graph.Precision,
        };
        model.Validate();
        return new EmbeddingModelReading(model, findings);
    }

    private OnnxGraphFile ReadGraph(CancellationToken cancellationToken)
    {
        var path = Path.Combine(folder, draft.ModelFile);
        if (!File.Exists(path))
        {
            throw new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingModelMissing));
        }
        try
        {
            return OnnxGraphFile.Read(path, cancellationToken);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw Invalid("model", exception);
        }
    }

    private void CheckInputs(OnnxGraphFile graph)
    {
        var names = graph.Inputs.Select(input => input.Name).ToList();
        var blocked = graph.Inputs.Where(input => !ModelSession.IsPastInput(input.Name) && Problem(input) is not null)
            .Select(input => $"{input.Name}: {Problem(input)}").ToList();
        if (!names.Contains("input_ids"))
        {
            blocked.Add("input_ids: missing");
        }
        if (blocked.Count > 0)
        {
            Add(EmbeddingModelAspect.Inputs, EmbeddingFindingLevel.Blocked, List(blocked));
            return;
        }
        Add(EmbeddingModelAspect.Inputs, EmbeddingFindingLevel.Read, List([.. names.Where(ModelSession.IsTokenInput)]));
    }

    private static string? Problem(GraphValue input) =>
        !ModelSession.IsTokenInput(input.Name) ? "unknown"
        : input.ElementType != OnnxGraphFile.Int64Type ? "not int64"
        : input.Shape is null ? null
        : input.Shape.Length != 2 ? "not texts by tokens"
        // Every call has another number of texts and tokens.
        : input.Shape.Any(size => size is not null) ? "fixed size"
        : null;

    private void CheckWeightFiles(OnnxGraphFile graph)
    {
        var bad = graph.WeightFiles.Where(name => !PlainFileName.IsValid(name)).ToList();
        if (bad.Count > 0 || graph.WeightFiles.Count > MaxWeightFiles)
        {
            Add(EmbeddingModelAspect.WeightFiles, EmbeddingFindingLevel.Blocked, bad.Count > 0 ? List(bad) : "too many");
            return;
        }
        Add(EmbeddingModelAspect.WeightFiles, EmbeddingFindingLevel.Read, graph.WeightFiles.Count == 0 ? null : List([.. graph.WeightFiles]));
    }

    private void CheckTokenizer(bool lowersCase)
    {
        try
        {
            using var document = Parse(Path.Combine(folder, TokenizerFile), MaxTokenizerBytes, maxDepth: 256);
            if (document is null)
            {
                Add(EmbeddingModelAspect.Tokenizer, EmbeddingFindingLevel.Blocked, $"{TokenizerFile} is missing");
                return;
            }
            var root = document.RootElement;
            CheckVocabulary(root);
            var tokenizer = EmbeddingTokenizer.FromJson(root);
            var leftOut = tokenizer is UnigramTokenizer unigram ? UnigramSteps.Check(root, unigram) : [];
            Add(EmbeddingModelAspect.Tokenizer, EmbeddingFindingLevel.Read, EmbeddingTokenizer.ModelType(root));
            if (lowersCase)
            {
                leftOut.Add("do_lower_case");
            }
            if (leftOut.Count > 0)
            {
                Add(EmbeddingModelAspect.Tokenizer, EmbeddingFindingLevel.Assumed, $"without {List(leftOut)}");
            }
        }
        catch (Exception exception) when (exception is not (IOException or UnauthorizedAccessException) && EmbeddingTokenizer.IsInvalidFile(exception))
        {
            Add(EmbeddingModelAspect.Tokenizer, EmbeddingFindingLevel.Blocked, exception is InvalidDataException ? exception.Message : "damaged");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Invalid(TokenizerFile, exception);
        }
    }

    /// <summary>Counted before the tables are built: they need many times the memory of the file.</summary>
    private static void CheckVocabulary(JsonElement root)
    {
        if (Count(root, "added_tokens") > MaxAddedTokens
            || (root.TryGetProperty("model", out var model) && (Count(model, "vocab") > MaxVocabulary || Count(model, "merges") > MaxVocabulary)))
        {
            throw new InvalidDataException("The vocabulary is too large.");
        }
    }

    private static int Count(JsonElement element, string name) =>
        !element.TryGetProperty(name, out var list) ? 0
        : list.ValueKind == JsonValueKind.Array ? list.GetArrayLength()
        : list.ValueKind == JsonValueKind.Object ? list.GetPropertyCount()
        : 0;

    private (string Query, string Passage) Prefixes()
    {
        var file = ReadJson("config_sentence_transformers.json");
        var prompts = file is { } root && root.TryGetProperty("prompts", out var found) && found.ValueKind == JsonValueKind.Object ? found : (JsonElement?)null;
        // The names Sentence Transformers looks for, then those of other families (nomic: "search_query"/"search_document"; Stella,
        // for example dunzhang/stella_en_1.5B_v5: "s2p_query", sentence-to-passage retrieval, no passage prompt of its own; Jina
        // Embeddings v3: "retrieval.query"/"retrieval.passage", one of several task prompts it keeps, the other task prompts of
        // which do not apply to search), then the prompt it uses for every text.
        var usual = Text(file, "default_prompt_name") is { } name ? Text(prompts, name) : null;
        var query = options.QueryPrefix ?? Text(prompts, "query") ?? Text(prompts, "search_query") ?? Text(prompts, "s2p_query")
            ?? Text(prompts, "retrieval.query") ?? usual ?? "";
        var passage = options.PassagePrefix ?? Text(prompts, "document") ?? Text(prompts, "passage") ?? Text(prompts, "corpus")
            ?? Text(prompts, "search_document") ?? Text(prompts, "retrieval.passage") ?? usual ?? "";
        if (Math.Max(query.Length, passage.Length) > MaxPrefixLength)
        {
            Add(EmbeddingModelAspect.Prefixes, EmbeddingFindingLevel.Blocked, "too long");
            return ("", "");
        }
        // Two empty prompts say nothing: Sentence Transformers writes them when nobody has set any.
        var known = query.Length + passage.Length > 0 || (options.QueryPrefix is not null && options.PassagePrefix is not null);
        Add(EmbeddingModelAspect.Prefixes, known ? EmbeddingFindingLevel.Read : EmbeddingFindingLevel.Assumed,
            known ? $"query \"{Clean(query, MaxValueLength / 2)}\", passage \"{Clean(passage, MaxValueLength / 2)}\"" : "none");
        return (query, passage);
    }

    /// <summary>The pooling and its output. When there is none, a finding says so, and the result is not used.</summary>
    private (EmbeddingPooling Pooling, GraphValue? Output) ChoosePooling(OnnxGraphFile graph, ModuleList modules, JsonElement? config, bool hasPrefix)
    {
        var states = Find(graph, EmbeddingPooling.Mean);
        var sentence = Find(graph, EmbeddingPooling.Model);
        var (declared, text) = Declared(config);
        var level = EmbeddingFindingLevel.Read;
        EmbeddingPooling chosen;
        if (options.Pooling is { } wanted)
        {
            chosen = wanted;
        }
        else if (declared == EmbeddingPooling.Mean && hasPrefix && config is { } settings && settings.TryGetProperty("include_prompt", out var include)
            && include.ValueKind == JsonValueKind.False)
        {
            Add(EmbeddingModelAspect.Pooling, EmbeddingFindingLevel.Blocked, "Mean without the tokens of the prefix");
            return (EmbeddingPooling.Mean, null);
        }
        else if (modules.Projections.Count == 0 && declared is not null && states is not null)
        {
            chosen = declared.Value;
        }
        else if (sentence is not null)
        {
            chosen = EmbeddingPooling.Model;
        }
        else if (declared is null && text is not null)
        {
            Add(EmbeddingModelAspect.Pooling, EmbeddingFindingLevel.Blocked, text);
            return (EmbeddingPooling.Mean, null);
        }
        else
        {
            chosen = declared ?? EmbeddingPooling.Mean;
            level = declared is null ? EmbeddingFindingLevel.Assumed : level;
        }
        Add(EmbeddingModelAspect.Pooling, level, chosen.ToString());

        var output = chosen == EmbeddingPooling.Model ? sentence : states;
        Add(EmbeddingModelAspect.Outputs, output is null ? EmbeddingFindingLevel.Blocked : EmbeddingFindingLevel.Read,
            output?.Name ?? $"none that fits: {List([.. graph.Outputs.Select(value => value.Name)])}");
        if (modules.Projections.Count > 0)
        {
            var fits = chosen == EmbeddingPooling.Model && (modules.ProjectedDimensions is not { } expected || output?.Shape?[^1] is not { } actual || expected == actual);
            Add(EmbeddingModelAspect.Projection, fits ? EmbeddingFindingLevel.Read : EmbeddingFindingLevel.Blocked, List(modules.Projections));
        }
        return (chosen, output);
    }

    /// <summary>The output the session would take, when it has the type and the shape the session can read.</summary>
    private static GraphValue? Find(OnnxGraphFile graph, EmbeddingPooling pooling)
    {
        string name;
        try
        {
            name = ModelSession.SelectOutput(pooling, [.. graph.Outputs.Select(value => value.Name)]);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        var output = graph.Outputs.First(value => value.Name == name);
        return output.ElementType is OnnxGraphFile.FloatType or OnnxGraphFile.Float16Type
            && (output.Shape is null || output.Shape.Length == (pooling == EmbeddingPooling.Model ? 2 : 3)) ? output : null;
    }

    /// <summary>What the settings of the pooling say: one the engine has, or the name of another one. Neither when they say nothing.</summary>
    private static (EmbeddingPooling? Pooling, string? Text) Declared(JsonElement? config)
    {
        if (config is not { } settings)
        {
            return (null, null);
        }
        var modes = new List<string>();
        foreach (var setting in settings.EnumerateObject())
        {
            if (setting.Name == "pooling_mode" && setting.Value.ValueKind == JsonValueKind.String)
            {
                modes.Add(setting.Value.GetString()!);
            }
            else if (setting.Name == "pooling_mode" && setting.Value.ValueKind == JsonValueKind.Array)
            {
                modes.AddRange(setting.Value.EnumerateArray().Select(mode => mode.ToString()));
            }
            else if (setting.Name.StartsWith("pooling_mode_", StringComparison.Ordinal) && setting.Value.ValueKind == JsonValueKind.True)
            {
                modes.Add(setting.Name["pooling_mode_".Length..]);
            }
        }
        return modes switch
        {
            [] => (null, null),
            ["mean" or "mean_tokens"] => (EmbeddingPooling.Mean, null),
            ["cls" or "cls_token"] => (EmbeddingPooling.Cls, null),
            ["lasttoken"] => (EmbeddingPooling.LastToken, null),
            _ => (null, List(modes)),
        };
    }

    private int Dimensions(GraphValue? output, ModuleList modules, JsonElement? pooling, JsonElement? config, EmbeddingPooling chosen)
    {
        var isProjected = modules.Projections.Count > 0;
        // With a layer in between, the length of the token states says nothing about the vector.
        var found = options.Dimensions ?? output?.Shape?[^1]
            ?? (isProjected && chosen == EmbeddingPooling.Model
                ? modules.ProjectedDimensions
                : Number(pooling, "word_embedding_dimension") ?? Number(pooling, "embedding_dimension")
                    ?? Number(config, "hidden_size") ?? Number(config, "dim") ?? Number(config, "d_model") ?? Number(config, "n_embd"));
        if (found is not (> 0 and <= MaxDimensions))
        {
            Add(EmbeddingModelAspect.Dimensions, EmbeddingFindingLevel.Blocked, found is null ? "unknown" : Invariant(found.Value));
            return 1;
        }
        Add(EmbeddingModelAspect.Dimensions, EmbeddingFindingLevel.Read, Invariant(found.Value));
        return (int)found.Value;
    }

    private int TokenLimit(JsonElement? sentence, JsonElement? config)
    {
        // As Sentence Transformers does: its own limit, otherwise the smaller one of the tokenizer and of the model.
        var positions = Limit(config, "max_position_embeddings");
        if (positions is > 2 && Text(config, "model_type") is "roberta" or "xlm-roberta" or "xlm-roberta-xl" or "camembert" or "mpnet")
        {
            positions -= 2; // Their positions begin behind the one for the padding.
        }
        var tokenizer = Limit(ReadJson("tokenizer_config.json", maxBytes: MaxTokenizerConfigBytes), "model_max_length");
        var found = options.MaxInputTokens ?? Limit(sentence, "max_seq_length")
            ?? (positions is { } a && tokenizer is { } b ? Math.Min(a, b) : positions ?? tokenizer);
        if (found < 8)
        {
            Add(EmbeddingModelAspect.TokenLimit, EmbeddingFindingLevel.Blocked, Invariant(found.Value));
            return UsualTokenLimit;
        }
        Add(EmbeddingModelAspect.TokenLimit, found is null ? EmbeddingFindingLevel.Assumed : EmbeddingFindingLevel.Read, Invariant(found ?? UsualTokenLimit));
        return found ?? UsualTokenLimit;
    }

    /// <summary>A limit; tokenizers without one state a number with thirty digits.</summary>
    private static int? Limit(JsonElement? element, string name) => Number(element, name) is <= MaxTokenLimit and var limit ? limit : null;

    /// <summary>The steps of the model as Sentence Transformers lists them.</summary>
    private sealed record ModuleList(string PoolingFolder, IReadOnlyList<string> Projections, int? ProjectedDimensions, bool Normalizes);

    private ModuleList Modules()
    {
        using var document = ReadDocument(ModulesFile, Path.Combine(folder, ModulesFile), MaxJsonBytes);
        var poolingFolder = "1_Pooling";
        var projections = new List<string>();
        int? projected = null;
        var normalizes = false;
        if (document is null)
        {
            return new ModuleList(poolingFolder, projections, projected, normalizes);
        }
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw Invalid(ModulesFile);
        }
        foreach (var module in document.RootElement.EnumerateArray())
        {
            // The class name; the packages before it have changed over time.
            var type = (module.ValueKind == JsonValueKind.Object ? Text(module, "type") : null)?.Split('.')[^1] ?? throw Invalid(ModulesFile);
            switch (type)
            {
                case "Transformer" or "Dropout":
                    break;
                case "Pooling":
                    poolingFolder = Folder(module);
                    break;
                case "Normalize":
                    normalizes = true;
                    break;
                case "Dense":
                    projections.Add(type);
                    projected = Number(ReadJson("config.json", Folder(module)), "out_features");
                    break;
                default:
                    projections.Add(type);
                    projected = null;
                    break;
            }
        }
        return new ModuleList(poolingFolder, projections, projected, normalizes);
    }

    private static string Folder(JsonElement module) => Text(module, "path") is { } path && PlainFileName.IsValid(path) ? path : throw Invalid(ModulesFile);

    /// <summary>The object in a small JSON file, or null when there is no such file.</summary>
    /// <param name="name">The name of the file.</param>
    /// <param name="subfolder">A plain name. A link instead of a folder could lead anywhere and is not followed.</param>
    /// <param name="maxBytes">The largest size.</param>
    private JsonElement? ReadJson(string name, string? subfolder = null, int maxBytes = MaxJsonBytes)
    {
        var inside = subfolder is null ? folder : Path.Combine(folder, subfolder);
        var label = subfolder is null ? name : $"{name} of a module";
        if (subfolder is not null && new DirectoryInfo(inside) is { Exists: true } directory && directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw Invalid(label);
        }
        using var document = ReadDocument(label, Path.Combine(inside, name), maxBytes);
        if (document is null)
        {
            return null;
        }
        return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : throw Invalid(label);
    }

    private static JsonDocument? ReadDocument(string label, string path, int maxBytes)
    {
        try
        {
            return Parse(path, maxBytes, maxDepth: 64);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw Invalid(label, exception);
        }
    }

    private static JsonDocument? Parse(string path, int maxBytes, int maxDepth)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        using var stream = File.OpenRead(path);
        if (stream.Length > maxBytes)
        {
            throw new InvalidDataException("The file is too large.");
        }
        // Never more than its length at the start, also when it grows meanwhile.
        var bytes = new byte[stream.Length];
        var json = bytes.AsMemory(0, stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false));
        return JsonDocument.Parse(json.Span.StartsWith(Encoding.UTF8.Preamble) ? json[Encoding.UTF8.Preamble.Length..] : json, new JsonDocumentOptions { MaxDepth = maxDepth });
    }

    private static string? Text(JsonElement? element, string name) =>
        element is { } value && value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    private static bool Flag(JsonElement? element, string name) => element is { } value && value.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True;

    private static int? Number(JsonElement? element, string name) =>
        element is { } value && value.TryGetProperty(name, out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var result) && result > 0
            ? result
            : null;

    private void Add(EmbeddingModelAspect aspect, EmbeddingFindingLevel level, string? value) =>
        _findings.Add(new EmbeddingModelFinding(aspect, level, value is null ? null : Clean(value, MaxValueLength)));

    private static string List(IReadOnlyList<string> values) =>
        string.Join(", ", values.Take(MaxListed).Select(value => Clean(value, 60))) + (values.Count > MaxListed ? ", …" : "");

    private static string Invariant(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Text of a stranger for a message: short, on one line, and without characters that hide or turn around what follows.</summary>
    private static string Clean(string value, int maxLength)
    {
        var text = new StringBuilder();
        foreach (var rune in value.EnumerateRunes())
        {
            if (text.Length >= maxLength)
            {
                return text.Append('…').ToString();
            }
            text.Append(Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator ? " " : rune.ToString());
        }
        return text.ToString();
    }

    private static EmbeddingException Invalid(string reason, Exception? innerException = null) =>
        new(EngineMessage.Create(EngineMessageCodes.EmbeddingModelInvalid, ("Reason", reason)), innerException);
}

/// <summary>
/// The steps of a Unigram tokenizer that <see cref="UnigramTokenizer"/> does not look at. It was made for the XLM-RoBERTa family and takes other
/// files, too, but would give other tokens than the model was trained with, without an error.
/// </summary>
internal static class UnigramSteps
{
    /// <summary>The steps that are left out and change little.</summary>
    /// <exception cref="InvalidDataException">A step is not supported.</exception>
    public static List<string> Check(JsonElement root, UnigramTokenizer tokenizer)
    {
        var leftOut = new List<string>();
        foreach (var step in Steps(root, "normalizer", "normalizers"))
        {
            switch (Type(step))
            {
                case "Precompiled":
                    break;
                // A ▁ is no white space: at the end of a text it would be a token of its own, and the engine folds to a space.
                case "Replace" when IsSpaceFolding(step) && tokenizer.SplitsAtWhitespace && step.GetProperty("content").GetString() == "▁":
                    leftOut.Add("Replace");
                    break;
                case "Replace" when IsSpaceFolding(step):
                    break;
                // Splitting at white space takes it away at the ends, too.
                case "Strip" when tokenizer.SplitsAtWhitespace:
                    break;
                case "Strip":
                    leftOut.Add("Strip");
                    break;
                case var other:
                    throw new InvalidDataException($"Unsupported normalizer '{other}' for a Unigram tokenizer.");
            }
        }
        var splits = false;
        foreach (var step in Steps(root, "pre_tokenizer", "pretokenizers"))
        {
            switch (Type(step))
            {
                case "WhitespaceSplit":
                    // Only in front of Metaspace does the tokenizer do it.
                    if (!tokenizer.SplitsAtWhitespace)
                    {
                        leftOut.Add("WhitespaceSplit");
                    }
                    break;
                case "Metaspace" when tokenizer.SplitsAtWhitespace
                    && (IsUsual(step, "prepend_scheme", "always") || IsUsual(step, "prepend_scheme", "first") || IsUsual(step, "prepend_scheme", "never")):
                    splits = true;
                    break;
                case "Metaspace" when IsUsual(step, "replacement", "▁") && !IsFalse(step, "add_prefix_space")
                    && (IsUsual(step, "prepend_scheme", "always") || IsUsual(step, "prepend_scheme", "first")):
                    splits = true;
                    if (IsFalse(step, "split"))
                    {
                        leftOut.Add("Metaspace without split");
                    }
                    break;
                case var other:
                    throw new InvalidDataException($"Unsupported pre-tokenizer '{other}' for a Unigram tokenizer.");
            }
        }
        if (!splits)
        {
            throw new InvalidDataException("A Unigram tokenizer without Metaspace is not supported.");
        }
        var (prefix, suffix) = BpeTokenizer.ParsePostProcessor(root.TryGetProperty("post_processor", out var post) ? post : default, []);
        if (prefix is not [var first] || suffix is not [var last] || first != tokenizer.BosId || last != tokenizer.EosId)
        {
            throw new InvalidDataException("A Unigram tokenizer without <s> before and </s> behind every text is not supported.");
        }
        if (root.GetProperty("model").TryGetProperty("byte_fallback", out var fallback) && fallback.ValueKind == JsonValueKind.True)
        {
            leftOut.Add("byte_fallback");
        }
        return leftOut;
    }

    private static IEnumerable<JsonElement> Steps(JsonElement root, string name, string listName) =>
        !root.TryGetProperty(name, out var step) || step.ValueKind != JsonValueKind.Object ? []
        : Type(step) == "Sequence" ? step.GetProperty(listName).EnumerateArray()
        : [step];

    private static string? Type(JsonElement step) => step.GetProperty("type").GetString();

    private static bool IsSpaceFolding(JsonElement step) =>
        step.GetProperty("pattern").TryGetProperty("Regex", out var pattern) && pattern.GetString() == " {2,}"
        && step.GetProperty("content").GetString() is " " or "▁";

    private static bool IsUsual(JsonElement step, string name, string usual) =>
        !step.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null || value.GetString() == usual;

    private static bool IsFalse(JsonElement step, string name) => step.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.False;
}
