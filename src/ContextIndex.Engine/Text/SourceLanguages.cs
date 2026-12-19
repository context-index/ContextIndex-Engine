// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Text;

internal enum LanguageGroup
{
    /// <summary>Source code that was supported before the generic languages (C#, SQL, Dart).</summary>
    Dedicated,
    Code,
    Configuration,
    Text,
}

/// <summary>A source language; <see cref="Id"/> is also the document kind of its files.</summary>
internal sealed record SourceLanguage(string Id, LanguageGroup Group, string[] Extensions, string[] FileNames, string[] Interpreters);

/// <summary>Detection of languages by file name, extension and shebang line.</summary>
internal static class SourceLanguages
{
    /// <summary>Every known language.</summary>
    public static IReadOnlyList<SourceLanguage> All { get; } =
    [
        new("csharp", LanguageGroup.Dedicated, [".cs"], [], []),
        new("sql", LanguageGroup.Dedicated, [".sql"], [], []),
        new("dart", LanguageGroup.Dedicated, [".dart"], [], []),
        new("typescript", LanguageGroup.Code, [".ts", ".tsx", ".mts", ".cts"], [], ["ts-node", "tsx", "deno", "bun"]),
        new("javascript", LanguageGroup.Code, [".js", ".jsx", ".mjs", ".cjs"], [], ["node", "nodejs"]),
        new("vue", LanguageGroup.Code, [".vue"], [], []),
        new("svelte", LanguageGroup.Code, [".svelte"], [], []),
        new("python", LanguageGroup.Code, [".py", ".pyi", ".pyw"], [], ["python", "python2", "python3", "pypy", "pypy3"]),
        new("java", LanguageGroup.Code, [".java"], [], []),
        new("kotlin", LanguageGroup.Code, [".kt", ".kts"], [], ["kotlin"]),
        new("scala", LanguageGroup.Code, [".scala", ".sc"], [], ["scala"]),
        new("groovy", LanguageGroup.Code, [".groovy", ".gradle"], ["Jenkinsfile"], ["groovy"]),
        new("go", LanguageGroup.Code, [".go"], [], []),
        new("rust", LanguageGroup.Code, [".rs"], [], []),
        new("php", LanguageGroup.Code, [".php"], [], ["php"]),
        new("ruby", LanguageGroup.Code, [".rb", ".rake", ".gemspec"], ["Gemfile", "Rakefile", "Vagrantfile", "Podfile", "Fastfile"], ["ruby"]),
        new("swift", LanguageGroup.Code, [".swift"], [], ["swift"]),
        new("c", LanguageGroup.Code, [".c", ".h"], [], []),
        new("cpp", LanguageGroup.Code, [".cpp", ".cc", ".cxx", ".hpp", ".hh", ".hxx"], [], []),
        new("csharp-script", LanguageGroup.Code, [".csx"], [], ["dotnet-script"]),
        new("shell", LanguageGroup.Code, [".sh", ".bash", ".zsh", ".ksh"], [], ["sh", "bash", "zsh", "ksh", "dash", "ash"]),
        new("powershell", LanguageGroup.Code, [".ps1", ".psm1", ".psd1"], [], ["pwsh", "powershell"]),
        new("lua", LanguageGroup.Code, [".lua"], [], ["lua", "luajit"]),
        new("haskell", LanguageGroup.Code, [".hs"], [], ["runhaskell", "runghc"]),
        new("julia", LanguageGroup.Code, [".jl"], [], ["julia"]),
        new("perl", LanguageGroup.Code, [".pl", ".pm"], [], ["perl"]),
        new("graphql", LanguageGroup.Code, [".graphql", ".gql"], [], []),
        new("terraform", LanguageGroup.Code, [".tf", ".hcl"], [], []),
        new("dockerfile", LanguageGroup.Code, [".dockerfile"], ["Dockerfile", "Containerfile"], []),
        new("makefile", LanguageGroup.Code, [".mk"], ["Makefile", "GNUmakefile"], ["make"]),
        new("cmake", LanguageGroup.Code, [".cmake"], ["CMakeLists.txt"], []),
        new("batch", LanguageGroup.Text, [".bat", ".cmd"], [], []),
        new("yaml", LanguageGroup.Configuration, [".yml", ".yaml"], [], []),
        new("json", LanguageGroup.Configuration, [".json", ".jsonc"], [], []),
        new("toml", LanguageGroup.Configuration, [".toml"], [], []),
        new("ini", LanguageGroup.Configuration, [".ini", ".cfg", ".conf", ".properties"], [".editorconfig"], []),
        new("dotenv", LanguageGroup.Configuration, [], [".env.example", ".env.sample", ".env.template", ".env.dist"], []),
        new("msbuild", LanguageGroup.Configuration, [".csproj", ".fsproj", ".vbproj", ".props", ".targets"], [], []),
        new("solution", LanguageGroup.Configuration, [".sln", ".slnx"], [], []),
        new("gomod", LanguageGroup.Configuration, [], ["go.mod", "go.work"], []),
        new("maven", LanguageGroup.Configuration, [], ["pom.xml"], []),
    ];

