// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>Capability consistency checker, store-contract shape and package closure of the core packages.</summary>
public sealed class ArchitectureTests
{
    [Fact]
    public void Every_optional_member_is_marked_with_its_feature_and_every_feature_has_a_member()
    {
        var members = StoreCapabilityChecks.FeatureMembers();
        var optional = StoreCapabilityChecks.VirtualMembers()
            .Where(m => !m.IsAbstract && m.Name.EndsWith("CoreAsync", StringComparison.Ordinal) && m.Name != "DisposeCoreAsync")
            .ToArray();
        Assert.Equal(optional.Select(m => m.Name).Order(), members.Select(m => m.Method.Name).Order());
        Assert.Equal(Enum.GetValues<StoreFeature>().Order(), members.Select(m => m.Feature).Distinct().Order());
    }

    [Fact]
    public void Public_entry_points_are_not_virtual()
    {
        var publicVirtual = typeof(IndexStoreBase).GetMethods()
            .Where(m => m.DeclaringType == typeof(IndexStoreBase) && m.IsVirtual && !m.IsFinal && m.Name != "get_Capabilities")
            .Select(m => m.Name)
            .ToArray();
        Assert.Empty(publicVirtual);
    }

    [Fact]
    public void Default_capabilities_match_the_design_table()
    {
        var defaults = StoreCapabilities.Defaults;
        Assert.Equal(CapabilityLevel.Emulated, defaults.StreamedWrite);
        Assert.Equal(CapabilityLevel.Emulated, defaults.BulkVectorLoad);
        Assert.Equal(CapabilityLevel.NotSupported, defaults.VectorSearch);
        Assert.Equal(CapabilityLevel.NoOp, defaults.VectorIndexMaintenance);
        Assert.Equal(CapabilityLevel.NoOp, defaults.PruneEmbeddings);
        Assert.Equal(CapabilityLevel.NotSupported, defaults.Deduplication);
        Assert.Equal(CapabilityLevel.Emulated, defaults.Generation);
        Assert.Equal(CapabilityLevel.Emulated, defaults.Sweep);
        Assert.Equal(CapabilityLevel.Emulated, defaults.Statistics);
        Assert.Equal(CapabilityLevel.Emulated, defaults.ReadSnapshot);
        Assert.Equal(CapabilityLevel.NotSupported, defaults.Transfer);
        Assert.Equal(CapabilityLevel.NotSupported, defaults.Graph);
        Assert.Equal(CapabilityLevel.Emulated, defaults.VectorRead);
        Assert.Equal(CapabilityLevel.Emulated, defaults.InstanceId);
        Assert.All(Enum.GetValues<StoreFeature>(), f => Assert.Equal(CapabilityLevel.Native, StoreCapabilities.AllNative.Get(f)));
    }

    [Fact]
    public void The_consistency_check_finds_misdeclared_stores()
    {
        Assert.Empty(StoreCapabilityChecks.FindInconsistencies(typeof(InMemoryIndexStore), StoreCapabilities.Defaults));
        var claimsNative = StoreCapabilityChecks.FindInconsistencies(
            typeof(InMemoryIndexStore), StoreCapabilities.Defaults with { Graph = CapabilityLevel.Native });
        Assert.Equal(2, claimsNative.Count);
        var overridesButNotSupported = StoreCapabilityChecks.FindInconsistencies(
            typeof(StatisticsStore), StoreCapabilities.Defaults with { Statistics = CapabilityLevel.NotSupported });
        Assert.Contains("GetStatisticsCoreAsync", Assert.Single(overridesButNotSupported), StringComparison.Ordinal);
    }

    [Fact]
    public void The_in_memory_store_overrides_no_optional_member()
    {
        var missing = StoreCapabilityChecks.MissingOverrides(typeof(InMemoryIndexStore));
        Assert.Equal(
            StoreCapabilityChecks.VirtualMembers().Where(m => !m.IsAbstract).Select(m => m.Name).Order(),
            missing.Order());
    }

