// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Tests that start a process, alone: it inherits the files that are open at that moment, and another test could not delete them.</summary>
[CollectionDefinition(nameof(ChildProcess), DisableParallelization = true)]
public sealed class ChildProcess;

/// <summary>
/// The native files of llama.cpp in a folder of their own. The native library is chosen once per process, so every case is a process of its
/// own: an application that has no native package. The name of the folder has letters outside ASCII, as the name of a user can have.
/// </summary>
[Collection(nameof(ChildProcess))]
public sealed class NativeFolderTests : IDisposable
{
    private const string App = "ContextIndex.Engine.Chat.LlamaCpp.BareApp";
    private const string Ok = "ok";

    private readonly string _folder = Directory.CreateTempSubdirectory("ci-engine-حزمة-").FullName;
    private readonly string _model;

    public NativeFolderTests()
    {
        _model = Path.Combine(_folder, "model.gguf");
        File.WriteAllBytes(_model, GgufRobustnessTests.WithVocabulary());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Pack => Path.Combine(_folder, "pack");

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task Without_a_folder_the_runtime_is_missing_as_before()
    {
        CopyPack();
        Assert.Equal([EngineMessageCodes.ChatRuntimeMissing], await RunAsync("open"));
        Assert.Equal([Ok, EngineMessageCodes.ChatRuntimeMissing], await RunAsync("no-folder", "open"));
    }

    [Fact]
    public async Task The_libraries_of_the_folder_are_used()
    {
        CopyPack();
        var output = await RunAsync("folder=" + Pack, "open", "folder=" + Pack, "open");
        // The same folder again is no change.
        Assert.Equal([Ok, Ok, Ok, Ok], output.Take(4));
        if (!OperatingSystem.IsMacOS()) // .NET does not list the libraries of a process there.
        {
            var libraries = output.Skip(4).ToList();
            Assert.Contains(libraries, file => file.Contains("ggml-base", StringComparison.Ordinal));
            Assert.Contains(libraries, file => Path.GetFileName(file) is "llama.dll" or "libllama.so");
            Assert.All(libraries, file => Assert.StartsWith(Pack, file, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task The_last_call_before_the_first_model_counts()
    {
        CopyPack();
        Assert.Equal([Ok, Ok, EngineMessageCodes.ChatRuntimeMissing], await RunAsync("folder=" + Pack, "no-folder", "open"));
    }

    [Fact]
    public async Task A_call_after_the_library_was_loaded_is_refused()
    {
        CopyPack();
        var other = Path.Combine(_folder, "other");
        Assert.Equal(
            [Ok, Ok, EngineMessageCodes.ChatNativeFolderTooLate, EngineMessageCodes.ChatNativeFolderTooLate, Ok],
            (await RunAsync("folder=" + Pack, "open", "folder=" + other, "no-folder", "open")).Take(5));
        // LLamaSharp does not look again after it found nothing.
        Assert.Equal(
            [EngineMessageCodes.ChatRuntimeMissing, EngineMessageCodes.ChatNativeFolderTooLate, EngineMessageCodes.ChatRuntimeMissing],
            await RunAsync("open", "folder=" + Pack, "open"));
    }

    [Fact]
    public async Task A_folder_is_not_ignored_when_the_application_used_LLamaSharp_before()
    {
        CopyPack();
        Assert.Equal(
            [Ok, "LLamaSharp found no library", EngineMessageCodes.ChatNativeFolderTooLate], await RunAsync("folder=" + Pack, "llamasharp", "open"));
    }

    [Fact]
    public async Task A_wrong_folder_is_refused_and_changes_nothing()
    {
        CopyPack();
        Assert.Equal(
            [Ok, EngineMessageCodes.ChatNativeFolderInvalid, Ok],
            (await RunAsync("folder=" + Pack, "folder=" + Path.Combine(_folder, "missing"), "open")).Take(3));
    }

    [Theory]
    [InlineData("native", "")]
    [InlineData("native/avx2", "")]
    [InlineData("native/vulkan", "ggml-vulkan")]
    [InlineData("native/cuda12", "ggml-cuda")]
    public void A_folder_needs_every_library_of_its_build(string build, string gpuLibrary)
    {
        string[] names = ["llama", "ggml", "ggml-base", .. gpuLibrary.Length == 0 ? Array.Empty<string>() : [gpuLibrary]];
        var folder = Path.Combine(Pack, "runtimes", LlamaCppNativeLibrary.Runtime, build);
        Assert.Equal("it does not exist", LlamaCppNativeLibrary.Problem(Pack));
        Directory.CreateDirectory(folder);
        Assert.Equal("it has no build of llama.cpp for this platform", LlamaCppNativeLibrary.Problem(Pack));
        foreach (var name in names)
        {
            File.WriteAllText(Path.Combine(folder, LlamaCppNativeLibrary.FileName(name)), "");
        }
        Assert.Null(LlamaCppNativeLibrary.Problem(Pack));
        foreach (var name in names.Skip(1))
        {
            var file = Path.Combine(folder, LlamaCppNativeLibrary.FileName(name));
            File.Delete(file);
            Assert.Equal("a build of llama.cpp in it is not complete", LlamaCppNativeLibrary.Problem(Pack));
            File.WriteAllText(file, "");
        }
    }

    [Fact]
    public void A_refused_folder_is_not_named_in_the_message()
    {
        var failure = Assert.Throws<ChatFailureException>(() => LlamaCppNativeLibrary.UseFolders(Path.Combine(_folder, "missing")));
        // Another test of this process may have loaded the library already.
        Assert.Contains(failure.ErrorCode, new[] { EngineMessageCodes.ChatNativeFolderInvalid, EngineMessageCodes.ChatNativeFolderTooLate });
        Assert.DoesNotContain("ci-engine", failure.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("packs/vulkan")]
    public void A_folder_needs_a_full_path(string folder) =>
        Assert.Throws<ArgumentException>(() => LlamaCppNativeLibrary.UseFolders(folder));

    /// <summary>The files of the native package for this machine, as an application would unpack them.</summary>
    private void CopyPack()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "runtimes", LlamaCppNativeLibrary.Runtime);
        Assert.True(Directory.Exists(source), "The native package has no files for this platform.");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(Pack, "runtimes", LlamaCppNativeLibrary.Runtime, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private async Task<string[]> RunAsync(params string[] steps)
    {
        var tests = Path.Combine(PackageClosure.RepositoryRoot(), "tests");
        // The output folder of the application: built with the tests, in the same configuration.
        var folder = Path.Combine(
            tests, App, Path.GetRelativePath(Path.Combine(tests, typeof(NativeFolderTests).Assembly.GetName().Name!), AppContext.BaseDirectory));
        using var process = Process.Start(new ProcessStartInfo("dotnet", [Path.Combine(folder, App + ".dll"), _model, .. steps])
        {
            // LLamaSharp also looks into the working directory; that of the tests has the native files.
            WorkingDirectory = _folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            CreateNoWindow = true,
        })!;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            Assert.True(process.ExitCode == 0, $"Exit code 0x{process.ExitCode:X8}: {await errors}");
            return (await output).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        }
        finally
        {
            process.Kill();
        }
    }
}
