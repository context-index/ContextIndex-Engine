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
            Files = [new ModelFile("model.gguf", Convert.ToHexString(SHA256.HashData(content)), content.Length) { Role = ModelFileRoles.Model }],
            Chat = new ChatModelFacts { ContextTokens = 128, Layers = 1, KeyValueHeads = 1, HeadSize = 8, AttentionHeads = 1, EmbeddingLength = 8, VocabularyTokens = 262, SupportedReplyLanguages = ["de", "pt-BR"] },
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
        var file = Path.Combine(installed.Folder, installed.Model.FileOf(ModelFileRoles.Model)!.Path);
        AssertFacts(installed.Model.Chat! with { SupportedReplyLanguages = null }, file);
        var options = new LlamaCppModelOptions(file) { ContextTokens = 100_000, SupportedReplyLanguages = installed.Model.Chat!.SupportedReplyLanguages };
        await using var model = await LlamaCppChatModel.OpenAsync(options, Ct);
        Assert.Equal(["de", "pt-BR"], model.Info.SupportedReplyLanguages!);
        Assert.Equal(installed.Model.Chat!.ContextTokens, model.Info.ContextTokens);
    }

    /// <summary>
    /// What a catalog says before the download is never less than what the loader reads from the file. The sizes are those of the headers of the pinned
    /// files: all layers, the embeddings, the output of its own (0: none), and the other tensors.
    /// </summary>
    [Theory]
    [InlineData("qwen2.5-0.5b-instruct-q4km", 247213056, 93592576, 144643072, 3584)]
    [InlineData("granite-4.0-micro-q4km", 1885184000, 210739200, 0, 10240)]
    [InlineData("qwen3-4b-q4km", 2172248064, 319065600, 0, 10240)]
    [InlineData("qwen3-8b-q4km", 4161245184, 350060544, 510504960, 16384)]
    public void The_estimate_before_the_download_agrees_with_the_loader(string id, long layers, long embeddings, long output, long others)
    {
        var model = ModelCatalog.BuiltInChat.Find(id)!;
        var facts = model.Chat!;
        var sizes = new GgufSizes(
            "x",
            new Dictionary<string, long>
            {
                ["x.block_count"] = facts.Layers!.Value, ["x.embedding_length"] = facts.EmbeddingLength!.Value,
                ["x.attention.head_count"] = facts.AttentionHeads!.Value, ["x.attention.head_count_kv"] = facts.KeyValueHeads!.Value,
                ["x.attention.key_length"] = facts.HeadSize!.Value, ["x.attention.value_length"] = facts.HeadSize!.Value,
            },
            facts.VocabularyTokens!.Value,
            [("blk.0.all", layers), ("token_embd.weight", embeddings), ("output_norm.weight", others), .. output > 0 ? [("output.weight", output)] : Array.Empty<(string, long)>()]);
        foreach (var (context, answers) in new[] { (4096, 1), (16384, 2), (32768, 1) })
        {
            var loader = LlamaModelMemory.Create(sizes, context, answers, 0)!;
            var estimate = model.EstimateChatMemory(context, answers)!;
            Assert.Equal((loader.ContextBytesPerLayer * facts.Layers.Value, loader.FixedBytes), (estimate.CacheBytes, estimate.OverheadBytes));
            // The file has its header and the embeddings besides, which stay in the memory of the computer.
            Assert.InRange(estimate.TotalBytes - loader.BytesFor(loader.Layers), 0, embeddings + 10_000_000);
        }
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
                AttentionHeads = heads,
                EmbeddingLength = Number("embedding_length"),
                VocabularyTokens = (int)header.Tokens,
            });

        int? Number(string name) => header.Numbers.TryGetValue(header.Architecture + "." + name, out var value) ? (int)value : null;
    }
}
