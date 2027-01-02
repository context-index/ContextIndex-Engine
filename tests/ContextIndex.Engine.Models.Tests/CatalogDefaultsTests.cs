// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>The sampling values a catalog recommends for a chat model.</summary>
public sealed class ChatModelSamplingTests
{
    private static ModelManifest Model(string id) => ModelCatalog.BuiltInChat.Find(id)!;

    private static ChatModelSampling Values(double temperature, double topP, int topK, double minP, double? repeatPenalty) =>
        new() { Temperature = temperature, TopP = topP, TopK = topK, MinP = minP, RepeatPenalty = repeatPenalty };

    [Theory]
    [InlineData("qwen3-4b-q4km")]
    [InlineData("qwen3-8b-q4km")]
    public void Qwen3_has_one_set_for_answers_and_one_for_thinking(string id)
    {
        var chat = Model(id).Chat!;

        Assert.Equal(Values(0.7, 0.8, 20, 0, 1.05), chat.Sampling);
        Assert.Equal(Values(0.6, 0.95, 20, 0, null), chat.ThinkingSampling);
        Assert.Equal(chat.Sampling, chat.SamplingFor(thinking: false));
        // The repeat penalty is not said for thinking, so that of the other set stays.
        Assert.Equal(Values(0.6, 0.95, 20, 0, 1.05), chat.SamplingFor(thinking: true));
    }

    [Theory]
    [InlineData("qwen2.5-0.5b-instruct-q4km", 0.5, 0.8, 20, 0.05, 1.1)]
    [InlineData("granite-4.0-micro-q4km", 0.6, 0.9, 40, 0.05, 1.1)]
    public void A_model_that_does_not_think_has_one_set(string id, double temperature, double topP, int topK, double minP, double repeatPenalty)
    {
        var chat = Model(id).Chat!;

        Assert.Null(chat.ThinkingSampling);
        Assert.Equal(Values(temperature, topP, topK, minP, repeatPenalty), chat.SamplingFor(thinking: false));
        Assert.Equal(chat.SamplingFor(thinking: false), chat.SamplingFor(thinking: true));
    }

    [Fact]
    public void The_host_may_replace_each_value_alone()
    {
        var catalog = Values(0.7, 0.8, 20, 0, 1.05);

        Assert.Same(catalog, catalog.OverriddenBy(null));
        Assert.Equal(catalog, catalog.OverriddenBy(new ChatModelSampling()));
        Assert.Equal(catalog with { Temperature = 0.2 }, catalog.OverriddenBy(new ChatModelSampling { Temperature = 0.2 }));
        Assert.Equal(catalog with { TopP = 0.5 }, catalog.OverriddenBy(new ChatModelSampling { TopP = 0.5 }));
        Assert.Equal(catalog with { TopK = 7 }, catalog.OverriddenBy(new ChatModelSampling { TopK = 7 }));
        Assert.Equal(catalog with { MinP = 0.1 }, catalog.OverriddenBy(new ChatModelSampling { MinP = 0.1 }));
        Assert.Equal(catalog with { RepeatPenalty = 1 }, catalog.OverriddenBy(new ChatModelSampling { RepeatPenalty = 1 }));
    }

    [Fact]
    public void A_temperature_of_zero_leaves_out_what_a_model_refuses_with_it()
    {
        var catalog = Values(0.7, 0.8, 20, 0, 1.05);

        Assert.Equal(new ChatModelSampling { Temperature = 0, RepeatPenalty = 1.05 }, catalog.OverriddenBy(new ChatModelSampling { Temperature = 0 }));
        // What the host says itself stays: the model reports the mistake.
        Assert.Equal(40, catalog.OverriddenBy(new ChatModelSampling { Temperature = 0, TopK = 40 }).TopK);
    }

