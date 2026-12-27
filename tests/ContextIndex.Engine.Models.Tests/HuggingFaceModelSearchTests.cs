// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using System.Text;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>The model search against a fake server: the requests, what is read from an answer, and the rules for the token and addresses.</summary>
public sealed class HuggingFaceModelSearchTests
{
    private const string Token = "hf_secretToken123";
    private readonly FakeHub _hub = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HuggingFaceClient Client(HuggingFaceOptions? options = null) =>
        new(new HttpClient(_hub), options ?? new HuggingFaceOptions { GetAccessTokenAsync = _ => ValueTask.FromResult<string?>(Token) });

    [Fact]
    public async Task A_chat_search_asks_for_gguf_and_reads_its_metadata()
    {
        _hub.Answer = _ => """
            [{ "id": "owner/Model-GGUF", "downloads": 42, "likes": 7, "lastModified": "2026-12-08T23:42:42.000Z", "gated": "manual",
               "pipeline_tag": "text-generation", "tags": ["gguf", "license:mit"],
               "cardData": { "license": "apache-2.0", "language": ["en", "de", "multilingual"], "base_model": "base/model" },
               "gguf": { "total": 26895998464, "architecture": "qwen3", "context_length": 262144, "totalFileSize": 11673303648 },
               "siblings": [{ "rfilename": "Model-Q4_K_M.gguf" }, { "rfilename": "Model.i1-IQ2_M.gguf", "size": 123 },
                            { "rfilename": "Model-BF16-00001-of-00002.gguf" }, { "rfilename": "mmproj-F16.gguf" },
                            { "rfilename": "README.md" }, { "rfilename": "../outside.gguf" }] }]
            """;

        var hit = Assert.Single(await Client().SearchModelsAsync("qwen 3&x", HuggingFaceModelKind.Chat, "de-CH", HuggingFaceModelSort.Likes, Ct));

        Assert.Equal(
            "https://huggingface.co/api/models?filter=gguf&search=qwen%203%26x&filter=de&sort=likes&direction=-1&limit=100"
            + "&expand=downloads&expand=likes&expand=lastModified&expand=gguf&expand=cardData&expand=tags&expand=gated&expand=pipeline_tag"
            + "&expand=siblings&expand=config",
            Assert.Single(_hub.Requests).Address);
        Assert.Equal(("owner/Model-GGUF", "apache-2.0", "text-generation", true), (hit.Id, hit.Licence, hit.PipelineTag, hit.RequiresAccess));
        Assert.Equal((26895998464, 11673303648, "qwen3", 262144), (hit.ParameterCount, hit.WeightsBytes, hit.Architecture, hit.ContextTokens));
        Assert.Equal((42, 7, new DateTimeOffset(2026, 12, 8, 23, 42, 42, TimeSpan.Zero)), (hit.Downloads, hit.Likes, hit.LastModified));
        Assert.Equal(["en", "de"], hit.Languages);
        Assert.Equal(["base/model"], hit.BaseModels);
        Assert.Equal(["BF16", "IQ2_M", "Q4_K_M"], hit.Quantizations);
        Assert.Equal(5, hit.Files.Count);
        Assert.Equal([new HuggingFaceModelFile("Model-Q4_K_M.gguf", null), new HuggingFaceModelFile("Model.i1-IQ2_M.gguf", 123)], hit.Files.Take(2));
        Assert.Empty(hit.Precisions);
        Assert.True(hit.HasVision);
    }

    // Four entries of answers of huggingface.co in 2026-12 to a chat search, with fewer files and tags and without the chat templates. The
    // "config" is as it came: the repositories of these models have a vision_config in config.json, the answer never has it.
    private const string VisionAnswer = """
        [{"id":"ggml-org/Qwen2.5-VL-3B-Instruct-GGUF","config":{},"downloads":845494,
          "gguf":{"total":3085938688,"architecture":"qwen2vl","context_length":128000,"totalFileSize":6178315264},
          "tags":["gguf","base_model:Qwen/Qwen2.5-VL-3B-Instruct","license:apache-2.0"],
          "siblings":[{"rfilename":"Qwen2.5-VL-3B-Instruct-Q4_K_M.gguf"},{"rfilename":"mmproj-Qwen2.5-VL-3B-Instruct-Q8_0.gguf"},
                      {"rfilename":"mmproj-Qwen2.5-VL-3B-Instruct-f16.gguf"}]},
         {"id":"unsloth/gemma-3-4b-it-GGUF","config":{"architectures":["Gemma3ForConditionalGeneration"],"model_type":"gemma3"},"downloads":209384,
          "gguf":{"total":3880263168,"architecture":"gemma3","context_length":131072,"totalFileSize":7767803520},
          "tags":["transformers","gguf","gemma3","image-text-to-text"],"pipeline_tag":"image-text-to-text",
          "siblings":[{"rfilename":"gemma-3-4b-it-Q4_K_M.gguf"},{"rfilename":"mmproj-BF16.gguf"},{"rfilename":"mmproj-F16.gguf"}]},
         {"id":"unsloth/gemma-3n-E2B-it-GGUF","config":{},"downloads":62018,
          "gguf":{"total":4455632480,"architecture":"gemma3n","context_length":32768,"totalFileSize":8918846560},
          "tags":["transformers","gguf","gemma3","unsloth"],"pipeline_tag":"image-text-to-text",
          "siblings":[{"rfilename":"gemma-3n-E2B-it-Q4_K_M.gguf"},{"rfilename":"gemma-3n-E2B-it-Q8_0.gguf"}]},
         {"id":"lmstudio-community/gemma-3-1b-it-GGUF","config":{},"downloads":198352,
          "gguf":{"total":999885952,"architecture":"gemma3","context_length":32768,"totalFileSize":751575552},
          "tags":["gguf","text-generation","base_model:google/gemma-3-1b-it"],"pipeline_tag":"text-generation",
          "siblings":[{"rfilename":"gemma-3-1b-it-Q4_K_M.gguf"},{"rfilename":"gemma-3-1b-it-Q8_0.gguf"}]}]
        """;

