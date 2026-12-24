// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>What the application asks the helper for. It goes through the standard input: a command line can be read by other users.</summary>
internal sealed record PreparationRequest
{
    /// <summary>Marks the lines of the helper on its standard output, where the libraries of a vendor write too.</summary>
    public required string Marker { get; init; }

    /// <summary><see cref="OnnxEmbeddingModel.ToJson"/>.</summary>
    public required string Model { get; init; }

    /// <summary>The folder with the files of the model; it is only read.</summary>
    public required string ModelFolder { get; init; }

    public required OnnxProviderTarget Target { get; init; }

    /// <summary>The shapes in the order of <see cref="FixedShapes.Of"/>.</summary>
    public required EmbeddingInputShape[] Shapes { get; init; }

    /// <summary>An empty folder. A shape gets the folder <see cref="ShapeFolder"/> in it, everything else goes to <see cref="WorkFolder"/>.</summary>
    public required string OutputFolder { get; init; }

    public required double MinProviderShare { get; init; }

    public required double MinCosine { get; init; }

    [JsonIgnore]
    public string WorkFolder => Path.Combine(OutputFolder, "work");

    [JsonIgnore]
    public string AnswerFile => Path.Combine(WorkFolder, "answer.json");

    /// <summary>The name of the folder for a shape, by its place in the list.</summary>
    public static string ShapeFolder(int place) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"s{place}");
}

/// <summary>What the helper found about one shape.</summary>
internal sealed record PreparedShapeFindings
{
    /// <summary>The provider compiled something, or keeps something in its cache. False: the other values are 0 or null.</summary>
    public required bool Compiled { get; init; }

    public required double CompileSeconds { get; init; }

    public required double RunSeconds { get; init; }

    public required double MinCosine { get; init; }

    public required double? ProviderShare { get; init; }
}

/// <summary>An error with its code and values.</summary>
internal sealed record StoredProblem(string Code, Dictionary<string, string> Values)
{
    private const int MaxLength = 100;

    /// <summary>The errors the preparation can have, with the names of their values. No other one is taken from the helper or from a file.</summary>
    private static readonly Dictionary<string, string[]> Known = new(StringComparer.Ordinal)
    {
        [EngineMessageCodes.EmbeddingPreparationFailed] = ["Reason"],
        [EngineMessageCodes.EmbeddingProviderLibraryFailed] = ["Reason"],
        [EngineMessageCodes.EmbeddingDeviceUnavailable] = ["Error"],
        [EngineMessageCodes.EmbeddingModelInvalid] = ["Reason"],
        [EngineMessageCodes.EmbeddingProbeTextsFailed] = ["Failed", "Total"],
        [EngineMessageCodes.EmbeddingModelMissing] = [],
        [EngineMessageCodes.EmbeddingRuntimeMissing] = [],
        [EngineMessageCodes.EmbeddingRuntimeTooOld] = ["Native", "Managed"],
    };

    public static StoredProblem Of(EngineMessage message) => new(message.Code, new(message.Args, StringComparer.Ordinal));

    /// <exception cref="InvalidDataException">The code is not known, or a value is missing, too many or not a plain word.</exception>
    public EngineMessage ToMessage()
    {
        if (!Known.TryGetValue(Code, out var names) || Values.Count != names.Length)
        {
            throw new InvalidDataException("The error is not known.");
        }
        return EngineMessage.Create(Known.Keys.First(code => code == Code), [.. names.Select(name =>
            Values.TryGetValue(name, out var value) && IsPlain(value) ? (name, (object)value) : throw new InvalidDataException("A value of the error is not valid."))]);
    }

    private static bool IsPlain([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? value) =>
        value is { Length: > 0 and <= MaxLength } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '`');
}

/// <summary>What the helper answers: the findings, up to the first shape that does not fit, or an error.</summary>
internal sealed record PreparationAnswer
{
    private const int MaxBytes = 1_000_000;

    public static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        WriteIndented = true,
        NewLine = "\n",
    };

    public required PreparedShapeFindings[] Shapes { get; init; }

    /// <summary>The smallest similarity of a text in two shapes; null: not all shapes were compared.</summary>
    public required double? ShapeCosine { get; init; }

    public required StoredProblem? Problem { get; init; }

    public static byte[] Write<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);

    /// <summary>Reads a file this class wrote; null when there is none.</summary>
    /// <exception cref="InvalidDataException">It is damaged.</exception>
    public static T? Read<T>(string path)
        where T : class
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[MaxBytes + 1];
            var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            return length <= MaxBytes && JsonSerializer.Deserialize<T>(bytes.AsSpan(0, length), Json) is { } value
                ? value
                : throw new InvalidDataException("The file is empty or too long.");
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or ArgumentException)
        {
            throw new InvalidDataException("The file is damaged.", exception);
        }
    }

    /// <summary>
    /// The result for these shapes. The helper has run the code of a vendor, so its answer is checked like other foreign data.
    /// </summary>
    /// <exception cref="InvalidDataException">The answer cannot be right.</exception>
    public ModelPreparation Judge(IReadOnlyList<EmbeddingInputShape> shapes, double minProviderShare, double minCosine)
    {
        if (ShapeCosine is not (null or (>= -1.001 and <= 1.001)))
        {
            throw new InvalidDataException("The findings are not possible.");
        }
        var prepared = ToShapes(Shapes, shapes);
        if (Problem is not null)
        {
            return new ModelPreparation(ModelPreparationState.Failed, prepared, Problem.ToMessage());
        }
        if (Shapes.Select(found => Refusal(found, minProviderShare, minCosine)).FirstOrDefault(reason => reason is not null) is { } refused)
        {
            return new ModelPreparation(ModelPreparationState.Unsuitable, prepared, Failure(refused));
        }
        if (Shapes.Length != shapes.Count || ShapeCosine is not { } cosine)
        {
            throw new InvalidDataException("A shape is missing.");
        }
        return cosine >= ModelSession.MinShapeCosine
            ? new ModelPreparation(ModelPreparationState.Ready, prepared, null)
            : new ModelPreparation(ModelPreparationState.Unsuitable, prepared, Failure("shapes"));
    }

    /// <summary>The findings for people.</summary>
    /// <exception cref="InvalidDataException">There are too many, or a value is not possible.</exception>
    public static PreparedShape[] ToShapes(PreparedShapeFindings[] findings, IReadOnlyList<EmbeddingInputShape> shapes) =>
        findings.Length <= shapes.Count && findings.All(IsPossible)
            ?
            [
                .. findings.Select((found, place) => new PreparedShape(
                    shapes[place], TimeSpan.FromSeconds(found.CompileSeconds), TimeSpan.FromSeconds(found.RunSeconds), found.MinCosine, found.ProviderShare)),
            ]
            : throw new InvalidDataException("The findings are not possible.");

    /// <summary>Why a shape does not fit; null when it does.</summary>
    public static string? Refusal(PreparedShapeFindings found, double minProviderShare, double minCosine) =>
        !found.Compiled ? "not-compiled"
        : !(found.MinCosine >= minCosine) ? "vectors"
        : found.ProviderShare < minProviderShare ? "provider-share"
        : null;

    public static EngineMessage Failure(string reason) =>
        EngineMessage.Create(EngineMessageCodes.EmbeddingPreparationFailed, ("Reason", reason));

    private static bool IsPossible(PreparedShapeFindings found) =>
        found is { CompileSeconds: >= 0 and < 1e7, RunSeconds: >= 0 and < 1e7, MinCosine: >= -1.001 and <= 1.001, ProviderShare: null or (>= 0 and <= 1) };
}
