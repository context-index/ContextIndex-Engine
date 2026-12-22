// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// Tests that start a process, alone: it inherits the files that ONNX Runtime has open at that moment, and another test could not delete
/// its model while the process runs.
/// </summary>
[CollectionDefinition(nameof(ChildProcess), DisableParallelization = true)]
public sealed class ChildProcess;

/// <summary>
/// An application without the native ONNX Runtime package, in a process of its own: a wrong native library ends the process, and the process
/// of the tests has the right one. On a Windows without its own onnxruntime.dll the first test passes without the guard, too.
/// </summary>
[Collection(nameof(ChildProcess))]
public sealed class BareAppTests
{
    private const string App = "ContextIndex.Engine.Embeddings.Onnx.BareApp";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The output folder of the application: built with the tests, in the same configuration.</summary>
    private static string AppFolder => Path.Combine(
        PackageClosure.RepositoryRoot(), "tests", App,
        Path.GetRelativePath(Path.Combine(PackageClosure.RepositoryRoot(), "tests", typeof(BareAppTests).Assembly.GetName().Name!), AppContext.BaseDirectory));

    [Fact]
    public async Task Without_the_native_package_the_runtime_is_reported_as_missing()
    {
        var (exitCode, output, errors) = await RunAsync(AppFolder);
        Assert.True(exitCode == 0, $"Exit code 0x{exitCode:X8}: {errors}");
        // Only the code: no ONNX Runtime library stays in the process, also not the one of Windows.
        Assert.Equal([EngineMessageCodes.EmbeddingRuntimeMissing], output);
    }

    /// <summary>
    /// A library that no dependency file names, as after copying files by hand: it is used, and on Windows preferred to the one of Windows.
    /// It is newer than the managed part of the application (1.32.0 and 1.24.4), which is supported.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_newer_library_in_the_folder_of_the_application_is_used(bool inRuntimes)
    {
        var (exitCode, output, errors, library) = await RunWithAsync(TestsLibrary, inRuntimes);
        Assert.True(exitCode == 0, $"Exit code 0x{exitCode:X8}: {errors}");
        Assert.Equal("embedded", output[0]);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal([library], output[1..]);
        }
    }

    [Fact]
    public async Task A_library_of_the_same_version_is_used()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The DirectML package is for Windows only.");
        var (exitCode, output, errors, _) = await RunWithAsync(DirectMlLibrary);
        Assert.True(exitCode == 0, $"Exit code 0x{exitCode:X8}: {errors}");
        Assert.Equal("embedded", output[0]);
    }

    /// <summary>The managed part notices it by itself, but its error does not say which version is wrong.</summary>
    [Fact]
    public async Task A_library_older_than_a_newer_managed_part_is_refused_with_both_versions()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The DirectML package is for Windows only.");
        var (exitCode, output, errors, _) = await RunWithAsync(DirectMlLibrary, managed: typeof(Microsoft.ML.OnnxRuntime.OrtEnv).Assembly.Location);
        Assert.True(exitCode == 0, $"Exit code 0x{exitCode:X8}: {errors}");
        Assert.Equal([EngineMessageCodes.EmbeddingRuntimeTooOld, "Managed=1.32.0", "Native=1.24.4"], output[..3]);
    }

    /// <summary>Without the check, the managed part 1.24.4 ends the process with an access violation.</summary>
    [Fact]
    public async Task A_library_older_than_the_lowest_version_is_refused_and_does_not_end_the_process()
    {
        var old = Path.Combine(Environment.SystemDirectory, "onnxruntime.dll");
        Assert.SkipUnless(OperatingSystem.IsWindows() && File.Exists(old), "Only a Windows with its own onnxruntime.dll has an old one to test with.");
        var version = FileVersionInfo.GetVersionInfo(old);
        Assert.SkipUnless(version.FileMajorPart == 1 && version.FileMinorPart < OnnxNativeLibrary.Lowest.Minor, "The onnxruntime.dll of this Windows is not old.");
        // The one of Windows 10 (1.0) does not have the function the managed part starts with: an ordinary error, no access violation.
        Assert.SkipUnless(
            (await File.ReadAllBytesAsync(old, Ct)).AsSpan().IndexOf("OrtGetApiBase"u8) >= 0, "The onnxruntime.dll of this Windows has no C API.");
        var (exitCode, output, errors, _) = await RunWithAsync(old);
        Assert.True(exitCode == 0, $"Exit code 0x{exitCode:X8}: {errors}");
        Assert.Equal([EngineMessageCodes.EmbeddingRuntimeTooOld, "Managed=1.24.4"], output[..2]);
        Assert.StartsWith($"Native=1.{version.FileMinorPart}.", output[2], StringComparison.Ordinal);
    }

    /// <summary>The rule itself, on every Windows: also one without its own onnxruntime.dll.</summary>
    [Fact]
    public void A_library_of_the_system_folder_is_recognised()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The guard is for Windows only.");
        Assert.True(OnnxNativeLibrary.IsPartOfWindows(NativeLibrary.Load(Path.Combine(Environment.SystemDirectory, "version.dll"))));
        Assert.False(OnnxNativeLibrary.IsPartOfWindows(NativeLibrary.GetMainProgramHandle()));
    }

    private static string Platform => (OperatingSystem.IsWindows() ? "win-" : OperatingSystem.IsMacOS() ? "osx-" : "linux-")
        + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    private static string LibraryName => OperatingSystem.IsWindows() ? "onnxruntime.dll" : OperatingSystem.IsMacOS() ? "libonnxruntime.dylib" : "libonnxruntime.so";

    /// <summary>The native library of the tests, 1.32.0.</summary>
    private static string TestsLibrary => Path.Combine(AppContext.BaseDirectory, "runtimes", Platform, "native", LibraryName);

    /// <summary>The native library of the DirectML package 1.24.4, which has no newer version.</summary>
    private static string DirectMlLibrary => Path.Combine(
        typeof(BareAppTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(data => data.Key == "DirectMlPackage").Value!,
        "runtimes", Platform, "native", LibraryName);

    /// <summary>Runs a copy of the application with a native library in its folder and, when given, another managed part.</summary>
    private static async Task<(int ExitCode, string[] Output, string Errors, string Library)> RunWithAsync(
        string native, bool inRuntimes = false, string? managed = null)
    {
        var folder = Directory.CreateTempSubdirectory("ci-engine-bare-app-").FullName;
        try
        {
            foreach (var file in Directory.GetFiles(AppFolder))
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }
            if (managed is not null)
            {
                File.Copy(managed, Path.Combine(folder, Path.GetFileName(managed)), true);
            }
            var target = inRuntimes ? Path.Combine(folder, "runtimes", Platform, "native") : folder;
            Directory.CreateDirectory(target);
            var library = Path.Combine(target, LibraryName);
            File.Copy(native, library);
            var (exitCode, output, errors) = await RunAsync(folder);
            return (exitCode, output, errors, library);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static async Task<(int ExitCode, string[] Output, string Errors)> RunAsync(string folder)
    {
        using var process = Process.Start(new ProcessStartInfo("dotnet", [Path.Combine(folder, App + ".dll")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        })!;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            return (process.ExitCode, (await output).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries), await errors);
        }
        finally
        {
            process.Kill();
        }
    }
}
