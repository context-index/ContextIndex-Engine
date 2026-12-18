// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using System.Text.Json;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// Reads the restored package closure of an engine project (its <c>obj/project.assets.json</c>) for the closure test (design 4.4).
/// Skeleton: phase 1 extends it to the Study app's whole package set restored for win-x64 and adds the publish-size baseline.
/// </summary>
public static class PackageClosure
{
    /// <summary>Package id prefixes that must never be in the closure of the core packages or the SQLite store.</summary>
    public static readonly IReadOnlyList<string> BannedPackagePrefixes =
    [
        "Npgsql",
        "Pgvector",
        "Microsoft.AspNetCore.",
        "Microsoft.EntityFrameworkCore",
        "Microsoft.Extensions.Hosting",
        "Microsoft.CodeAnalysis",
        "TreeSitter",
        "Microsoft.SqlServer.TransactSql.ScriptDom",
        "Microsoft.ML.OnnxRuntime.Gpu",
        "Microsoft.ML.OnnxRuntime.DirectML",
    ];

    public static readonly IReadOnlyList<string> BannedFrameworkReferences = ["Microsoft.AspNetCore.App"];

    public static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ContextIndex.Engine.slnx")))
            {
                return directory.FullName;
            }
        }
        throw new InvalidOperationException("The repository root (ContextIndex.Engine.slnx) was not found.");
    }

    /// <summary>Package ids (all target frameworks) and framework references of a project under <c>src/</c>.</summary>
    public static (IReadOnlyList<string> Packages, IReadOnlyList<string> FrameworkReferences) Read(string projectName)
    {
        var assets = AssetsPath(projectName);
        using var json = JsonDocument.Parse(File.ReadAllText(assets));
        // Build-only references (PrivateAssets="all", for example the public API analyzer) never reach a consumer.
        var buildOnly = DirectDependencies(json.RootElement)
            .Where(d => string.Equals(d.Value, "All", StringComparison.OrdinalIgnoreCase))
            .Select(d => d.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var packages = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in json.RootElement.GetProperty("targets").EnumerateObject())
        {
            foreach (var library in target.Value.EnumerateObject())
            {
                var name = library.Name.Split('/')[0];
                if (library.Value.TryGetProperty("type", out var type) && type.GetString() == "package" && !buildOnly.Contains(name))
                {
                    packages.Add(name);
                }
            }
        }
        var frameworkReferences = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var framework in json.RootElement.GetProperty("project").GetProperty("frameworks").EnumerateObject())
        {
            if (framework.Value.TryGetProperty("frameworkReferences", out var references))
            {
                foreach (var reference in references.EnumerateObject())
                {
                    frameworkReferences.Add(reference.Name);
                }
            }
        }
        return ([.. packages], [.. frameworkReferences]);
    }

    /// <summary>The direct package references of a project under <c>src/</c> with their suppressed assets ("All" = build only).</summary>
    public static IReadOnlyDictionary<string, string> DirectDependencies(string projectName)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(AssetsPath(projectName)));
        return DirectDependencies(json.RootElement);
    }

    private static Dictionary<string, string> DirectDependencies(JsonElement root)
    {
        var dependencies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var framework in root.GetProperty("project").GetProperty("frameworks").EnumerateObject())
        {
            if (!framework.Value.TryGetProperty("dependencies", out var direct))
            {
                continue;
            }
            foreach (var dependency in direct.EnumerateObject())
            {
                dependencies[dependency.Name] = dependency.Value.TryGetProperty("suppressParent", out var suppress)
                    ? suppress.GetString() ?? string.Empty
                    : string.Empty;
            }
        }
        return dependencies;
    }

    private static string AssetsPath(string projectName)
    {
        var assets = Path.Combine(RepositoryRoot(), "src", projectName, "obj", "project.assets.json");
        return File.Exists(assets) ? assets : throw new InvalidOperationException($"{assets} does not exist: restore the solution first.");
    }

    /// <summary>The banned packages and framework references found in a project's closure.</summary>
    public static IReadOnlyList<string> FindBanned(string projectName)
    {
        var (packages, frameworkReferences) = Read(projectName);
        return
        [
            .. packages.Where(p => BannedPackagePrefixes.Any(prefix => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))),
            .. frameworkReferences.Where(f => BannedFrameworkReferences.Contains(f, StringComparer.OrdinalIgnoreCase)),
        ];
    }
}
