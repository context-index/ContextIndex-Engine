# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Writes the table of pack sizes of docs/PACKAGES.md: per package its compressed .nupkg, the compressed .nupkg files of its third-party
dependencies (every platform; an application restores all of them but publishes only the files of its own platform) and the native files
among them, and the whole closure: the package, the engine packages it needs and the third-party dependencies (what one `dotnet add package`
restores). Needs the restore results of the solution (build it first).
Usage: python3 scripts/pack-sizes.py <folder with .nupkg files> [--write]   (--write replaces the table between the markers in docs/PACKAGES.md)"""
import pathlib
import sys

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


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        sys.exit(__doc__)
    text = table(sys.argv[1])
    if len(sys.argv) == 3 and sys.argv[2] == "--write":
        path = engine.REPOSITORY / "docs" / "PACKAGES.md"
        document = path.read_text(encoding="utf-8")
        start, stop = document.index(BEGIN) + len(BEGIN), document.index(END)
        path.write_text(document[:start] + "\n" + text + "\n" + document[stop:], encoding="utf-8", newline="\n")
    print(text)
