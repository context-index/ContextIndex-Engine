// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Testing;

/// <summary>The packages, framework references and engine projects a package brings to a consumer.</summary>
public sealed record PackageClosureResult(
    IReadOnlyList<string> Packages, IReadOnlyList<string> FrameworkReferences, IReadOnlyList<string> Projects);

/// <summary>What deploying a package closure for one runtime adds, in bytes (the engine's share of an installer).</summary>
public sealed record DeploymentSize(long EngineAssemblies, long PackageAssemblies, long NativeAssets, IReadOnlyList<string> NativeFiles)
{
    public long Total => EngineAssemblies + PackageAssemblies + NativeAssets;
}

/// <summary>
/// Reads the restored closure of the engine's packages for the closure and size tests. A package's closure is the
/// packages its restore resolved (all target frameworks, without build-only references such as the public API analyzer), plus the
/// framework references of the package itself, of every engine project it references (followed through their own restore
/// results) and of every package in it. Project and package names are checked against fixed patterns and the repository's own
/// project list before any path is built from them.
/// </summary>
public static partial class PackageClosure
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

    /// <summary>The project names under <c>src/</c> (the allow-list for every project name read from a restore result).</summary>
    public static IReadOnlyList<string> SourceProjects() =>
    [
        .. Directory.GetFiles(Path.Combine(RepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .Where(name => ProjectName().IsMatch(name))
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>The meta-package: no code, only dependencies on other packages. It is the one package that references packages for others to use.</summary>
    public const string StarterPackage = "ContextIndex.Engine.Starter";

    /// <summary>The MSBuild SDK of the native files: no assembly of its own, no reference to any package, nothing that could reference another package.</summary>
    public const string NativesSdkPackage = "ContextIndex.Engine.Natives.Sdk";

    /// <summary>The packages that must not reference <paramref name="package"/>: every package but itself, the meta-package and the SDK package.</summary>
    public static IReadOnlyList<string> OtherPackages(string package) =>
        [.. SourceProjects().Where(project => project != package && project != StarterPackage && project != NativesSdkPackage)];

    /// <summary>The closure of a project under <c>src/</c>.</summary>
    public static PackageClosureResult Closure(string projectName)
    {
        var projects = SourceProjects();
        using var root = LoadAssets(Known(projectName, projects));
        return Closure(root.RootElement, name => projects.Contains(name, StringComparer.Ordinal) ? LoadAssets(Known(name, projects)) : null);
    }

    /// <summary>
    /// The closure of <paramref name="root"/> (a restore result); <paramref name="loadProject"/> returns the restore result of a
    /// referenced project, or null for a project outside the allow-list (which then fails the closure).
    /// </summary>
    public static PackageClosureResult Closure(JsonElement root, Func<string, JsonDocument?> loadProject)
    {
        ArgumentNullException.ThrowIfNull(loadProject);
        var buildOnly = BuildOnlyDependencies(root);
        var packages = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var frameworkReferences = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var projects = new SortedSet<string>(StringComparer.Ordinal);
        AddFrameworkReferences(root, frameworkReferences);
        var pending = new Queue<string>();
        foreach (var (name, library) in TargetLibraries(root))
        {
            var type = library.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type == "package" && !buildOnly.Contains(name))
            {
                packages.Add(name);
                if (library.TryGetProperty("frameworkReferences", out var references))
                {
                    foreach (var reference in references.EnumerateArray())
                    {
                        frameworkReferences.Add(reference.GetString() ?? string.Empty);
                    }
                }
            }
            else if (type == "project" && projects.Add(name))
            {
                pending.Enqueue(name);
            }
        }
        while (pending.TryDequeue(out var project))
        {
            using var assets = loadProject(project)
                ?? throw new InvalidOperationException("A referenced project is not one of the repository's projects.");
            AddFrameworkReferences(assets.RootElement, frameworkReferences);
            foreach (var (name, library) in TargetLibraries(assets.RootElement))
            {
                if (library.TryGetProperty("type", out var t) && t.GetString() == "project" && projects.Add(name))
                {
                    pending.Enqueue(name);
                }
            }
        }
        return new PackageClosureResult([.. packages], [.. frameworkReferences], [.. projects]);
    }

    /// <summary>Package ids (all target frameworks) and framework references of a project's closure.</summary>
    public static (IReadOnlyList<string> Packages, IReadOnlyList<string> FrameworkReferences) Read(string projectName)
    {
        var closure = Closure(projectName);
        return (closure.Packages, closure.FrameworkReferences);
    }

    /// <summary>The direct package references of a project under <c>src/</c> with their suppressed assets ("All" = build only).</summary>
    public static IReadOnlyDictionary<string, string> DirectDependencies(string projectName)
    {
        using var assets = LoadAssets(Known(projectName, SourceProjects()));
        return DirectDependencies(assets.RootElement);
    }

    /// <summary>The banned packages and framework references found in a project's closure.</summary>
    public static IReadOnlyList<string> FindBanned(string projectName) => FindBanned(Closure(projectName));

    public static IReadOnlyList<string> FindBanned(PackageClosureResult closure)
    {
        ArgumentNullException.ThrowIfNull(closure);
        return
        [
            .. closure.Packages.Where(p => BannedPackagePrefixes.Any(prefix => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))),
            .. closure.FrameworkReferences.Where(f => BannedFrameworkReferences.Contains(f, StringComparer.OrdinalIgnoreCase)),
        ];
    }

    /// <summary>
    /// The bytes a deployment of <paramref name="projectName"/> for <paramref name="runtime"/> adds: the engine assemblies of its
    /// closure (as built next to the running tests), the runtime assemblies of its packages and their native assets for the runtime
    /// (exact runtime id or its family, for example <c>win-x64</c> and <c>win</c>), read from the NuGet packages folder.
    /// </summary>
    public static DeploymentSize MeasureDeployment(string projectName, string runtime)
    {
        if (!RuntimeId().IsMatch(runtime))
        {
            throw new ArgumentException("The runtime id is not of the form os-arch.", nameof(runtime));
        }
        var projects = SourceProjects();
        var name = Known(projectName, projects);
        var closure = Closure(name);
        long engine = 0;
        foreach (var project in closure.Projects.Append(name))
        {
            var assembly = Path.Combine(AppContext.BaseDirectory, Known(project, projects) + ".dll");
            engine += File.Exists(assembly) ? new FileInfo(assembly).Length : throw new FileNotFoundException("An engine assembly is missing.", Path.GetFileName(assembly));
        }

        using var assets = LoadAssets(name);
        var root = assets.RootElement;
        var packagesFolder = PackagesFolder(root);
        var family = runtime[..runtime.IndexOf('-', StringComparison.Ordinal)];
        var buildOnly = BuildOnlyDependencies(root);
        var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long managed = 0, native = 0;
        var nativeFiles = new List<string>();
        var libraries = root.GetProperty("libraries");
        foreach (var (key, library) in TargetLibraryEntries(root))
        {
            var id = key.Split('/')[0];
            if (!library.TryGetProperty("type", out var type) || type.GetString() != "package" || buildOnly.Contains(id))
            {
                continue;
            }
            var packagePath = libraries.GetProperty(key).GetProperty("path").GetString() ?? string.Empty;
            if (!PackagePath().IsMatch(packagePath))
            {
                throw new InvalidOperationException("A package path in the restore result has an unexpected form.");
            }
            if (library.TryGetProperty("runtime", out var runtimeAssets))
            {
                foreach (var file in runtimeAssets.EnumerateObject())
                {
                    managed += SizeOf(packagesFolder, packagePath, file.Name, counted);
                }
            }
            if (library.TryGetProperty("runtimeTargets", out var targets))
            {
                foreach (var file in targets.EnumerateObject())
                {
                    var rid = file.Value.TryGetProperty("rid", out var r) ? r.GetString() : null;
                    if (rid != runtime && rid != family)
                    {
                        continue;
                    }
                    var size = SizeOf(packagesFolder, packagePath, file.Name, counted);
                    if (file.Value.TryGetProperty("assetType", out var assetType) && assetType.GetString() == "native")
                    {
                        native += size;
                        if (size > 0)
                        {
                            nativeFiles.Add(Path.GetFileName(file.Name));
                        }
                    }
                    else
                    {
                        managed += size;
                    }
                }
            }
        }
        return new DeploymentSize(engine, managed, native, nativeFiles);
    }

    private static long SizeOf(string packagesFolder, string packagePath, string file, HashSet<string> counted)
    {
        if (file.EndsWith("/_._", StringComparison.Ordinal))
        {
            return 0;
        }
        if (!AssetPath().IsMatch(file) || file.Contains("..", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("An asset path in the restore result has an unexpected form.");
        }
        var full = Path.GetFullPath(Path.Combine(packagesFolder, packagePath, file));
        if (!full.StartsWith(packagesFolder, StringComparison.OrdinalIgnoreCase) || !counted.Add(full))
        {
            return 0;
        }
        var info = new FileInfo(full);
        return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0 ? info.Length : 0;
    }

    private static string PackagesFolder(JsonElement root)
    {
        foreach (var folder in root.GetProperty("packageFolders").EnumerateObject())
        {
            var full = Path.GetFullPath(folder.Name);
            if (Path.IsPathFullyQualified(folder.Name) && Directory.Exists(full))
            {
                return Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
            }
        }
        throw new InvalidOperationException("The restore result names no existing packages folder.");
    }

    private static string Known(string projectName, IReadOnlyList<string> projects)
    {
        var index = projects.ToList().IndexOf(projectName);
        // The returned name is the allow-list entry, not the value passed in.
        return index >= 0 ? projects[index] : throw new ArgumentException("Not a project of the repository.", nameof(projectName));
    }

    private static JsonDocument LoadAssets(string knownProject)
    {
        var assets = Path.Combine(RepositoryRoot(), "src", knownProject, "obj", "project.assets.json");
        return File.Exists(assets)
            ? JsonDocument.Parse(File.ReadAllText(assets))
            : throw new InvalidOperationException($"The restore result of {knownProject} does not exist: restore the solution first.");
    }

    private static IEnumerable<(string Name, JsonElement Library)> TargetLibraries(JsonElement root) =>
        TargetLibraryEntries(root).Select(entry => (entry.Key.Split('/')[0], entry.Library));

    private static IEnumerable<(string Key, JsonElement Library)> TargetLibraryEntries(JsonElement root)
    {
        foreach (var target in root.GetProperty("targets").EnumerateObject())
        {
            foreach (var library in target.Value.EnumerateObject())
            {
                yield return (library.Name, library.Value);
            }
        }
    }

    private static void AddFrameworkReferences(JsonElement root, SortedSet<string> frameworkReferences)
    {
        foreach (var framework in root.GetProperty("project").GetProperty("frameworks").EnumerateObject())
        {
            if (framework.Value.TryGetProperty("frameworkReferences", out var references))
            {
                foreach (var reference in references.EnumerateObject())
                {
                    frameworkReferences.Add(reference.Name);
                }
            }
        }
    }

    private static HashSet<string> BuildOnlyDependencies(JsonElement root) =>
        DirectDependencies(root)
            .Where(d => string.Equals(d.Value, "All", StringComparison.OrdinalIgnoreCase))
            .Select(d => d.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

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

    [GeneratedRegex("^[A-Za-z0-9.]{1,100}$")]
    private static partial Regex ProjectName();

    [GeneratedRegex("^[a-z]{2,10}-[a-z0-9]{2,10}$")]
    private static partial Regex RuntimeId();

    [GeneratedRegex("^[a-z0-9._-]{1,100}/[a-z0-9.+_-]{1,64}$")]
    private static partial Regex PackagePath();

    [GeneratedRegex("^[A-Za-z0-9._+/-]{1,260}$")]
    private static partial Regex AssetPath();
}
