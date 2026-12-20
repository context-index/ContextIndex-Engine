// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text.Json;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>
/// Closure and size of the SQLite store: its closure through project references and restored packages may not
/// contain Npgsql, Pgvector, ASP.NET Core or any other banned package, and the size of a win-x64 deployment of it is measured (no
/// limit yet: the baseline is recorded first).
/// </summary>
public sealed class ClosureTests
{
    private const string Store = "ContextIndex.Engine.Store.Sqlite";

    [Fact]
    public void The_sqlite_store_closure_has_no_banned_package_or_framework_reference()
    {
        var closure = PackageClosure.Closure(Store);
        Assert.Empty(PackageClosure.FindBanned(closure));
        Assert.Equal(["ContextIndex.Engine", "ContextIndex.Engine.Abstractions"], closure.Projects);
        Assert.Equal(["Microsoft.NETCore.App"], closure.FrameworkReferences);
    }

    [Fact]
    public void The_sqlite_store_depends_only_on_sqlite_and_dapper_packages()
    {
        var (packages, frameworkReferences) = PackageClosure.Read(Store);
        Assert.Contains("Microsoft.Data.Sqlite", packages, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Dapper", packages, StringComparer.OrdinalIgnoreCase);
        Assert.All(packages, package => Assert.True(
            package.StartsWith("Microsoft.Data.Sqlite", StringComparison.OrdinalIgnoreCase)
            || package.StartsWith("SQLitePCLRaw.", StringComparison.OrdinalIgnoreCase)
            || package.Equals("SQLite", StringComparison.OrdinalIgnoreCase)
            || package.Equals("Dapper", StringComparison.OrdinalIgnoreCase)
            || package.StartsWith("System.", StringComparison.OrdinalIgnoreCase),
            $"Unexpected package in the SQLite store closure: {package}"));
        Assert.DoesNotContain("Microsoft.AspNetCore.App", frameworkReferences, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The same check for the packed packages is scripts/check-packages.py; this one runs on every platform of the CI.</summary>
    [Fact]
    public void Every_platform_in_natives_json_has_its_files_in_the_restored_packages()
    {
        using var listed = JsonDocument.Parse(File.ReadAllText(Path.Combine(PackageClosure.RepositoryRoot(), "natives.json")));
        var root = listed.RootElement;
        var natives = root.GetProperty("natives").EnumerateArray()
            .Where(native => native.GetProperty("broughtInBy").EnumerateArray().Any(package => package.GetString() == Store)).ToList();
        foreach (var platform in root.GetProperty("requiredRids").EnumerateArray().Concat(root.GetProperty("optionalRids").EnumerateArray()))
        {
            var runtime = platform.GetString()!;
            var files = natives.Where(native => native.GetProperty("rid").GetString() == runtime).ToList();
            var deployment = PackageClosure.MeasureDeployment(Store, runtime);
            Assert.NotEmpty(files);
            Assert.Equal(files.Select(file => file.GetProperty("name").GetString()!), deployment.NativeFiles);
            Assert.Equal(files.Sum(file => file.GetProperty("size").GetInt64()), deployment.NativeAssets);
        }
    }

    [Fact]
    public void The_win_x64_deployment_size_of_the_sqlite_store_closure_is_measured()
    {
        var size = PackageClosure.MeasureDeployment(Store, "win-x64");
        Assert.True(size.EngineAssemblies > 0);
        Assert.True(size.PackageAssemblies > 0);
        Assert.Contains("e_sqlite3.dll", size.NativeFiles, StringComparer.OrdinalIgnoreCase);
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{Store} win-x64: engine assemblies {size.EngineAssemblies} B, package assemblies {size.PackageAssemblies} B, " +
            $"native assets {size.NativeAssets} B, total {size.Total} B");
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "closure-size.txt"), line + Environment.NewLine);
    }
}