    [Fact]
    public async Task A_model_reads_images_when_the_repository_has_a_projector()
    {
        _hub.Answer = _ => VisionAnswer;

        var hits = await Client().SearchModelsAsync("x", HuggingFaceModelKind.Chat, cancellationToken: Ct);

        Assert.Equal(
            [("ggml-org/Qwen2.5-VL-3B-Instruct-GGUF", true), ("unsloth/gemma-3-4b-it-GGUF", true),
             ("unsloth/gemma-3n-E2B-it-GGUF", false), ("lmstudio-community/gemma-3-1b-it-GGUF", false)],
            hits.Select(hit => (hit.Id, hit.HasVision)));
        // The tag of the owner says images, without a projector the GGUF files cannot read them.
        Assert.Equal("image-text-to-text", hits[2].PipelineTag);
    }

    [Theory]
    [InlineData("Model.mmproj-Q8_0.gguf", true)]
    [InlineData("sub/Model-MMPROJ.GGUF", true)]
    [InlineData("mmproj/Model-Q4_K_M.gguf", false)]
    [InlineData("Old_Support/mmproj-F16.gguf_file", false)]
    [InlineData("mmproj.json", false)]
    public async Task A_projector_is_a_gguf_file_with_that_name(string file, bool expected)
    {
        _hub.Answer = _ => $$"""[{ "id": "owner/name", "siblings": [{ "rfilename": "{{file}}" }] }]""";

        var hit = Assert.Single(await Client().SearchModelsAsync("x", HuggingFaceModelKind.Chat, cancellationToken: Ct));

        Assert.Equal(expected, hit.HasVision);
    }

    [Fact]
    public async Task An_embedding_search_merges_its_requests_and_reads_safetensors()
    {
        var commit = new string('a', 40);
        _hub.Answer = address => address.Contains("pipeline_tag=feature-extraction&", StringComparison.Ordinal)
            ? $$"""
              [{ "id": "owner/small", "sha": "{{commit}}", "downloads": 5, "library_name": "sentence-transformers", "gated": false,
                 "config": { "model_type": "bert" }, "tags": ["license:mit", "base_model:quantized:base/model"],
                 "safetensors": { "parameters": { "I64": 512, "F32": 117653760 }, "total": 117654272, "totalFileSize": 470641600 },
                 "siblings": [{ "rfilename": "onnx/model.onnx" }, { "rfilename": "onnx/model_qint8_avx512.onnx" }, { "rfilename": "onnx/model_fp16.onnx" }] }]
              """
            : address.Contains("filter=onnx", StringComparison.Ordinal)
                ? """[{ "id": "owner/large", "downloads": 9 }, { "id": "owner/small", "downloads": 5 }]"""
                : "[]";

        var hits = await Client().SearchModelsAsync("", HuggingFaceModelKind.Embedding, cancellationToken: Ct);

        Assert.Equal(["owner/large", "owner/small"], hits.Select(hit => hit.Id));
        Assert.Equal(3, _hub.Requests.Count);
        Assert.All(_hub.Requests, request => Assert.DoesNotContain("search=", request.Address, StringComparison.Ordinal));
        Assert.All(_hub.Requests, request => Assert.Contains("&expand=safetensors", request.Address, StringComparison.Ordinal));
        var small = hits[1];
        Assert.Equal((commit, "mit", "bert", "sentence-transformers", false),
            (small.Revision, small.Licence, small.Architecture, small.LibraryName, small.RequiresAccess));
        Assert.Equal((117654272, 470641600), (small.ParameterCount, small.WeightsBytes));
        Assert.Equal(["F32", "I64"], small.Precisions);
        Assert.Equal(["FP16", "QINT8"], small.Quantizations);
        Assert.Equal(["base/model"], small.BaseModels);
    }

