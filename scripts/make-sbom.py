# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Writes an SPDX 2.3 SBOM for every packed NuGet package and puts it into the package (_manifest/spdx_2.3/manifest.spdx.json).
Run it after 'dotnet pack', on the machine that packed: versions and licences come from the restore result. No network access.
Usage: python3 scripts/make-sbom.py <folder with .nupkg files> [<folder for copies of the SBOMs>]"""
import datetime
import hashlib
import json
import os
import pathlib
import re
import sys
import time
import zipfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import engine_packages as engine  # noqa: E402


def spdx_id(kind, name):
    return f"SPDXRef-{kind}-" + re.sub(r"[^A-Za-z0-9.-]", "-", name)


def package_entry(package_id, version, licence, declared):
    return {
        "SPDXID": spdx_id("Package", f"{package_id}-{version}"),
        "name": package_id,
        "versionInfo": version,
        "downloadLocation": f"https://www.nuget.org/api/v2/package/{package_id}/{version}",
        "licenseConcluded": licence or "NOASSERTION",
        "licenseDeclared": declared or "NOASSERTION",
        "externalRefs": [{
            "referenceCategory": "PACKAGE-MANAGER", "referenceType": "purl", "referenceLocator": f"pkg:nuget/{package_id}@{version}"}],
    }


def document(package, direct, dependencies):
    """The SBOM of a package: its files and all packages it brings to an application. 'created' is added when it is written."""
    files, digests = [], []
    described = sorted((name, data) for name, data in package.files.items() if name != engine.SBOM_PATH)
    for number, (name, data) in enumerate(described, 1):
        digests.append(hashlib.sha1(data).hexdigest())
        files.append({
            "SPDXID": f"SPDXRef-File-{number}", "fileName": f"./{name}",
            "checksums": [{"algorithm": "SHA1", "checksumValue": digests[-1]},
                          {"algorithm": "SHA256", "checksumValue": hashlib.sha256(data).hexdigest()}],
            "licenseConcluded": "NOASSERTION", "copyrightText": "NOASSERTION"})
    verification = hashlib.sha1("".join(sorted(digests)).encode()).hexdigest()
    root = package_entry(package.id, package.version, engine.ENGINE_LICENCE, engine.ENGINE_LICENCE)
    root |= {
        "supplier": "Person: " + engine.text_of(package.metadata, "authors"), "copyrightText": engine.text_of(package.metadata, "copyright"),
        "filesAnalyzed": True, "licenseInfoFromFiles": ["NOASSERTION"],
        "packageVerificationCode": {
            "packageVerificationCodeValue": verification, "packageVerificationCodeExcludedFiles": [f"./{engine.SBOM_PATH}"]}}
    packages = [root]
    relationships = [("SPDXRef-DOCUMENT", "DESCRIBES", root["SPDXID"])]
    relationships += [(root["SPDXID"], "CONTAINS", file["SPDXID"]) for file in files]
    relationships += [(root["SPDXID"], "DEPENDS_ON", spdx_id("Package", key.replace("/", "-"))) for key in sorted(direct)]
    for key, dependency in sorted(dependencies.items()):
        # What the package itself declares: an SPDX expression, or nothing that SPDX can name.
        declared = None if dependency.licence_hint else dependency.licence
        entry = package_entry(dependency.id, dependency.version, dependency.licence, declared)
        entry |= {"copyrightText": dependency.copyright or "NOASSERTION", "filesAnalyzed": False}
        if dependency.licence_hint:
            entry["licenseComments"] = f"The package has no licence expression ({dependency.licence_hint})."
        if dependency.sha512:
            entry["checksums"] = [{"algorithm": "SHA512", "checksumValue": dependency.sha512}]
        if dependency.source:
            entry["sourceInfo"] = f"{dependency.source} {dependency.commit}".strip()
        packages.append(entry)
        relationships += [(entry["SPDXID"], "DEPENDS_ON", spdx_id("Package", other.replace("/", "-"))) for other in sorted(dependency.requires)]
    return {
        "spdxVersion": "SPDX-2.3",
        "dataLicense": "CC0-1.0",
        "SPDXID": "SPDXRef-DOCUMENT",
        "name": f"{package.id} {package.version}",
        "documentNamespace": f"https://github.com/context-index/ContextIndex-Engine/sbom/{package.id}/{package.version}/{verification}",
        "creationInfo": {"creators": ["Person: " + engine.text_of(package.metadata, "authors"), "Tool: ContextIndex-Engine-make-sbom"]},
        "packages": packages,
        "files": files,
        "hasExtractedLicensingInfos": [{
            "licenseId": engine.ENGINE_LICENCE, "name": "ContextIndex Engine Source Available License 1.0",
            "extractedText": package.files["LICENSE.md"].decode("utf-8").replace("\r\n", "\n")}],
        "relationships": [
            {"spdxElementId": source, "relationshipType": kind, "relatedSpdxElement": target} for source, kind, target in relationships],
    }


def sbom_problems(package, direct, dependencies):
    """Why the SBOM in the package is not the one of this package (empty list: it is)."""
    if engine.SBOM_PATH not in package.files:
        return [f"{package.path.name}: no SBOM; run scripts/make-sbom.py after packing"]
    actual = json.loads(package.files[engine.SBOM_PATH])
    created = actual.get("creationInfo", {}).pop("created", None)
    if not created or actual != document(package, direct, dependencies):
        return [f"{package.path.name}: the SBOM does not describe this package; run scripts/make-sbom.py again"]
    return []


def replace(source, target, attempts=20, delay=0.25):
    """os.replace, again for a few seconds: on Windows a virus scanner that reads a new file refuses the replacement for a moment."""
    for attempt in range(1, attempts + 1):
        try:
            os.replace(source, target)
            return
        except PermissionError:
            if attempt == attempts:
                raise
            time.sleep(delay)


def embed(path, content):
    """Puts the SBOM into the package, instead of an older one."""
    temporary = path.with_suffix(".tmp")
    with zipfile.ZipFile(path) as source, zipfile.ZipFile(temporary, "w", zipfile.ZIP_DEFLATED) as target:
        if ".signature.p7s" in source.namelist():
            raise engine.PackageError(f"{path.name} is signed and must not be changed")
        if b'Extension="json"' not in source.read("[Content_Types].xml"):
            raise engine.PackageError(f"{path.name} has no natives.json, so its content types do not cover the SBOM")
        for entry in source.infolist():
            if entry.filename != engine.SBOM_PATH:
                target.writestr(entry, source.read(entry))
        target.writestr(engine.SBOM_PATH, content)
    replace(temporary, path)


def make(folder, copies=None, repository=engine.REPOSITORY):
    policy = engine.load_policy(repository)
    packages = engine.read_packages(folder)
    if not packages:
        raise engine.PackageError(f"no packages in {folder}")
    for package in packages:
        sbom = document(package, *engine.closure(package, repository, policy))
        sbom["creationInfo"]["created"] = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        content = json.dumps(sbom, indent=2, ensure_ascii=False).encode("utf-8")
        embed(package.path, content)
        if copies:
            copies.mkdir(parents=True, exist_ok=True)
            (copies / f"{package.id}.{package.version}.spdx.json").write_bytes(content)
        print(f"{package.id}: SBOM with {len(sbom['files'])} files and {len(sbom['packages']) - 1} dependencies")


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        sys.exit(__doc__)
    try:
        make(pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2]) if len(sys.argv) == 3 else None)
    except engine.PackageError as error:
        sys.exit(f"ERROR: {error}")
