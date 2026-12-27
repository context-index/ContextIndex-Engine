// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Models;

/// <summary>
/// The rules of a manifest. Ids and paths become names on the disk, so they are checked for every platform: a manifest that is valid on
/// one is valid on all, and no path leaves the folder of its model.
/// </summary>
internal static partial class ManifestRules
{
    public const string RecordFileName = "model.json";

    private const int MaxFiles = 1000;

    /// <summary>1 PiB. Far below the largest number, so that sums with the reserve of the disk never overflow.</summary>
    private const long MaxTotalBytes = 1L << 50;
    private const int MaxPathLength = 200;

    /// <summary>Far above every model.</summary>
    private const int MaxContextTokens = 100_000_000;
    private const int MaxModelDimension = 10_000;
    private const int MaxEmbeddingLength = 1_000_000;
    private const int MaxTextLanguages = 100;
    private const int MaxTextLength = 2000;

    public static bool IsValidId(string? id) => id is not null && Id().IsMatch(id) && IsValidName(id);

    /// <summary>A relative path with <c>/</c> between its parts that stays in its folder on every platform.</summary>
    public static bool IsValidPath(string? path) =>
        path is { Length: > 0 and <= MaxPathLength } && path.Split('/').All(IsValidName);

    public static bool IsValidRepository(string? repository) =>
        repository is not null && Repository().IsMatch(repository) && !repository.Contains("..", StringComparison.Ordinal);

    /// <summary>A short plain name: it is written into a file that other applications read.</summary>
    public static bool IsValidApplication(string name) => Application().IsMatch(name);

    public static bool IsCommit(string? revision) => revision is not null && Commit().IsMatch(revision);

    public static bool IsSha256(string? value) => value is not null && Sha256().IsMatch(value);

    public static void Check(ModelManifest manifest)
    {
        if (!IsValidId(manifest.Id))
        {
            throw ModelException.InvalidManifest("the id is not allowed");
        }
        if (string.IsNullOrWhiteSpace(manifest.EngineFormat))
        {
            throw ModelException.InvalidManifest("the engine format is missing");
        }
        if (manifest.Licence is null || string.IsNullOrWhiteSpace(manifest.Licence.Name))
        {
            throw ModelException.InvalidManifest("the licence is missing");
        }
        if (manifest.Repository is not null && !(IsValidRepository(manifest.Repository) && IsCommit(manifest.Revision)))
        {
            throw ModelException.InvalidManifest("the repository or its commit is not valid");
        }
        if (manifest.Files is not { Count: > 0 and <= MaxFiles })
        {
            throw ModelException.InvalidManifest("it has no files or too many");
        }
        if (manifest.Chat is { } chat
            && !(IsWithin(chat.ContextTokens, MaxContextTokens) && IsWithin(chat.Layers, MaxModelDimension)
                && IsWithin(chat.KeyValueHeads, MaxModelDimension) && IsWithin(chat.HeadSize, MaxModelDimension)
                && IsWithin(chat.AttentionHeads, MaxModelDimension) && IsWithin(chat.EmbeddingLength, MaxEmbeddingLength)
                && IsWithin(chat.VocabularyTokens, MaxContextTokens)))
        {
            throw ModelException.InvalidManifest("a number of the chat model is not possible");
        }
        if (!LanguageTags.IsList(manifest.Chat?.SupportedReplyLanguages))
        {
            throw ModelException.InvalidManifest("the reply languages of the chat model are not a list of different language tags");
        }
        if (manifest.Chat is { } facts && !new[] { facts.Sampling, facts.ThinkingSampling, facts.SamplingFor(true) }.All(set => set is null || set.IsValid))
        {
            throw ModelException.InvalidManifest("a sampling value of the chat model is not possible");
        }
        if (manifest.Texts is { } texts && !AreTexts(texts))
        {
            throw ModelException.InvalidManifest("the texts are not plain texts by different language tags");
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { RecordFileName };
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var file in manifest.Files)
        {
            if (file is null || !IsValidPath(file.Path) || (file.RemotePath is not null && !IsValidPath(file.RemotePath)))
            {
                throw ModelException.InvalidManifest("the path of a file is not allowed");
            }
            if (!IsSha256(file.Sha256) || file.SizeBytes <= 0 || file.SizeBytes > MaxTotalBytes - total)
            {
                throw ModelException.InvalidManifest("a file has no valid checksum or size");
            }
            total += file.SizeBytes;
            if (!names.Add(file.Path))
            {
                throw ModelException.InvalidManifest("two files have the same name, or a file is named " + RecordFileName);
            }
            for (var slash = file.Path.LastIndexOf('/'); slash > 0; slash = file.Path.LastIndexOf('/', slash - 1))
            {
                folders.Add(file.Path[..slash]);
            }
        }
        if (names.Overlaps(folders))
        {
            throw ModelException.InvalidManifest("a file has the name of a folder");
        }
        CheckRoles(manifest);
    }

