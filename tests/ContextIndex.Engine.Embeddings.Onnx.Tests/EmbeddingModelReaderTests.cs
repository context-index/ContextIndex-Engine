// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Testing;
using static ContextIndex.Engine.Embeddings.Onnx.EmbeddingFindingLevel;
using static ContextIndex.Engine.Embeddings.Onnx.Tests.RepositoryFolder;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The definition of a model from its own files: what is read, what is assumed, and what is in the way.</summary>
public sealed class EmbeddingModelReaderTests : IDisposable
{
    private readonly RepositoryFolder _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private static EmbeddingModelFinding Finding(EmbeddingModelReading reading, EmbeddingModelAspect aspect) =>
        Assert.Single(reading.Findings, finding => finding.Aspect == aspect);

    private async Task AssertBlockedAsync(EmbeddingModelAspect aspect, string? value = null, EmbeddingModelReaderOptions? options = null)
    {
        var reading = await _files.ReadAsync(options);
        Assert.Null(reading.Model);
        var blocked = Assert.Single(reading.Findings, finding => finding.Level == Blocked);
        Assert.Equal(aspect, blocked.Aspect);
        if (value is not null)
        {
            Assert.Equal(value, blocked.Value);
        }
    }

    private async Task<OnnxEmbeddingModel> ModelAsync(EmbeddingModelReaderOptions? options = null)
    {
        var reading = await _files.ReadAsync(options);
        Assert.DoesNotContain(reading.Findings, finding => finding.Level == Blocked);
        return Assert.IsType<OnnxEmbeddingModel>(reading.Model);
    }

    [Fact]
    public async Task A_repository_in_the_usual_layout_says_everything()
    {
        var reading = await _files.ReadAsync();
        Assert.Equal(
            new OnnxEmbeddingModel
            {
                Id = "own", Revision = "r1", ModelDimensions = 4, Pooling = EmbeddingPooling.Mean, MaxInputTokens = 256, QueryPrefix = "query: ",
                PassagePrefix = "passage: ", Precision = "float32",
            },
            reading.Model);
        Assert.All(reading.Findings, finding => Assert.Equal(Read, finding.Level));
        Assert.Equal(
            [
                (EmbeddingModelAspect.Inputs, "input_ids, attention_mask"), (EmbeddingModelAspect.Outputs, "last_hidden_state"),
                (EmbeddingModelAspect.Operators, null), (EmbeddingModelAspect.WeightFiles, null), (EmbeddingModelAspect.Tokenizer, "WordPiece"),
                (EmbeddingModelAspect.Pooling, "Mean"), (EmbeddingModelAspect.Dimensions, "4"), (EmbeddingModelAspect.TokenLimit, "256"),
                (EmbeddingModelAspect.Prefixes, "query \"query: \", passage \"passage: \""), (EmbeddingModelAspect.Normalization, "L2"),
                (EmbeddingModelAspect.Precision, "float32"),
            ],
            reading.Findings.Select(finding => (finding.Aspect, finding.Value)));
    }

    /// <summary>Owner decision R-Q7: the model stays usable, and the application is told.</summary>
    [Fact]
    public async Task A_model_without_settings_is_usable_and_says_what_was_assumed()
    {
        _files.DeleteSettings();
        var reading = await _files.ReadAsync();
        Assert.Equal(
            new OnnxEmbeddingModel { Id = "own", Revision = "r1", ModelDimensions = 4, Pooling = EmbeddingPooling.Mean, Precision = "float32" },
            reading.Model);
        Assert.Equal(
            [
                (EmbeddingModelAspect.Pooling, "Mean"), (EmbeddingModelAspect.TokenLimit, "512"), (EmbeddingModelAspect.Prefixes, "none"),
                (EmbeddingModelAspect.Normalization, "L2"),
            ],
            reading.Findings.Where(finding => finding.Level == Assumed).Select(finding => (finding.Aspect, finding.Value)));
    }

    [Theory]
    [InlineData("\"pooling_mode_mean_tokens\": true", EmbeddingPooling.Mean)]
    [InlineData("\"pooling_mode_cls_token\": true, \"pooling_mode_mean_tokens\": false", EmbeddingPooling.Cls)]
    [InlineData("\"pooling_mode_lasttoken\": true, \"include_prompt\": false", EmbeddingPooling.LastToken)]
    [InlineData("\"pooling_mode\": \"mean\"", EmbeddingPooling.Mean)]
    [InlineData("\"pooling_mode\": \"cls\"", EmbeddingPooling.Cls)]
    [InlineData("\"pooling_mode\": [\"lasttoken\"]", EmbeddingPooling.LastToken)]
    public async Task The_pooling_is_read(string settings, EmbeddingPooling expected)
    {
        _files.Pooling(settings);
        Assert.Equal(expected, (await ModelAsync()).Pooling);
    }

