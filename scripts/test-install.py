# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Install test of the packed packages: every package is restored from the folder of the packed files into a throw-away console project
(for every target framework the package claims), built, and one public type of it is used. The restored dependency closure must be the one of
the closure tests: the engine packages of the project references of the package and no others (the core pulls in no optional package), no
banned package, and no third-party package at all for the packages that have none.
Usage: python3 scripts/test-install.py <folder with .nupkg files> [--only <package id>]... [--cache <folder>] [--keep]
Third-party dependencies come from nuget.org (or from --cache, when it holds them). Needs the .NET SDK of global.json."""
import argparse
import json
import os
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import engine_packages as engine  # noqa: E402

PREFIX = "ContextIndex.Engine"
# The banned packages and framework references of tests/Shared/PackageClosure.cs.
BANNED = ("Npgsql", "Pgvector", "Microsoft.AspNetCore.", "Microsoft.EntityFrameworkCore", "Microsoft.Extensions.Hosting", "Microsoft.CodeAnalysis",
          "TreeSitter", "Microsoft.SqlServer.TransactSql.ScriptDom", "Microsoft.ML.OnnxRuntime.Gpu", "Microsoft.ML.OnnxRuntime.DirectML")
BANNED_FRAMEWORKS = ("Microsoft.AspNetCore.App",)
# Packages whose third-party dependencies are listed in docs/PACKAGES.md; the packages not listed bring none.
THIRD_PARTY = {
    "Store.Sqlite": ("Microsoft.Data.Sqlite", "Dapper"), "Analyzers.Documents": ("AngleSharp",), "Analyzers.Code": ("Microsoft.CodeAnalysis", "TreeSitter"),
    "Analyzers.Pdf": ("PdfPig",), "Embeddings.Onnx": ("Microsoft.ML.OnnxRuntime",), "Chat.LlamaCpp": ("LLamaSharp",), "WebSearch": ("AngleSharp",),
    "Testing": ("xunit.v3",)}
# One public type of every package, used in a few lines. The program prints "OK" when it works.
SMOKE = {
    "Abstractions": ("ContextIndex.Engine", 'Console.WriteLine(DocumentKey.IsValid("notes/plan.md") && ContentHash.Compute("a").Length == 64 ? "OK" : "FAIL");'),
    "": ("ContextIndex.Engine;ContextIndex.Engine.Text", 'Console.WriteLine(EngineBuilder.Create() is not null && TextChunker.Chunk("Hello world.").Count > 0 ? "OK" : "FAIL");'),
    "Store.Sqlite": ("ContextIndex.Engine.Store.Sqlite", """var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