    /// <summary>A runtime gets one model and at most one projector, so a manifest that names more, or a projector alone, is a mistake.</summary>
    private static void CheckRoles(ModelManifest manifest)
    {
        if (manifest.Files.Any(file => file.Role is { } role && !Role().IsMatch(role)))
        {
            throw ModelException.InvalidManifest("the role of a file is not allowed");
        }
        var models = manifest.Files.Where(file => file.Role == ModelFileRoles.Model).ToList();
        var projectors = manifest.Files.Where(file => file.Role == ModelFileRoles.Projector).ToList();
        if (models.Count > 1 || projectors.Count > models.Count)
        {
            throw ModelException.InvalidManifest("it names two models or projectors, or a projector without the model");
        }
        if (manifest.EngineFormat == ModelFormats.GgufChat
            && models.Concat(projectors).Any(file => !file.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)))
        {
            throw ModelException.InvalidManifest("the model or its projector is no GGUF file");
        }
    }

    /// <summary>Both manifests pin the same content at the same places.</summary>
    public static bool SameFiles(ModelManifest first, ModelManifest second) =>
        first.Files.Count == second.Files.Count
        && first.Files.Select(Pin).ToHashSet().SetEquals(second.Files.Select(Pin));

    private static (string, string, long) Pin(ModelFile file) => (file.Path, file.Sha256.ToUpperInvariant(), file.SizeBytes);

    private static bool AreTexts(IReadOnlyDictionary<string, ModelTexts> texts) =>
        texts.Count <= MaxTextLanguages
        && LanguageTags.IsList([.. texts.Keys])
        && texts.Values.All(value => value is not null && IsText(value.Description) && IsText(value.Notes) && IsText(value.Languages));

    /// <summary>Null, or a text for people: not blank, not endless, and no control characters but the line feed.</summary>
    private static bool IsText(string? text) =>
        text is null || (text.Length <= MaxTextLength && !string.IsNullOrWhiteSpace(text) && !text.Any(c => char.IsControl(c) && c != '\n'));

    private static bool IsWithin(int? value, int most) => value is null or > 0 && value.GetValueOrDefault() <= most;

    private static bool IsValidName(string name) =>
        name.Length > 0
        && name[^1] is not ('.' or ' ')
        && !name.Any(c => char.IsControl(c) || char.IsSurrogate(c) || c is '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
        && !DeviceName().IsMatch(name);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{0,99}\z")]
    private static partial Regex Id();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,95}/[A-Za-z0-9][A-Za-z0-9._-]{0,95}\z")]
    private static partial Regex Repository();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._-]{0,63}\z")]
    private static partial Regex Application();

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,31}\z")]
    private static partial Regex Role();

    [GeneratedRegex(@"^[0-9a-f]{40}\z")]
    private static partial Regex Commit();

    [GeneratedRegex(@"^[0-9A-Fa-f]{64}\z")]
    private static partial Regex Sha256();

    // Windows opens a device for these names, also with an extension.
    [GeneratedRegex(@"^(con|prn|aux|nul|conin\$|conout\$|(com|lpt)[0-9\u00b9\u00b2\u00b3]) *(\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();
}
