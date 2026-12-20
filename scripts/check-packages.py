# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Checks the packed NuGet packages after make-sbom.py:
- the expected files and metadata are there and nothing else is;
- every package carries its own icon (docs/brand/icons/<package id>.png, a PNG of at most 1 MB and 128 x 128 pixels or more) and the nuspec names it;
- the SBOM in every package describes exactly this package and its dependencies;
- natives.json lists every native file a package brings, with origin and licence, and no required platform is missing;
- every third-party dependency has a known, compatible licence and its row in THIRD-PARTY-NOTICES.md.
Usage: python3 scripts/check-packages.py <folder with .nupkg and .snupkg files>"""
import importlib
import json
import pathlib
import re
import struct
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import engine_packages as engine  # noqa: E402

make_sbom = importlib.import_module("make-sbom")

REQUIRED = {"README.md", "LICENSE.md", "THIRD-PARTY-NOTICES.md", "natives.json"}
GENERIC_ICON = "contextindex-icon-128.png"  # docs/brand: the icon of a package that has no file of its own yet
ICON_FOLDER = pathlib.PurePosixPath("docs/brand/icons")
PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"
MAXIMUM_ICON_SIZE = 1024 * 1024  # NuGet: at most 1 MB, PNG or JPEG, 128 x 128 pixels or more
PLUMBING = re.compile(r"(_rels/\.rels|\[Content_Types\]\.xml|package/services/metadata/core-properties/\w+\.psmdcp)")


def icon_problems(package, repository):
    """The icon of a package: the file of the repository that belongs to the package id (else the generic icon), listed in the nuspec,
    in the root of the package, a PNG of at most 1 MB and 128 x 128 pixels or more."""
    file = package.path.name
    own = repository / ICON_FOLDER / f"{package.id}.png"
    source = own if own.is_file() else repository / "docs" / "brand" / GENERIC_ICON
    name = engine.text_of(package.metadata, "icon")
    if not name:
        return []  # reported with the other missing metadata
    if name != source.name:
        return [f"{file}: the nuspec names the icon {name}, expected {source.name}"
                + ("" if own.is_file() else f" ({ICON_FOLDER}/{package.id}.png is missing, so the generic icon is used)")]
    if name not in package.files:
        return [f"{file}: the icon {name} named in the nuspec is not in the package"]
    data = package.files[name]
    errors = []
    if not source.is_file() or data != source.read_bytes():
        errors.append(f"{file}: the icon {name} is not the file {source.relative_to(repository).as_posix()}; pack again")
    if not data.startswith(PNG_SIGNATURE) or len(data) < 24:
        return errors + [f"{file}: the icon {name} is not a PNG file"]
    width, height = struct.unpack(">II", data[16:24])
    if min(width, height) < 128:
        errors.append(f"{file}: the icon {name} is {width} x {height} pixels, NuGet wants at least 128 x 128")
    if len(data) > MAXIMUM_ICON_SIZE:
        errors.append(f"{file}: the icon {name} is larger than 1 MB")
    return errors


def content_problems(package, repository=engine.REPOSITORY):
    """Missing and unexpected files, missing metadata and paths of the build machine."""
    errors = icon_problems(package, repository)
    file = package.path.name
    names = {name for name in package.files if not PLUMBING.fullmatch(name)}
    library = re.compile(r"lib/net\d+\.0/" + re.escape(package.id) + r"\.(dll|xml)")
    libraries = {name for name in names if library.fullmatch(name)}
    # Native files are checked against natives.json.
    natives = {name for name in names if engine.native_architectures(package.files[name]) is not None}
    for name in sorted(REQUIRED - names):
        errors.append(f"{file}: {name} is missing")
    for name in sorted(names - REQUIRED - libraries - natives - {package.id + ".nuspec", engine.SBOM_PATH, engine.text_of(package.metadata, "icon")}):
        errors.append(f"{file}: unexpected file {name}")
    frameworks = {name.split("/")[1] for name in libraries}
    if not frameworks or len(libraries) != 2 * len(frameworks):
        errors.append(f"{file}: every target framework needs the assembly and its XML documentation")
    for field in ("authors", "description", "tags", "readme", "icon", "license", "projectUrl", "releaseNotes", "copyright"):
        if not engine.text_of(package.metadata, field):
            errors.append(f"{file}: the metadata has no {field}")
    source = package.metadata.get("repository")
    if source is None or source.get("type") != "git" or not re.fullmatch(r"[0-9a-f]{40}", source.get("commit", "")):
        errors.append(f"{file}: the metadata has no repository commit")
    # A path of the build machine must not be in the assemblies (deterministic build in CI).
    for name in sorted(libraries):
        if re.search(rb"[A-Za-z]:\\(Users|source)\\|/home/", package.files[name]):
            errors.append(f"{file}: {name} contains a path of the build machine")
    if not package.path.with_suffix(".snupkg").is_file():
        errors.append(f"{file}: no symbol package")
    return errors


def check(folder, repository=engine.REPOSITORY):
    """(errors, notes, packages) of the packages in a folder."""
    packages = engine.read_packages(folder)
    policy = engine.load_policy(repository)
    errors, notes, closures = [], [], {}
    natives = json.loads((repository / "natives.json").read_text(encoding="utf-8"))
    for package in packages:
        errors.extend(content_problems(package, repository))
        if "natives.json" in package.files and json.loads(package.files["natives.json"]) != natives:
            errors.append(f"{package.path.name}: its natives.json is not the one of the repository; pack again")
        try:
            closures[package.id] = engine.closure(package, repository, policy)
            errors.extend(make_sbom.sbom_problems(package, *closures[package.id]))
        except engine.PackageError as error:
            errors.append(str(error))
    found = {package.id for package in packages}
    expected = {path.stem for path in (repository / "src").glob("*/*.csproj")}
    if found != expected:
        errors.append(f"packages {sorted(found)} differ from the projects {sorted(expected)}")
    # A project without its own icon would silently pack the generic one.
    for project in sorted(expected):
        if not (repository / ICON_FOLDER / f"{project}.png").is_file():
            errors.append(f"{project}: {ICON_FOLDER}/{project}.png is missing")
    versions = {package.version for package in packages}
    if len(versions) != 1:
        errors.append(f"the packages have different versions: {sorted(versions)}")
    # Without every closure, the lists would be reported as wrong although only a package is.
    if len(closures) == len(packages):
        native_errors, notes = engine.native_problems(engine.collect_natives(packages, closures, policy), natives, policy.get("acceptedNativeGaps", []))
        errors.extend(native_errors)
        errors.extend(engine.notice_problems(closures, (repository / "THIRD-PARTY-NOTICES.md").read_text(encoding="utf-8"), policy))
    return errors, notes, packages


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    errors, notes, packages = check(pathlib.Path(sys.argv[1]))
    for note in notes:
        print("NOTE:", note)
    for error in errors:
        print("ERROR:", error)
    if errors:
        sys.exit(1)
    print(f"{len(packages)} packages OK, version {packages[0].version}")
