// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>What the package brings to an application, and its exceptions. These tests need no server.</summary>
public sealed class ClosureTests
{
    private const string Store = "ContextIndex.Engine.Store.PostgreSql";

    [Fact]
    public void The_store_brings_only_npgsql_and_its_two_abstractions()
    {
        var closure = PackageClosure.Closure(Store);
        Assert.Equal(
            ["Microsoft.Extensions.DependencyInjection.Abstractions", "Microsoft.Extensions.Logging.Abstractions", "Npgsql"],
            closure.Packages);
        Assert.Equal(["ContextIndex.Engine.Abstractions"], closure.Projects);
        Assert.Equal(["Microsoft.NETCore.App"], closure.FrameworkReferences);
    }

    [Fact]
    public void The_store_brings_no_native_file() =>
        Assert.Empty(PackageClosure.MeasureDeployment(Store, "win-x64").NativeFiles);
}

public sealed class PostgreSqlEngineExceptionTests : EngineExceptionTests
{
    protected override System.Reflection.Assembly[] Assemblies =>
        [typeof(IndexStoreBase).Assembly, typeof(PostgreSqlIndexStore).Assembly];
}
