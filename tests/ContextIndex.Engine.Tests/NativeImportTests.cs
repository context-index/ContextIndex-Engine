// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using System.Runtime.InteropServices;

namespace ContextIndex.Engine.Tests;

/// <summary>Where the native libraries of Windows are loaded from.</summary>
public sealed class NativeImportTests
{
    /// <summary>Without this, Windows also looks in the folder of the app and in the PATH, where another file of that name may lie.</summary>
    [Fact]
    public void Libraries_of_windows_come_from_its_system_folder()
    {
        var imports = typeof(ContextIndex.Engine.Files.RealPath).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(method => method.GetCustomAttribute<DllImportAttribute>()?.Value.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();
        Assert.NotEmpty(imports);
        Assert.All(imports, method =>
            Assert.Equal(DllImportSearchPath.System32, method.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>()?.Paths));
    }
}