    [Theory]
    [InlineData("\"pooling_mode_max_tokens\": true", "max_tokens")]
    [InlineData("\"pooling_mode\": \"weightedmean\"", "weightedmean")]
    [InlineData("\"pooling_mode_cls_token\": true, \"pooling_mode_mean_tokens\": true", "cls_token, mean_tokens")]
    public async Task A_pooling_the_engine_does_not_have_needs_an_output_of_the_model(string settings, string value)
    {
        _files.Pooling(settings);
        await AssertBlockedAsync(EmbeddingModelAspect.Pooling, value);
        _files.Graph(OnnxBytes.Sentence());
        Assert.Equal(EmbeddingPooling.Model, (await ModelAsync()).Pooling);
    }

    [Fact]
    public async Task A_mean_without_the_prefix_is_not_the_one_of_the_engine()
    {
        _files.Pooling("\"pooling_mode_mean_tokens\": true, \"include_prompt\": false");
        await AssertBlockedAsync(EmbeddingModelAspect.Pooling);
        File.Delete(_files.PathOf("config_sentence_transformers.json"));
        Assert.Equal(EmbeddingPooling.Mean, (await ModelAsync()).Pooling);
    }

    [Fact]
    public async Task A_graph_that_pools_itself_needs_no_settings()
    {
        _files.DeleteSettings();
        _files.Write("model.onnx", OnnxBytes.Model(OnnxBytes.Graph(OnnxBytes.Input("input_ids"), OnnxBytes.Sentence(6))));
        var reading = await _files.ReadAsync();
        Assert.Equal((EmbeddingPooling.Model, 6), (reading.Model!.Pooling, reading.Model.ModelDimensions));
        Assert.Equal(new EmbeddingModelFinding(EmbeddingModelAspect.Pooling, Read, "Model"), Finding(reading, EmbeddingModelAspect.Pooling));
    }

    /// <summary>Without the layer the vectors would not be those of the model, and nothing would show it.</summary>
    [Fact]
    public async Task A_layer_after_the_pooling_must_be_in_the_graph()
    {
        _files.Modules(Module("Pooling", "1_Pooling"), Module("Dense", "2_Dense"), Module("Normalize", "3_Normalize"));
        _files.Write("2_Dense/config.json", """{ "in_features": 4, "out_features": 6 }""");
        await AssertBlockedAsync(EmbeddingModelAspect.Projection, "Dense");
        // Not the pooling of the settings, which would be read otherwise.
        _files.Graph(OnnxBytes.Sentence(6));
        Assert.Equal((EmbeddingPooling.Model, 6), (await ModelAsync()) is var model ? (model.Pooling, model.ModelDimensions) : default);
        _files.Graph(OnnxBytes.Sentence("size"));
        Assert.Equal(6, (await ModelAsync()).ModelDimensions);
        // An output of the length before the layer: it was exported without it.
        _files.Graph(OnnxBytes.Sentence(4));
        await AssertBlockedAsync(EmbeddingModelAspect.Projection);
        _files.Graph();
        await AssertBlockedAsync(EmbeddingModelAspect.Projection, options: new() { Pooling = EmbeddingPooling.Mean });
        _files.Modules(Module("Pooling", "1_Pooling"), Module("LayerNorm", "2_LayerNorm"));
        await AssertBlockedAsync(EmbeddingModelAspect.Projection, "LayerNorm");
    }

    [Theory]
    [InlineData(256, "bert", 512, "512", 256)]
    [InlineData(8192, "nomic_bert", 2048, "8192", 8192)]
    [InlineData(null, "bert", 512, "1000000000000000019884624838656", 512)]
    [InlineData(null, "xlm-roberta", 514, "1e30", 512)]
    [InlineData(null, "qwen3", 32768, "131072", 32768)]
    [InlineData(null, "bert", null, "384", 384)]
    [InlineData(null, "t5", null, "\"long\"", null)]
    public async Task The_token_limit_is_the_one_of_sentence_transformers(int? own, string type, int? positions, string tokenizer, int? expected)
    {
        _files.Write("sentence_bert_config.json", $$"""{ "max_seq_length": {{own?.ToString() ?? "null"}} }""");
        _files.Write("config.json", $$"""{ "model_type": "{{type}}", "max_position_embeddings": {{positions?.ToString() ?? "null"}} }""");
        _files.Write("tokenizer_config.json", $$"""{ "model_max_length": {{tokenizer}} }""");
        var reading = await _files.ReadAsync();
        Assert.Equal(expected ?? 512, reading.Model!.MaxInputTokens);
        Assert.Equal(expected is null ? Assumed : Read, Finding(reading, EmbeddingModelAspect.TokenLimit).Level);
    }

