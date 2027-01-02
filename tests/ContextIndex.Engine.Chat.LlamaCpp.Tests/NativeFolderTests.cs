// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Runtime.InteropServices;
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

    /// <summary><see cref="LlamaCppModelOptions.DisableVulkanF16"/> sets the native library's own environment variable, once, before the
    /// first model of this process is loaded.</summary>
    [Fact]
    public async Task Disabling_vulkan_f16_sets_the_native_variable_once()
    {
        CopyPack();
        Assert.Equal(
            [Ok, "vk16-env unset", Ok, Ok, "vk16-env 1", Ok],
            (await RunAsync("folder=" + Pack, "vk16-env", "open-gpu-no-vk16", "vk16-env")).Take(6));
    }

    /// <summary><see cref="LlamaCppNativeLibrary.DisableVulkanF16"/> sets the same variable for an application that starts llama.cpp itself,
    /// without <see cref="LlamaCppModelOptions.DisableVulkanF16"/> (Edu Index 9b).</summary>
    [Fact]
    public async Task An_application_that_starts_llama_cpp_itself_can_set_the_native_variable_too()
    {
        CopyPack();
        Assert.Equal(
            [Ok, "vk16-env unset", Ok, Ok, "vk16-env 1", Ok],
            (await RunAsync("folder=" + Pack, "vk16-env", "disable-vk16", "vk16-env")).Take(6));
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

    /// <summary>The folder has only the build for the processor, as a test machine needs no graphics processor.</summary>
    [Fact]
    public async Task The_build_for_the_processor_can_be_started_by_name_and_a_build_without_a_card_says_so()
    {
        Assert.SkipWhen(
            OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64,
            "On Apple Silicon every build has Metal, a usable graphics processor: there is no build without a card.");
        CopyPack();
        Assert.Equal(
            [Ok, "processor True", Ok, "card False", Ok, Ok],
            (await RunAsync("folder=" + Pack, "processor-build", "gpu-build", "open")).Take(6));
        Assert.Equal([Ok, "card False", Ok], (await RunAsync("folder=" + Pack, "gpu-build")).Take(3));
    }

    /// <summary><see cref="LlamaCppNativeLibrary.LoadedGpuBuild"/> alone cannot tell "not started" from "started with the processor build":
    /// both are null. <see cref="LlamaCppNativeLibrary.IsStarted"/> tells them apart.</summary>
    [Fact]
    public async Task Whether_the_library_has_started_is_told_apart_from_which_build_it_loaded()
    {
        CopyPack();
        Assert.Equal(
            [Ok, "started False", Ok, "processor True", Ok, "started True", Ok, "no build", Ok],
            (await RunAsync("folder=" + Pack, "started", "processor-build", "started", "build")).Take(9));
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

    /// <summary>The build is the one for the processor with a library more: no test machine needs a graphics processor.</summary>
    [Fact]
    public async Task The_application_chooses_the_build_for_graphics_processors()
    {
        Assert.SkipUnless(LlamaCppNativeLibrary.Runtime is "win-x64" or "linux-x64", "There are no builds for graphics processors.");
        CopyPack();
        var own = Path.Combine(_folder, "my vulkan");
        CopyGpuBuild(own);
        var output = await RunAsync("folder=" + Pack, "choose=" + own, "build", "open-gpu", "build", "open-gpu", "choose=" + own);
        Assert.Equal(
            [Ok, Ok, "no build", Ok, "asked with 0", Ok, new LlamaCppBuild(LlamaCppBuildKind.Vulkan, own).ToString(), Ok, Ok, EngineMessageCodes.ChatNativeFolderTooLate],
            output.Take(10));
        Assert.Contains(output.Skip(10), file => Path.GetDirectoryName(file) == own && Path.GetFileName(file) is "llama.dll" or "libllama.so");
    }

    [Fact]
    public async Task The_application_is_asked_only_for_graphics_processors_and_can_choose_none()
    {
        Assert.SkipUnless(LlamaCppNativeLibrary.Runtime is "win-x64" or "linux-x64", "There are no builds for graphics processors.");
        CopyPack();
        CopyGpuBuild(Path.Combine(Pack, "runtimes", LlamaCppNativeLibrary.Runtime, "native", "vulkan"));
        Assert.Equal([Ok, Ok, "asked with 1", Ok, "no build", Ok], (await RunAsync("folder=" + Pack, "choose=", "open-gpu", "build")).Take(6));
        Assert.Equal([Ok, Ok, Ok], (await RunAsync("folder=" + Pack, "choose=", "open")).Take(3));
        // An incomplete choice fails the load, and the next load asks again.
        Assert.Equal(
            [Ok, Ok, "asked with 1", EngineMessageCodes.ChatNativeFolderInvalid, Ok, "asked with 1", Ok],
            (await RunAsync("folder=" + Pack, "choose=" + _folder, "open-gpu", "choose=", "open-gpu")).Take(7));
    }

    /// <summary>LLamaSharp leaves the first libraries of such a build in the process and goes on with the build for the processor.</summary>
    [Fact]
    public async Task A_chosen_build_that_cannot_be_loaded_is_not_reported_as_used()
    {
        Assert.SkipUnless(LlamaCppNativeLibrary.Runtime is "win-x64" or "linux-x64", "There are no builds for graphics processors.");
        CopyPack();
        var own = Path.Combine(_folder, "damaged");
        CopyGpuBuild(own);
        await File.WriteAllTextAsync(Path.Combine(own, LlamaCppNativeLibrary.FileName("llama")), "damaged", Ct);
        var output = await RunAsync("folder=" + Pack, "choose=" + own, "open-gpu", "build");
        Assert.Equal([Ok, Ok, "asked with 0", Ok, "no build", Ok], output.Take(6));
        Assert.Contains(output, file => Path.GetDirectoryName(file) == own);
    }

    /// <summary>The application adds the native libraries of the process at the end: there are none.</summary>
    [Fact]
    public async Task The_installed_graphics_processors_are_listed_without_a_native_library()
    {
        CopyPack();
        var output = await RunAsync("folder=" + Pack, "installed");
        Assert.Equal([Ok, Ok], output.Where(line => !line.StartsWith("gpu ", StringComparison.Ordinal)));
    }

    /// <summary>A folder without the layout of LLamaSharp. No other file is taken, although there is a complete pack and a build to choose.</summary>
    [Fact]
    public async Task The_named_library_is_used_before_everything_else()
    {
        CopyPack();
        var own = Path.Combine(_folder, "my build");
        CopyBuild(own);
        foreach (var open in new[] { "open", "open-gpu" })
        {
            var output = await RunAsync("folder=" + Pack, "choose=" + _folder, "library=" + Library(own), open, "library=" + Library(own), "build");
            // "asked with" would be the function of ChooseGpuBuild. The same library again is no change.
            Assert.Equal([Ok, Ok, Ok, Ok, Ok, "no build", Ok], output.Take(7));
            if (!OperatingSystem.IsMacOS()) // .NET does not list the libraries of a process there.
            {
                var libraries = output.Skip(7).ToList();
                Assert.All(libraries, file => Assert.Equal(own, Path.GetDirectoryName(file), ignoreCase: true));
                Assert.All(["llama", "ggml", "ggml-base", "ggml-cpu"], name => Assert.Contains(LlamaCppNativeLibrary.FileName(name), libraries.Select(Path.GetFileName)));
            }
        }
        Assert.Equal([Ok, Ok], (await RunAsync("library=" + Library(own), "open")).Take(2));
    }

    [Fact]
    public async Task The_named_library_can_be_a_build_for_graphics_processors()
    {
        Assert.SkipUnless(LlamaCppNativeLibrary.Runtime is "win-x64" or "linux-x64", "There are no builds for graphics processors.");
        var own = Path.Combine(_folder, "my build");
        CopyBuild(own);
        CopyGpuBuild(own);
        Assert.Equal(
            [Ok, Ok, new LlamaCppBuild(LlamaCppBuildKind.Vulkan, own).ToString(), Ok], (await RunAsync("library=" + Library(own), "open", "build")).Take(4));
    }

    [Fact]
    public async Task A_named_library_that_cannot_be_loaded_is_not_replaced_by_another_build()
    {
        CopyPack();
        var own = Path.Combine(_folder, "damaged");
        CopyBuild(own);
        await File.WriteAllTextAsync(Library(own), "damaged", Ct);
        Assert.Equal([Ok, Ok, EngineMessageCodes.ChatRuntimeMissing], (await RunAsync("folder=" + Pack, "library=" + Library(own), "open")).Take(3));
        Assert.Equal([Ok, Ok, Ok, Ok], (await RunAsync("folder=" + Pack, "library=" + Library(own), "no-library", "open")).Take(4));
    }

    [Fact]
    public async Task A_library_named_too_late_or_wrongly_is_refused()
    {
        CopyPack();
        var own = Path.Combine(_folder, "my build");
        CopyBuild(own);
        Assert.Equal(
            [Ok, Ok, EngineMessageCodes.ChatNativeFolderTooLate, Ok], (await RunAsync("folder=" + Pack, "open", "library=" + Library(own), "no-library")).Take(4));
        Assert.Equal(
            [Ok, "LLamaSharp found no library", EngineMessageCodes.ChatNativeFolderTooLate], await RunAsync("library=" + Library(own), "llamasharp", "open"));
        // The library of the last call that was accepted stays.
        Assert.Equal(
            [Ok, EngineMessageCodes.ChatNativeFolderInvalid, Ok],
            (await RunAsync("library=" + Library(own), "library=" + Library(Path.Combine(_folder, "missing")), "open")).Take(3));
    }

    [Fact]
    public void A_named_library_needs_its_name_and_its_companions()
    {
        var file = Library(Pack);
        Assert.Equal("the library in it does not exist", LlamaCppNativeLibrary.LibraryProblem(file));
        Assert.Equal("the library in it must be named " + LlamaCppNativeLibrary.FileName("llama"), LlamaCppNativeLibrary.LibraryProblem(_model));
        Directory.CreateDirectory(Pack);
        foreach (var name in new[] { "llama", "ggml", "ggml-base" })
        {
            File.WriteAllText(Path.Combine(Pack, LlamaCppNativeLibrary.FileName(name)), "");
            Assert.Equal(name == "ggml-base" ? null : "the build of llama.cpp in it is not complete", LlamaCppNativeLibrary.LibraryProblem(file));
        }
        foreach (var path in new[] { "", " ", LlamaCppNativeLibrary.FileName("llama") })
        {
            Assert.Throws<ArgumentException>(() => LlamaCppNativeLibrary.UseLibrary(path));
        }
    }

    [Fact]
    public void Complete_builds_are_found_without_loading_them()
    {
        var native = Path.Combine(Pack, "runtimes", LlamaCppNativeLibrary.Runtime, "native");
        foreach (var (build, names) in new Dictionary<string, string[]>
        {
            ["avx2"] = ["llama", "ggml", "ggml-base"],
            ["vulkan"] = ["llama", "ggml", "ggml-base", "ggml-vulkan"],
            ["cuda12"] = ["llama", "ggml", "ggml-base", "ggml-cuda"],
            ["cuda13"] = ["llama", "ggml", "ggml-base", "ggml-cuda"],
            ["cuda14"] = ["llama", "ggml", "ggml-cuda"],
        })
        {
            Directory.CreateDirectory(Path.Combine(native, build));
            foreach (var name in names)
            {
                File.WriteAllText(Path.Combine(native, build, LlamaCppNativeLibrary.FileName(name)), "");
            }
        }
        Assert.Equal(
            [
                new(LlamaCppBuildKind.Cuda, Path.Combine(native, "cuda13")), new(LlamaCppBuildKind.Cuda, Path.Combine(native, "cuda12")),
                new LlamaCppBuild(LlamaCppBuildKind.Vulkan, Path.Combine(native, "vulkan")),
            ],
            LlamaCppNativeLibrary.GpuBuilds([Path.Combine(_folder, "missing"), Pack]));
        Assert.Equal(
            EngineMessageCodes.ChatNativeFolderInvalid,
            Assert.Throws<ChatFailureException>(() => LlamaCppNativeLibrary.Checked([new(LlamaCppBuildKind.Vulkan, Path.Combine(native, "cuda13"))])).ErrorCode);
        Assert.Throws<ChatFailureException>(() => LlamaCppNativeLibrary.Checked([new(LlamaCppBuildKind.Vulkan, "vulkan")]));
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

    private static string Library(string folder) => Path.Combine(folder, LlamaCppNativeLibrary.FileName("llama"));

    /// <summary>The build for the processor of this machine, all its files in one folder.</summary>
    private static void CopyBuild(string target)
    {
        var native = Path.Combine(AppContext.BaseDirectory, "runtimes", LlamaCppNativeLibrary.Runtime, "native");
        Directory.CreateDirectory(target);
        // Only on x64 there are several, one for each kind of processor; every test machine has AVX2.
        var source = Path.Combine(native, "avx2");
        foreach (var file in Directory.GetFiles(Directory.Exists(source) ? source : native))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }
    }

    /// <summary>A build that calls itself one for Vulkan: its library for that is a copy of another one.</summary>
    private static void CopyGpuBuild(string target)
    {
        var native = Path.Combine(AppContext.BaseDirectory, "runtimes", LlamaCppNativeLibrary.Runtime, "native");
        var source = Directory.GetDirectories(native).First(build => Path.GetFileName(build) == "avx2");
        Directory.CreateDirectory(target);
        foreach (var name in new[] { "llama", "ggml", "ggml-base" })
        {
            File.Copy(Path.Combine(source, LlamaCppNativeLibrary.FileName(name)), Path.Combine(target, LlamaCppNativeLibrary.FileName(name)), true);
        }
        File.Copy(
            Path.Combine(source, LlamaCppNativeLibrary.FileName("ggml-base")), Path.Combine(target, LlamaCppNativeLibrary.FileName("ggml-vulkan")));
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
