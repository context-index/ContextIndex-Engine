// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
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

    /// <summary>A library that no dependency file names, as after copying files by hand: it is preferred to the one of Windows.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_library_in_the_folder_of_the_application_is_used(bool inRuntimes)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The guard is for Windows only.");
        var folder = Directory.CreateTempSubdirectory("ci-engine-bare-app-").FullName;
        try
        {
            foreach (var file in Directory.GetFiles(AppFolder))
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }
            var runtime = "win-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            var target = inRuntimes ? Path.Combine(folder, "runtimes", runtime, "native") : folder;
            Directory.CreateDirectory(target);
            var library = Path.Combine(target, "onnxruntime.dll");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "runtimes", runtime, "native", "onnxruntime.dll"), library);

            var (exitCode, output, errors) = await RunAsync(folder);
            Assert.True(exitCode == 0, $"Exit code 0x{exitCode:X8}: {errors}");
            Assert.Equal(["embedded", library], output);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>The rule itself, on every Windows: also one without its own onnxruntime.dll.</summary>
    [Fact]
    public void A_library_of_the_system_folder_is_recognised()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The guard is for Windows only.");
        Assert.True(OnnxNativeLibrary.IsPartOfWindows(NativeLibrary.Load(Path.Combine(Environment.SystemDirectory, "version.dll"))));
        Assert.False(OnnxNativeLibrary.IsPartOfWindows(NativeLibrary.GetMainProgramHandle()));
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
