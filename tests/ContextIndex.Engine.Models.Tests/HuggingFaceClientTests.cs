// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>Downloads and file lists against a fake server: resume, redirects, the access token and broken answers.</summary>
public sealed class HuggingFaceClientTests : ModelFixture
{
    private const string Token = "hf_secretToken123";
    private readonly FakeServer _server = new();

    public HuggingFaceClientTests()
    {
        _server.Files[$"/owner/name/resolve/{new string('a', 40)}/onnx/model.onnx"] = Weights;
        _server.Files[$"/owner/name/resolve/{new string('a', 40)}/data/tokenizer.json"] = Tokenizer;
    }

    private HuggingFaceClient Client(HuggingFaceOptions? options = null) =>
        new(new HttpClient(_server), options ?? new HuggingFaceOptions { GetAccessTokenAsync = _ => ValueTask.FromResult<string?>(Token) });

    private async Task<ModelInstallResult> InstallAsync(HuggingFaceClient? client = null, ModelInstallerOptions? options = null, ModelDisk? disk = null) =>
        await (await OpenAsync(options, disk)).InstallAsync(Id, client ?? Client(), cancellationToken: Ct);

    [Fact]
    public async Task Only_an_installation_contacts_the_server()
    {
        var client = Client();
        var installer = await OpenAsync();
        await installer.GetSearchModelStatusAsync(verifyContent: true, Ct);
        Assert.Empty(_server.Requests);
        await installer.InstallAsync(Id, client, cancellationToken: Ct);
        AssertInstalled();
        Assert.Equal(2, _server.Requests.Count);
        await installer.InstallAsync(Id, client, cancellationToken: Ct);
        Assert.Equal(2, _server.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_vision_model_is_installed_with_its_projector_or_not_at_all(bool damaged)
    {
        var projector = Gguf("a projector");
        var weights = Gguf("weights");
        Model = Model with
        {
            EngineFormat = ModelFormats.GgufChat,
            Files =
            [
                FileOf("model.gguf", weights) with { RemotePath = "x-Q4_K_M.gguf", Role = ModelFileRoles.Model },
                FileOf("mmproj.gguf", projector) with { RemotePath = "mmproj-x-f16.gguf", Role = ModelFileRoles.Projector },
            ],
        };
        var folder = $"/owner/name/resolve/{Model.Revision}/";
        _server.Files[folder + "x-Q4_K_M.gguf"] = weights;
        _server.Files[folder + "mmproj-x-f16.gguf"] = damaged ? Gguf("A projector") : projector;
        var options = Options() with { SupportedEngineFormats = [ModelFormats.GgufChat] };

        if (damaged)
        {
            await FailsAsync(EngineMessageCodes.ModelFileCorrupt, async () => await InstallAsync(options: options));
            Assert.False(Directory.Exists(Installed));
            return;
        }
        var result = await InstallAsync(options: options);

        Assert.Equal(projector, File.ReadAllBytes(Path.Combine(result.Folder, result.Model.FileOf(ModelFileRoles.Projector)!.Path)));
        using var lease = await (await OpenAsync(options)).OpenModelAsync(Id, Ct);
        Assert.Equal(["mmproj.gguf", "model.gguf"], lease!.CheckedFiles!.Order(StringComparer.Ordinal));
        AssertNoLeftovers();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_truncated_download_is_continued_also_after_a_restart(bool throws)
    {
        _server.CutAfter = 250_000;
        _server.CutThrows = throws;
        await FailsAsync(EngineMessageCodes.ModelTransferInterrupted, async () => await InstallAsync());
        Assert.Equal(ModelState.Missing, await StateAsync());
        AssertNoLeftovers(exceptDownloads: true);
        var partial = Assert.Single(Directory.GetFiles(Path.Combine(ModelsFolder, ".engine-downloads", Id)));
        var kept = new FileInfo(partial).Length;
        Assert.InRange(kept, 1, 250_000);

        _server.CutAfter = null;
        await InstallAsync();

        AssertInstalled();
        Assert.Equal(kept, _server.Requests[1].RangeStart);
        Assert.Equal(Model.TotalBytes - kept, Events.OfType<ModelInstallFinished>()[^1].TransferredBytes);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.RequestedRangeNotSatisfiable)]
    public async Task A_server_that_cannot_continue_sends_the_whole_file(HttpStatusCode answerToRange)
    {
        _server.CutAfter = 250_000;
        await FailsAsync(EngineMessageCodes.ModelTransferInterrupted, async () => await InstallAsync());
        _server.CutAfter = null;
        _server.AnswerToRange = answerToRange;
        await InstallAsync();
        AssertInstalled();
    }

    [Fact]
    public async Task A_damaged_partial_download_is_discarded_and_the_next_attempt_succeeds()
    {
        _server.CutAfter = 250_000;
        await FailsAsync(EngineMessageCodes.ModelTransferInterrupted, async () => await InstallAsync());
        _server.CutAfter = null;
        var partial = Assert.Single(Directory.GetFiles(Path.Combine(ModelsFolder, ".engine-downloads", Id)));
        File.WriteAllBytes(partial, new byte[new FileInfo(partial).Length]);
        await FailsAsync(EngineMessageCodes.ModelFileCorrupt, async () => await InstallAsync());
        await InstallAsync();
        AssertInstalled();
    }

    [Fact]
    public async Task Complete_downloads_survive_a_failed_activation()
    {
        var disk = new TestDisk { BeforeMove = (_, _) => throw new UnauthorizedAccessException("in use") };
        await FailsAsync(EngineMessageCodes.ModelFolderAccessFailed, async () => await InstallAsync(disk: disk));
        AssertNoLeftovers(exceptDownloads: true);
        await InstallAsync();
        AssertInstalled();
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task An_old_partial_download_is_removed_at_the_start()
    {
        _server.CutAfter = 250_000;
        await FailsAsync(EngineMessageCodes.ModelTransferInterrupted, async () => await InstallAsync());
        var partial = Assert.Single(Directory.GetFiles(Path.Combine(ModelsFolder, ".engine-downloads", Id)));
        File.SetLastWriteTimeUtc(partial, DateTime.UtcNow.AddDays(-6));
        await OpenAsync();
        Assert.True(File.Exists(partial));
        File.SetLastWriteTimeUtc(partial, DateTime.UtcNow.AddDays(-8));
        await OpenAsync();
        AssertNoLeftovers();
    }

    [Fact]
    public async Task A_server_that_stops_sending_ends_the_transfer()
    {
        _server.CutAfter = 1000;
        _server.CutHangs = true;
        await FailsAsync(
            EngineMessageCodes.ModelTransferInterrupted,
            async () => await InstallAsync(options: Options() with { StallTimeout = TimeSpan.FromMilliseconds(200) }));
    }

    [Fact]
    public async Task The_token_goes_to_the_base_address_only_and_appears_in_no_error()
    {
        _server.RedirectFilesTo = "https://cdn-lfs.hf.co/blob";
        await InstallAsync();
        AssertInstalled();
        Assert.Equal(4, _server.Requests.Count);
        Assert.All(_server.Requests, request => Assert.Equal(request.Uri.Host == "huggingface.co" ? "Bearer " + Token : null, request.Authorization));

        _server.Status = HttpStatusCode.InternalServerError;
        var failed = await Assert.ThrowsAsync<ModelException>(async () => await Client().ListFilesAsync("owner/name", cancellationToken: Ct));
        Assert.DoesNotContain(Token, failed.ToString(), StringComparison.Ordinal);
        var options = new HuggingFaceOptions { GetAccessTokenAsync = _ => ValueTask.FromResult<string?>(Token + "\n") };
        Assert.DoesNotContain(Token, options.ToString(), StringComparison.Ordinal);
        var invalid = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Client(options).ListFilesAsync("owner/name", cancellationToken: Ct));
        Assert.DoesNotContain(Token, invalid.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://example.org/blob")]
    [InlineData("http://cdn-lfs.hf.co/blob")]
    [InlineData("https://cdn-lfs.hf.co:8443/blob")]
    [InlineData("https://user@cdn-lfs.hf.co/blob")]
    [InlineData("https://evilhf.co/blob")]
    [InlineData("https://hf.co.example.org/blob")]
    [InlineData("http://huggingface.co/blob")]
    [InlineData("file:///etc/passwd")]
    public async Task A_redirect_to_another_address_is_refused_before_it_is_contacted(string address)
    {
        _server.RedirectFilesTo = address;
        await FailsAsync(EngineMessageCodes.ModelDownloadHostRefused, async () => await InstallAsync());
        Assert.Single(_server.Requests);
        Assert.Equal(ModelState.Missing, await StateAsync());
    }

    [Theory]
    [InlineData("//[")]
    [InlineData("https://[")]
    [InlineData("https://:0")]
    [InlineData("")]
    public async Task A_redirect_without_a_usable_address_has_a_code(string address)
    {
        _server.RawLocation = address;
        await FailsAsync(EngineMessageCodes.ModelDownloadFailed, async () => await InstallAsync());
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Endless_redirects_end()
    {
        _server.RedirectFilesTo = "https://huggingface.co/owner/name/resolve";
        var exception = await FailsAsync(EngineMessageCodes.ModelDownloadFailed, async () => await InstallAsync());
        Assert.Equal("too many redirects", exception.EngineMessage.Args["Reason"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, EngineMessageCodes.ModelDownloadDenied)]
    [InlineData(HttpStatusCode.Forbidden, EngineMessageCodes.ModelDownloadDenied)]
    [InlineData(HttpStatusCode.NotFound, EngineMessageCodes.ModelFileMissing)]
    [InlineData(HttpStatusCode.ServiceUnavailable, EngineMessageCodes.ModelDownloadFailed)]
    public async Task An_error_of_the_server_has_a_code(HttpStatusCode status, string code)
    {
        _server.Status = status;
        await FailsAsync(code, async () => await InstallAsync());
    }

    [Fact]
    public async Task A_mirror_is_used_with_its_path()
    {
        _server.PathPrefix = "/mirror";
        await InstallAsync(Client(new HuggingFaceOptions { BaseAddress = new Uri("http://localhost:5001/mirror") }));
        AssertInstalled();
        Assert.All(_server.Requests, request => Assert.Equal("localhost", request.Uri.Host));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "Bearer ")]
    public async Task A_mirror_gets_the_access_token_only_when_the_host_says_so(bool send, string? scheme)
    {
        _server.PathPrefix = "/mirror";
        await InstallAsync(Client(new HuggingFaceOptions
        {
            BaseAddress = new Uri("http://localhost:5001/mirror"),
            GetAccessTokenAsync = _ => ValueTask.FromResult<string?>(Token),
            SendAccessTokenToMirror = send,
        }));
        Assert.All(_server.Requests, request => Assert.Equal(scheme is null ? null : scheme + Token, request.Authorization));
    }

    [Theory]
    [InlineData("http://huggingface.co/")]
    [InlineData("ftp://huggingface.co/")]
    [InlineData("https://user:password@huggingface.co/")]
    public void An_unsafe_base_address_is_refused(string address) =>
        Assert.Throws<ArgumentException>(() => Client(new HuggingFaceOptions { BaseAddress = new Uri(address) }));

    [Fact]
    public void A_default_authorization_is_refused()
    {
        using var http = new HttpClient(_server);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        Assert.Throws<ArgumentException>(() => new HuggingFaceClient(http));
    }

    [Fact]
    public async Task The_files_of_a_repository_are_listed_over_several_pages()
    {
        var commit = new string('b', 40);
        var sha = new string('c', 64);
        _server.Files["/api/models/owner/name/revision/main"] = Encoding.UTF8.GetBytes($$"""{"sha":"{{commit}}"}""");
        _server.Files[$"/api/models/owner/name/tree/{commit}?recursive=true"] = Encoding.UTF8.GetBytes($$"""
            [{"type":"directory","path":"onnx","size":0},
             {"type":"file","path":"onnx/model.onnx","size":130,"lfs":{"oid":"{{sha}}","size":130} },
             {"type":"file","path":"../outside","size":5}]
            """);
        _server.NextPage = $"https://huggingface.co/api/models/owner/name/tree/{commit}?recursive=true&cursor=2";
        _server.Files[$"/api/models/owner/name/tree/{commit}?recursive=true&cursor=2"] = """[{"type":"file","path":"config.json","size":7}]"""u8.ToArray();

        var list = await Client().ListFilesAsync("owner/name", cancellationToken: Ct);

        Assert.Equal(("owner/name", commit), (list.Repository, list.Revision));
        Assert.Equal([new HuggingFaceFile("onnx/model.onnx", 130, sha), new HuggingFaceFile("config.json", 7, null)], list.Files);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"sha\":\"main\"}")]
    [InlineData("<html>")]
    public async Task An_invalid_answer_has_a_code(string answer)
    {
        _server.Files["/api/models/owner/name/revision/main"] = Encoding.UTF8.GetBytes(answer);
        var exception = await Assert.ThrowsAsync<ModelException>(async () => await Client().ListFilesAsync("owner/name", cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.ModelDownloadFailed, exception.ErrorCode);
        await Assert.ThrowsAsync<ArgumentException>(async () => await Client().ListFilesAsync("../name", cancellationToken: Ct));
    }

    private void AnswerWith(string json, string revision = "main") =>
        _server.Files[$"/api/models/owner/name/revision/{revision}"] = Encoding.UTF8.GetBytes(json);

    private static readonly string Commit = new('b', 40);

    private static async Task<ModelException> RefusedAsync(string code, Func<Task> call)
    {
        var exception = await Assert.ThrowsAsync<ModelException>(call);
        Assert.Equal(code, exception.ErrorCode);
        return exception;
    }

    [Theory]
    [InlineData("""{ "sha": "$", "id": "owner/name", "gated": false, "private": false, "cardData": { "license": "apache-2.0" }, "tags": ["license:mit"] }""", "apache-2.0", false)]
    [InlineData("""{ "sha": "$", "gated": "manual", "cardData": { "license": ["mit"] } }""", "mit", true)]
    [InlineData("""{ "sha": "$", "gated": "auto", "cardData": null, "tags": ["onnx", "license:other", 5] }""", "other", true)]
    [InlineData("""{ "sha": "$", "private": true, "cardData": { "license": ["mit", "apache-2.0"] } }""", null, true)]
    [InlineData("""{ "sha": "$", "gated": null, "cardData": { "license": "<b>free</b>" } }""", null, false)]
    [InlineData("""{ "sha": "$", "cardData": [], "tags": "x" }""", null, false)]
    public async Task A_repository_says_its_commit_licence_and_access(string answer, string? licence, bool requiresAccess)
    {
        AnswerWith(answer.Replace("$", Commit, StringComparison.Ordinal));
        Assert.Equal(new HuggingFaceRepository("owner/name", Commit, licence, requiresAccess), await Client().GetRepositoryAsync("owner/name", cancellationToken: Ct));
        var request = Assert.Single(_server.Requests);
        Assert.Equal("Bearer " + Token, request.Authorization);
    }

    [Fact]
    public async Task A_manifest_is_made_from_the_repository_and_one_of_its_files()
    {
        var sha = new string('c', 64);
        AnswerWith($$"""{ "sha": "{{Commit}}", "cardData": { "license": "apache-2.0" } }""", Commit);
        var file = new HuggingFaceFile("Qwen3-Q4_K_M.gguf", 123, sha);

        var manifest = await Client().CreateManifestAsync("owner/name", Commit, file, Ct);

        Assert.Equal(ModelFormats.GgufChat, manifest.EngineFormat);
        Assert.Equal(("apache-2.0", false), (manifest.Licence.Name, manifest.Licence.RequiresAcceptance));
        Assert.Equal(("owner/name", Commit), (manifest.Repository, manifest.Revision));
        Assert.Equal([new ModelFile(file.Path, sha, file.SizeBytes)], manifest.Files);
        Assert.True(ManifestRules.IsValidId(manifest.Id));
        // Another file of the same repository (another quantization) gets another id.
        Assert.NotEqual(manifest.Id, (await Client().CreateManifestAsync("owner/name", Commit, file with { Path = "Qwen3-Q8_0.gguf" }, Ct)).Id);
    }

    /// <summary>
    /// Two different files of the same repository and commit whose unsafe characters sanitize to the same text still get different ids
    /// (Edu Index request B13): the sanitized name alone used to collapse "a!b.gguf" and "a-b.gguf" into the same id.
    /// </summary>
    [Fact]
    public async Task Two_files_whose_sanitized_name_is_the_same_still_get_different_ids()
    {
        var sha = new string('c', 64);
        AnswerWith($$"""{ "sha": "{{Commit}}", "cardData": { "license": "apache-2.0" } }""", Commit);
        var first = await Client().CreateManifestAsync("owner/name", Commit, new HuggingFaceFile("a!b.gguf", 1, sha), Ct);
        AnswerWith($$"""{ "sha": "{{Commit}}", "cardData": { "license": "apache-2.0" } }""", Commit);
        var second = await Client().CreateManifestAsync("owner/name", Commit, new HuggingFaceFile("a-b.gguf", 1, sha), Ct);

        Assert.NotEqual(first.Id, second.Id);
        Assert.True(ManifestRules.IsValidId(first.Id) && ManifestRules.IsValidId(second.Id));
    }

    /// <summary>
    /// An embedding model's manifest (Edu Index request B8) pins its ONNX weights the same way as a chat model pins its GGUF file, but hashes
    /// the small files beside them itself: Hugging Face reports no checksum for a file it does not store with Git LFS.
    /// </summary>
    [Fact]
    public async Task An_onnx_embedding_manifest_hashes_its_small_files_itself()
    {
        AnswerWith($$"""{ "sha": "{{Commit}}", "cardData": { "license": "apache-2.0" } }""", Commit);
        var weights = new HuggingFaceFile("onnx/model.onnx", 400_000, new string('c', 64));
        var tokenizer = "{\"version\":\"1.0\"}"u8.ToArray();
        _server.Files[$"/owner/name/resolve/{Commit}/data/tokenizer.json"] = tokenizer;

        var manifest = await Client().CreateManifestAsync("owner/name", Commit, weights, ["data/tokenizer.json"], 1024 * 1024, Ct);

        Assert.Equal(ModelFormats.OnnxEmbedding, manifest.EngineFormat);
        Assert.Equal(("apache-2.0", false), (manifest.Licence.Name, manifest.Licence.RequiresAcceptance));
        Assert.Equal(("owner/name", Commit), (manifest.Repository, manifest.Revision));
        Assert.Equal(2, manifest.Files.Count);
        var model = manifest.FileOf(ModelFileRoles.Model);
        Assert.Equal((weights.Path, weights.Sha256, weights.SizeBytes), (model?.Path, model?.Sha256, model?.SizeBytes));
        var small = Assert.Single(manifest.Files, file => file.Role != ModelFileRoles.Model);
        Assert.Equal(("data/tokenizer.json", Convert.ToHexString(SHA256.HashData(tokenizer)), tokenizer.LongLength), (small.Path, small.Sha256, small.SizeBytes));
        Assert.True(ManifestRules.IsValidId(manifest.Id));
    }

    [Fact]
    public async Task An_onnx_embedding_manifest_needs_at_least_one_small_file() =>
        await Assert.ThrowsAsync<ArgumentException>(async () => await Client().CreateManifestAsync(
            "owner/name", Commit, new HuggingFaceFile("model.onnx", 1, new string('c', 64)), [], 1024 * 1024, Ct));

    [Fact]
    public async Task A_later_commit_of_the_same_file_gets_another_id()
    {
        var sha = new string('c', 64);
        var otherCommit = new string('9', 40);
        var file = new HuggingFaceFile("Qwen3-Q4_K_M.gguf", 123, sha);
        AnswerWith($$"""{ "sha": "{{Commit}}", "cardData": { "license": "apache-2.0" } }""", Commit);
        var manifest = await Client().CreateManifestAsync("owner/name", Commit, file, Ct);
        AnswerWith($$"""{ "sha": "{{otherCommit}}", "cardData": { "license": "apache-2.0" } }""", otherCommit);
        var laterManifest = await Client().CreateManifestAsync("owner/name", otherCommit, file, Ct);

        Assert.NotEqual(manifest.Id, laterManifest.Id);
        Assert.True(ManifestRules.IsValidId(laterManifest.Id));
    }

    [Fact]
    public async Task A_repository_without_a_stated_licence_still_gets_a_manifest_that_needs_acceptance()
    {
        AnswerWith($$"""{ "sha": "{{Commit}}" }""", Commit);
        var manifest = await Client().CreateManifestAsync("owner/name", Commit, new HuggingFaceFile("model.gguf", 1, new string('a', 64)), Ct);
        Assert.True(manifest.Licence.RequiresAcceptance);
    }

    [Fact]
    public async Task A_file_without_a_checksum_cannot_be_pinned_into_a_manifest() =>
        await Assert.ThrowsAsync<ModelException>(
            async () => await Client().CreateManifestAsync("owner/name", Commit, new HuggingFaceFile("model.gguf", 1, null), Ct));

    [Theory]
    [InlineData("new-owner/new.name", "new-owner/new.name")]
    [InlineData("../name", "owner/name")]
    [InlineData("https://example.org/a", "owner/name")]
    public async Task A_renamed_repository_has_its_new_name_and_an_unusable_one_is_ignored(string id, string expected)
    {
        AnswerWith($$"""{ "sha": "{{Commit}}", "id": "{{id}}" }""", "refs%2Fpr%2F1");
        Assert.Equal(expected, (await Client().GetRepositoryAsync("owner/name", "refs/pr/1", Ct)).Id);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("5")]
    [InlineData("{\"sha\":\"main\"}")]
    [InlineData("{\"sha\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"cardData\":{\"license\":\"\\ud800\"}}")]
    [InlineData("<html>")]
    public async Task An_invalid_answer_about_a_repository_has_a_code(string answer)
    {
        AnswerWith(answer);
        await RefusedAsync(EngineMessageCodes.ModelDownloadFailed, () => Client().GetRepositoryAsync("owner/name", cancellationToken: Ct));
    }

    [Fact]
    public async Task A_small_file_is_read_up_to_its_limit()
    {
        var content = Encoding.UTF8.GetBytes("""{ "hidden_size": 384 }""");
        _server.Files[$"/owner/name/resolve/{Commit}/1_Pooling/my%20config.json"] = content;
        _server.Files["/owner/name/resolve/refs%2Fpr%2F1/config.json"] = content;

        Assert.Equal(content, await Client().ReadFileAsync("owner/name", Commit, "1_Pooling/my config.json", content.Length, Ct));
        Assert.Equal(content, await Client().ReadFileAsync("owner/name", "refs/pr/1", "config.json", int.MaxValue, Ct));

        var stated = await RefusedAsync(EngineMessageCodes.ModelDownloadFailed,
            () => Client().ReadFileAsync("owner/name", "refs/pr/1", "config.json", content.Length - 1, Ct));
        Assert.Equal("file too large", stated.EngineMessage.Args["Reason"]);
        // The length is not stated here: the limit counts what arrives.
        _server.CutAfter = content.Length - 1;
        var counted = await RefusedAsync(EngineMessageCodes.ModelDownloadFailed,
            () => Client().ReadFileAsync("owner/name", "refs/pr/1", "config.json", 5, Ct));
        Assert.Equal("file too large", counted.EngineMessage.Args["Reason"]);
    }

    [Fact]
    public async Task The_head_of_a_large_file_is_read_with_a_byte_range()
    {
        var content = Encoding.UTF8.GetBytes(new string('x', 1_000));
        _server.Files[$"/owner/name/resolve/{Commit}/model.gguf"] = content;

        var head = await Client().ReadFileHeadAsync("owner/name", Commit, "model.gguf", 10, Ct);

        Assert.Equal(content[..10], head.Head);
        Assert.Equal(content.Length, head.Length);
        Assert.Equal(0, _server.Requests.Single().RangeStart);
    }

    [Fact]
    public async Task A_file_no_larger_than_the_limit_is_read_whole()
    {
        var content = Encoding.UTF8.GetBytes("small file");
        _server.Files[$"/owner/name/resolve/{Commit}/model.gguf"] = content;

        var head = await Client().ReadFileHeadAsync("owner/name", Commit, "model.gguf", content.Length, Ct);

        Assert.Equal(content, head.Head);
        Assert.Equal(content.Length, head.Length);

        var moreThanTheFile = await Client().ReadFileHeadAsync("owner/name", Commit, "model.gguf", content.Length + 50, Ct);
        Assert.Equal(content, moreThanTheFile.Head);
        Assert.Equal(content.Length, moreThanTheFile.Length);
    }

    [Fact]
    public async Task A_server_that_ignores_the_range_still_gives_the_real_length()
    {
        var content = Encoding.UTF8.GetBytes(new string('y', 1_000));
        _server.Files[$"/owner/name/resolve/{Commit}/model.gguf"] = content;
        _server.AnswerToRange = HttpStatusCode.OK;

        var head = await Client().ReadFileHeadAsync("owner/name", Commit, "model.gguf", 10, Ct);

        // The whole file arrived; only what was asked for is kept, and its real length is known from what was sent.
        Assert.Equal(content[..10], head.Head);
        Assert.Equal(content.Length, head.Length);
    }

    [Fact]
    public async Task A_missing_file_s_head_has_a_code()
    {
        var missing = await RefusedAsync(EngineMessageCodes.ModelFileMissing, () => Client().ReadFileHeadAsync("owner/name", Commit, "model.gguf", 10, Ct));
        Assert.Equal("model.gguf", missing.EngineMessage.Args["File"]);
    }

    [Fact]
    public async Task Arguments_of_the_head_are_checked_like_those_of_a_whole_file()
    {
        var client = Client();
        await Assert.ThrowsAsync<ArgumentException>("repository", () => client.ReadFileHeadAsync("name", Commit, "model.gguf", 10, Ct));
        await Assert.ThrowsAsync<ArgumentException>("path", () => client.ReadFileHeadAsync("owner/name", Commit, "../model.gguf", 10, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("maxBytes", () => client.ReadFileHeadAsync("owner/name", Commit, "model.gguf", 0, Ct));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task A_small_file_follows_the_rules_of_a_download()
    {
        _server.Files[$"/owner/name/resolve/{Commit}/config.json"] = [1, 2, 3];
        _server.RedirectFilesTo = "https://cdn-lfs.hf.co/blob";
        Assert.Equal([1, 2, 3], await Client().ReadFileAsync("owner/name", Commit, "config.json", 10, Ct));
        Assert.Equal(["Bearer " + Token, null], _server.Requests.Select(request => request.Authorization));

        _server.RedirectFilesTo = "https://example.org/blob";
        await RefusedAsync(EngineMessageCodes.ModelDownloadHostRefused, () => Client().ReadFileAsync("owner/name", Commit, "config.json", 10, Ct));
        Assert.Equal(3, _server.Requests.Count);

        _server.RedirectFilesTo = null;
        var missing = await RefusedAsync(EngineMessageCodes.ModelFileMissing, () => Client().ReadFileAsync("owner/name", Commit, "modules.json", 10, Ct));
        Assert.Equal("modules.json", missing.EngineMessage.Args["File"]);
        _server.Status = HttpStatusCode.Forbidden;
        await RefusedAsync(EngineMessageCodes.ModelDownloadDenied, () => Client().ReadFileAsync("owner/name", Commit, "config.json", 10, Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_small_file_that_does_not_arrive_has_a_code(bool hangs)
    {
        _server.Files[$"/owner/name/resolve/{Commit}/config.json"] = new byte[100];
        (_server.CutAfter, _server.CutThrows, _server.CutHangs) = (10, !hangs, hangs);
        var client = Client(new HuggingFaceOptions { ListTimeout = TimeSpan.FromMilliseconds(hangs ? 200 : 30_000) });
        var failed = await RefusedAsync(EngineMessageCodes.ModelDownloadFailed, () => client.ReadFileAsync("owner/name", Commit, "config.json", 1_000, Ct));
        Assert.Equal(hangs ? "no answer in time" : "connection lost", failed.EngineMessage.Args["Reason"]);
    }

    [Fact]
    public async Task Arguments_that_lead_to_another_address_are_refused_before_a_request()
    {
        var client = Client();
        foreach (var repository in new[] { "name", "../name", "owner/name/x", "owner/..", "" })
        {
            await Assert.ThrowsAsync<ArgumentException>("repository", () => client.GetRepositoryAsync(repository, cancellationToken: Ct));
            await Assert.ThrowsAsync<ArgumentException>("repository", () => client.ReadFileAsync(repository, Commit, "config.json", 10, Ct));
        }
        foreach (var revision in new[] { "", " ", ".", ".." })
        {
            await Assert.ThrowsAsync<ArgumentException>("revision", () => client.GetRepositoryAsync("owner/name", revision, Ct));
            await Assert.ThrowsAsync<ArgumentException>("revision", () => client.ReadFileAsync("owner/name", revision, "config.json", 10, Ct));
        }
        foreach (var path in new[] { "", "/config.json", "../config.json", "a//b", "a\\b", "a?b", "https://example.org/a" })
        {
            await Assert.ThrowsAsync<ArgumentException>("path", () => client.ReadFileAsync("owner/name", Commit, path, 10, Ct));
        }
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("maxBytes", () => client.ReadFileAsync("owner/name", Commit, "config.json", 0, Ct));
        Assert.Empty(_server.Requests);
    }

    private sealed record Request(Uri Uri, string? Authorization, long? RangeStart);

    private sealed class FakeServer : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        public List<Request> Requests { get; } = [];

        public string PathPrefix { get; set; } = string.Empty;

        public string? RedirectFilesTo { get; set; }

        public string? RawLocation { get; set; }

        public string? NextPage { get; set; }

        public int? CutAfter { get; set; }

        public bool CutThrows { get; set; }

        public bool CutHangs { get; set; }

        public HttpStatusCode AnswerToRange { get; set; } = HttpStatusCode.PartialContent;

        public HttpStatusCode? Status { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var range = request.Headers.Range?.Ranges.SingleOrDefault();
            var start = range?.From;
            Requests.Add(new Request(uri, request.Headers.Authorization?.ToString(), start));
            var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
            var path = uri.PathAndQuery;
            if (Status is { } status)
            {
                response.StatusCode = status;
            }
            else if (RedirectFilesTo is { } target && path.StartsWith("/owner", StringComparison.Ordinal))
            {
                response.StatusCode = HttpStatusCode.Found;
                response.Headers.Location = new Uri(target + path);
            }
            else if (RawLocation is not null && path.StartsWith("/owner", StringComparison.Ordinal))
            {
                response.StatusCode = HttpStatusCode.Found;
                response.Headers.TryAddWithoutValidation("Location", RawLocation);
            }
            else if (!path.StartsWith(PathPrefix, StringComparison.Ordinal)
                || !Files.TryGetValue(path[PathPrefix.Length..].Replace("/blob", string.Empty, StringComparison.Ordinal), out var content))
            {
                response.StatusCode = HttpStatusCode.NotFound;
            }
            else if (start is not null && AnswerToRange == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                response.StatusCode = AnswerToRange;
            }
            else
            {
                var from = start is not null && AnswerToRange == HttpStatusCode.PartialContent ? (int)start : 0;
                var to = range is not null && AnswerToRange == HttpStatusCode.PartialContent
                    ? (int)Math.Min(range.To ?? content.Length - 1, content.Length - 1) : content.Length - 1;
                var rest = content[from..(to + 1)];
                response.Content = CutAfter is { } cut && cut < rest.Length
                    ? new StreamContent(new CutStream(rest[..cut], CutThrows, CutHangs))
                    : new ByteArrayContent(rest);
                if (from > 0 || to < content.Length - 1)
                {
                    response.StatusCode = HttpStatusCode.PartialContent;
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, content.Length);
                }
                if (NextPage is { } next && path.EndsWith("?recursive=true", StringComparison.Ordinal))
                {
                    response.Headers.Add("Link", $"<{next}>; rel=\"next\"");
                }
            }
            return Task.FromResult(response);
        }
    }

    /// <summary>Ends early: like a closed connection (an exception or just the end), or it never answers again.</summary>
    private sealed class CutStream(byte[] content, bool throws, bool hangs) : MemoryStream(content)
    {
        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            if (read == 0 && hangs)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            return read > 0 || !throws ? read : throw new HttpIOException(HttpRequestError.ResponseEnded);
        }
    }
}
