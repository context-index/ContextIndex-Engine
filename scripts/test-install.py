# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Install test of the packed packages: every package is restored from the folder of the packed files into a throw-away console project
(for every target framework the package claims), built, and one public type of it is used. The restored dependency closure must be the one of
the closure tests: the engine packages of the project references of the package and no others (the core pulls in no optional package), no
banned package, and no third-party package at all for the packages that have none. The meta-package ContextIndex.Engine.Starter is
restored alone (only that package is referenced), brings exactly the packages of its project references and the third-party packages of
those, and the C# example of its README, taken from the packed README, indexes a folder with a text, a Markdown and a C# file and finds each.
The MSBuild SDK package ContextIndex.Engine.Natives.Sdk is named with an Sdk element in a new project (it cannot be installed as a library), and the
restore of that project must contain the native packages its settings choose.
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
    "Store.Sqlite": ("Microsoft.Data.Sqlite", "Dapper"), "Store.PostgreSql": ("Npgsql",), "Analyzers.Documents": ("AngleSharp",), "Analyzers.Code": ("Microsoft.CodeAnalysis", "TreeSitter"),
    "Analyzers.Pdf": ("PdfPig",), "Embeddings.Onnx": ("Microsoft.ML.OnnxRuntime",), "Chat.LlamaCpp": ("LLamaSharp",), "WebSearch": ("AngleSharp",),
    "Testing": ("xunit.v3",)}
# One public type of every package, used in a few lines. The program prints "OK" when it works.
SMOKE = {
    "Abstractions": ("ContextIndex.Engine", 'Console.WriteLine(DocumentKey.IsValid("notes/plan.md") && ContentHash.Compute("a").Length == 64 ? "OK" : "FAIL");'),
    "": ("ContextIndex.Engine;ContextIndex.Engine.Text", 'Console.WriteLine(EngineBuilder.Create() is not null && TextChunker.Chunk("Hello world.").Count > 0 ? "OK" : "FAIL");'),
    "Store.Sqlite": ("ContextIndex.Engine.Store.Sqlite", """var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
await using (var store = new SqliteIndexStore(path)) { Console.WriteLine(store.Capabilities is not null ? "OK" : "FAIL"); }
foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) { File.Delete(file); }"""),
    # No server here: the constructor is only read by reflection, which loads Npgsql.
    "Store.PostgreSql": ("ContextIndex.Engine.Store.PostgreSql", 'Console.WriteLine(typeof(PostgreSqlIndexStore).GetConstructors()[0].GetParameters()[0].ParameterType.Name == "NpgsqlDataSource" ? "OK" : "FAIL");'),
    "Analyzers.Documents": ("ContextIndex.Engine.Analyzers.Documents", 'Console.WriteLine(DocumentAnalyzers.Create().Count > 0 ? "OK" : "FAIL");'),
    "Analyzers.Code": ("ContextIndex.Engine.Analyzers.Code", 'Console.WriteLine(CodeAnalyzers.Create().Count > 0 ? "OK" : "FAIL");'),
    "Analyzers.Pdf": ("ContextIndex.Engine.Analyzers.Pdf", 'Console.WriteLine(PdfAnalyzers.Create().Count > 0 ? "OK" : "FAIL");'),
    "Models": ("ContextIndex.Engine.Models", 'Console.WriteLine(ModelCatalog.BuiltIn is not null ? "OK" : "FAIL");'),
    "Embeddings.Onnx": ("ContextIndex.Engine.Embeddings.Onnx", 'Console.WriteLine(ExecutionProviders.Cpu is not null ? "OK" : "FAIL");'),
    "Chat": ("ContextIndex.Engine.Chat", 'Console.WriteLine(new ChatToolRegistry() is not null ? "OK" : "FAIL");'),
    "Chat.LlamaCpp": ("ContextIndex.Engine.Chat.LlamaCpp", 'Console.WriteLine(typeof(LlamaCppChatModel).Assembly.GetName().Name == "ContextIndex.Engine.Chat.LlamaCpp" ? "OK" : "FAIL");'),
    "Chat.OpenAICompatible": ("ContextIndex.Engine.Chat.OpenAICompatible", 'using var model = new OllamaChatModel(new OllamaChatOptions(new Uri("http://localhost:11434"), "model", 8000)); Console.WriteLine(model.CountTokens("Hello") > 0 ? "OK" : "FAIL");'),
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
    # A meta-package has the empty marker lib/<framework>/_._ instead of an assembly.
    return sorted({name.split("/")[1] for name in package.files if re.fullmatch(r"lib/net\d+\.0/([^/]+\.dll|_\._)", name)})


def installed_runtimes():
    result = subprocess.run(["dotnet", "--list-runtimes"], capture_output=True, text=True, check=False)
    return {"net" + match.group(1) + ".0" for match in re.finditer(r"Microsoft\.NETCore\.App (\d+)\.", result.stdout)}


def restored_third_party(assets_path):
    """{id: version} of the third-party packages in a restore result (all frameworks)."""
    assets = json.loads(assets_path.read_text(encoding="utf-8"))
    found = {}
    for target in assets["targets"].values():
        for key, library in target.items():
            name, _, version = key.partition("/")
            if library["type"] == "package" and not name.startswith(PREFIX):
                found[name] = version
    return found


def allowed_third_party(package_id, repository):
    """The prefixes of the third-party packages that docs/PACKAGES.md lists for the package and for every engine package it reaches."""
    return tuple(prefix for name in sorted(project_closure(repository, package_id)) for prefix in THIRD_PARTY.get(name[len(PREFIX) + 1:], ()))


def meta_problems(assets_path, package, packages, repository):
    """What a meta-package may bring: the third-party packages (with versions) of the packages it depends on, and nothing else."""
    policy = engine.load_policy(repository)
    members = {name for name in project_closure(repository, package.id) if name != package.id}
    expected = {}
    for member in (item for item in packages if item.id in members):
        for key, dependency in engine.closure(member, repository, policy)[1].items():
            if not dependency.engine:
                expected[dependency.id] = dependency.version
    restored = restored_third_party(assets_path)
    errors = [f"{package.id}: brings {name} {version}, which none of its packages needs" for name, version in sorted(restored.items()) if name not in expected]
    errors += [f"{package.id}: misses {name} {version} of its packages" for name, version in sorted(expected.items()) if name not in restored]
    errors += [f"{package.id}: brings {name} {restored[name]}, its packages have {version}" for name, version in sorted(expected.items())
               if name in restored and restored[name] != version]
    return errors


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
                  and not any(name.lower().startswith(prefix.lower()) for prefix in allowed_third_party(package_id, repository)))
    errors.extend(f"{package_id}: has the banned framework reference {name}" for name in sorted(frameworks) if name in BANNED_FRAMEWORKS)
    allowed = allowed_third_party(package_id, repository)
    for name in sorted(others):
        if not allowed and not name.startswith(("System.", "Microsoft.NETCore.", "Microsoft.Extensions.", "runtime.")):
            errors.append(f"{package_id}: brings the third-party package {name}, but docs/PACKAGES.md lists none")
    return errors