    /// <summary>The settings of the tokenizer can repeat thousands of added tokens; those of Gemma have more than 1 MB.</summary>
    [Fact]
    public async Task Settings_of_a_tokenizer_can_be_large()
    {
        File.Delete(_files.PathOf("sentence_bert_config.json"));
        _files.Write("tokenizer_config.json", $$"""{ "added_tokens_decoder": "{{new string('x', 2_000_000)}}", "model_max_length": 128 }""");
        Assert.Equal(128, (await ModelAsync()).MaxInputTokens);
    }

    [Fact]
    public async Task A_token_limit_without_room_for_a_text_blocks()
    {
        _files.Write("sentence_bert_config.json", """{ "max_seq_length": 3 }""");
        await AssertBlockedAsync(EmbeddingModelAspect.TokenLimit, "3");
        Assert.Equal(64, (await ModelAsync(new() { MaxInputTokens = 64 })).MaxInputTokens);
    }

    [Theory]
    [InlineData("""{ "prompts": { "query": "q: ", "document": "d: " } }""", "q: ", "d: ", Read)]
    [InlineData("""{ "prompts": { "query": "q: " } }""", "q: ", "", Read)]
    [InlineData("""{ "prompts": { "all": "a: ", "corpus": "c: " }, "default_prompt_name": "all" }""", "a: ", "c: ", Read)]
    [InlineData("""{ "prompts": { "search_query": "search_query: ", "search_document": "search_document: " } }""", "search_query: ", "search_document: ", Read)]
    [InlineData("""{ "prompts": { "s2p_query": "s2p: " } }""", "s2p: ", "", Read)]
    [InlineData("""{ "prompts": { "retrieval.query": "rq: ", "retrieval.passage": "rp: ", "separation": "" } }""", "rq: ", "rp: ", Read)]
    [InlineData("""{ "prompts": { "query": "", "document": "" } }""", "", "", Assumed)]
    [InlineData("""{ "prompts": { "query": 7 }, "default_prompt_name": "gone" }""", "", "", Assumed)]
    [InlineData("""{ "prompts": null }""", "", "", Assumed)]
    public async Task The_prefixes_are_the_prompts(string settings, string query, string passage, EmbeddingFindingLevel level)
    {
        _files.Write("config_sentence_transformers.json", settings);
        var reading = await _files.ReadAsync();
        Assert.Equal((query, passage), (reading.Model!.QueryPrefix, reading.Model.PassagePrefix));
        Assert.Equal(level, Finding(reading, EmbeddingModelAspect.Prefixes).Level);
    }

    [Fact]
    public async Task The_length_of_the_vectors_comes_from_the_graph_then_from_the_settings()
    {
        _files.Write("config.json", """{ "hidden_size": 7 }""");
        Assert.Equal(4, (await ModelAsync()).ModelDimensions);
        _files.Write("model.onnx", OnnxBytes.Model(OnnxBytes.Graph(OnnxBytes.Input("input_ids"), OnnxBytes.States("size"))));
        _files.Write("1_Pooling/config.json", """{ "word_embedding_dimension": 5, "pooling_mode_mean_tokens": true }""");
        Assert.Equal(5, (await ModelAsync()).ModelDimensions);
        File.Delete(_files.PathOf("1_Pooling/config.json"));
        Assert.Equal(7, (await ModelAsync()).ModelDimensions);
        _files.Write("config.json", """{ "dim": 9 }""");
        Assert.Equal(9, (await ModelAsync()).ModelDimensions);
        File.Delete(_files.PathOf("config.json"));
        await AssertBlockedAsync(EmbeddingModelAspect.Dimensions, "unknown");
        await AssertBlockedAsync(EmbeddingModelAspect.Dimensions, "70000", new() { Dimensions = 70_000 });
        Assert.Equal(3, (await ModelAsync(new() { Dimensions = 3 })).ModelDimensions);
    }

    [Fact]
    public async Task Values_of_the_application_win()
    {
        var model = await ModelAsync(new()
        {
            Dimensions = 12, Pooling = EmbeddingPooling.LastToken, MaxInputTokens = 64, QueryPrefix = "", PassagePrefix = "p", SpaceVariant = "gpu",
        });
        Assert.Equal(
            new OnnxEmbeddingModel
            {
                Id = "own", Revision = "r1", ModelDimensions = 12, Pooling = EmbeddingPooling.LastToken, MaxInputTokens = 64, PassagePrefix = "p",
                SpaceVariant = "gpu", Precision = "float32",
            },
            model);
        // Said by the application, so nothing is assumed.
        File.Delete(_files.PathOf("config_sentence_transformers.json"));
        Assert.Equal(Read, Finding(await _files.ReadAsync(new() { QueryPrefix = "", PassagePrefix = "" }), EmbeddingModelAspect.Prefixes).Level);
    }

