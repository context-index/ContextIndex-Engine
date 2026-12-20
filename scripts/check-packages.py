# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Checks the packed NuGet packages after make-sbom.py:
- the expected files and metadata are there and nothing else is;
- the SBOM in every package describes exactly this package and its dependencies;
- natives.json lists every native file a package brings, with origin and licence, and no required platform is missing;
- every third-party dependency has a known, compatible licence and its row in THIRD-PARTY-NOTICES.md.
Usage: python3 scripts/check-packages.py <folder with .nupkg and .snupkg files>"""
import importlib
import json
import pathlib
import re
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import engine_packages as engine  # noqa: E402

make_sbom = importlib.import_module("make-sbom")

ICON = "icon-512.png"
REQUIRED = {"README.md", "LICENSE.md", "THIRD-PARTY-NOTICES.md", "natives.json", ICON}
ICON_SOURCE = "docs/brand/" + ICON
PLACEHOLDER = re.compile(r"\b(todo|fixme|tbd|xxx|lorem|ipsum|placeholder|coming soon)\b|<your |\{\{", re.IGNORECASE)
PLUMBING = re.compile(r"(_rels/\.rels|\[Content_Types\]\.xml|package/services/metadata/core-properties/\w+\.psmdcp)")


def content_problems(package):
    """Missing and unexpected files, missing metadata and paths of the build machine."""
    errors = []
    file = package.path.name
    names = {name for name in package.files if not PLUMBING.fullmatch(name)}
    library = re.compile(r"lib/net\d+\.0/" + re.escape(package.id) + r"\.(dll|xml)")
    libraries = {name for name in names if library.fullmatch(name)}
    # Native files are checked against natives.json.
    natives = {name for name in names if engine.native_architectures(package.files[name]) is not None}
    for name in sorted(REQUIRED - names):
        errors.append(f"{file}: {name} is missing")
    for name in sorted(names - REQUIRED - libraries - natives - {package.id + ".nuspec", engine.SBOM_PATH}):
        errors.append(f"{file}: unexpected file {name}")
    frameworks = {name.split("/")[1] for name in libraries}
    if not frameworks or len(libraries) != 2 * len(frameworks):
        errors.append(f"{file}: every target framework needs the assembly and its XML documentation")
    for field in ("authors", "title", "description", "tags", "readme", "icon", "license", "projectUrl", "releaseNotes", "copyright"):
        if not engine.text_of(package.metadata, field):
            errors.append(f"{file}: the metadata has no {field}")
    errors.extend(metadata_problems(package))
    errors.extend(readme_problems(package))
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


def metadata_problems(package):
    """Title, description, tags, icon, repository and licence of the nuspec."""
    errors, file, fields = [], package.path.name, package.metadata
    description, tags = engine.text_of(fields, "description"), engine.text_of(fields, "tags").replace(";", " ").split()
    if description and (len(description) < 40 or PLACEHOLDER.search(description) or not description.endswith(".")):
        errors.append(f"{file}: the description must be one real sentence (at least 40 characters, ending with a full stop)")
    if description and len(description) > 1000:
        errors.append(f"{file}: the description is longer than 1000 characters")
    title = engine.text_of(fields, "title")
    if title and (PLACEHOLDER.search(title) or title == package.id):
        errors.append(f"{file}: the title must be a readable name, not the package id")
    if tags and (len(tags) < 4 or "contextindex" not in tags or len(set(tags)) != len(tags)):
        errors.append(f"{file}: the tags need contextindex, at least four different tags in all")
    if engine.text_of(fields, "icon") not in ("", ICON):
        errors.append(f"{file}: the icon must be {ICON}")
    if ICON in package.files:
        icon = package.files[ICON]
        if icon[:8] != b"\x89PNG\r\n\x1a\n" or len(icon) > 1024 * 1024:
            errors.append(f"{file}: {ICON} is not a PNG file of at most 1 MB")
    source = fields.get("repository")
    if source is not None and (source.get("branch") != "main" or not source.get("url", "").startswith("https://github.com/")):
        errors.append(f"{file}: the metadata has no repository branch main and a GitHub url")
    if engine.text_of(fields, "requireLicenseAcceptance") not in ("", "false"):
        errors.append(f"{file}: requireLicenseAcceptance must be off")
    license_element = fields.get("license")
    if license_element is not None and license_element.get("type") == "file" and engine.text_of(fields, "license") != "LICENSE.md":
        errors.append(f"{file}: the licence file must be LICENSE.md")
    return errors


def readme_problems(package):
    """The README opens with what the package is, has the install line, an example, the link to PACKAGES.md and the licence."""
    readme = package.files.get("README.md")
    if readme is None:
        return []
    file, text = package.path.name, readme.decode("utf-8")
    body = re.sub(r"<!--.*?-->\s*", "", text.replace("\r\n", "\n"), flags=re.DOTALL)
    errors = []
    lines = body.splitlines()
    if not lines or lines[0].strip() != "# " + package.id:
        errors.append(f"{file}: the README must start with the heading # {package.id}")
    elif len(lines) < 3 or not lines[1].strip() == "" or not lines[2].strip() or lines[2].startswith(("#", "`", "-")):
        errors.append(f"{file}: the README must say what the package is right after the heading")
    if f"dotnet add package {package.id}" not in body:
        errors.append(f"{file}: the README has no install line (dotnet add package {package.id})")
    if not re.search(r"```csharp\n.*?\n```", body, re.DOTALL):
        errors.append(f"{file}: the README has no C# example")
    if "docs/PACKAGES.md" not in body:
        errors.append(f"{file}: the README has no link to docs/PACKAGES.md")
    if not re.search(r"licen[sc]e", body, re.IGNORECASE) or "LICENSE.md" not in body:
        errors.append(f"{file}: the README does not name the licence and link LICENSE.md")
    match = PLACEHOLDER.search(body)
    if match:
        errors.append(f"{file}: the README still contains a placeholder ({match.group(0)})")
    return errors


def check(folder, repository=engine.REPOSITORY):
    """(errors, notes, packages) of the packages in a folder."""
    packages = engine.read_packages(folder)
    policy = engine.load_policy(repository)
    errors, notes, closures = [], [], {}
    natives = json.loads((repository / "natives.json").read_text(encoding="utf-8"))
    for package in packages:
        errors.extend(content_problems(package))
        if "natives.json" in package.files and json.loads(package.files["natives.json"]) != natives:
            errors.append(f"{package.path.name}: its natives.json is not the one of the repository; pack again")
        try:
            closures[package.id] = engine.closure(package, repository, policy)
            errors.extend(make_sbom.sbom_problems(package, *closures[package.id]))
        except engine.PackageError as error:
            errors.append(str(error))
    if not (repository / ICON_SOURCE).is_file():
        errors.append(f"{ICON_SOURCE} is missing: the packages have no icon")
    found = {package.id for package in packages}
    expected = {path.stem for path in (repository / "src").glob("*/*.csproj")}
    if found != expected:
        errors.append(f"packages {sorted(found)} differ from the projects {sorted(expected)}")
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