def run(command, folder, environment):
    return subprocess.run(command, cwd=folder, env=environment, capture_output=True, text=True, check=False)


def create_project(folder, package, framework, packages, program):
    """A console project that references only this package, restored from the folder of the packed files."""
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
    (folder / "Program.cs").write_text(program, encoding="utf-8")


def readme_example(package):
    """The C# example of the packed README of a package. The line breaks in the file are those of the computer that packed it."""
    match = re.search(r"```csharp\n(.*?)\n```", package.files["README.md"].decode("utf-8").replace("\r\n", "\n"), re.DOTALL)
    if match is None:
        raise engine.PackageError(f"{package.id}: the README has no C# example")
    return match.group(1) + "\n"


# The files the example of the Starter README indexes: a text, a Markdown and a C# file, each with a word only it has, and the document
# (as the engine names it) that a search for the word must find.
STARTER_FILES = {
    "plan.txt": "The harbour plan names a lighthouse keeper called Quillfeather.\n",
    "notes.md": "# Notes\n\nThe ledger mentions a marmalade shipment from Zanzibar.\n",
    "Invoices.cs": "namespace Shop;\n\npublic static class Invoices\n{\n    public static int ReadInvoiceNumberCarefully(string text) => text.Length;\n}\n",
}
STARTER_SEARCHES = {"Quillfeather": "plan.txt", "marmalade": "notes.md", "ReadInvoiceNumberCarefully": "Invoices.cs"}