    [Fact]
    public void Without_a_set_for_answers_only_thinking_has_values()
    {
        var thinking = new ChatModelSampling { Temperature = 0.6 };
        var chat = new ChatModelFacts { ThinkingSampling = thinking };

        Assert.Null(chat.SamplingFor(thinking: false));
        Assert.Equal(thinking, chat.SamplingFor(thinking: true));
        Assert.Null(new ChatModelFacts().SamplingFor(thinking: true));
    }

    [Theory]
    [InlineData("""{"temperature":-0.1}""")]
    [InlineData("""{"topP":0}""")]
    [InlineData("""{"topP":1.01}""")]
    [InlineData("""{"topK":0}""")]
    [InlineData("""{"minP":-0.1}""")]
    [InlineData("""{"minP":1.1}""")]
    [InlineData("""{"repeatPenalty":0}""")]
    [InlineData("""{"temperature":0,"topP":0.9}""")]
    [InlineData("""{"temperature":0,"topK":20}""")]
    [InlineData("""{"temperature":0,"minP":0}""")]
    [InlineData("""{"temperature":"0.7"}""")]
    public void Values_a_chat_model_refuses_are_refused_in_a_manifest(string values)
    {
        foreach (var chat in new[] { $$"""{"sampling":{{values}}}""", $$"""{"thinkingSampling":{{values}}}""" })
        {
            Assert.Equal(EngineMessageCodes.ModelManifestInvalid, Assert.Throws<ModelException>(() => Parse(chat)).ErrorCode);
        }
    }

    [Fact]
    public void A_thinking_set_that_is_wrong_only_together_with_the_other_one_is_refused() =>
        Assert.Throws<ModelException>(() => Parse("""{"sampling":{"temperature":0},"thinkingSampling":{"topP":0.9}}"""));

    [Fact]
    public void The_values_survive_json()
    {
        var model = Model("qwen3-4b-q4km");

        var read = ModelManifest.Parse(JsonSerializer.SerializeToUtf8Bytes(model, ModelJson.Default.ModelManifest));

        Assert.Equal(model.Chat, read.Chat);
        Assert.Equal(model.Recommended, read.Recommended);
        Assert.Equal(model.Texts!.OrderBy(text => text.Key), read.Texts!.OrderBy(text => text.Key));
    }

    private static ModelManifest Parse(string chat) => ModelManifest.Parse(Encoding.UTF8.GetBytes(
        $$"""{"id":"a","engineFormat":"gguf-chat-1","licence":{"name":"MIT"},"files":[{"path":"model.gguf","sizeBytes":1,"sha256":"{{new string('0', 64)}}"}],"chat":{{chat}}}"""));
}

/// <summary>What a catalog says about a model to people, and which one it recommends.</summary>
public sealed class ModelTextsTests
{
    private static ModelManifest With(string more) => ModelManifest.Parse(Encoding.UTF8.GetBytes(
        $$"""{"id":"a","engineFormat":"gguf-chat-1","licence":{"name":"MIT"},"files":[{"path":"model.gguf","sizeBytes":1,"sha256":"{{new string('0', 64)}}"}]{{more}}}"""));

    [Fact]
    public void Every_built_in_chat_model_is_described_in_six_languages()
    {
        foreach (var model in ModelCatalog.BuiltInChat.Models)
        {
            Assert.Equal(["ar", "de", "en", "fr", "it", "tr"], model.Texts!.Keys.Order(StringComparer.Ordinal));
            foreach (var language in new[] { "ar", "de", "en", "fr", "it", "tr" })
            {
                var texts = model.TextsFor(language)!;
                Assert.False(string.IsNullOrWhiteSpace(texts.Description));
                Assert.False(string.IsNullOrWhiteSpace(texts.Languages));
                // Notes are optional, but then in every language.
                Assert.Equal(model.Texts["en"].Notes is null, texts.Notes is null);
                if (language != "en")
                {
                    Assert.NotEqual(model.Texts["en"].Description, texts.Description);
                }
            }
        }
    }

