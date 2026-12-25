// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// Which DirectML.dll is used, loading another one, and the safe part of a package. Packages are made here; the real one, and a DirectML that is
/// too old for a real device, are tried by hand (docs/PACKAGES.md).
/// </summary>
public sealed class DirectMlLibraryTests : IDisposable
{
    private const string Beside = "app/DirectML.dll";
    private const string Loaded = "loaded/DirectML.dll";
    private const string Preferred = "own/DirectML.dll";
    private const string System32 = "system/DirectML.dll";

    private static readonly DirectMlPackage.Limits Small = new(100_000, 1_000, 100);

    private readonly string _root = Directory.CreateTempSubdirectory("ci-engine-dml-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Target => Path.Combine(_root, "directml");

    public void Dispose() => Delete(_root);

    /// <summary>Another program, for example a virus scanner, can hold a new <c>DirectML.dll</c> for a moment.</summary>
    private static void Delete(string folder)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception exception) when (attempt < 50 && exception is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(100);
            }
        }
    }

    /// <param name="files">The places with a file; the library of the process always has one.</param>
    /// <param name="loaded">A library of this name is in the process.</param>
    /// <param name="version">The version of every file.</param>
    private static DirectMlLibraryInfo Choose(string files, bool loaded, string? version = "1.15.4") => DirectMlLibrary.Choose(
        Beside, loaded ? Loaded : null, Preferred, [System32], files.Split(' ').Contains, _ => version is null ? null : Version.Parse(version), _ => false);

    [Theory]
    [InlineData("app/DirectML.dll own/DirectML.dll system/DirectML.dll", true, Beside, false)]
    [InlineData("own/DirectML.dll system/DirectML.dll", true, Loaded, true)]
    [InlineData("own/DirectML.dll system/DirectML.dll", false, Preferred, false)]
    [InlineData("system/DirectML.dll", false, System32, false)]
    public void The_library_is_the_one_ONNX_Runtime_takes(string files, bool loaded, string expected, bool isLoaded) =>
        Assert.Equal(new DirectMlLibraryInfo(DirectMlLibraryState.Usable, expected, new Version(1, 15, 4), isLoaded), Choose(files, loaded));

    [Theory]
    [InlineData("1.13.1", DirectMlLibraryState.TooOld)]
    [InlineData("1.0.2007", DirectMlLibraryState.TooOld)]
    [InlineData(null, DirectMlLibraryState.TooOld)]
    [InlineData("1.14.0", DirectMlLibraryState.Usable)]
    [InlineData("2.0.0", DirectMlLibraryState.Usable)]
    // Not a version of the redistributable library (only 1.x and 2.x are), although most of them compare as higher than the lowest one.
    [InlineData("10.0.19041.1000", DirectMlLibraryState.TooOld)]
    [InlineData("11.0.0", DirectMlLibraryState.TooOld)]
    [InlineData("3.0.0", DirectMlLibraryState.TooOld)]
    [InlineData("0.0.0", DirectMlLibraryState.TooOld)]
    public void The_version_decides_whether_it_can_be_used(string? version, DirectMlLibraryState expected) =>
        Assert.Equal(expected, Choose(System32, false, version).State);

    [Fact]
    public void Without_a_file_it_is_missing() =>
        Assert.Equal(new DirectMlLibraryInfo(DirectMlLibraryState.Missing, null, null, false), Choose("", false));

    [Fact]
    public async Task Other_systems_have_no_DirectML()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This is Windows.");
        Assert.Equal(new DirectMlLibraryInfo(DirectMlLibraryState.NotSupported, null, null, false), DirectMlLibrary.Current("/x/DirectML.dll"));
        Assert.Throws<PlatformNotSupportedException>(() => DirectMlLibrary.Load("/x/DirectML.dll"));
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => DirectMlLibrary.ExtractAsync(Stream.Null, new string('0', 128), Target, Ct));
        Assert.False(Directory.Exists(Target));
    }

    [Fact]
    public void Only_a_full_path_to_the_library_is_accepted()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is a part of Windows.");
        foreach (var path in new[] { "DirectML.dll", @"native\DirectML.dll", @"\DirectML.dll", @"C:DirectML.dll", Path.Combine(_root, "other.dll"), _root, " " })
        {
            Assert.Throws<ArgumentException>("path", () => DirectMlLibrary.Load(path));
            Assert.Throws<ArgumentException>("preferredPath", () => DirectMlLibrary.Current(path));
        }
        Assert.Throws<ArgumentNullException>("path", () => DirectMlLibrary.Load(null!));
    }

    [Fact]
    public void Looking_loads_nothing_and_a_file_that_is_no_library_is_not_loaded()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is a part of Windows.");
        var before = DirectMlLibrary.Current();
        Assert.SkipWhen(before.IsLoaded, "Another test has loaded DirectML.");
        var path = Path.Combine(_root, "DirectML.dll");
        Assert.Equal(EngineMessageCodes.EmbeddingRuntimeMissing, Assert.Throws<EmbeddingException>(() => DirectMlLibrary.Load(path)).ErrorCode);
        Assert.Equal(before, DirectMlLibrary.Current(path));

        File.WriteAllText(path, "not a library");
        Assert.Equal(new DirectMlLibraryInfo(DirectMlLibraryState.TooOld, path, null, false), DirectMlLibrary.Current(path));
        var refused = Assert.Throws<EmbeddingException>(() => DirectMlLibrary.Load(path));
        Assert.Equal(EngineMessageCodes.EmbeddingDirectMlTooOld, refused.ErrorCode);
        Assert.DoesNotContain(_root, refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(DirectMlLibrary.LoadedPath("DirectML.dll"));
        Assert.Equal(before, DirectMlLibrary.Current());
    }

    [Fact]
    public void The_library_that_is_loaded_is_the_one_it_says()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is a part of Windows.");
        Assert.Equal(
            Path.Combine(Environment.SystemDirectory, "kernel32.dll"), DirectMlLibrary.LoadedPath("kernel32.dll"), ignoreCase: true);
        Assert.Null(DirectMlLibrary.LoadedPath(Path.Combine(_root, "kernel32.dll")));
    }

    [Fact]
    public void An_old_library_has_a_message_with_both_versions() =>
        Assert.Equal(
            "The DirectML library 1.8.0 is too old; the version 1.14.0 or a newer one is needed.",
            DirectMlLibrary.TooOld(new Version(1, 8, 0)).Message);

    private static byte[] Package(params (string Name, byte[] Content)[] files)
    {
        using var package = new MemoryStream();
        using (var archive = new ZipArchive(package, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(content);
            }
        }
        return package.ToArray();
    }

    private static byte[] GoodPackage(byte content = 1) => Package(
        ("bin/x64-win/DirectML.dll", [content, 64]), ("bin/arm64-win/DirectML.dll", [content, 65]), ("bin/x86-win/DirectML.dll", [content, 86]),
        ("bin/x64-win/DirectML.Debug.dll", [0]), ("LICENSE.txt", "terms"u8.ToArray()), ("../DirectML.dll", [0]), ("bin/x64-win/../../../evil.dll", [0]));

    private Task<string> ExtractAsync(byte[] package, string? sha512 = null, Architecture processor = Architecture.X64, DirectMlPackage.Limits? limits = null) =>
        DirectMlPackage.ExtractAsync(
            new MemoryStream(package), sha512 ?? Convert.ToHexString(SHA512.HashData(package)), Target, processor, limits ?? Small, Ct);

    private string[] Written() => [.. Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(_root, file)).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData(Architecture.X64, 64)]
    [InlineData(Architecture.Arm64, 65)]
    [InlineData(Architecture.X86, 86)]
    public async Task Only_the_library_of_the_processor_and_the_licence_are_written(Architecture processor, byte expected)
    {
        var path = await ExtractAsync(GoodPackage(), processor: processor);
        Assert.Equal(Path.Combine(Target, "DirectML.dll"), path);
        Assert.Equal([1, expected], File.ReadAllBytes(path));
        Assert.Equal("terms", File.ReadAllText(Path.Combine(Target, "DirectML-LICENSE.txt")));
        Assert.Equal([Path.Combine("directml", "DirectML-LICENSE.txt"), Path.Combine("directml", "DirectML.dll")], Written());
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => ExtractAsync(GoodPackage(), processor: Architecture.S390x));
    }

    [Fact]
    public async Task The_checksum_is_compared_before_the_package_is_read()
    {
        var package = GoodPackage();
        var hash = SHA512.HashData(package);
        await ExtractAsync(package, Convert.ToBase64String(hash));
        await ExtractAsync(package, Convert.ToHexStringLower(hash));
        Delete(Target);

        // Not a package at all: only the checksum can say so first.
        var wrong = await Assert.ThrowsAsync<InvalidDataException>(() => ExtractAsync([1, 2, 3], Convert.ToHexString(hash)));
        Assert.Contains("checksum", wrong.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidDataException>(() => ExtractAsync([1, 2, 3]));
        foreach (var invalid in new[] { "", "abc", new string('g', 128), Convert.ToHexString(SHA256.HashData(package)), Convert.ToBase64String(SHA256.HashData(package)) })
        {
            await Assert.ThrowsAsync<ArgumentException>("sha512", () => ExtractAsync(package, invalid));
        }
        Assert.Empty(Written());
    }

    [Fact]
    public async Task A_package_without_exactly_one_library_and_licence_is_refused()
    {
        byte[] some = [1];
        await Assert.ThrowsAsync<InvalidDataException>(() => ExtractAsync(Package(("LICENSE.txt", some))));
        await Assert.ThrowsAsync<InvalidDataException>(() => ExtractAsync(Package(("bin/x64-win/DirectML.dll", some))));
        await Assert.ThrowsAsync<InvalidDataException>(() => ExtractAsync(Package(
            ("LICENSE.txt", some), ("bin/x64-win/DirectML.dll", some), ("BIN/x64-win/directml.dll", some))));
        Assert.Empty(Written());
    }

    [Fact]
    public async Task Sizes_are_limited_by_what_is_read()
    {
        // Compressed to a few bytes: only the unpacked size is over the limit.
        await Assert.ThrowsAsync<InvalidDataException>(() => ExtractAsync(
            Package(("LICENSE.txt", new byte[101]), ("bin/x64-win/DirectML.dll", new byte[1]))));
        Assert.Empty(Written());
        await Assert.ThrowsAsync<InvalidDataException>(() => ExtractAsync(
            Package(("LICENSE.txt", new byte[100]), ("bin/x64-win/DirectML.dll", new byte[1_001]))));
        Assert.Equal([Path.Combine("directml", "DirectML-LICENSE.txt")], Written());
        await ExtractAsync(Package(("LICENSE.txt", new byte[100]), ("bin/x64-win/DirectML.dll", new byte[1_000])));

        var package = GoodPackage();
        await ExtractAsync(package, limits: Small with { Package = package.Length });
        await Assert.ThrowsAsync<InvalidDataException>(() => ExtractAsync(package, limits: Small with { Package = package.Length - 1 }));
    }

    [Fact]
    public async Task The_same_library_stays_and_another_one_replaces_it()
    {
        var path = await ExtractAsync(GoodPackage());
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, old);
        // Open as the loader of Windows opens it: it can be read, not replaced.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(path, await ExtractAsync(GoodPackage()));
        }
        Assert.Equal(old, File.GetLastWriteTimeUtc(path));

        await ExtractAsync(GoodPackage(content: 2));
        Assert.Equal([2, 64], File.ReadAllBytes(path));
        Assert.Equal(2, Written().Length);
    }

    [Fact]
    public async Task A_cancelled_call_and_a_relative_folder_write_nothing()
    {
        var package = GoodPackage();
        var hash = Convert.ToHexString(SHA512.HashData(package));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DirectMlPackage.ExtractAsync(
            new MemoryStream(package), hash, Target, Architecture.X64, Small, new CancellationToken(canceled: true)));
        await Assert.ThrowsAsync<ArgumentException>("targetFolder", () => DirectMlPackage.ExtractAsync(
            new MemoryStream(package), hash, "directml", Architecture.X64, Small, Ct));
        Assert.Empty(Written());
    }
}
