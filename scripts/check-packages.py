# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Checks the packed NuGet packages: the expected files and metadata are there and nothing else is.
Usage: python3 scripts/check-packages.py <folder with .nupkg and .snupkg files>"""
import pathlib
import re
import sys
import xml.etree.ElementTree as ElementTree
import zipfile

folder = pathlib.Path(sys.argv[1])
repository = pathlib.Path(__file__).resolve().parent.parent
expected = {path.stem for path in (repository / "src").glob("*/*.csproj")}
REQUIRED = {"README.md", "LICENSE.md", "THIRD-PARTY-NOTICES.md", "contextindex-icon-128.png"}
PLUMBING = re.compile(r"(_rels/\.rels|\[Content_Types\]\.xml|package/services/metadata/core-properties/[0-9a-f]+\.psmdcp)")
errors = []
versions = set()
found = set()
for package in sorted(folder.glob("*.nupkg")):
    with zipfile.ZipFile(package) as archive:
        names = {name for name in archive.namelist() if not PLUMBING.fullmatch(name)}
        nuspec = next(name for name in names if name.endswith(".nuspec"))
        metadata = ElementTree.fromstring(archive.read(nuspec))[0]
        data = {child.tag.split("}")[1]: child for child in metadata}
        package_id, version = data["id"].text, data["version"].text
        found.add(package_id)
        versions.add(version)
        library = re.compile(r"lib/net\d+\.0/" + re.escape(package_id) + r"\.(dll|xml)")
        libraries = {name for name in names if library.fullmatch(name)}
        for name in sorted(REQUIRED - names):
            errors.append(f"{package.name}: {name} is missing")
        for name in sorted(names - REQUIRED - libraries - {nuspec}):
            errors.append(f"{package.name}: unexpected file {name}")
        frameworks = {name.split("/")[1] for name in libraries}
        if not frameworks or len(libraries) != 2 * len(frameworks):
            errors.append(f"{package.name}: every target framework needs the assembly and its XML documentation")
        for field in ("authors", "description", "tags", "readme", "icon", "license", "projectUrl", "releaseNotes", "copyright"):
            if field not in data or not (data[field].text or "").strip():
                errors.append(f"{package.name}: the metadata has no {field}")
        source = data.get("repository")
        if source is None or source.get("type") != "git" or not re.fullmatch(r"[0-9a-f]{40}", source.get("commit", "")):
            errors.append(f"{package.name}: the metadata has no repository commit")
        # A path of the build machine must not be in the assemblies (deterministic build in CI).
        for name in sorted(libraries):
            if re.search(rb"[A-Za-z]:\\(Users|source)\\|/home/", archive.read(name)):
                errors.append(f"{package.name}: {name} contains a path of the build machine")
    if not package.with_suffix(".snupkg").is_file():
        errors.append(f"{package.name}: no symbol package")
if found != expected:
    errors.append(f"packages {sorted(found)} differ from the projects {sorted(expected)}")
if len(versions) != 1:
    errors.append(f"the packages have different versions: {sorted(versions)}")
for error in errors:
    print("ERROR:", error)
if errors:
    sys.exit(1)
print(f"{len(found)} packages OK, version {versions.pop()}")