    private static readonly Dictionary<string, SourceLanguage> ByExtension = Index(l => l.Extensions, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, SourceLanguage> ByFileName = Index(l => l.FileNames, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, SourceLanguage> ByInterpreter = Index(l => l.Interpreters, StringComparer.Ordinal);

    private static readonly HashSet<string> ScriptFolders =
        new(StringComparer.OrdinalIgnoreCase) { "scripts", "script", ".husky", "githooks", ".githooks" };

    /// <summary>The language of a '/'-separated path by well-known file name, then by extension.</summary>
    public static SourceLanguage? ForPath(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        if (ByFileName.TryGetValue(name, out var named))
        {
            return named;
        }
        if (IsContainerFile(name))
        {
            return ByFileName["Dockerfile"];
        }
        if (name.StartsWith("Makefile.", StringComparison.OrdinalIgnoreCase))
        {
            return ByFileName["Makefile"];
        }
        var dot = name.LastIndexOf('.');
        return dot < 0 ? null : ByExtension.GetValueOrDefault(name[dot..]);
    }

    /// <summary>The language a shebang line names (<c>#!/usr/bin/env python3</c>), or null.</summary>
    public static SourceLanguage? ForShebang(string? firstLine)
    {
        if (firstLine is null || !firstLine.StartsWith("#!", StringComparison.Ordinal))
        {
            return null;
        }
        var parts = firstLine[2..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var program = parts.Length == 0 ? null : ProgramName(parts[0]);
        if (program == "env")
        {
            program = parts.Skip(1).FirstOrDefault(p => !p.StartsWith('-')) is { } argument ? ProgramName(argument) : null;
        }
        if (program is null)
        {
            return null;
        }
        // python3.12, ruby2.7, perl5.36
        return ByInterpreter.GetValueOrDefault(program) ?? ByInterpreter.GetValueOrDefault(program.TrimEnd("0123456789.".ToCharArray()));

        static string ProgramName(string path) => path[(path.LastIndexOf('/') + 1)..].ToLowerInvariant();
    }

    /// <summary>True for well-known build and configuration files (Dockerfile, Makefile, ...).</summary>
    public static bool IsWellKnownFile(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        return ByFileName.ContainsKey(name) || IsContainerFile(name);
    }

    /// <summary>True for a file without extension in a script folder; its language comes from the shebang line.</summary>
    public static bool IsScriptWithoutExtension(string path)
    {
        var segments = path.Split('/');
        return segments.Length > 1 && segments[^1].Length > 0 && !segments[^1].Contains('.') && ScriptFolders.Contains(segments[^2]);
    }

    private static bool IsContainerFile(string name) =>
        name.StartsWith("Dockerfile.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Containerfile.", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, SourceLanguage> Index(Func<SourceLanguage, string[]> names, StringComparer comparer) =>
        All.SelectMany(l => names(l).Select(n => (Name: n, Language: l))).ToDictionary(x => x.Name, x => x.Language, comparer);
}
