// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Xunit;
using Xunit.v3;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// Reports the test as skipped where the NuGet package of a native library has no file for this platform. A file that the package has
/// but that is missing or does not load still fails the test: only a known gap of the package is skipped.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequiresNativeAttribute(string package) : BeforeAfterTestAttribute
{
    public string Package => package;

    public override void Before(MethodInfo methodUnderTest, IXunitTest test) =>
        Assert.SkipWhen(
            MissingHere(package),
            $"The package {package} has no native library for {RuntimeInformation.RuntimeIdentifier} (docs/PLATFORMS.md).");

    /// <summary>Whether the package has no file for this platform. Clean-up code needs it too: it also runs after a skipped test.</summary>
    internal static bool MissingHere(string package) => MissingOn(NativePackages.Platforms(package), RuntimeInformation.RuntimeIdentifier);

    /// <summary>Whether none of the platforms covers the runtime: the same id, or its family (osx for osx-arm64).</summary>
    internal static bool MissingOn(IReadOnlySet<string> platforms, string runtime) =>
        !platforms.Contains(runtime) && !platforms.Contains(runtime.Split('-')[0]);
}

/// <summary>What the dependency file (<c>.deps.json</c>) of the running tests says about native libraries.</summary>
internal static class NativePackages
{
    /// <summary>The platforms a package has native files for. A package that the tests do not reference is an error.</summary>
    public static IReadOnlySet<string> Platforms(string package)
    {
        var file = Path.Combine(AppContext.BaseDirectory, Assembly.GetExecutingAssembly().GetName().Name + ".deps.json");
        using var document = JsonDocument.Parse(File.ReadAllText(file));
        return Platforms(document.RootElement, package);
    }

    internal static IReadOnlySet<string> Platforms(JsonElement root, string package)
    {
        var libraries = root.GetProperty("targets").EnumerateObject().SelectMany(target => target.Value.EnumerateObject())
            .Where(library => library.Name.StartsWith(package + "/", StringComparison.OrdinalIgnoreCase)).ToList();
        if (libraries.Count == 0)
        {
            throw new InvalidOperationException($"The tests do not reference the package {package}.");
        }
        return libraries
            .Where(library => library.Value.TryGetProperty("runtimeTargets", out _))
            .SelectMany(library => library.Value.GetProperty("runtimeTargets").EnumerateObject())
            .Where(file => file.Value.GetProperty("assetType").GetString() == "native")
            .Select(file => file.Value.GetProperty("rid").GetString()!)
            .ToHashSet(StringComparer.Ordinal);
    }
}
