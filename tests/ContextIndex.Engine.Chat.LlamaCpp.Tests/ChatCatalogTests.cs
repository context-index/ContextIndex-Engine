// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using ContextIndex.Engine.Models;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>From an entry of a catalog to an open chat model, with the installer of <c>ContextIndex.Engine.Models</c>.</summary>
public sealed class ChatCatalogTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ci-engine-catalog-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task A_chat_model_of_a_catalog_is_installed_and_opened()
    {
        var content = GgufRobustnessTests.WithVocabulary();
        var source = Directory.CreateDirectory(Path.Combine(_folder, "source")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(source, "model.gguf"), content, Ct);
        var own = new ModelManifest
        {
            Id = "tiny",
            EngineFormat = ModelFormats.GgufChat,
            Licence = new ModelLicence("MIT"),
            Files = [new ModelFile("model.gguf", Convert.ToHexString(SHA256.HashData(content)), content.Length)],
            Chat = new ChatModelFacts { ContextTokens = 128, Layers = 1, KeyValueHeads = 1, HeadSize = 8, SupportedReplyLanguages = ["de", "pt-BR"] },
        };
        var installation = new ModelInstallerOptions
        {
            ModelsFolder = Path.Combine(_folder, "models"),
            Catalog = new ModelCatalog([.. ModelCatalog.BuiltInChat.Models, own]),
            SupportedEngineFormats = [ModelFormats.GgufChat],
        };
        var installer = await ModelInstaller.OpenAsync(installation, Ct);

        var installed = await installer.InstallAsync("tiny", IModelSource.FromDirectory(source), null, Ct);

        // The facts are known without the file, and the file says the same.
        var file = Path.Combine(installed.Folder, installed.Model.Files[0].Path);
        AssertFacts(installed.Model.Chat! with { SupportedReplyLanguages = null }, file);
        var options = new LlamaCppModelOptions(file) { ContextTokens = 100_000, SupportedReplyLanguages = installed.Model.Chat!.SupportedReplyLanguages };
        await using var model = await LlamaCppChatModel.OpenAsync(options, Ct);
        Assert.Equal(["de", "pt-BR"], model.Info.SupportedReplyLanguages!);
        Assert.Equal(installed.Model.Chat!.ContextTokens, model.Info.ContextTokens);
    }

    /// <summary>With the file of a built-in model in <c>CONTEXTINDEX_ENGINE_TEST_GGUF</c>: the catalog says what its header says.</summary>
    [Fact]
    public void The_facts_of_a_built_in_model_are_those_of_its_file()
    {
        var path = Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_TEST_GGUF");
        Assert.SkipWhen(string.IsNullOrEmpty(path), "CONTEXTINDEX_ENGINE_TEST_GGUF names no model.");
        var length = new FileInfo(path).Length;
        var model = ModelCatalog.BuiltInChat.Models.FirstOrDefault(model => model.TotalBytes == length);
        Assert.SkipWhen(model is null, "CONTEXTINDEX_ENGINE_TEST_GGUF names no model of the catalog.");
        AssertFacts(model.Chat!, path);
    }

    private static void AssertFacts(ChatModelFacts facts, string path)
    {
        using var stream = File.OpenRead(path);
        var header = GgufHeader.ReadSizes(stream);
        var heads = Number("attention.head_count")!.Value;
        Assert.Equal(
            facts,
            new ChatModelFacts
            {
                ContextTokens = Number("context_length"),
                Layers = Number("block_count"),
                KeyValueHeads = Number("attention.head_count_kv") ?? heads,
                HeadSize = Number("attention.key_length") ?? (Number("embedding_length") / heads),
            });

        int? Number(string name) => header.Numbers.TryGetValue(header.Architecture + "." + name, out var value) ? (int)value : null;
    }
}