    [Fact]
    public void One_chat_model_is_recommended()
    {
        Assert.Equal("qwen3-4b-q4km", Assert.Single(ModelCatalog.BuiltInChat.Models, model => model.Recommended).Id);
        Assert.False(With("").Recommended);
        Assert.True(With(""","recommended":true""").Recommended);
    }

    [Fact]
    public void A_text_comes_from_the_tag_then_its_shorter_forms_then_english()
    {
        var model = With(""","texts":{"en":{"description":"d","notes":"n","languages":"l"},"de":{"description":"D","notes":"N"},"de-CH":{"description":"Dch"}}""");

        Assert.Equal(new ModelTexts { Description = "Dch", Notes = "N", Languages = "l" }, model.TextsFor("de-CH"));
        Assert.Equal(new ModelTexts { Description = "Dch", Notes = "N", Languages = "l" }, model.TextsFor("DE-ch"));
        Assert.Equal(new ModelTexts { Description = "D", Notes = "N", Languages = "l" }, model.TextsFor("de-AT"));
        Assert.Equal(new ModelTexts { Description = "d", Notes = "n", Languages = "l" }, model.TextsFor("fr"));
        Assert.Throws<ArgumentException>(() => model.TextsFor(" "));
    }

    [Fact]
    public void Without_a_text_there_is_none()
    {
        Assert.Null(With("").Texts);
        Assert.Null(With("").TextsFor("en"));
        Assert.Null(With(""","texts":{"de":{"description":"D"}}""").TextsFor("fr"));
        Assert.Null(With(""","texts":{}""").TextsFor("en"));
    }

    [Theory]
    [InlineData("""{"German":{"description":"d"}}""")]
    [InlineData("""{"":{"description":"d"}}""")]
    [InlineData("""{"de":{"description":"d"},"DE":{"description":"d"}}""")]
    [InlineData("""{"en":null}""")]
    [InlineData("""{"en":{"description":""}}""")]
    [InlineData("""{"en":{"notes":"  "}}""")]
    [InlineData("""{"en":{"languages":"a\u0000b"}}""")]
    [InlineData("""{"en":{"description":"a\u001b[2Jb"}}""")]
    [InlineData("""{"en":"d"}""")]
    public void Texts_that_cannot_be_shown_are_refused(string texts) =>
        Assert.Equal(EngineMessageCodes.ModelManifestInvalid, Assert.Throws<ModelException>(() => With($$""","texts":{{texts}}""")).ErrorCode);

    [Fact]
    public void A_text_has_a_longest_length_and_may_have_several_lines()
    {
        Assert.NotNull(With($$$""","texts":{"en":{"description":"{{{new string('a', 2000)}}}","notes":"one\ntwo"}}""").Texts);
        Assert.Throws<ModelException>(() => With($$$""","texts":{"en":{"description":"{{{new string('a', 2001)}}}"}}"""));
    }
}

/// <summary>The estimate of a chat model whose catalog entry does not say everything.</summary>
public sealed class ChatModelMemoryFallbackTests
{
    private const long MiB = 1L << 20;

    private static ModelManifest Manifest(long weights, ChatModelFacts? facts = null, string format = ModelFormats.GgufChat) => new()
    {
        Id = "a",
        EngineFormat = format,
        Licence = new ModelLicence("MIT"),
        Files = [new ModelFile("model.gguf", new string('0', 64), weights) { Role = ModelFileRoles.Model }],
        Chat = facts,
    };

    [Fact]
    public void A_model_without_facts_is_estimated_with_assumed_values()
    {
        var memory = Manifest(2000 * MiB).EstimateChatMemory(8192)!;

        // 160 KiB for each of 8,192 tokens; 300 MiB and 2 KiB for each of 40 x 8,192 attention results plus 8 x 8,192 numbers.
        Assert.Equal(
            new ChatModelMemory(2000 * MiB, 8192 * 160L * 1024, (300 * MiB) + (2048L * ((8192 * 40) + (8 * 8192))), 0) { UsesAssumedValues = true },
            memory);
    }

