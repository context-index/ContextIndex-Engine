// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.EditionTool;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>The command-line tool. Its key files exist only in memory here.</summary>
[RequiresNative("SQLite")]
public sealed class EditionToolTests : IAsyncDisposable
{
    private readonly EditionFixture _fixture = new();
    private readonly MemoryKeyFiles _files = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_key_signs_an_index_and_the_edition_is_verified_with_the_public_key(bool withPassword)
    {
        string[] password = withPassword ? ["--password-env", "KEY_PASSWORD"] : [];
        _files.Variables["KEY_PASSWORD"] = Guid.NewGuid().ToString();
        await using (await _fixture.CreateStoreAsync("index"))
        {
        }
        var edition = _fixture.EditionPath("tool");

        Assert.Equal(0, await RunAsync(["keygen", "--key", "private", "--public", "public", .. password]));
        Assert.Contains("WARNING: whoever has the private key file can publish under your name.", _error.ToString());
        Assert.Equal(!withPassword, _error.ToString().Contains("has no password", StringComparison.Ordinal));
        Assert.Contains(withPassword ? "ENCRYPTED PRIVATE KEY" : "BEGIN PRIVATE KEY", _files.Files["private"]);
        Assert.Equal(0, await RunAsync(
            ["sign", "--index", _fixture.PathOf("index"), "--edition", edition, "--key", "private", "--publisher", "Claimed Name", .. password]));
        Assert.Equal(0, await RunAsync(["verify", "--edition", edition, "--trust", "Example Press=public"]));
        Assert.Contains("Status: Valid", _output.ToString());
        Assert.Contains("Publisher: Example Press", _output.ToString());
        Assert.DoesNotContain("Claimed Name", _output.ToString());

        Assert.Equal(0, await RunAsync(["inspect", "--edition", edition]));
        Assert.Contains("NOT CHECKED", _output.ToString());
        Assert.Contains("Claimed publisher: Claimed Name", _output.ToString());
        Assert.Contains("Collection c: 2 documents, 2 passages", _output.ToString());

        Assert.Equal(1, await RunAsync(["verify", "--edition", edition, "--trust", "A=public", "--revoked", "A=public"]));
        Assert.Contains("Status: KeyRevoked", _output.ToString());
        await EditionFixture.ExecuteAsync(edition, "DELETE FROM chunks;");
        Assert.Equal(1, await RunAsync(["verify", "--edition", edition, "--trust", "A=public"]));
        Assert.Contains("Status: ContentChanged", _output.ToString());
        AssertNoSecret();
    }

    [Fact]
    public async Task Wrong_use_ends_with_an_explanation_and_no_secret()
    {
        Assert.Equal(0, await RunAsync(["keygen", "--key", "private", "--public", "public"]));
        _files.Variables["KEY_PASSWORD"] = Guid.NewGuid().ToString();
        Assert.Equal(0, await RunAsync(["keygen", "--key", "locked", "--public", "public2", "--password-env", "KEY_PASSWORD"]));
        _files.Variables["WRONG"] = "wrong";
        await using (await _fixture.CreateStoreAsync("index"))
        {
        }
        var index = _fixture.PathOf("index");
        var edition = _fixture.EditionPath("never");
        string[][] wrong =
        [
            [],
            ["unknown"],
            ["keygen"],
            ["keygen", "--key"],
            ["keygen", "--key", "private", "--public", "other"],
            ["keygen", "--key", "new", "--public", "other", "--password-env", "NOT_SET"],
            ["sign", "--index", index, "--edition", edition, "--publisher", "P", "--key", "missing"],
            ["sign", "--index", index, "--edition", edition, "--publisher", "P", "--key", "public"],
            ["sign", "--index", index, "--edition", edition, "--publisher", "P", "--key", "locked"],
            ["sign", "--index", index, "--edition", edition, "--publisher", "P", "--key", "locked", "--password-env", "WRONG"],
            ["sign", "--index", index + "missing", "--edition", edition, "--publisher", "P", "--key", "private"],
            ["verify", "--edition", index],
            ["verify", "--edition", index, "--trust", "public"],
            ["verify", "--edition", index, "--trust", "P=private"],
            ["verify", "--edition", index, "--trust", "P=public"],
            ["inspect", "--edition", index, "--trust", "P=public"],
        ];
        foreach (var args in wrong)
        {
            var before = _error.ToString().Length;
            Assert.Equal(2, await RunAsync(args));
            Assert.True(_error.ToString().Length > before, string.Join(' ', args));
        }
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(edition)!));
        AssertNoSecret();
    }

    [Fact]
    public async Task A_file_is_never_replaced_and_a_private_one_belongs_to_its_owner()
    {
        var path = Path.Combine(_fixture.Folder, "any text.txt");
        await new KeyFiles().CreateAsync(path, "no key", isPrivate: true, Ct);
        Assert.Equal("no key", await new KeyFiles().ReadAsync(path, Ct));
        await Assert.ThrowsAsync<IOException>(() => new KeyFiles().CreateAsync(path, "other", isPrivate: true, Ct));
        Assert.Equal("no key", await File.ReadAllTextAsync(path, Ct));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    private Task<int> RunAsync(string[] args) => new EditionCommands(_output, _error, _files).RunAsync(args, Ct);

    private void AssertNoSecret()
    {
        var printed = _output.ToString() + _error;
        foreach (var key in new[] { "private", "locked" }.Where(_files.Files.ContainsKey))
        {
            Assert.DoesNotContain(_files.Files[key].Split('\n')[1].Trim(), printed);
        }
        Assert.DoesNotContain(_files.Variables["KEY_PASSWORD"], printed);
    }

    private sealed class MemoryKeyFiles : KeyFiles
    {
        public Dictionary<string, string> Files { get; } = [];

        public Dictionary<string, string> Variables { get; } = [];

        public override Task<string> ReadAsync(string path, CancellationToken cancellationToken) =>
            Files.TryGetValue(path, out var content) ? Task.FromResult(content) : throw new FileNotFoundException("The file does not exist.");

        public override Task CreateAsync(string path, string content, bool isPrivate, CancellationToken cancellationToken) =>
            Files.TryAdd(path, content) ? Task.CompletedTask : throw new IOException("The file exists already.");

        public override string? Environment(string name) => Variables.GetValueOrDefault(name);
    }
}