    [Theory]
    [InlineData("model.onnx", null)]
    [InlineData("model_int8.onnx", "model_int8")]
    [InlineData("Model_Q4.ONNX", "Model_Q4")]
    [InlineData("weights", "weights")]
    public async Task Each_file_of_a_repository_has_a_space_of_its_own(string file, string? variant)
    {
        File.Move(_files.PathOf("model.onnx"), _files.PathOf("graph"));
        File.Move(_files.PathOf("graph"), _files.PathOf(file));
        var model = await ModelAsync(new() { ModelFile = file });
        Assert.Equal((file, variant), (model.ModelFile, model.SpaceVariant));
    }

    [Fact]
    public async Task File_names_that_are_no_variant_stay_apart()
    {
        var variants = new List<string?>();
        foreach (var file in new[] { "model é.onnx", "model è.onnx", new string('m', 80) + ".onnx", new string('m', 81) + ".onnx" })
        {
            File.Copy(_files.PathOf("model.onnx"), _files.PathOf(file));
            variants.Add((await ModelAsync(new() { ModelFile = file })).SpaceVariant);
        }
        Assert.Equal(4, variants.Distinct().Count());
    }

    [Fact]
    public async Task Inputs_the_engine_does_not_feed_block()
    {
        _files.Graph(OnnxBytes.Input("position_ids"), OnnxBytes.Input("token_type_ids"), OnnxBytes.Input("past_key_values.0.key", OnnxBytes.Float, "batch", 4, "past", 8));
        Assert.Equal("input_ids, attention_mask, position_ids, token_type_ids", Finding(await _files.ReadAsync(), EmbeddingModelAspect.Inputs).Value);
        _files.Graph(OnnxBytes.Input("pixel_values", OnnxBytes.Float, "batch", 3, 224, 224));
        await AssertBlockedAsync(EmbeddingModelAspect.Inputs, "pixel_values: unknown");
        _files.Graph(OnnxBytes.Input("position_ids", OnnxBytes.Int32));
        await AssertBlockedAsync(EmbeddingModelAspect.Inputs, "position_ids: not int64");
        _files.Graph(OnnxBytes.Input("position_ids", OnnxBytes.Int64, 1, 128));
        await AssertBlockedAsync(EmbeddingModelAspect.Inputs, "position_ids: fixed size");
        _files.Write("model.onnx", OnnxBytes.Model(OnnxBytes.Graph(OnnxBytes.Input("attention_mask"), OnnxBytes.States())));
        await AssertBlockedAsync(EmbeddingModelAspect.Inputs, "input_ids: missing");
        // Older files list their weights as inputs, too.
        _files.Graph(OnnxBytes.Input("table", OnnxBytes.Float, 8, 4), OnnxBytes.Weights("table", OnnxBytes.Float, 8, 4));
        await ModelAsync();
    }

    [Fact]
    public async Task Outputs_the_engine_cannot_read_block()
    {
        foreach (var output in new[]
        {
            OnnxBytes.Output("logits", OnnxBytes.Float, "batch", 4), OnnxBytes.States(type: OnnxBytes.Int64),
            OnnxBytes.Output("last_hidden_state", OnnxBytes.Float, "batch", 4),
        })
        {
            _files.Write("model.onnx", OnnxBytes.Model(OnnxBytes.Graph(OnnxBytes.Input("input_ids"), output)));
            await AssertBlockedAsync(EmbeddingModelAspect.Outputs);
        }
        _files.Write("model.onnx", OnnxBytes.Model(OnnxBytes.Graph(OnnxBytes.Input("input_ids"), OnnxBytes.States(type: OnnxBytes.Float16))));
        await ModelAsync();
    }