    [Fact]
    public void A_large_file_is_assumed_to_need_more_for_each_token()
    {
        const long weights = 40L << 30;

        Assert.Equal(8192 * (weights >> 16), Manifest(weights).EstimateChatMemory(8192)!.CacheBytes);
    }

    [Fact]
    public void The_facts_that_are_there_are_used()
    {
        var layersKnown = Manifest(MiB, new ChatModelFacts { Layers = 10, KeyValueHeads = 2, HeadSize = 64, ContextTokens = 512 });

        var memory = layersKnown.EstimateChatMemory(8192)!;

        Assert.True(memory.UsesAssumedValues);
        // The window stops at what the model was trained for.
        Assert.Equal(512 * 4L * 2 * 64 * 10, memory.CacheBytes);
    }

    [Theory]
    [InlineData("qwen2.5-0.5b-instruct-q4km")]
    [InlineData("granite-4.0-micro-q4km")]
    [InlineData("qwen3-4b-q4km")]
    [InlineData("qwen3-8b-q4km")]
    public void Without_their_facts_real_models_are_never_estimated_lower(string id)
    {
        var model = ModelCatalog.BuiltInChat.Find(id)!;
        foreach (var (context, answers) in new[] { (512, 1), (4096, 1), (8192, 1), (16384, 4), (32768, 1) })
        {
            var exact = model.EstimateChatMemory(context, answers)!;
            var rough = (model with { Chat = null }).EstimateChatMemory(context, answers)!;

            Assert.False(exact.UsesAssumedValues);
            Assert.True(rough.UsesAssumedValues);
            Assert.True(rough.CacheBytes >= exact.CacheBytes, $"{id} {context} {answers}: keys and values");
            Assert.True(rough.OverheadBytes >= exact.OverheadBytes, $"{id} {context} {answers}: overhead");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_estimate_counts_one_parallel_sequence_unless_more_are_asked_for(bool withFacts)
    {
        var model = ModelCatalog.BuiltInChat.Find("qwen3-4b-q4km")!;
        model = withFacts ? model : model with { Chat = null };

        var one = model.EstimateChatMemory(8192)!;
        var three = model.EstimateChatMemory(8192, parallelAnswers: 3)!;

        Assert.Equal(one, model.EstimateChatMemory(8192, parallelAnswers: 1));
        Assert.Equal(3 * one.CacheBytes, three.CacheBytes);
        Assert.Equal(3 * (one.OverheadBytes - (300 * MiB)), three.OverheadBytes - (300 * MiB));
        Assert.Equal(one.WeightsBytes, three.WeightsBytes);
    }

    [Fact]
    public void A_projector_is_no_part_of_the_weights_the_assumption_follows()
    {
        var model = Manifest(40L << 30);
        var vision = model with { Files = [.. model.Files, new ModelFile("mmproj.gguf", new string('0', 64), 700) { Role = ModelFileRoles.Projector }] };

        Assert.Equal(model.EstimateChatMemory(4096)! with { ProjectorBytes = 700 }, vision.EstimateChatMemory(4096));
    }

    [Fact]
    public void Another_engine_format_without_facts_has_no_estimate()
    {
        Assert.Null(Manifest(MiB, format: ModelFormats.OnnxEmbedding).EstimateChatMemory(4096));
        Assert.All(ModelCatalog.BuiltIn.Models, model => Assert.Null(model.EstimateChatMemory(4096)));
    }

    [Fact]
    public void Huge_numbers_stay_the_largest_one()
    {
        var memory = Manifest(1L << 50).EstimateChatMemory(int.MaxValue, int.MaxValue)!;

        Assert.Equal((long.MaxValue, long.MaxValue), (memory.CacheBytes, memory.TotalBytes));
    }
}