await using (var store = new SqliteIndexStore(path)) { Console.WriteLine(store.Capabilities is not null ? "OK" : "FAIL"); }
foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) { File.Delete(file); }"""),
    "Analyzers.Documents": ("ContextIndex.Engine.Analyzers.Documents", 'Console.WriteLine(DocumentAnalyzers.Create().Count > 0 ? "OK" : "FAIL");'),
    "Analyzers.Code": ("ContextIndex.Engine.Analyzers.Code", 'Console.WriteLine(CodeAnalyzers.Create().Count > 0 ? "OK" : "FAIL");'),
    "Analyzers.Pdf": ("ContextIndex.Engine.Analyzers.Pdf", 'Console.WriteLine(PdfAnalyzers.Create().Count > 0 ? "OK" : "FAIL");'),
    "Models": ("ContextIndex.Engine.Models", 'Console.WriteLine(ModelCatalog.BuiltIn is not null ? "OK" : "FAIL");'),
    "Embeddings.Onnx": ("ContextIndex.Engine.Embeddings.Onnx", 'Console.WriteLine(ExecutionProviders.Cpu is not null ? "OK" : "FAIL");'),
    "Chat": ("ContextIndex.Engine.Chat", 'Console.WriteLine(new ChatToolRegistry() is not null ? "OK" : "FAIL");'),
    "Chat.LlamaCpp": ("ContextIndex.Engine.Chat.LlamaCpp", 'Console.WriteLine(typeof(LlamaCppChatModel).Assembly.GetName().Name == "ContextIndex.Engine.Chat.LlamaCpp" ? "OK" : "FAIL");'),
    "Scheduling": ("ContextIndex.Engine.Scheduling", 'Console.WriteLine(typeof(RunScheduler).Assembly.GetName().Name == "ContextIndex.Engine.Scheduling" ? "OK" : "FAIL");'),
    "Hosting": ("ContextIndex.Engine.Hosting", 'Console.WriteLine(typeof(EngineHost).Assembly.GetName().Name == "ContextIndex.Engine.Hosting" ? "OK" : "FAIL");'),
    "WebSearch": ("ContextIndex.Engine.WebSearch", 'Console.WriteLine(typeof(SearxngSearchProvider).Assembly.GetName().Name == "ContextIndex.Engine.WebSearch" ? "OK" : "FAIL");'),
    "Testing": ("ContextIndex.Engine.Testing", 'Console.WriteLine(new InMemoryIndexStore() is not null && new VirtualTimeProvider() is not null ? "OK" : "FAIL");'),
}


def project_closure(repository, package_id):
    """The engine projects a package reaches through project references, itself included."""
    found, queue = set(), [package_id]
    while queue:
        name = queue.pop()
        if name in found:
            continue
        found.add(name)
        text = (repository / "src" / name / f"{name}.csproj").read_text(encoding="utf-8")
        queue.extend(re.findall(r'<ProjectReference Include="[^"]*?([\w.]+)\.csproj"', text))
    return found


def frameworks_of(package):
    """The target frameworks a package claims: the folders of its assemblies."""
    return sorted({name.split("/")[1] for name in package.files if re.fullmatch(r"lib/net\d+\.0/[^/]+\.dll", name)})


def installed_runtimes():
    result = subprocess.run(["dotnet", "--list-runtimes"], capture_output=True, text=True, check=False)
    return {"net" + match.group(1) + ".0" for match in re.finditer(r"Microsoft\.NETCore\.App (\d+)\.", result.stdout)}


def closure_problems(assets_path, package_id, repository):
    """Problems of the restored closure against the closure tests."""
    assets = json.loads(assets_path.read_text(encoding="utf-8"))
    errors, engine_ids, others, frameworks = [], set(), set(), set()
    for target in assets["targets"].values():
        for key, library in target.items():
            name = key.split("/")[0]
            if library["type"] != "package":
                continue
            (engine_ids if name.startswith(PREFIX) else others).add(name)
            frameworks.update(library.get("frameworkReferences", []))
    expected = project_closure(repository, package_id)
    if engine_ids != expected:
        errors.append(f"{package_id}: installs the engine packages {sorted(engine_ids)}, the closure test expects {sorted(expected)}")
    errors.extend(f"{package_id}: brings the banned package {name}" for name in sorted(others)
                  if any(name.lower().startswith(prefix.lower()) for prefix in BANNED)
                  and not any(name.lower().startswith(prefix.lower()) for prefix in THIRD_PARTY.get(package_id[len(PREFIX) + 1:], ())))
    errors.extend(f"{package_id}: has the banned framework reference {name}" for name in sorted(frameworks) if name in BANNED_FRAMEWORKS)
    allowed = THIRD_PARTY.get(package_id[len(PREFIX) + 1:], ())
    for name in sorted(others):
        if not allowed and not name.startswith(("System.", "Microsoft.NETCore.", "Microsoft.Extensions.", "runtime.")):
            errors.append(f"{package_id}: brings the third-party package {name}, but docs/PACKAGES.md lists none")
    return errors


def run(command, folder, environment):
    return subprocess.run(command, cwd=folder, env=environment, capture_output=True, text=True, check=False)


def install(package, packages, work, cache, environment, runtimes, repository):
    """(errors, notes) of one package."""
    errors, notes = [], []
    key = package.id[len(PREFIX) + 1:]
    if key not in SMOKE:
        return [f"{package.id}: no use of a public type is defined in scripts/test-install.py"], notes
    namespaces, statements = SMOKE[key]
    for framework in frameworks_of(package):
        folder = work / f"{package.id}.{framework}"
        folder.mkdir(parents=True)
        (folder / "nuget.config").write_text(
            '<?xml version="1.0" encoding="utf-8"?>\n<configuration><packageSources><clear />'
            f'<add key="local" value="{packages.as_posix()}" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>'
            '<packageSourceMapping><packageSource key="local"><package pattern="ContextIndex.Engine*" /></packageSource>'
            '<packageSource key="nuget.org"><package pattern="*" /></packageSource></packageSourceMapping></configuration>\n', encoding="utf-8")
        (folder / "Probe.csproj").write_text(
            f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>{framework}</TargetFramework>'
            '<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors>'
            '<NuGetAudit>false</NuGetAudit></PropertyGroup>'
            f'<ItemGroup><PackageReference Include="{package.id}" Version="{package.version}" /></ItemGroup></Project>\n', encoding="utf-8")
        usings = "".join(f"using {name};\n" for name in namespaces.split(";"))
        (folder / "Program.cs").write_text(usings + statements + "\n", encoding="utf-8")
        label = f"{package.id} {package.version} on {framework}"
        build = run(["dotnet", "build", "-c", "Release", "-nodeReuse:false", "-m:1", "-v:q", "-nologo"], folder, environment)
        if build.returncode != 0:
            errors.append(f"{label}: restore or build failed:\n{(build.stdout + build.stderr)[-1500:]}")
            continue
        errors.extend(closure_problems(folder / "obj" / "project.assets.json", package.id, repository))
        if framework not in runtimes:
            notes.append(f"{label}: built, not run (no {framework} runtime installed)")
            continue
        result = run(["dotnet", str(folder / "bin" / "Release" / framework / "Probe.dll")], folder, environment)
        if result.returncode != 0 or result.stdout.strip().splitlines()[-1:] != ["OK"]:
            errors.append(f"{label}: the program failed:\n{(result.stdout + result.stderr)[-1500:]}")
        else:
            print(f"OK   {label}")
    return errors, notes


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("packages", type=pathlib.Path)
    parser.add_argument("--only", action="append", default=[], help="a package id; repeatable")
    parser.add_argument("--cache", type=pathlib.Path, help="NuGet packages folder (default: a new temporary one)")
    parser.add_argument("--keep", action="store_true", help="keep the throw-away projects")
    arguments = parser.parse_args()
    packages = [package for package in engine.read_packages(arguments.packages) if not arguments.only or package.id in arguments.only]
    if not packages:
        sys.exit("no package found")
    work = pathlib.Path(tempfile.mkdtemp(prefix="ci-install-"))
    cache = arguments.cache or work / "nuget"
    cache.mkdir(parents=True, exist_ok=True)
    # A packed engine package of the same version in the cache would hide a changed file.
    for folder in cache.glob("contextindex.engine*"):
        shutil.rmtree(folder)
    environment = {**os.environ, "NUGET_PACKAGES": str(cache), "DOTNET_CLI_USE_MSBUILD_SERVER": "0", "MSBUILDDISABLENODEREUSE": "1",
                   "DOTNET_NOLOGO": "1", "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_ADD_GLOBAL_TOOLS_TO_PATH": "false"}
    runtimes = installed_runtimes()
    errors, notes = [], []
    try:
        for package in packages:
            more_errors, more_notes = install(package, arguments.packages.resolve(), work, cache, environment, runtimes, engine.REPOSITORY)
            errors.extend(more_errors)
            notes.extend(more_notes)
    finally:
        if not arguments.keep:
            shutil.rmtree(work, ignore_errors=True)
    for note in notes:
        print("NOTE:", note)
    for error in errors:
        print("ERROR:", error)
    if errors:
        sys.exit(1)
    print(f"{len(packages)} packages installed and used")


if __name__ == "__main__":
    main()
