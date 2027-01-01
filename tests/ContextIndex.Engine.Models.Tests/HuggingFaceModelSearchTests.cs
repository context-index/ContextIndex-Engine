// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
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
        Assert.False(hit.HasVision);
        Assert.Equal((42, 7, new DateTimeOffset(2026, 12, 8, 23, 42, 42, TimeSpan.Zero)), (hit.Downloads, hit.Likes, hit.LastModified));
        Assert.Equal(["en", "de"], hit.Languages);
        Assert.Equal(["base/model"], hit.BaseModels);
        Assert.Equal(["BF16", "IQ2_M", "Q4_K_M"], hit.Quantizations);
        Assert.Equal(5, hit.Files.Count);
        Assert.Equal([new HuggingFaceModelFile("Model-Q4_K_M.gguf", null), new HuggingFaceModelFile("Model.i1-IQ2_M.gguf", 123)], hit.Files.Take(2));
        Assert.Empty(hit.Precisions);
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
    public async Task A_vision_config_is_recognised_without_a_projector_file_of_its_own()
    {
        _hub.Answer = _ => """
            [{ "id": "owner/vision-model", "config": { "model_type": "qwen3_vl", "vision_config": { "depth": 27 } },
               "siblings": [{ "rfilename": "model.gguf" }] },
             { "id": "owner/text-model", "config": { "model_type": "qwen3" } },
             { "id": "owner/no-config" }]
            """;

        var hits = await Client().SearchModelsAsync("", HuggingFaceModelKind.Chat, cancellationToken: Ct);

        Assert.Equal([true, false, false], hits.Select(hit => hit.HasVision));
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
            Assert.False(hit.HasVision);
            Assert.False(hit.RequiresAccess);
            Assert.Equal((0, 0), (hit.Downloads, hit.Likes));
            Assert.Empty(hit.Languages);
            Assert.Empty(hit.BaseModels);
            Assert.Empty(hit.Files);
            Assert.Empty(hit.Tags);
            Assert.Empty(hit.Quantizations);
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
