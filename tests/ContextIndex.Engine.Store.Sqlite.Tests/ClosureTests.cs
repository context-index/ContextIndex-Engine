// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>
/// Closure and size test skeleton (design 4.4, E4): the SQLite store's package closure may not contain Npgsql, Pgvector, ASP.NET Core
/// or any other banned package. Phase 1 extends it to the Study app's whole package set (win-x64) and adds the size baseline.
/// </summary>
public sealed class ClosureTests
{
    [Fact]
    public void The_sqlite_store_closure_has_no_banned_package_or_framework_reference() =>
        Assert.Empty(PackageClosure.FindBanned("ContextIndex.Engine.Store.Sqlite"));

    [Fact]
    public void The_sqlite_store_depends_only_on_sqlite_and_dapper_packages()
    {
        var (packages, frameworkReferences) = PackageClosure.Read("ContextIndex.Engine.Store.Sqlite");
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

    [Fact(Skip = "Phase 1: publish the Study app package set self-contained for win-x64 and store the size baseline (design 4.4).")]
    public void The_engine_share_of_the_installer_stays_within_10_percent_of_the_baseline()
    {
    }
}
