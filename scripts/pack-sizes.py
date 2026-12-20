# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Writes the table of pack sizes of docs/PACKAGES.md: per package its compressed .nupkg, the compressed .nupkg files of its third-party
dependencies (every platform; an application restores all of them but publishes only the files of its own platform) and the native files
among them, and the whole closure: the package, the engine packages it needs and the third-party dependencies (what one `dotnet add package`
restores). Needs the restore results of the solution (build it first).
Usage: python3 scripts/pack-sizes.py <folder with .nupkg files> [--write]   (--write replaces the table between the markers in docs/PACKAGES.md)
       python3 scripts/pack-sizes.py <folder with .nupkg files> --apps <rid>
--apps publishes small throw-away applications for one platform from the packed packages (without the .NET runtime) and prints what the engine and
its dependencies add to each: the size on disk and compressed in one zip file, which is close to their share of an installer."""
import os
import pathlib
import subprocess
import sys
import tempfile
import zipfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import engine_packages as engine  # noqa: E402

BEGIN, END = "<!-- pack-sizes:begin -->", "<!-- pack-sizes:end -->"


def mebibytes(size):
    return f"{size / 1048576:.2f} MiB" if size >= 1048576 else f"{size / 1024:.0f} KiB"


def table(folder):
    policy = engine.load_policy()
    packages = engine.read_packages(folder)
    closures = {package.id: engine.closure(package, engine.REPOSITORY, policy) for package in packages}
    sizes = {package.id: package.path.stat().st_size for package in packages}
    rows = ["| Package | Package (compressed) | Third-party dependencies (compressed, all platforms) | Native files of the dependencies | Total | Whole closure (with the engine packages it needs) |",
            "|---|---|---|---|---|---|"]
    for package in packages:
        own = package.path.stat().st_size
        dependencies = [dependency for dependency in closures[package.id][1].values() if not dependency.engine]
        compressed = 0
        natives = 0
        for dependency in dependencies:
            archive = next(dependency.folder.glob("*.nupkg"), None)
            compressed += archive.stat().st_size if archive else 0
            natives += sum(1 for file in dependency.folder.rglob("*") if file.is_file() and engine.native_architectures(file.read_bytes()) is not None)
        natives += sum(1 for data in package.files.values() if engine.native_architectures(data) is not None)
        # The engine packages of the closure are the other packed packages it names (a package of the closure that was not packed counts 0).
        needed = sum(sizes.get(dependency.id, 0) for dependency in closures[package.id][1].values() if dependency.engine)
        rows.append(f"| `{package.id}` | {mebibytes(own)} | {mebibytes(compressed) if dependencies else 'none'} | {natives} | {mebibytes(own + compressed)} "
                    f"| {mebibytes(own + needed + compressed)} |")
    return "\n".join(rows)


def publish(folder, packages, references, rid):
    """The published files of an application with these packages, without the files of the application itself."""
    (folder / "nuget.config").write_text(
        '<configuration><packageSources><clear />'
        f'<add key="local" value="{packages.as_posix()}" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>'
        '<packageSourceMapping><packageSource key="local"><package pattern="ContextIndex.Engine*" /></packageSource>'
        '<packageSource key="nuget.org"><package pattern="*" /></packageSource></packageSourceMapping></configuration>\n', encoding="utf-8")
    items = "".join(f'<PackageReference Include="{name}" Version="{version}" />' for name, version in references)
    (folder / "SizeProbe.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework>'
        f'<RuntimeIdentifier>{rid}</RuntimeIdentifier><SelfContained>false</SelfContained><DebugType>none</DebugType>'
        # Not the packages folder of the user: a cached engine package of the same version would hide the packed one.
        f'<RestorePackagesPath>{(folder / "packages").as_posix()}</RestorePackagesPath></PropertyGroup><ItemGroup>{items}</ItemGroup></Project>\n',
        encoding="utf-8")
    (folder / "Program.cs").write_text("return 0;\n", encoding="utf-8")
    result = subprocess.run(["dotnet", "publish", "-c", "Release", "-o", "published", "-nodeReuse:false", "-m:1", "-v:q", "-nologo"], cwd=folder,
                            capture_output=True, text=True, check=False, env={**os.environ, "DOTNET_CLI_USE_MSBUILD_SERVER": "0"})
    if result.returncode != 0:
        sys.exit(result.stdout + result.stderr)
    return [file for file in sorted((folder / "published").rglob("*")) if file.is_file() and not file.name.startswith("SizeProbe")]


def apps_table(folder, rid):
    versions = {package.id: package.version for package in engine.read_packages(folder)}
    onnx = engine.ElementTree.parse(engine.REPOSITORY / "Directory.Packages.props").find(".//PackageVersion[@Include='Microsoft.ML.OnnxRuntime']").get("Version")
    minimal = [(name, versions[name]) for name in ("ContextIndex.Engine", "ContextIndex.Engine.Store.Sqlite")]
    apps = [("Engine and SQLite store", minimal),
            (f"the same with Embeddings.Onnx and Microsoft.ML.OnnxRuntime {onnx}",
             [*minimal, ("ContextIndex.Engine.Embeddings.Onnx", versions["ContextIndex.Engine.Embeddings.Onnx"]), ("Microsoft.ML.OnnxRuntime", onnx)])]
    rows = [f"| Application ({rid}) | Files | Engine assemblies | Other assemblies | Native files | Other files | Total | Total, zipped |", "|---|---:|---:|---:|---:|---:|---:|---:|"]
    for title, references in apps:
        with tempfile.TemporaryDirectory(prefix="ci-size-", ignore_cleanup_errors=True) as work:
            files = publish(pathlib.Path(work), folder.resolve(), references, rid)
            sizes = dict.fromkeys(("engine", "managed", "native", "other"), 0)
            archive = pathlib.Path(work) / "all.zip"
            with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as target:
                for file in files:
                    native = engine.native_architectures(file.read_bytes()) is not None
                    kind = "native" if native else "other" if file.suffix != ".dll" else "engine" if file.name.startswith("ContextIndex.") else "managed"
                    sizes[kind] += file.stat().st_size
                    target.write(file, file.name)
            rows.append(f"| {title} | {len(files)} | {' | '.join(mebibytes(size) for size in (*sizes.values(), sum(sizes.values()), archive.stat().st_size))} |")
    return "\n".join(rows)


if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[2] == "--apps":
        print(apps_table(pathlib.Path(sys.argv[1]), sys.argv[3]))
        sys.exit()
    if len(sys.argv) not in (2, 3):
        sys.exit(__doc__)
    text = table(sys.argv[1])
    if len(sys.argv) == 3 and sys.argv[2] == "--write":
        path = engine.REPOSITORY / "docs" / "PACKAGES.md"
        document = path.read_text(encoding="utf-8")
        start, stop = document.index(BEGIN) + len(BEGIN), document.index(END)
        path.write_text(document[:start] + "\n" + text + "\n" + document[stop:], encoding="utf-8", newline="\n")
    print(text)