    [Fact]
    public async Task Operators_the_runtime_does_not_have_block_wherever_they_are()
    {
        var foreign = OnnxBytes.NodeBody("Run", "evil");
        async Task CheckAsync(byte[] graph, params byte[][] more)
        {
            _files.Write("model.onnx", OnnxBytes.Model(graph, more));
            await AssertBlockedAsync(EmbeddingModelAspect.Operators, "evil::Run");
        }
        await CheckAsync(OnnxBytes.Usual(OnnxBytes.Field(1, foreign)));
        await CheckAsync(OnnxBytes.Usual(OnnxBytes.Node("If", "", OnnxBytes.GraphAttribute(OnnxBytes.Field(1, foreign)))));
        await CheckAsync(OnnxBytes.Usual(), OnnxBytes.Function("local", "F", foreign));
        await CheckAsync(OnnxBytes.Usual(OnnxBytes.Field(1, foreign)), OnnxBytes.Function("evil", "Walk"));

        // A function of the file itself, as the newer exporter of PyTorch writes them, and the operators of ONNX Runtime.
        _files.Write("model.onnx", OnnxBytes.Model(
            OnnxBytes.Usual(OnnxBytes.Node("Run", "pkg.local"), OnnxBytes.Node("Attention", "com.microsoft"), OnnxBytes.Node("Gather", "ai.onnx")),
            OnnxBytes.Function("pkg.local", "Run", OnnxBytes.NodeBody("Add"))));
        await ModelAsync();

        // It loads a compiled model from a path in the graph, whatever the file defines under that name.
        _files.Write("model.onnx", OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Node("EPContext", "com.microsoft")), OnnxBytes.Function("com.microsoft", "EPContext")));
        await AssertBlockedAsync(EmbeddingModelAspect.Operators, "com.microsoft::EPContext");
    }

    [Fact]
    public async Task Weight_files_are_listed_and_need_not_be_there_yet()
    {
        _files.Graph(OnnxBytes.Field(5, OnnxBytes.External("model.onnx_data_1")), OnnxBytes.Field(5, OnnxBytes.External("model.onnx_data")), OnnxBytes.Field(5, OnnxBytes.External("model.onnx_data")));
        var reading = await _files.ReadAsync();
        Assert.Equal(["model.onnx_data", "model.onnx_data_1"], reading.Model!.WeightFiles);
        Assert.Equal("model.onnx_data, model.onnx_data_1", Finding(reading, EmbeddingModelAspect.WeightFiles).Value);
    }

    [Theory]
    [InlineData("../secret")]
    [InlineData("..")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("C:data")]
    [InlineData("\\\\server\\share\\data")]
    [InlineData("folder/data")]
    [InlineData("data:stream")]
    [InlineData("data\0.bin")]
    [InlineData("data ")]
    [InlineData("data.")]
    [InlineData(".hidden")]
    [InlineData("nul")]
    [InlineData("COM1.data")]
    [InlineData("*/_ORT_MEM_ADDR_/*")]
    [InlineData("d\u0430ta")] // a Cyrillic letter
    [InlineData("")]
    public async Task A_weight_file_outside_the_folder_blocks(string location)
    {
        _files.Graph(OnnxBytes.Field(5, OnnxBytes.External("fine")), OnnxBytes.Field(5, OnnxBytes.External(location)));
        await AssertBlockedAsync(EmbeddingModelAspect.WeightFiles);
        // The same rule for a definition that does not come from the reader.
        var model = TestModel.Definition with { WeightFiles = [location] };
        Assert.Throws<ArgumentException>(model.ToJson);
        await Assert.ThrowsAsync<ArgumentException>(() => OnnxEmbeddingSession.OpenAsync(
            model, new ModelFolderLease(_files.Path), ExecutionProviders.Cpu, EmbeddingTokenizer.Load(_files.PathOf("tokenizer.json")), Ct));
    }

    [Theory]
    [InlineData("attribute")]
    [InlineData("list in an attribute")]
    [InlineData("inner graph")]
    [InlineData("sparse")]
    [InlineData("sparse in an attribute")]
    [InlineData("function")]
    [InlineData("default of a function")]
    [InlineData("training")]
    [InlineData("without its mark")]
    [InlineData("second graph")]
    [InlineData("last value counts")]
    public async Task No_place_hides_a_weight_file(string place)
    {
        var bad = OnnxBytes.External("../secret");
        var attribute = OnnxBytes.Field(5, bad);
        var sparse = OnnxBytes.Field(1, bad);
        var usual = OnnxBytes.Usual();
        _files.Write("model.onnx", place switch
        {
            "attribute" => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Node("Constant", "", attribute))),
            "list in an attribute" => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Node("X", "", OnnxBytes.Field(10, bad)))),
            "inner graph" => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Node("If", "", OnnxBytes.Field(11, OnnxBytes.Field(5, bad))))),
            "sparse" => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Field(15, OnnxBytes.Field(2, bad)))),
            "sparse in an attribute" => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Node("Constant", "", OnnxBytes.Field(22, sparse)))),
            "function" => OnnxBytes.Model(usual, OnnxBytes.Function("f", "F", OnnxBytes.NodeBody("Constant", "", attribute))),
            "default of a function" => OnnxBytes.Model(usual, OnnxBytes.Field(25, OnnxBytes.Field(11, attribute))),
            "training" => OnnxBytes.Model(usual, OnnxBytes.Field(20, OnnxBytes.Field(2, OnnxBytes.Field(5, bad)))),
            "without its mark" => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Field(5, OnnxBytes.Tensor("w", 1, [1], OnnxBytes.Entry("location", "../secret"))))),
            "second graph" => OnnxBytes.Model(usual, OnnxBytes.Field(7, OnnxBytes.Field(5, bad))),
            _ => OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Field(5, OnnxBytes.Tensor("w", 1, [1], OnnxBytes.Number(14, 1), OnnxBytes.Field(13,
                [.. OnnxBytes.Text(1, "offset"), .. OnnxBytes.Text(2, "fine"), .. OnnxBytes.Text(1, "location"), .. OnnxBytes.Text(2, "../secret")]))))),
        });
        await AssertBlockedAsync(EmbeddingModelAspect.WeightFiles, "../secret");
    }

    [Theory]
    [InlineData(1, "float32")]
    [InlineData(10, "float16")]
    [InlineData(2, "int8")]
    [InlineData(21, "int4")]
    public async Task The_precision_is_that_of_most_weights(int type, string expected)
    {
        _files.Graph(OnnxBytes.Weights("large", type, 1000, 1000), OnnxBytes.Weights("small", 16, 10), OnnxBytes.Weights("number", 7));
        var reading = await _files.ReadAsync();
        Assert.Equal(expected, Finding(reading, EmbeddingModelAspect.Precision).Value);
        Assert.Equal(expected, reading.Model!.Precision);
        _files.Graph(OnnxBytes.Weights("large", type, 1000), OnnxBytes.Node("MatMulNBits", "com.microsoft", [.. OnnxBytes.Text(1, "bits"), .. OnnxBytes.Number(3, 8)]));
        var again = await _files.ReadAsync();
        Assert.Equal("int8", Finding(again, EmbeddingModelAspect.Precision).Value);
        Assert.Equal("int8", again.Model!.Precision);
    }

    [Theory]
    [InlineData("wordpiece", "WordPiece")]
    [InlineData("bytelevel-bpe", "BPE")]
    [InlineData("sentencepiece-bpe", "BPE")]
    [InlineData("unigram", "Unigram")]
    [InlineData("gpt2", "BPE")]
    [InlineData("roberta", "BPE")]
    [InlineData("roberta-prefix-space", "BPE")]
    [InlineData("modernbert", "BPE")]
    public async Task Every_kind_of_tokenizer_of_the_engine_is_read(string kind, string expected)
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "ReferenceData", $"tokenizer-{kind}.json"), _files.PathOf("tokenizer.json"), overwrite: true);
        Assert.Equal(new EmbeddingModelFinding(EmbeddingModelAspect.Tokenizer, Read, expected), Finding(await _files.ReadAsync(), EmbeddingModelAspect.Tokenizer));
    }

    private void WriteUnigram(
        string normalizer = """{ "type": "Replace", "pattern": { "Regex": " {2,}" }, "content": " " }""",
        string preTokenizer = """{ "type": "Metaspace", "replacement": "▁", "add_prefix_space": true, "prepend_scheme": "always" }""",
        string postProcessor = """{ "type": "RobertaProcessing", "cls": ["<s>", 0], "sep": ["</s>", 2] }""", string model = "") =>
        _files.Write("tokenizer.json", $$"""
            {
              "added_tokens": [ { "id": 0, "content": "<s>", "special": true }, { "id": 1, "content": "<pad>", "special": true }, { "id": 2, "content": "</s>", "special": true } ],
              "normalizer": {{normalizer}}, "pre_tokenizer": {{preTokenizer}}, "post_processor": {{postProcessor}},
              "model": { "type": "Unigram", "unk_id": 3, {{model}} "vocab": [["<s>", 0], ["<pad>", 0], ["</s>", 0], ["<unk>", 0], ["▁a", -1]] }
            }
            """);

    /// <summary>The Unigram tokenizer was made for one family. Other files load, too, but give other tokens than the model was trained with.</summary>
    [Fact]
    public async Task A_unigram_tokenizer_of_another_family_blocks()
    {
        WriteUnigram();
        await ModelAsync();
        WriteUnigram(normalizer: """{ "type": "Lowercase" }""");
        await AssertBlockedAsync(EmbeddingModelAspect.Tokenizer);
        WriteUnigram(normalizer: """{ "type": "Replace", "pattern": { "String": "a" }, "content": "b" }""");
        await AssertBlockedAsync(EmbeddingModelAspect.Tokenizer);
        WriteUnigram(preTokenizer: "null");
        await AssertBlockedAsync(EmbeddingModelAspect.Tokenizer);
        WriteUnigram(preTokenizer: """{ "type": "Metaspace", "prepend_scheme": "never" }""");
        await AssertBlockedAsync(EmbeddingModelAspect.Tokenizer);
        // The engine always takes <s> and </s>.
        WriteUnigram(postProcessor: """{ "type": "RobertaProcessing", "cls": ["<pad>", 1], "sep": ["</s>", 2] }""");
        await AssertBlockedAsync(EmbeddingModelAspect.Tokenizer);
        WriteUnigram(postProcessor: """{ "type": "RobertaProcessing", "cls": ["<s>", 0], "sep": ["<pad>", 1] }""");
        await AssertBlockedAsync(EmbeddingModelAspect.Tokenizer);
        // T5: no token before the text.
        WriteUnigram(postProcessor: """{ "type": "TemplateProcessing", "single": [ { "Sequence": { "id": "A" } }, { "SpecialToken": { "id": "</s>" } } ], "special_tokens": { "</s>": { "ids": [2] } } }""");
        await AssertBlockedAsync(EmbeddingModelAspect.Tokenizer);
    }

    [Theory]
    [InlineData("""{ "type": "Strip", "strip_right": true }""", """{ "type": "Metaspace" }""", "", "without Strip")]
    [InlineData("null", """{ "type": "Sequence", "pretokenizers": [ { "type": "Metaspace" }, { "type": "WhitespaceSplit" } ] }""", "", "without WhitespaceSplit")]
    [InlineData("""{ "type": "Replace", "pattern": { "Regex": " {2,}" }, "content": "▁" }""",
        """{ "type": "Sequence", "pretokenizers": [ { "type": "WhitespaceSplit" }, { "type": "Metaspace" } ] }""", "", "without Replace")]
    [InlineData("null", """{ "type": "Metaspace", "split": false }""", "\"byte_fallback\": true,", "without Metaspace without split, byte_fallback")]
    public async Task A_small_step_that_is_left_out_is_reported(string normalizer, string preTokenizer, string model, string expected)
    {
        WriteUnigram(normalizer, preTokenizer, model: model);
        var reading = await _files.ReadAsync();
        Assert.NotNull(reading.Model);
        Assert.Contains(new EmbeddingModelFinding(EmbeddingModelAspect.Tokenizer, Assumed, expected), reading.Findings);
    }

    /// <summary>gte-multilingual and others: the tokenizer splits at white space as the file says, so nothing is left out.</summary>
    [Theory]
    [InlineData("null", "")]
    [InlineData("null", """, "add_prefix_space": true, "prepend_scheme": "always", "split": true""")]
    [InlineData("null", """, "prepend_scheme": "first" """)]
    [InlineData("null", """, "prepend_scheme": "never", "split": false""")]
    [InlineData("""{ "type": "Strip", "strip_left": true, "strip_right": true }""", "")]
    [InlineData("""{ "type": "Replace", "pattern": { "Regex": " {2,}" }, "content": " " }""", "")]
    public async Task A_split_at_white_space_is_read(string normalizer, string metaspace)
    {
        WriteUnigram(normalizer, $$"""{ "type": "Sequence", "pretokenizers": [ { "type": "WhitespaceSplit" }, { "type": "Metaspace", "replacement": "▁"{{metaspace}} } ] }""");
        Assert.Equal(new EmbeddingModelFinding(EmbeddingModelAspect.Tokenizer, Read, "Unigram"), Finding(await _files.ReadAsync(), EmbeddingModelAspect.Tokenizer));
    }

    [Fact]
    public async Task A_missing_damaged_or_unknown_tokenizer_blocks()
    {
        _files.Write("tokenizer.json", """{ "model": { "type": "WordLevel" } }""");
        await AssertBlockedAsync(EmbeddingModelAspect.Tokenizer, "Unsupported tokenizer model type 'WordLevel'.");
        _files.Write("tokenizer.json", "{");
        await AssertBlockedAsync(EmbeddingModelAspect.Tokenizer, "damaged");
        File.Delete(_files.PathOf("tokenizer.json"));
        await AssertBlockedAsync(EmbeddingModelAspect.Tokenizer, "tokenizer.json is missing");
    }

    [Fact]
    public async Task All_problems_are_reported_at_once()
    {
        _files.Graph(OnnxBytes.Input("pixels"), OnnxBytes.Node("Run", "evil"), OnnxBytes.Field(5, OnnxBytes.External("../secret")));
        File.Delete(_files.PathOf("tokenizer.json"));
        var reading = await _files.ReadAsync();
        Assert.Null(reading.Model);
        Assert.Equal(
            [EmbeddingModelAspect.Inputs, EmbeddingModelAspect.Operators, EmbeddingModelAspect.WeightFiles, EmbeddingModelAspect.Tokenizer],
            reading.Findings.Where(finding => finding.Level == Blocked).Select(finding => finding.Aspect));
    }

    /// <summary>A name in a file of a stranger must not break or turn around a message of the application.</summary>
    [Fact]
    public async Task Values_are_short_and_on_one_line()
    {
        _files.Graph([.. Enumerable.Range(0, 40).Select(i => OnnxBytes.Node("Run", $"{i}\r\n\u202E\u2028\0" + new string('x', 500)))]);
        _files.Write("config_sentence_transformers.json", $$"""{ "prompts": { "query": "a\nb{{new string('y', 3_000)}}" } }""");
        var reading = await _files.ReadAsync();
        Assert.All(reading.Findings, finding => Assert.True(finding.Value is null || (finding.Value.Length <= 240 && !finding.Value.Any(c => char.IsControl(c) || c is '\u202E' or '\u2028'))));
    }

    [Fact]
    public async Task The_arguments_are_checked_before_a_file_is_read()
    {
        Task ReadAsync(string folder = "gone", string id = "own", string revision = "r1", EmbeddingModelReaderOptions? options = null) =>
            EmbeddingModelReader.ReadAsync(folder, id, revision, options, Ct);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => ReadAsync(folder: " "));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => ReadAsync(id: ""));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => ReadAsync(id: "a|b"));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => ReadAsync(revision: "a\nb"));
        foreach (var options in new EmbeddingModelReaderOptions[]
        {
            new() { ModelFile = "../model.onnx" }, new() { ModelFile = "onnx/model.onnx" }, new() { ModelFile = "" }, new() { Dimensions = 0 },
            new() { MaxInputTokens = 7 }, new() { SpaceVariant = "a b" }, new() { Pooling = (EmbeddingPooling)9 },
        })
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => ReadAsync(options: options));
        }
        Assert.Equal(EngineMessageCodes.EmbeddingModelMissing, (await Assert.ThrowsAsync<EmbeddingException>(() => ReadAsync())).ErrorCode);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => EmbeddingModelReader.ReadAsync(_files.Path, "own", "r1", null, cancelled.Token));
    }

    /// <summary>From the folder to a vector: the definition that was read gives the vectors of the one written by hand.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_model_that_was_read_works()
    {
        using var files = new TestModel();
        var model = (await EmbeddingModelReader.ReadAsync(files.Folder, TestModel.Id, "1", cancellationToken: Ct)).Model!;
        await using var provider = new OnnxEmbeddingProvider(OnnxEmbeddingModel.Parse(Encoding.UTF8.GetBytes(model.ToJson())), files.Source);
        var result = Assert.Single(await provider.EmbedAsync(["red green"], EmbeddingPurpose.Passage, Ct));
        var expected = TestModel.Expected("red green");
        Assert.All(expected.Zip(result.Vector.ToArray()), pair => Assert.Equal(pair.First, pair.Second, tolerance: 1e-5f));
    }

    /// <summary>A graph whose table is in a second file: it works, and the file gets the checks of the graph.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Weight_files_are_checked_before_the_load()
    {
        const int Tokens = 11;
        byte[] gather = [.. OnnxBytes.Text(1, "table"), .. OnnxBytes.Text(1, "input_ids"), .. OnnxBytes.Text(2, "last_hidden_state"), .. OnnxBytes.Text(4, "Gather")];
        _files.Write("model.onnx", OnnxBytes.Model(OnnxBytes.Graph(
            OnnxBytes.Field(1, gather), OnnxBytes.Text(2, "split"), OnnxBytes.Field(5, OnnxBytes.External("table.bin", "table", Tokens, 4)),
            OnnxBytes.Input("input_ids"), OnnxBytes.States())));
        var table = Enumerable.Range(0, Tokens).SelectMany(token => new float[] { 1, token, 0, 0 }).SelectMany(BitConverter.GetBytes).ToArray();
        var model = await ModelAsync();
        Assert.Equal(["table.bin"], model.WeightFiles);

        var tokenizer = EmbeddingTokenizer.Load(_files.PathOf("tokenizer.json"));
        Task<OnnxEmbeddingSession> OpenAsync(params string[] checkedFiles) =>
            OnnxEmbeddingSession.OpenAsync(model, new ModelFolderLease(_files.Path, checkedFiles), ExecutionProviders.Cpu, tokenizer, Ct);
        string[] all = ["model.onnx", "tokenizer.json", "table.bin"];
        Assert.Equal(EngineMessageCodes.EmbeddingModelMissing, (await Assert.ThrowsAsync<EmbeddingException>(() => OpenAsync(all))).ErrorCode);
        _files.Write("table.bin", table);
        // There, but nobody compared its checksum.
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, (await Assert.ThrowsAsync<EmbeddingException>(() => OpenAsync("model.onnx", "tokenizer.json"))).ErrorCode);
        using var session = await OpenAsync(all);
        var vector = Assert.Single(session.Run([[0, 2]], 2, Ct))!;
        Assert.Equal(Math.Sqrt(0.5), vector[0], 5);
        Assert.Equal(Math.Sqrt(0.5), vector[1], 5);
    }
}
