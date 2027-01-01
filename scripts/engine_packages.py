# Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026-2027 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Reads the packed NuGet packages and everything they bring to an application: the dependencies with their licences and the native files.
Used by make-sbom.py, make-natives.py and check-packages.py. Works offline: the versions come from the restore results of the projects
(src/<id>/obj/project.assets.json), the licences and native files from the NuGet packages folder named there."""
import base64
import dataclasses
import hashlib
import json
import pathlib
import re
import struct
import xml.etree.ElementTree as ElementTree
import zipfile

REPOSITORY = pathlib.Path(__file__).resolve().parent.parent
ENGINE_LICENCE = "LicenseRef-ContextIndex-Engine-1.0"
SBOM_PATH = "_manifest/spdx_2.3/manifest.spdx.json"
REQUIRED_RIDS = ("win-x64", "linux-x64", "linux-arm64", "osx-arm64")
OPTIONAL_RIDS = ("win-arm64", "osx-x64")
# Meta-packages have no code of their own, only dependencies (IncludeBuildOutput=false in the project): no assembly, no symbol package,
# only the empty marker lib/<framework>/_._ . Every other package has an assembly and its XML documentation per target framework.
META_PACKAGES = ("ContextIndex.Engine.Starter",)
# MSBuild SDK packages (PackageType MSBuildSdk) have no code and no dependency; an application names them with <Sdk Name="..." Version="..." />.
# Their files are the SDK files and the one file of the repository they pack (build/ContextIndex.Engine.Natives.props).
SDK_PACKAGES = ("ContextIndex.Engine.Natives.Sdk",)
SDK_FILES = {"Sdk/Sdk.props", "Sdk/Sdk.targets", "Sdk/ContextIndex.Engine.Natives.props"}
# The store packages also carry the store-upgrade cost document, so an application can read it without the repository.
STORE_DOC_PACKAGES = ("ContextIndex.Engine.Store.Sqlite", "ContextIndex.Engine.Store.PostgreSql")
STORE_DOC_FILES = {"docs/STORE-MIGRATION-POLICY.md"}


class PackageError(Exception):
    """A package cannot be evaluated; the message names the package and the reason."""


@dataclasses.dataclass
class Package:
    """A packed package of the engine."""
    path: pathlib.Path
    id: str
    version: str
    metadata: dict
    files: dict  # path in the package: content


@dataclasses.dataclass
class Dependency:
    """A package in the closure of an engine package."""
    id: str
    version: str
    engine: bool
    folder: pathlib.Path | None = None  # in the NuGet packages folder; None for a project of this repository
    sha512: str = ""
    licence: str | None = ENGINE_LICENCE  # SPDX expression; None: unknown
    licence_hint: str = ""  # what the package itself says when its licence is unknown
    copyright: str = ""
    source: str = ""
    commit: str = ""
    requires: set = dataclasses.field(default_factory=set)

    @property
    def key(self):
        return f"{self.id}/{self.version}"


def nuspec_fields(content):
    """The metadata elements of a nuspec by name."""
    return {child.tag.split("}")[1]: child for child in ElementTree.fromstring(content)[0]}


def text_of(fields, name):
    return ((fields[name].text if name in fields else "") or "").strip()


def read_package(path):
    with zipfile.ZipFile(path) as archive:
        files = {name: archive.read(name) for name in archive.namelist() if not name.endswith("/")}
    nuspecs = [name for name in files if "/" not in name and name.endswith(".nuspec")]
    if len(nuspecs) != 1:
        raise PackageError(f"{path.name}: expected one nuspec, found {len(nuspecs)}")
    metadata = nuspec_fields(files[nuspecs[0]])
    return Package(path, text_of(metadata, "id"), text_of(metadata, "version"), metadata, files)


def read_packages(folder):
    return [read_package(path) for path in sorted(pathlib.Path(folder).glob("*.nupkg"))]


# ---- Licences

def load_policy(repository=REPOSITORY):
    return json.loads((repository / "scripts" / "third-party-licences.json").read_text(encoding="utf-8"))


def expression_allowed(expression, allowed):
    """Whether an SPDX licence expression can be met with the allowed licences only (AND: all parts, OR: one part). An expression with
    anything else in it, such as WITH, is not allowed."""
    tokens = re.findall(r"[()]|[^\s()]+", expression)

    def either():
        result = both()
        while tokens and tokens[0] == "OR":
            tokens.pop(0)
            result = both() or result
        return result

    def both():
        result = one()
        while tokens and tokens[0] == "AND":
            tokens.pop(0)
            result = one() and result
        return result

    def one():
        token = tokens.pop(0) if tokens else ")"
        if token != "(":
            return token in allowed
        result = either()
        return bool(tokens) and tokens.pop(0) == ")" and result

    return either() and not tokens


def licence_of(fields, package_id, version, folder, policy):
    """(SPDX expression or None, what the package says). A package without an expression needs an entry under "reviewed", made by a person
    for exactly this licence file, or for exactly this version when the package has only an address."""
    element = fields.get("license")
    if element is not None and element.get("type") == "expression":
        return text_of(fields, "license"), ""
    reviewed = next((entry for name, entry in policy["reviewed"].items() if name.lower() == package_id.lower()), {})
    if element is not None:
        name = text_of(fields, "license").replace("\\", "/")
        file = folder / name
        digest = hashlib.sha256(file.read_bytes()).hexdigest() if file.is_file() else "missing"
        return reviewed.get("licence") if reviewed.get("licenceFileSha256") == digest else None, f"licence file {name}, SHA-256 {digest}"
    hint = f"licence address {text_of(fields, 'licenseUrl') or 'missing'}"
    return reviewed.get("licence") if reviewed.get("version") == version else None, hint


# ---- Dependencies

def framework_name(name):
    """net11.0 for the spellings net11.0 and .NETCoreApp,Version=v11.0."""
    return re.sub(r"^\.NETCoreApp,Version=v", "net", name).lower()


def minimum_version(text):
    """The lowest version of a NuGet version range, which is the one a restore selects."""
    return text.strip("[]() ").split(",")[0].strip()


def closure(package, repository, policy):
    """(direct dependencies as keys, {key: Dependency}) of a package over all its target frameworks."""
    path = repository / "src" / package.id / "obj" / "project.assets.json"
    if not path.is_file():
        raise PackageError(f"{package.id}: no restore result; build the solution first")
    assets = json.loads(path.read_text(encoding="utf-8"))
    folders = [pathlib.Path(folder) for folder in assets["packageFolders"]]
    targets = {framework_name(name): libraries for name, libraries in assets["targets"].items() if "/" not in name}
    direct, found = set(), {}

    def visit(package_id, resolved, visited):
        if package_id.lower() not in resolved:
            raise PackageError(f"{package.id}: the dependency {package_id} is not in the restore result; build and pack again")
        key, library = resolved[package_id.lower()]
        if key in visited:
            return key
        visited.add(key)
        if key not in found:
            found[key] = describe(key, library, assets["libraries"][key], folders, policy)
        for required in library.get("dependencies", {}):
            # A dependency without any asset for this framework is left out of the restore result.
            if required.lower() in resolved:
                found[key].requires.add(visit(required, resolved, visited))
        return key

    dependencies = package.metadata.get("dependencies")
    for group in dependencies if dependencies is not None else []:
        target = targets.get(framework_name(group.get("targetFramework", "")))
        if target is None:
            raise PackageError(f"{package.id}: the restore result has no framework {group.get('targetFramework')}")
        resolved = {key.split("/")[0].lower(): (key, library) for key, library in target.items()}
        visited = set()
        for element in group:
            key = visit(element.get("id"), resolved, visited)
            if minimum_version(element.get("version")) != key.split("/")[1]:
                raise PackageError(f"{package.id}: the package asks for {element.get('id')} {element.get('version')}, "
                                   f"but the restore result has {key}; build and pack again")
            direct.add(key)
    return direct, found


def describe(key, target, library, folders, policy):
    package_id, version = key.split("/")
    if target["type"] == "project":
        return Dependency(package_id, version, True)
    folder = next((folder / library["path"] for folder in folders if (folder / library["path"]).is_dir()), None)
    nuspec = next(folder.glob("*.nuspec"), None) if folder else None
    if nuspec is None:
        raise PackageError(f"{key} is not in the NuGet packages folder; restore the solution first")
    fields = nuspec_fields(nuspec.read_bytes())
    licence, hint = licence_of(fields, package_id, version, folder, policy)
    repository = fields["repository"].attrib if "repository" in fields else {}
    return Dependency(
        package_id, version, False, folder, base64.b64decode(library.get("sha512", "")).hex(), licence, hint, text_of(fields, "copyright"),
        repository.get("url") or text_of(fields, "projectUrl"), repository.get("commit", ""))


# ---- Native files

PE = {0x14C: "x86", 0x1C4: "arm", 0x8664: "x64", 0xAA64: "arm64"}
ELF = {3: "x86", 40: "arm", 62: "x64", 183: "arm64"}
MACH = {7: "x86", 12: "arm", 0x01000007: "x64", 0x0100000C: "arm64"}


def native_architectures(data):
    """None when the content is not native code, otherwise the known processor architectures in it (empty: native, but not known). The
    content decides, not the file name. .NET assemblies are not native."""
    if data[:2] == b"MZ" and len(data) >= 64:
        header = struct.unpack_from("<I", data, 60)[0]
        if data[header:header + 4] != b"PE\0\0" or len(data) < header + 26:
            return None
        machine, size = struct.unpack_from("<H", data, header + 4)[0], struct.unpack_from("<H", data, header + 20)[0]
        # Data directory 14 is the .NET header.
        directory = header + 24 + (112 if struct.unpack_from("<H", data, header + 24)[0] == 0x20B else 96) + 14 * 8
        managed = directory + 8 <= header + 24 + size and struct.unpack_from("<I", data, directory)[0] != 0
        return None if managed else {PE[machine]} if machine in PE else set()
    if data[:4] == b"\x7fELF" and len(data) >= 20:
        machine = struct.unpack_from("<H" if data[5] == 1 else ">H", data, 18)[0]
        return {ELF[machine]} if machine in ELF else set()
    if data[:4] in (b"\xcf\xfa\xed\xfe", b"\xce\xfa\xed\xfe") and len(data) >= 8:
        machine = struct.unpack_from("<I", data, 4)[0]
        return {MACH[machine]} if machine in MACH else set()
    if data[:4] == b"\xca\xfe\xba\xbe" and len(data) >= 8:
        count = struct.unpack_from(">I", data, 4)[0]
        # The same first bytes start a Java class, where this number is at least 45.
        if count > 20 or len(data) < 8 + 20 * count:
            return None
        machines = [struct.unpack_from(">I", data, 8 + 20 * index)[0] for index in range(count)]
        return {MACH[machine] for machine in machines if machine in MACH}
    return set() if data[:8] == b"!<arch>\n" or data[:4] == b"\0asm" else None


@dataclasses.dataclass
class Native:
    """A native file with the engine packages that bring it to an application."""
    entry: dict
    architectures: set


def native_entry(path, data, origin):
    runtime = re.match(r"runtimes/([^/]+)/", path)
    return {"name": path.rsplit("/", 1)[-1], "rid": runtime.group(1) if runtime else None, "path": path, "size": len(data),
            "sha256": hashlib.sha256(data).hexdigest(), **origin}


def collect_natives(packages, closures, policy):
    """Every native file in the packages themselves and in the packages they depend on."""
    found, users = {}, {}

    def add(owner, path, data, origin, user):
        architectures = native_architectures(data)
        if architectures is not None:
            found.setdefault((owner, path), Native(native_entry(path, data, origin), architectures))
            users.setdefault((owner, path), set()).add(user)

    seen = {}
    for package in packages:
        for path, data in package.files.items():
            # A file in an engine package has no nuspec that names its origin: a person adds it under "natives".
            origin = policy["natives"].get(path.rsplit("/", 1)[-1], {})
            add(package.id, path, data, {
                "package": package.id, "version": origin.get("version"), "source": origin.get("source"), "commit": origin.get("commit"),
                "licence": origin.get("licence")}, package.id)
        for key, dependency in closures[package.id][1].items():
            if dependency.engine:
                continue
            if key not in seen:
                seen[key] = []
                for file in sorted(dependency.folder.rglob("*")):
                    if file.is_file() and native_architectures(file.read_bytes()) is not None:
                        seen[key].append(file)
            for file in seen[key]:
                add(key, file.relative_to(dependency.folder).as_posix(), file.read_bytes(), {
                    "package": dependency.id, "version": dependency.version, "source": dependency.source or None,
                    "commit": dependency.commit or None, "licence": dependency.licence}, package.id)
    for key, native in found.items():
        native.entry["broughtInBy"] = sorted(users[key])
    return [found[key] for key in sorted(found)]


def natives_text(natives):
    """The content of natives.json: one line per file."""
    lines = ",\n".join("    " + json.dumps(native.entry, ensure_ascii=False) for native in natives)
    return (f'{{\n  "requiredRids": {json.dumps(REQUIRED_RIDS)},\n  "optionalRids": {json.dumps(OPTIONAL_RIDS)},\n'
            f'  "natives": [{chr(10) + lines + chr(10) + "  " if lines else ""}]\n}}\n')


def native_problems(natives, listed, accepted=()):
    """(errors, notes): files that natives.json does not list as they are, wrong architectures and missing platforms. "accepted" are the known
    gaps of exactly one package version ("acceptedNativeGaps"), each with its reason; an entry that is no gap any more is an error too."""
    errors, notes = [], []
    for field, rids in (("requiredRids", REQUIRED_RIDS), ("optionalRids", OPTIONAL_RIDS)):
        if listed.get(field) != list(rids):
            errors.append(f"natives.json has {field} {listed.get(field)}, the check uses {list(rids)}; run make-natives.py")
    expected = {(native.entry["package"], native.entry["version"], native.entry["path"]): native for native in natives}
    actual = {(entry.get("package"), entry.get("version"), entry.get("path")): entry for entry in listed.get("natives", [])}
    for key, native in expected.items():
        name = f"{key[0]} {key[1]}: {key[2]}"
        if key not in actual:
            errors.append(f"{name} is a native file that natives.json does not list")
        elif actual[key] != native.entry:
            fields = sorted(field for field in native.entry if actual[key].get(field) != native.entry[field])
            errors.append(f"{name} differs from natives.json in {', '.join(fields) or 'additional fields'}")
        if not native.entry["licence"] or not native.entry["source"]:
            errors.append(f"{name}: the origin or licence of the native file is not known")
        architecture = (native.entry["rid"] or "").rpartition("-")[2]
        if architecture in ("x64", "arm64") and native.architectures and architecture not in native.architectures:
            errors.append(f"{name} is built for {', '.join(sorted(native.architectures))}")
    errors.extend(f"natives.json lists {key[0]} {key[1]}: {key[2]}, which no package brings" for key in actual if key not in expected)

    reasons = {}
    for gap in accepted:
        if not gap.get("reason", "").strip():
            errors.append(f"the accepted gap of {gap['package']} {gap['version']} has no reason (scripts/third-party-licences.json)")
        for library in gap["libraries"]:
            reasons.update({(gap["package"], gap["version"], library, rid): gap.get("reason") for rid in gap["platforms"]})

    libraries = {}
    for native in natives:
        rid = native.entry["rid"] or ""
        # A platform without an architecture, such as osx, stands for every architecture in the file.
        rids = {rid} if "-" in rid else {f"{rid}-{architecture}" for architecture in native.architectures}
        library = re.sub(r"^lib|\.(dll|so|dylib|a|lib|exe)\b.*$", "", native.entry["name"])
        libraries.setdefault((native.entry["package"], native.entry["version"], library), set()).update(rids)
    for (package, version, library), rids in sorted(libraries.items(), key=str):
        for rid in REQUIRED_RIDS:
            if rid not in rids and (reason := reasons.pop((package, version, library, rid), None)):
                notes.append(f"{package} {version}: the native library {library} is missing for {rid} (accepted: {reason})")
            elif rid not in rids:
                errors.append(f"{package} {version}: the native library {library} is missing for {rid}")
        for rid in OPTIONAL_RIDS:
            if rid not in rids:
                notes.append(f"{package} {version}: the native library {library} is missing for {rid} (optional)")
    errors.extend(f"{package} {version}: the accepted gap of {library} for {rid} is none (any more); remove it from scripts/third-party-licences.json"
                  for package, version, library, rid in sorted(reasons))
    return errors, notes


# ---- Notices

def notices_table(text):
    """{package id in lower case: (id, set of versions, set of licences)} of the table "Dependencies of the packages"."""
    section = re.search(r"^## Dependencies of the packages$(.*?)(?=^## |\Z)", text, re.MULTILINE | re.DOTALL)
    rows = {}
    for line in section.group(1).splitlines() if section else []:
        cells = [cell.strip() for cell in line.strip().strip("|").split("|")]
        if not line.startswith("|") or len(cells) < 3 or cells[0] == "Package" or set(cells[0]) <= set("-: "):
            continue
        # Explanations in brackets, such as links, do not belong to the name or the licence.
        names, licence = re.sub(r"\([^()]*\)", "", cells[0]), re.sub(r"\s*\((?:[^()]|\([^()]*\))*\)", "", cells[2]).strip()
        for name in (part.strip() for part in names.split(",")):
            row = rows.setdefault(name.lower(), (name, set(), set()))
            row[1].add(cells[1])
            row[2].add(licence)
    return rows


def notice_problems(closures, notices, policy):
    """Every third-party dependency has a known and allowed licence and a row in the notices; the notices have no other row."""
    errors, used = [], {}
    for _, dependencies in closures.values():
        used.update({key: dependency for key, dependency in dependencies.items() if not dependency.engine})
    rows = notices_table(notices)
    for key, dependency in sorted(used.items()):
        name = f"{dependency.id} {dependency.version}"
        row = rows.get(dependency.id.lower())
        if row is None:
            errors.append(f"{name} is missing in THIRD-PARTY-NOTICES.md")
        elif dependency.version not in row[1]:
            errors.append(f"{name}: THIRD-PARTY-NOTICES.md has version {', '.join(sorted(row[1]))}")
        if dependency.licence is None:
            errors.append(f"{name}: unknown licence, a person has to read it ({dependency.licence_hint}; "
                          "then add it to scripts/third-party-licences.json)")
            continue
        if not expression_allowed(dependency.licence, policy["allowed"]):
            errors.append(f"{name}: the licence {dependency.licence} is not on the list of compatible licences")
        shown = policy["namesInNotices"].get(dependency.licence, dependency.licence)
        if row is not None and shown not in row[2]:
            errors.append(f"{name}: the licence is {shown}, THIRD-PARTY-NOTICES.md says {', '.join(sorted(row[2]))}")
    ids = {dependency.id.lower() for dependency in used.values()}
    errors.extend(f"THIRD-PARTY-NOTICES.md lists {row[0]}, which no package depends on" for name, row in sorted(rows.items()) if name not in ids)
    for name, row in sorted(rows.items()):
        versions = {dependency.version for dependency in used.values() if dependency.id.lower() == name}
        errors.extend(f"THIRD-PARTY-NOTICES.md lists {row[0]} {version}, which no package depends on" for version in sorted(row[1] - versions) if versions)
    return errors