def starter_problems(label, folder, framework, environment):
    """Runs the example of the README on a folder with the three files: every search has to name the file that has the word."""
    content = folder / "content"
    content.mkdir()
    for name, text in STARTER_FILES.items():
        (content / name).write_text(text, encoding="utf-8")
    errors = []
    for word, expected in STARTER_SEARCHES.items():
        result = run(["dotnet", str(folder / "bin" / "Release" / framework / "Probe.dll"), str(content), word], folder, environment)
        hits = [line.split(" [")[0] for line in result.stdout.splitlines() if line.strip()]
        if result.returncode != 0 or hits[:1] != [expected] or any(hit not in STARTER_FILES for hit in hits):
            errors.append(f"{label}: the search for {word} printed {hits} (expected {expected} first), exit code {result.returncode}:\n"
                          f"{(result.stdout + result.stderr)[-1500:]}")
    return errors


def sdk_install(package, packages, work, environment):
    """(errors, notes) of an MSBuild SDK package: a project that names it and chooses CPU natives must restore the native packages of that
    choice from the SDK, and nothing of the choices that were not made."""
    folder = work / f"{package.id}.sdk"
    create_project(folder, package, "net11.0", packages, "Console.WriteLine(\"OK\");\n")
    (folder / "Probe.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk">'
        f'<Sdk Name="{package.id}" Version="{package.version}" />'
        '<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>'
        '<Nullable>enable</Nullable><NuGetAudit>false</NuGetAudit><ContextIndexOnnx>Cpu</ContextIndexOnnx><ContextIndexLlama>Cpu</ContextIndexLlama>'
        '</PropertyGroup></Project>\n', encoding="utf-8")
    label = f"{package.id} {package.version} as an SDK"
    restore = run(["dotnet", "restore", "-v:q", "-nologo"], folder, environment)
    if restore.returncode != 0:
        return [f"{label}: restore failed:\n{(restore.stdout + restore.stderr)[-1500:]}"], []
    assets = json.loads((folder / "obj" / "project.assets.json").read_text(encoding="utf-8"))
    restored = {key.split("/")[0] for target in assets["targets"].values() for key in target}
    errors = [f"{label}: the restore has no {name}" for name in ("Microsoft.ML.OnnxRuntime", "Microsoft.ML.OnnxRuntime.Managed", "LLamaSharp.Backend.Cpu")
              if name not in restored]
    errors += [f"{label}: the restore has {name}, which the settings did not choose" for name in sorted(restored)
               if name.startswith(("Microsoft.ML.OnnxRuntime.DirectML", "Microsoft.ML.OnnxRuntime.Gpu", "LLamaSharp.Backend.Vulkan", "LLamaSharp.Backend.Cuda"))]
    if not errors:
        print(f"OK   {label}")
    return errors, []


def install(package, packages, all_packages, work, cache, environment, runtimes, repository):
    """(errors, notes) of one package."""
    errors, notes = [], []
    if package.id in engine.SDK_PACKAGES:
        return sdk_install(package, packages, work, environment)
    key = package.id[len(PREFIX) + 1:]
    meta = package.id in engine.META_PACKAGES
    if key not in SMOKE and not meta:
        return [f"{package.id}: no use of a public type is defined in scripts/test-install.py"], notes
    for framework in frameworks_of(package):
        folder = work / f"{package.id}.{framework}"
        if meta:
            program = readme_example(package)
        else:
            namespaces, statements = SMOKE[key]
            program = "".join(f"using {name};\n" for name in namespaces.split(";")) + statements + "\n"
        create_project(folder, package, framework, packages, program)
        label = f"{package.id} {package.version} on {framework}"
        build = run(["dotnet", "build", "-c", "Release", "-nodeReuse:false", "-m:1", "-v:q", "-nologo"], folder, environment)
        if build.returncode != 0:
            errors.append(f"{label}: restore or build failed:\n{(build.stdout + build.stderr)[-1500:]}")
            continue
        assets = folder / "obj" / "project.assets.json"
        errors.extend(closure_problems(assets, package.id, repository))
        if meta:
            errors.extend(meta_problems(assets, package, all_packages, repository))
        if framework not in runtimes:
            notes.append(f"{label}: built, not run (no {framework} runtime installed)")
            continue
        if meta:
            problems = starter_problems(label, folder, framework, environment)
            errors.extend(problems)
            if not problems:
                print(f"OK   {label}")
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
    everything = engine.read_packages(arguments.packages)
    packages = [package for package in everything if not arguments.only or package.id in arguments.only]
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
            more_errors, more_notes = install(package, arguments.packages.resolve(), everything, work, cache, environment, runtimes, engine.REPOSITORY)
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