    /// <summary>The one package that may bring Npgsql: hosts choose it, no other package refers to it.</summary>
    private const string PostgreSqlStore = "ContextIndex.Engine.Store.PostgreSql";

    public static TheoryData<string> Packages() => [.. PackageClosure.SourceProjects()];

    /// <summary>The code analyzers are the only package that may bring the parsers of programming languages, and nothing else that is banned.</summary>
    private static readonly string[] CodeParsers =
        ["Microsoft.CodeAnalysis.Analyzers", "Microsoft.CodeAnalysis.Common", "Microsoft.CodeAnalysis.CSharp", "TreeSitter.DotNet"];

    [Theory]
    [MemberData(nameof(Packages))]
    public void No_package_has_a_banned_dependency_through_project_references_or_restored_packages(string project) =>
        Assert.Equal(
            project switch
            {
                "ContextIndex.Engine.Analyzers.Code" or PackageClosure.StarterPackage => CodeParsers,
                PostgreSqlStore => ["Npgsql"],
                _ => [],
            },
            PackageClosure.FindBanned(project));

    [Fact]
    public void No_other_package_knows_the_hosting_package() =>
        Assert.All(
            PackageClosure.OtherPackages("ContextIndex.Engine.Hosting"),
            project => Assert.DoesNotContain("ContextIndex.Engine.Hosting", PackageClosure.Closure(project).Projects));

    [Theory]
    [MemberData(nameof(Packages))]
    public void No_package_references_the_postgresql_store(string project) =>
        Assert.DoesNotContain(PostgreSqlStore, PackageClosure.Closure(project).Projects);

    [Fact]
    public void The_closure_follows_project_references_and_package_framework_references()
    {
        Assert.Equal(["ContextIndex.Engine.Abstractions"], PackageClosure.Closure("ContextIndex.Engine").Projects);
        Assert.Equal(
            ["ContextIndex.Engine", "ContextIndex.Engine.Abstractions", "ContextIndex.Engine.Chat"],
            PackageClosure.Closure("ContextIndex.Engine.Testing").Projects);

        using var root = JsonDocument.Parse("""
            {"targets": {"net11.0": {
                "Npgsql/9.0.0": {"type": "package"},
                "Some.Package/1.0.0": {"type": "package", "frameworkReferences": ["Microsoft.AspNetCore.App"]},
                "Fake.Project/1.0.0": {"type": "project"}}},
             "project": {"frameworks": {"net11.0": {"dependencies": {}}}}}
            """);
        var nested = """
            {"targets": {"net11.0": {}},
             "project": {"frameworks": {"net11.0": {"frameworkReferences": {"Microsoft.AspNetCore.App": {"privateAssets": "none"}}}}}}
            """;
        var withNestedReference = PackageClosure.Closure(
            root.RootElement, name => name == "Fake.Project" ? JsonDocument.Parse(nested) : null);
        Assert.Equal(["Fake.Project"], withNestedReference.Projects);
        Assert.Equal(["Npgsql", "Microsoft.AspNetCore.App"], PackageClosure.FindBanned(withNestedReference));
        Assert.Throws<InvalidOperationException>(() => PackageClosure.Closure(root.RootElement, _ => null));
    }

    [Theory]
    [InlineData("ContextIndex.Engine.Abstractions")]
    [InlineData("ContextIndex.Engine")]
    public void Core_packages_have_no_third_party_package_yet(string project) =>
        Assert.Empty(PackageClosure.Read(project).Packages);

    private sealed class StatisticsStore : InMemoryIndexStore
    {
        protected override ValueTask<StoreStatistics> GetStatisticsCoreAsync(string collectionId, CancellationToken cancellationToken) =>
            base.GetStatisticsCoreAsync(collectionId, cancellationToken);
    }
}
