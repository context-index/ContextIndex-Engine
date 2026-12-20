// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The platforms of the native ONNX Runtime package, and when a test is skipped because of them.</summary>
public sealed class NativeRuntimeTests
{
    /// <summary>The package a host adds (docs/PLATFORMS.md).</summary>
    public const string Package = "Microsoft.ML.OnnxRuntime";

    [Fact]
    public void The_native_package_has_the_documented_platforms()
    {
        // Without this test, a platform that the package drops would only show up as skipped tests.
        var platforms = NativePackages.Platforms(Package);
        string[] desktop = ["linux-arm64", "linux-x64", "osx-arm64", "osx-x64", "win-arm64", "win-x64"];
        Assert.Equal(["linux-arm64", "linux-x64", "osx-arm64", "win-arm64", "win-x64"], desktop.Where(platforms.Contains));
    }

    [Theory]
    [InlineData("linux-arm64", false)]
    [InlineData("osx-arm64", false)] // the family osx
    [InlineData("osx-x64", false)]
    [InlineData("linux-x64", true)]
    [InlineData("linux-musl-arm64", true)]
    [InlineData("win-arm64", true)] // only a managed file
    public void A_test_is_skipped_only_where_the_package_has_no_native_file(string runtime, bool skipped)
    {
        using var dependencies = JsonDocument.Parse("""
            { "targets": { ".NETCoreApp,Version=v11.0": {
                "Other/1.0.0": { "runtimeTargets": { "a.so": { "rid": "linux-x64", "assetType": "native" } } },
                "Demo/1.0.0": { "runtimeTargets": {
                    "a.so": { "rid": "linux-arm64", "assetType": "native" }, "a.dylib": { "rid": "osx", "assetType": "native" },
                    "a.dll": { "rid": "win-arm64", "assetType": "runtime" } } } } } }
            """);
        Assert.Equal(skipped, RequiresNativeAttribute.MissingOn(NativePackages.Platforms(dependencies.RootElement, "Demo"), runtime));
        Assert.Throws<InvalidOperationException>(() => NativePackages.Platforms(dependencies.RootElement, "Absent"));
    }
}
