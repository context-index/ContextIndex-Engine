# Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026-2027 Husam Ebish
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
GENERIC_ICON = "icon-512.png"  # docs/brand: the icon of a package that has no file of its own yet
ICON_FOLDER = pathlib.PurePosixPath("docs/brand/icons")
PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"
MAXIMUM_ICON_SIZE = 1024 * 1024  # NuGet: at most 1 MB, PNG or JPEG, 128 x 128 pixels or more
PLACEHOLDER = re.compile(r"\b(todo|fixme|tbd|xxx|lorem|ipsum|placeholder|coming soon)\b|<your |\{\{", re.IGNORECASE)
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
    meta = package.id in engine.META_PACKAGES
    sdk = package.id in engine.SDK_PACKAGES
    store_doc = package.id in engine.STORE_DOC_PACKAGES
    library = re.compile(r"lib/net\d+\.0/" + re.escape(package.id) + r"\.(dll|xml)")
    libraries = {name for name in names if library.fullmatch(name)}
    # A meta-package has the empty marker lib/<framework>/_._ instead of an assembly.
    markers = {name for name in names if meta and re.fullmatch(r"lib/net\d+\.0/_\._", name)}
    # Native files are checked against natives.json.
    natives = {name for name in names if engine.native_architectures(package.files[name]) is not None}
    for name in sorted(REQUIRED - names):
        errors.append(f"{file}: {name} is missing")
    sdk_files = engine.SDK_FILES if sdk else set()
    store_doc_files = engine.STORE_DOC_FILES if store_doc else set()
    for name in sorted(names - REQUIRED - libraries - markers - natives - sdk_files - store_doc_files - {package.id + ".nuspec", engine.SBOM_PATH, engine.text_of(package.metadata, "icon")}):
        errors.append(f"{file}: unexpected file {name}")
    frameworks = {name.split("/")[1] for name in libraries}
    if meta:
        errors.extend(f"{file}: a meta-package has no code and no native file, but brings {name}" for name in sorted(natives | libraries))
        errors.extend(f"{file}: the marker {name} must be an empty file" for name in sorted(markers) if package.files[name])
        if not markers:
            errors.append(f"{file}: a meta-package needs the empty marker lib/<framework>/_._ for every target framework")
    elif sdk:
        errors.extend(sdk_problems(package, repository, names, natives | libraries))
    elif not frameworks or len(libraries) != 2 * len(frameworks):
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
    # A meta-package has no assembly, so it has no symbols.
    if not meta and not sdk and not package.path.with_suffix(".snupkg").is_file():
        errors.append(f"{file}: no symbol package")
    if meta and package.path.with_suffix(".snupkg").is_file():
        errors.append(f"{file}: a meta-package has no symbol package")
    if sdk and package.path.with_suffix(".snupkg").is_file():
        errors.append(f"{file}: an SDK package has no assembly, so no symbol package")
    return errors


def sdk_problems(package, repository, names, code):
    """An MSBuild SDK package: its package type, the SDK files, no assembly, no native file, no dependency group, and the choice of native
    files it packs is the file of the repository (build/ContextIndex.Engine.Natives.props), byte for byte."""
    errors, file = [], package.path.name
    for name in sorted(engine.SDK_FILES - names):
        errors.append(f"{file}: the SDK file {name} is missing")
    errors.extend(f"{file}: an SDK package has no code and no native file, but brings {name}" for name in sorted(code))
    errors.extend(f"{file}: an SDK package brings no lib or ref folder, but has {name}" for name in sorted(names) if name.startswith(("lib/", "ref/")))
    types = package.metadata.get("packageTypes")
    found = [element.get("name") for element in types] if types is not None else []
    if found != ["MSBuildSdk"]:
        errors.append(f"{file}: the package type must be MSBuildSdk, it is {found or 'the default'}")
    if package.metadata.get("dependencies") is not None and len(package.metadata["dependencies"]):
        errors.append(f"{file}: an SDK package has no dependency; the packages it adds are chosen by the application's settings")
    source = repository / "build" / "ContextIndex.Engine.Natives.props"
    packed = package.files.get("Sdk/ContextIndex.Engine.Natives.props")
    if packed is not None and (not source.is_file() or packed != source.read_bytes()):
        errors.append(f"{file}: Sdk/ContextIndex.Engine.Natives.props is not build/ContextIndex.Engine.Natives.props of the repository; pack again")
    return errors


def metadata_problems(package):
    """Title, description, tags, repository and licence of the nuspec (the icon: icon_problems)."""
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
    if package.id in engine.SDK_PACKAGES:
        # An SDK is not installed with dotnet add package: the README shows the Sdk element of the project file instead.
        if f'<Sdk Name="{package.id}"' not in body:
            errors.append(f'{file}: the README has no Sdk element (<Sdk Name="{package.id}" Version="..." />)')
        if not re.search(r"```xml\n.*?\n```", body, re.DOTALL):
            errors.append(f"{file}: the README has no project file example")
    else:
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


def meta_problems(package, repository):
    """A meta-package depends on exactly the packages its project references, each with the lowest version of this package (the range NuGet
    writes for a project reference of the same version), and on no third-party package; its README names every one of them."""
    errors, file = [], package.path.name
    project = (repository / "src" / package.id / f"{package.id}.csproj").read_text(encoding="utf-8")
    expected = set(re.findall(r'<ProjectReference Include="[^"]*?([\w.]+)\.csproj"', project))
    groups = package.metadata.get("dependencies")
    groups = list(groups) if groups is not None else []
    if not groups:
        errors.append(f"{file}: the metadata has no dependencies")
    for group in groups:
        found = {element.get("id") for element in group}
        if found != expected:
            errors.append(f"{file}: {group.get('targetFramework')} depends on {sorted(found)}, the project references {sorted(expected)}")
        errors.extend(f"{file}: {element.get('id')} {element.get('version')} is not a range from {package.version}"
                      for element in group if engine.minimum_version(element.get("version")) != package.version)
    readme = package.files.get("README.md", b"").decode("utf-8")
    errors.extend(f"{file}: the README does not name {name}" for name in sorted(expected) if f"`{name}`" not in readme)
    return errors


def check(folder, repository=engine.REPOSITORY):
    """(errors, notes, packages) of the packages in a folder."""
    packages = engine.read_packages(folder)
    policy = engine.load_policy(repository)
    errors, notes, closures = [], [], {}
    natives = json.loads((repository / "natives.json").read_text(encoding="utf-8"))
    for package in packages:
        errors.extend(content_problems(package, repository))
        if package.id in engine.META_PACKAGES:
            errors.extend(meta_problems(package, repository))
        if "natives.json" in package.files and json.loads(package.files["natives.json"]) != natives:
            errors.append(f"{package.path.name}: its natives.json is not the one of the repository; pack again")
        try:
            closures[package.id] = engine.closure(package, repository, policy)
            errors.extend(make_sbom.sbom_problems(package, *closures[package.id]))
        except engine.PackageError as error:
            errors.append(str(error))
    if not (repository / "docs" / "brand" / GENERIC_ICON).is_file():
        errors.append(f"docs/brand/{GENERIC_ICON} is missing: a new package has no icon")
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
