// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using System.Net.Http.Headers;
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
            var start = request.Headers.Range?.Ranges.Single().From;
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
                var rest = content[from..];
                response.Content = CutAfter is { } cut && cut < rest.Length
                    ? new StreamContent(new CutStream(rest[..cut], CutThrows, CutHangs))
                    : new ByteArrayContent(rest);
                if (from > 0)
                {
                    response.StatusCode = HttpStatusCode.PartialContent;
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, content.Length - 1, content.Length);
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
