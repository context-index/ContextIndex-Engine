// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using System.Text;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>Wrong manifests, records and server answers: every one is read or ends in a <see cref="ModelException"/> with a code.</summary>
[Collection(nameof(Robustness))]
public sealed class ModelRobustnessTests : ModelFixture
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    private static readonly string Commit = new('a', 40);

    private static string Manifest(string path = "a/model.onnx", string size = "5") =>
        $$"""
        {"id":"m","engineFormat":"onnx-embedding-1","licence":{"name":"MIT"},"repository":"owner/name","revision":"{{Commit}}",
        "files":[{"path":"{{path}}","sha256":"{{new string('0', 64)}}","sizeBytes":{{size}}}]}
        """;

    [Fact]
    public Task Damaged_manifests_have_a_code()
    {
        static (string, byte[]) Json(string name, string json) => (name, Encoding.UTF8.GetBytes(json));
        return HostileInput.ReadAllAsync(
            "models, manifests",
            [
                Json("deep lists", new string('[', 100_000)), Json("deep objects", HostileInput.Repeat("{\"files\":", 1_000_000)),
                Json("half a surrogate pair", Manifest("\\ud800")), Json("NUL", Manifest("a\\u0000b")),
                Json("huge size", Manifest(size: "99999999999999999999999")), Json("size as text", Manifest(size: "\"5\"")), Json("size as number with a point", Manifest(size: "5.5")),
                Json("a million files", Manifest().Replace("[{", "[" + HostileInput.Repeat("null,", 5_000_000) + "{", StringComparison.Ordinal)),
                Json("null", "null"), Json("a number", "1"),
                .. HostileInput.Damaged(Encoding.UTF8.GetBytes(Manifest()), HostileInput.Rounds(400)),
            ],
            (bytes, _) =>
            {
                ModelManifest.Parse(bytes);
                return Task.CompletedTask;
            },
            exception => exception is ModelException, Limit);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/../../x")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/x")]
    [InlineData("C:x")]
    [InlineData("\\\\\\\\server\\\\share\\\\x")]
    [InlineData("a\\\\..\\\\..\\\\x")]
    [InlineData("a//b")]
    [InlineData("./a")]
    [InlineData("nul")]
    [InlineData("a/con.txt")]
    [InlineData("a.")]
    [InlineData("a:stream")]
    public void Paths_that_lead_out_of_the_folder_are_refused(string path) =>
        Assert.Equal(
            EngineMessageCodes.ModelManifestInvalid,
            Assert.Throws<ModelException>(() => ModelManifest.Parse(Encoding.UTF8.GetBytes(Manifest(path)))).ErrorCode);

    [Fact]
    public Task Wrong_file_lists_have_a_code()
    {
        static (string, byte[]) Json(string name, string json) => (name, Encoding.UTF8.GetBytes(json));
        var valid = $"[{{\"type\":\"file\",\"path\":\"a.onnx\",\"size\":5,\"lfs\":{{\"oid\":\"{new string('0', 64)}\"}}}}]";
        return HostileInput.ReadAllAsync(
            "models, file lists",
            [
                Json("size as text", "[{\"type\":\"file\",\"path\":\"a\",\"size\":\"5\"}]"), Json("size null", "[{\"type\":\"file\",\"path\":\"a\",\"size\":null}]"),
                Json("huge size", "[{\"type\":\"file\",\"path\":\"a\",\"size\":1e99}]"), Json("negative size", "[{\"type\":\"file\",\"path\":\"a\",\"size\":-5}]"),
                Json("path half a surrogate pair", "[{\"type\":\"file\",\"path\":\"\\ud800\",\"size\":5}]"), Json("lfs as text", "[{\"type\":\"file\",\"path\":\"a\",\"size\":5,\"lfs\":\"x\"}]"),
                Json("entries of other types", "[1,null,\"a\",[],{}]"), Json("an object", "{}"), Json("deep lists", new string('[', 100_000)),
                Json("many files", "[" + HostileInput.Repeat("{},", 8_000_000) + "{}]"), Json("too large", "[" + new string(' ', 9_000_000) + "]"),
                .. HostileInput.Damaged(Encoding.UTF8.GetBytes(valid), HostileInput.Rounds(400)),
            ],
            async (bytes, token) =>
            {
                using var http = new HttpClient(new FixedServer(bytes));
                await new HuggingFaceClient(http).ListFilesAsync("owner/name", cancellationToken: token);
            },
            exception => exception is ModelException, Limit);
    }

    [Fact]
    public Task Wrong_answers_about_the_commit_have_a_code() => HostileInput.ReadAllAsync(
        "models, commit",
        [
            ("sha as number", "{\"sha\":1}"u8.ToArray()), ("sha half a surrogate pair", "{\"sha\":\"\\ud800\"}"u8.ToArray()), ("sha missing", "{}"u8.ToArray()),
            ("a list", "[]"u8.ToArray()), ("invalid UTF-8", [.. "{\"sha\":\""u8, 0xC3, 0x28, .. "\"}"u8]),
        ],
        async (bytes, token) =>
        {
            using var http = new HttpClient(new FixedServer("[]"u8.ToArray()) { Commit = bytes });
            await new HuggingFaceClient(http).ListFilesAsync("owner/name", cancellationToken: token);
        },
        exception => exception is ModelException, Limit);

    /// <summary>The time limit of <see cref="HttpClient"/> ends with the headers; after them the server may stay silent for ever.</summary>
    [Fact]
    public async Task A_server_that_stops_in_the_middle_of_a_list_does_not_block_for_ever()
    {
        using var http = new HttpClient(new FixedServer("[]"u8.ToArray()) { Hangs = true });
        var client = new HuggingFaceClient(http);
        var result = await HostileInput.MeasureAsync(
            "models, a list that never ends", async token => await client.ListFilesAsync("owner/name", cancellationToken: token), TimeSpan.FromSeconds(90));
        Assert.Equal(EngineMessageCodes.ModelDownloadFailed, Assert.IsType<ModelException>(result.Failure).ErrorCode);
    }

    [Fact]
    public async Task A_damaged_record_of_an_installed_model_is_no_failure()
    {
        var installer = await OpenAsync();
        await installer.InstallAsync(Id, IModelSource.FromDirectory(SourceFolder), cancellationToken: Ct);
        var record = Path.Combine(Installed, ManifestRules.RecordFileName);
        var valid = await File.ReadAllBytesAsync(record, Ct);
        await HostileInput.ReadAllAsync(
            "models, records", HostileInput.Damaged(valid, HostileInput.Rounds(100)),
            async (bytes, token) =>
            {
                await File.WriteAllBytesAsync(record, bytes, token);
                await (await OpenAsync()).GetSearchModelStatusAsync(verifyContent: false, token);
            },
            exception => exception is ModelException, Limit);
    }

    /// <summary>Answers with the same bytes to every list request.</summary>
    private sealed class FixedServer(byte[] list) : HttpMessageHandler
    {
        public byte[]? Commit { get; init; }

        public bool Hangs { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isList = request.RequestUri!.AbsolutePath.Contains("/tree/", StringComparison.Ordinal);
            var body = isList ? list : Commit ?? Encoding.UTF8.GetBytes($"{{\"sha\":\"{new string('a', 40)}\"}}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = isList && Hangs ? new StreamContent(new SilentStream()) : new ByteArrayContent(body),
            });
        }
    }

    private sealed class SilentStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}