    [Fact]
    public async Task Missing_and_unusable_values_are_empty_and_a_bad_id_is_left_out()
    {
        _hub.Answer = _ => """
            [{ "id": "owner/bare" },
             { "id": "owner/odd", "downloads": -1, "likes": "many", "lastModified": "soon", "cardData": [], "tags": {}, "gguf": 5,
               "siblings": {}, "config": null, "sha": "main" },
             { "id": "../bad" }, { "id": "noowner" }, {}, 5]
            """;

        var hits = await Client().SearchModelsAsync("x", HuggingFaceModelKind.Chat, cancellationToken: Ct);

        Assert.Equal(["owner/bare", "owner/odd"], hits.Select(hit => hit.Id));
        Assert.All(hits, hit =>
        {
            Assert.Null(hit.Revision);
            Assert.Null(hit.Licence);
            Assert.Null(hit.ParameterCount);
            Assert.Null(hit.WeightsBytes);
            Assert.Null(hit.LastModified);
            Assert.Null(hit.Architecture);
            Assert.False(hit.RequiresAccess);
            Assert.Equal((0, 0), (hit.Downloads, hit.Likes));
            Assert.Empty(hit.Languages);
            Assert.Empty(hit.BaseModels);
            Assert.Empty(hit.Files);
            Assert.Empty(hit.Tags);
            Assert.Empty(hit.Quantizations);
            Assert.False(hit.HasVision);
        });
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("<html>")]
    [InlineData("[{\"id\":\"owner/name\",\"tags\":[\"\\ud800\"]}]")]
    public async Task An_invalid_answer_has_a_code(string answer)
    {
        _hub.Answer = _ => answer;
        var failed = await Assert.ThrowsAsync<ModelException>(() => Client().SearchModelsAsync("x", HuggingFaceModelKind.Chat, cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.ModelDownloadFailed, failed.ErrorCode);
        Assert.DoesNotContain(Token, failed.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_mirror_is_asked_with_its_path_and_gets_the_token_only_when_the_host_says_so(bool send)
    {
        // A mirror may pass on the link to the next page of Hugging Face; a search does not follow it.
        _hub.Link = "<https://huggingface.co/api/models?cursor=2>; rel=\"next\"";
        var client = Client(new HuggingFaceOptions
        {
            BaseAddress = new Uri("http://localhost:5001/mirror"),
            GetAccessTokenAsync = _ => ValueTask.FromResult<string?>(Token),
            SendAccessTokenToMirror = send,
        });

        await client.SearchModelsAsync("x", HuggingFaceModelKind.Chat, cancellationToken: Ct);

        var request = Assert.Single(_hub.Requests);
        Assert.StartsWith("http://localhost:5001/mirror/api/models?filter=gguf", request.Address, StringComparison.Ordinal);
        Assert.Equal(send ? "Bearer " + Token : null, request.Authorization);
    }

    [Fact]
    public async Task Redirects_and_errors_follow_the_rules_of_a_download()
    {
        _hub.RedirectTo = "https://example.org/api/models";
        var refused = await Assert.ThrowsAsync<ModelException>(() => Client().SearchModelsAsync("x", HuggingFaceModelKind.Chat, cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.ModelDownloadHostRefused, refused.ErrorCode);
        Assert.Equal("Bearer " + Token, Assert.Single(_hub.Requests).Authorization);

        _hub.RedirectTo = null;
        _hub.Status = HttpStatusCode.Unauthorized;
        var denied = await Assert.ThrowsAsync<ModelException>(() => Client().SearchModelsAsync("x", HuggingFaceModelKind.Chat, cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.ModelDownloadDenied, denied.ErrorCode);
    }

    [Fact]
    public async Task Unusable_arguments_are_refused_before_a_request()
    {
        var client = Client();
        await Assert.ThrowsAsync<ArgumentException>("text", () => client.SearchModelsAsync(new string('x', 101), HuggingFaceModelKind.Chat, cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentException>("language", () => client.SearchModelsAsync("x", HuggingFaceModelKind.Chat, "de&limit=1", cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("kind", () => client.SearchModelsAsync("x", (HuggingFaceModelKind)9, cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("sort", () => client.SearchModelsAsync("x", HuggingFaceModelKind.Chat, sort: (HuggingFaceModelSort)9, cancellationToken: Ct));
        Assert.Empty(_hub.Requests);
    }

    private sealed class FakeHub : HttpMessageHandler
    {
        public List<(string Address, string? Authorization)> Requests { get; } = [];

        public Func<string, string> Answer { get; set; } = _ => "[]";

        public string? Link { get; set; }

        public string? RedirectTo { get; set; }

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!.AbsoluteUri;
            Requests.Add((address, request.Headers.Authorization?.ToString()));
            var response = new HttpResponseMessage(Status) { RequestMessage = request, Content = new ByteArrayContent(Encoding.UTF8.GetBytes(Answer(address))) };
            if (RedirectTo is not null)
            {
                response.StatusCode = HttpStatusCode.Found;
                response.Headers.Location = new Uri(RedirectTo);
            }
            if (Link is not null)
            {
                response.Headers.Add("Link", Link);
            }
            return Task.FromResult(response);
        }
    }
}
