// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;

namespace ContextIndex.Engine.Models;

/// <summary>The models a host offers, each pinned to exact files.</summary>
public interface IModelCatalog
{
    /// <summary>The models, in the order they are offered.</summary>
    IReadOnlyList<ModelManifest> Models { get; }

    /// <summary>The model with this id, or null.</summary>
    ModelManifest? Find(string id);
}

/// <summary>
/// A fixed list of models. <see cref="BuiltIn"/> has the models tested with the engine; a host adds its own with
/// <c>new ModelCatalog([.. ModelCatalog.BuiltIn.Models, own])</c>.
/// </summary>
public sealed class ModelCatalog : IModelCatalog
{
    /// <summary>The id of the default model for search by meaning.</summary>
    public const string DefaultSearchModelId = "multilingual-e5-small";

    private static readonly Lazy<ModelCatalog> BuiltInCatalog = new(() => Read("catalog.json"));
    private static readonly Lazy<ModelCatalog> BuiltInChatCatalog = new(() => Read("chat-catalog.json"));
    private readonly Dictionary<string, ModelManifest> _byId = new(StringComparer.Ordinal);

    /// <summary>Creates a catalog and checks its models.</summary>
    /// <exception cref="ModelException">A model is invalid, or an id appears twice.</exception>
    public ModelCatalog(IEnumerable<ModelManifest> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        Models = [.. models];
        foreach (var model in Models)
        {
            ManifestRules.Check(model);
            if (!_byId.TryAdd(model.Id, model))
            {
                throw ModelException.InvalidManifest("the catalog has an id twice");
            }
        }
    }

    /// <summary>The models that come with this version of the engine.</summary>
    public static ModelCatalog BuiltIn => BuiltInCatalog.Value;

    /// <summary>
    /// Chat models for local use, smallest first, each one GGUF file (<see cref="ModelFormats.GgufChat"/>). They are a catalog of their own, so that
    /// a list of <see cref="BuiltIn"/> keeps showing only models for search.
    /// </summary>
    public static ModelCatalog BuiltInChat => BuiltInChatCatalog.Value;

    /// <inheritdoc/>
    public IReadOnlyList<ModelManifest> Models { get; }

    /// <inheritdoc/>
    public ModelManifest? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return _byId.GetValueOrDefault(id);
    }

    private static ModelCatalog Read(string resource)
    {
        using var stream = typeof(ModelCatalog).Assembly.GetManifestResourceStream(resource)!;
        return new ModelCatalog(JsonSerializer.Deserialize(stream, ModelJson.Default.ModelManifestArray)!);
    }
}
