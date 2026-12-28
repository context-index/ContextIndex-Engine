// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.NoHost.Tests;

/// <summary>
/// No package except Hosting needs a generic host or a service container. The project files are not enough to see that: the abstractions of
/// both (<c>Microsoft.Extensions.Hosting.Abstractions</c>, <c>Microsoft.Extensions.DependencyInjection.Abstractions</c>) are part of .NET 11,
/// so code can use them without any reference. The compiled assemblies are therefore read too.
/// </summary>
public sealed class DependencyTests
{
    private const string Hosting = "ContextIndex.Engine.Hosting";

    /// <summary>Packages, assemblies and namespaces of the generic host and the service container.</summary>
    private static readonly string[] HostNames = ["Microsoft.Extensions.Hosting", "Microsoft.Extensions.DependencyInjection", "Microsoft.AspNetCore"];

    /// <summary>Every package but Hosting itself, the Starter (no code, it exists to bring Hosting with the others) and the MSBuild SDK of the native files (no code, no reference).</summary>
    public static TheoryData<string> Packages() => [.. PackageClosure.OtherPackages(Hosting)];

    [Theory]
    [MemberData(nameof(Packages))]
    public void No_project_file_leads_to_the_host(string package) => Assert.Empty(HostReferences(package));

    [Theory]
    [MemberData(nameof(Packages))]
    public void No_assembly_uses_a_type_of_the_host_or_the_container(string package)
    {
        var assembly = Path.Combine(AppContext.BaseDirectory, package + ".dll");
        Assert.True(File.Exists(assembly), $"{package} is new: add it to the references of this test project and to {nameof(ConstructionTests)}.");
        Assert.Empty(HostTypes(assembly));
    }

    [Fact]
    public void The_checks_find_what_they_look_for()
    {
        Assert.Contains(Hosting, HostReferences(PackageClosure.StarterPackage));
        // A project file that references the package of the host.
        Assert.Contains("Microsoft.Extensions.Hosting", References(Path.Combine("tests", Hosting + ".Tests", Hosting + ".Tests.csproj")).Where(IsHost));
        // This assembly uses both kinds of types, see below.
        Assert.Equal(
            ["Microsoft.Extensions.DependencyInjection.IServiceCollection", "Microsoft.Extensions.Hosting.IHostedService", "System.IServiceProvider"],
            HostTypes(typeof(DependencyTests).Assembly.Location));
    }

    /// <summary>Only here so that the check has something to find. No package needed a reference for it: the types come with .NET.</summary>
    internal static Type[] TypesOfTheHost() =>
    [
        typeof(Microsoft.Extensions.Hosting.IHostedService),
        typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection),
        typeof(IServiceProvider),
    ];

    private static bool IsHost(string name) =>
        name == Hosting || HostNames.Any(host => name == host || name.StartsWith(host + ".", StringComparison.OrdinalIgnoreCase));

    /// <summary>The references to the host in the project file of a package and of every package it references.</summary>
    private static SortedSet<string> HostReferences(string package)
    {
        var projects = PackageClosure.SourceProjects();
        var found = new SortedSet<string>(References(Path.Combine("src", "Directory.Build.props")).Where(IsHost), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal) { package };
        var pending = new Queue<string>(seen);
        while (pending.TryDequeue(out var name))
        {
            foreach (var reference in References(Path.Combine("src", name, name + ".csproj")))
            {
                if (IsHost(reference))
                {
                    found.Add(reference);
                }
                if (projects.FirstOrDefault(project => project == reference) is { } project && seen.Add(project))
                {
                    pending.Enqueue(project);
                }
            }
        }
        return found;
    }

    /// <summary>The names of the packages, projects, frameworks and assemblies an MSBuild file references.</summary>
    private static string[] References(string file) =>
    [
        .. XDocument.Load(Path.Combine(PackageClosure.RepositoryRoot(), file)).Descendants()
            .Where(element => element.Name.LocalName is "PackageReference" or "ProjectReference" or "FrameworkReference" or "Reference")
            .Select(element => (Kind: element.Name.LocalName, Include: element.Attribute("Include")?.Value))
            .Where(reference => reference.Include is not null)
            .Select(reference => reference.Kind == "ProjectReference"
                ? Path.GetFileNameWithoutExtension(reference.Include!.Replace('\\', '/'))
                : reference.Include!),
    ];

    /// <summary>The types of the host and the container an assembly names, and <see cref="IServiceProvider"/>, which is in the core library.</summary>
    private static string[] HostTypes(string assembly)
    {
        using var file = new PEReader(File.OpenRead(assembly));
        var metadata = file.GetMetadataReader();
        return
        [
            .. metadata.TypeReferences
                .Select(metadata.GetTypeReference)
                .Select(type => metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name))
                .Where(name => name == "System.IServiceProvider" || IsHost(name))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }
}
