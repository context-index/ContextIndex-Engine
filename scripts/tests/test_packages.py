# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Tests of make-sbom.py, make-natives.py and check-packages.py with small made-up packages.
Run: python3 -m unittest discover -s scripts/tests"""
import contextlib
import hashlib
import importlib
import io
import json
import pathlib
import struct
import sys
import tempfile
import unittest
import zipfile
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import engine_packages as engine  # noqa: E402

check_packages = importlib.import_module("check-packages")
make_natives = importlib.import_module("make-natives")
make_sbom = importlib.import_module("make-sbom")
test_install = importlib.import_module("test-install")

COMMIT = "0123456789abcdef0123456789abcdef01234567"
MIT = '<license type="expression">MIT</license>'


def elf(machine):
    return b"\x7fELF\x02\x01\x01" + bytes(9) + struct.pack("<HH", 3, machine) + bytes(40)


def pe(machine, managed):
    header = bytearray(64 + 24 + 240)
    header[0:2] = b"MZ"
    struct.pack_into("<I", header, 60, 64)
    header[64:68] = b"PE\0\0"
    struct.pack_into("<H", header, 68, machine)
    struct.pack_into("<H", header, 84, 240)
    struct.pack_into("<H", header, 88, 0x20B)
    struct.pack_into("<I", header, 88 + 112 + 14 * 8, 0x2000 if managed else 0)
    return bytes(header)


def mach(cpu):
    return b"\xcf\xfa\xed\xfe" + struct.pack("<I", cpu) + bytes(40)


def png(size, filler=b""):
    """The start of a PNG file of this size (enough for the checks of the icon)."""
    return b"\x89PNG\r\n\x1a\n" + struct.pack(">I", 13) + b"IHDR" + struct.pack(">II", size, size) + bytes(5) + filler


NATIVES = {
    "runtimes/win-x64/native/demo.dll": pe(0x8664, False),
    "runtimes/win-arm64/native/demo.dll": pe(0xAA64, False),
    "runtimes/linux-x64/native/libdemo.so": elf(62),
    "runtimes/linux-arm64/native/libdemo.so": elf(183),
    "runtimes/osx-arm64/native/libdemo.dylib": mach(0x0100000C),
    "runtimes/osx-x64/native/libdemo.dylib": mach(0x01000007),
}


DESCRIPTION = "Demonstrates what the package does in one honest sentence."


def readme(package_id, extra=""):
    return (f"<!-- header -->\n# {package_id}\n\nA demo package that does one thing.\n\n## Install\n\n```\ndotnet add package {package_id} --prerelease\n```\n\n"
            "```csharp\nConsole.WriteLine(1);\n```\n\n## Licence\n\nSee [LICENSE.md](https://example.org/LICENSE.md). "
            "All packages: [docs/PACKAGES.md](https://example.org/docs/PACKAGES.md).\n" + extra)


class Workspace:
    """A repository with two engine packages: Demo depends on Demo.Core and on the third-party package Native.Lib, which depends on
    Other.Lib. A build-only package is in the restore result, but not in the package."""

    def __init__(self, root, meta=False):
        self.root = root
        self.meta = meta
        self.packages = root / "packages"
        self.packages.mkdir()
        self.cache = root / "cache"
        (root / "scripts").mkdir()
        self.policy = {"allowed": ["MIT", "Apache-2.0"], "namesInNotices": {}, "reviewed": {}, "natives": {}}
        self.notices = ["| Native.Lib | 2.0.0 | MIT | x | Demo |", "| Other.Lib (with a remark) | 3.0.0 | Apache-2.0 | x | Demo |"]
        self.third_party("Native.Lib", "2.0.0", MIT, NATIVES)
        self.third_party("Other.Lib", "3.0.0", '<license type="expression">Apache-2.0</license>', {"lib/other.dll": pe(0x14C, True)})
        self.third_party("Build.Only", "1.0.0", '<license type="expression">GPL-3.0-only</license>', {"tools/tool.so": elf(62)})
        self.extra = {}
        self.readme_extra, self.fields, self.icon, self.references = "", {}, None, ("Demo", "Demo.Core")
        (root / "docs" / "brand").mkdir(parents=True)
        (root / "docs" / "brand" / "icon-512.png").write_bytes(png(512, b"generic"))
        self.write()
        self.pack()

    def third_party(self, package_id, version, licence, files):
        folder = self.cache / package_id.lower() / version
        for name, data in files.items():
            (folder / name).parent.mkdir(parents=True, exist_ok=True)
            (folder / name).write_bytes(data)
        (folder / f"{package_id.lower()}.nuspec").write_text(
            f'<package xmlns="urn:x"><metadata><id>{package_id}</id><version>{version}</version>{licence}<copyright>Them</copyright>'
            f'<repository type="git" url="https://example.org/{package_id}" commit="{COMMIT}" /></metadata></package>', encoding="utf-8")

    def write(self):
        (self.root / "scripts" / "third-party-licences.json").write_text(json.dumps(self.policy), encoding="utf-8")
        (self.root / "THIRD-PARTY-NOTICES.md").write_text(
            "# Notices\n\n## Dependencies of the packages\n\n| Package | Version | Licence | Copyright | Brought in by |\n|---|---|---|---|---|\n"
            + "\n".join(self.notices) + "\n\n## Build and test only\n\n| Package | Licence |\n|---|---|\n| Build.Only | GPL |\n", encoding="utf-8")

    def pack(self):
        """Writes the packages with the natives.json of the repository, as 'dotnet pack' does."""
        if not (self.root / "natives.json").exists():
            (self.root / "natives.json").write_text('{"natives": []}', encoding="utf-8")
        brand = self.root / "docs" / "brand"
        (brand / "icons").mkdir(parents=True, exist_ok=True)
        for package_id in ("Demo.Core", "Demo", "Demo.Starter"):
            if not (brand / "icons" / f"{package_id}.png").exists():
                (brand / "icons" / f"{package_id}.png").write_bytes(png(512, package_id.encode()))
        self.project("Demo.Core", {})
        self.project("Demo", {"Demo.Core": "1.0.0", "Native.Lib": "2.0.0"})
        if self.meta:
            self.project("Demo.Starter", {"Demo": "[1.0.0, )", "Demo.Core": "[1.0.0, )"}, meta=True)

    def project(self, package_id, dependencies, meta=False):
        source = self.root / "src" / package_id
        (source / "obj").mkdir(parents=True, exist_ok=True)
        # A meta-package has only project references; the packages in its restore result are those of its references.
        references = "".join(f'<ProjectReference Include="..\\{name}\\{name}.csproj" />' for name in self.references) if meta else ""
        (source / f"{package_id}.csproj").write_text(f"<Project>{references}</Project>", encoding="utf-8")
        libraries = {"Native.Lib/2.0.0": {"dependencies": {"Other.Lib": "3.0.0", "Not.Needed": "1.0.0"}}, "Other.Lib/3.0.0": {}, "Build.Only/1.0.0": {}}
        target = {key: {"type": "package", **value} for key, value in libraries.items()} if dependencies else {}
        details = {key: {"sha512": "AAEC", "path": key.lower()} for key in target}
        if dependencies:
            target["Demo.Core/1.0.0"] = {"type": "project"}
            details["Demo.Core/1.0.0"] = {"path": "../Demo.Core/Demo.Core.csproj"}
        if meta:
            target["Demo/1.0.0"] = {"type": "project", "dependencies": {"Demo.Core": "1.0.0", "Native.Lib": "2.0.0"}}
            details["Demo/1.0.0"] = {"path": "../Demo/Demo.csproj"}
        (source / "obj" / "project.assets.json").write_text(json.dumps({
            "targets": {"net11.0": target, "net11.0/win-x64": {}}, "libraries": details, "packageFolders": {str(self.cache): {}}}), encoding="utf-8")
        group = "".join(f'<dependency id="{name}" version="{version}" />' for name, version in dependencies.items())
        # The packing rule of src/Directory.Build.props: the own icon of the package, else the generic one.
        icon = self.root / "docs" / "brand" / "icons" / f"{package_id}.png"
        if not icon.exists():
            icon = self.root / "docs" / "brand" / "icon-512.png"
        fields = {"title": "Demo title", "description": DESCRIPTION, "tags": "contextindex;a;b;c", "icon": icon.name, **self.fields}
        shown = "".join(f"<{name}>{value}</{name}>" for name, value in fields.items() if value is not None)
        nuspec = (
            f'<package xmlns="urn:x"><metadata><id>{package_id}</id><version>1.0.0</version><authors>Me</authors>{shown}'
            '<readme>README.md</readme><license type="file">LICENSE.md</license><projectUrl>u</projectUrl>'
            f'<releaseNotes>r</releaseNotes><copyright>c</copyright><repository type="git" url="https://github.com/x/y" branch="main" commit="{COMMIT}" />'
            f'<dependencies><group targetFramework="net11.0">{group}</group></dependencies></metadata></package>')
        files = {
            "[Content_Types].xml": '<Types><Default Extension="json" ContentType="application/octet" /></Types>', f"{package_id}.nuspec": nuspec,
            "README.md": readme(package_id, self.readme_extra + ("\n`Demo` and `Demo.Core`.\n" if meta else "")), "LICENSE.md": "licence", "THIRD-PARTY-NOTICES.md": "n",
            icon.name: icon.read_bytes() if self.icon is None else self.icon,
            "natives.json": (self.root / "natives.json").read_text(encoding="utf-8"),
            **({"lib/net11.0/_._": ""} if meta else {f"lib/net11.0/{package_id}.dll": pe(0x14C, True), f"lib/net11.0/{package_id}.xml": "<doc />"}),
            **(self.extra if package_id == ("Demo.Starter" if self.meta else "Demo") else {})}
        with zipfile.ZipFile(self.packages / f"{package_id}.1.0.0.nupkg", "w") as archive:
            for name, data in files.items():
                archive.writestr(name, data)
        if not meta:
            (self.packages / f"{package_id}.1.0.0.snupkg").write_bytes(b"")

    def release(self):
        """The steps of the release: natives.json, pack, SBOM, check. Returns (errors, notes)."""
        self.write()
        self.pack()
        make_natives.make(self.packages, self.root)
        self.pack()
        self.sbom()
        return self.check()

    def sbom(self):
        with contextlib.redirect_stdout(io.StringIO()):
            make_sbom.make(self.packages, self.root / "sbom", self.root)

    def check(self):
        errors, notes, _ = check_packages.check(self.packages, self.root)
        return errors, notes


class PackageTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.work = Workspace(pathlib.Path(folder.name))

    def assertError(self, errors, *parts):
        self.assertTrue(any(all(part in error for part in parts) for error in errors), f"{parts} not in {errors}")

    def test_a_complete_release_has_no_errors(self):
        self.assertEqual(([], []), self.work.release())

    # SBOM

    def test_a_package_that_another_program_reads_for_a_moment_is_replaced_later(self):
        replace, calls = make_sbom.os.replace, []

        def busy_twice(source, target):
            calls.append(target)
            if len(calls) <= 2:
                raise PermissionError("in use")
            replace(source, target)

        with mock.patch.object(make_sbom.os, "replace", busy_twice), mock.patch.object(make_sbom.time, "sleep"):
            self.assertEqual(([], []), self.work.release())
        self.assertGreater(len(calls), 2)

    def test_a_package_that_stays_in_use_is_an_error(self):
        with mock.patch.object(make_sbom.os, "replace", side_effect=PermissionError("in use")), mock.patch.object(make_sbom.time, "sleep") as sleep:
            self.assertRaises(PermissionError, self.work.release)
        self.assertEqual(19, sleep.call_count)

    def test_the_sbom_lists_files_and_transitive_dependencies_with_licences(self):
        self.work.release()
        sbom = json.loads((self.work.root / "sbom" / "Demo.1.0.0.spdx.json").read_bytes())
        licences = {entry["name"]: entry["licenseConcluded"] for entry in sbom["packages"]}
        self.assertEqual({"Demo": engine.ENGINE_LICENCE, "Demo.Core": engine.ENGINE_LICENCE, "Native.Lib": "MIT", "Other.Lib": "Apache-2.0"}, licences)
        native = next(entry for entry in sbom["packages"] if entry["name"] == "Native.Lib")
        self.assertEqual("pkg:nuget/Native.Lib@2.0.0", native["externalRefs"][0]["referenceLocator"])
        self.assertEqual([{"algorithm": "SHA512", "checksumValue": "000102"}], native["checksums"])
        edges = {(edge["spdxElementId"], edge["relatedSpdxElement"]) for edge in sbom["relationships"] if edge["relationshipType"] == "DEPENDS_ON"}
        self.assertEqual({
            ("SPDXRef-Package-Demo-1.0.0", "SPDXRef-Package-Demo.Core-1.0.0"), ("SPDXRef-Package-Demo-1.0.0", "SPDXRef-Package-Native.Lib-2.0.0"),
            ("SPDXRef-Package-Native.Lib-2.0.0", "SPDXRef-Package-Other.Lib-3.0.0")}, edges)
        package = engine.read_package(self.work.packages / "Demo.1.0.0.nupkg")
        hashes = {file["fileName"][2:]: file["checksums"][1]["checksumValue"] for file in sbom["files"]}
        self.assertEqual({name: hashlib.sha256(data).hexdigest() for name, data in package.files.items() if name != engine.SBOM_PATH}, hashes)

    def test_the_sbom_can_be_written_again(self):
        self.work.release()
        self.work.sbom()
        self.assertEqual([], self.work.check()[0])
        with zipfile.ZipFile(self.work.packages / "Demo.1.0.0.nupkg") as archive:
            self.assertEqual(1, archive.namelist().count(engine.SBOM_PATH))

    def test_a_missing_sbom_fails(self):
        self.work.release()
        self.work.pack()
        self.assertError(self.work.check()[0], "Demo.1.0.0.nupkg", "no SBOM")

    def test_a_package_changed_after_its_sbom_fails(self):
        self.work.release()
        with zipfile.ZipFile(self.work.packages / "Demo.1.0.0.nupkg", "a") as archive:
            archive.writestr("_rels/.rels", "new")
        self.assertError(self.work.check()[0], "Demo.1.0.0.nupkg", "does not describe this package")

    def test_a_signed_package_is_not_changed(self):
        self.work.extra = {".signature.p7s": "s"}
        with self.assertRaisesRegex(engine.PackageError, "signed"):
            self.work.release()

    def test_a_restore_result_of_another_version_fails(self):
        self.work.release()
        path = self.work.root / "src" / "Demo" / "obj" / "project.assets.json"
        path.write_text(path.read_text(encoding="utf-8").replace("Native.Lib/2.0.0", "Native.Lib/2.1.0"), encoding="utf-8")
        (self.work.cache / "native.lib" / "2.0.0").rename(self.work.cache / "native.lib" / "2.1.0")
        path.write_text(path.read_text(encoding="utf-8").replace("native.lib/2.0.0", "native.lib/2.1.0"), encoding="utf-8")
        self.assertError(self.work.check()[0], "asks for Native.Lib 2.0.0", "Native.Lib/2.1.0")

    # natives.json

    def test_natives_json_lists_every_file_with_its_origin(self):
        self.work.release()
        entries = json.loads((self.work.root / "natives.json").read_text(encoding="utf-8"))["natives"]
        self.assertEqual(sorted(NATIVES), [entry["path"] for entry in entries])
        entry = next(entry for entry in entries if entry["rid"] == "linux-arm64")
        data = NATIVES[entry["path"]]
        self.assertEqual({
            "name": "libdemo.so", "rid": "linux-arm64", "path": "runtimes/linux-arm64/native/libdemo.so", "size": len(data),
            "sha256": hashlib.sha256(data).hexdigest(), "package": "Native.Lib", "version": "2.0.0", "source": "https://example.org/Native.Lib",
            "commit": COMMIT, "licence": "MIT", "broughtInBy": ["Demo"]}, entry)

    def test_an_unlisted_native_file_of_a_dependency_fails(self):
        self.work.release()
        (self.work.cache / "native.lib" / "2.0.0" / "runtimes/linux-x64/native/libnew.so").write_bytes(elf(62))
        self.assertError(self.work.check()[0], "libnew.so", "natives.json does not list")

    def test_an_unlisted_native_file_in_a_package_fails_whatever_its_name_is(self):
        self.work.extra = {"lib/net11.0/data.bin": elf(62)}
        self.work.pack()
        self.assertError(self.work.check()[0], "Demo", "data.bin", "natives.json does not list")

    def test_a_native_file_in_a_package_needs_a_known_origin(self):
        self.work.extra = {name.replace("demo", "own"): data for name, data in NATIVES.items()}
        self.assertError(self.work.release()[0], "own.dll", "origin or licence")
        origin = {"version": "1", "source": "https://example.org/own", "commit": COMMIT, "licence": "MIT"}
        self.work.policy["natives"] = {name: origin for name in ("own.dll", "libown.so", "libown.dylib")}
        self.assertEqual([], self.work.release()[0])

    def test_a_changed_and_a_removed_native_file_fail(self):
        self.work.release()
        folder = self.work.cache / "native.lib" / "2.0.0" / "runtimes"
        (folder / "linux-x64/native/libdemo.so").write_bytes(elf(62) + b"x")
        (folder / "win-arm64/native/demo.dll").unlink()
        errors = self.work.check()[0]
        self.assertError(errors, "linux-x64/native/libdemo.so", "differs from natives.json in sha256, size")
        self.assertError(errors, "win-arm64/native/demo.dll", "which no package brings")

    def test_a_listed_platform_without_its_file_in_the_packed_package_fails(self):
        origin = {"version": "1", "source": "https://example.org/own", "commit": COMMIT, "licence": "MIT"}
        own = {name.replace("demo", "own"): data for name, data in NATIVES.items()}
        self.work.policy["natives"] = {name: origin for name in ("own.dll", "libown.so", "libown.dylib")}
        self.work.extra = own
        self.assertEqual([], self.work.release()[0])
        for rid in engine.REQUIRED_RIDS + engine.OPTIONAL_RIDS:
            with self.subTest(rid):
                self.work.extra = {name: data for name, data in own.items() if f"/{rid}/" not in name}
                self.assertEqual(len(own) - 1, len(self.work.extra))
                self.work.pack()
                self.work.sbom()
                self.assertError(self.work.check()[0], f"natives.json lists Demo 1: runtimes/{rid}/native/", "which no package brings")

    def test_the_platform_lists_in_natives_json_are_the_checked_ones(self):
        self.work.release()
        path = self.work.root / "natives.json"
        path.write_text(path.read_text(encoding="utf-8").replace('"optionalRids": [', '"optionalRids": ["linux-riscv64", '), encoding="utf-8")
        self.work.pack()
        self.work.sbom()
        self.assertError(self.work.check()[0], "optionalRids", "linux-riscv64", "make-natives.py")

    def test_every_required_platform_is_needed(self):
        for rid in engine.REQUIRED_RIDS:
            with self.subTest(rid):
                file = next((self.work.cache / "native.lib" / "2.0.0" / "runtimes" / rid / "native").iterdir())
                data = file.read_bytes()
                file.unlink()
                self.assertEqual([f"Native.Lib 2.0.0: the native library demo is missing for {rid}"], self.work.release()[0])
                file.write_bytes(data)

    def accept(self, **changes):
        self.work.policy["acceptedNativeGaps"] = [{
            "package": "Native.Lib", "version": "2.0.0", "libraries": ["demo"], "platforms": ["linux-arm64"], "reason": "Not used.", **changes}]

    def test_an_accepted_gap_is_a_note_with_its_reason_and_hides_no_other_gap(self):
        runtimes = self.work.cache / "native.lib" / "2.0.0" / "runtimes"
        (runtimes / "linux-arm64/native/libdemo.so").unlink()
        self.accept()
        self.assertEqual(
            ([], ["Native.Lib 2.0.0: the native library demo is missing for linux-arm64 (accepted: Not used.)"]), self.work.release())
        (runtimes / "linux-x64/native/libdemo.so").unlink()
        self.assertEqual(["Native.Lib 2.0.0: the native library demo is missing for linux-x64"], self.work.release()[0])

    def test_an_accepted_gap_holds_for_one_library_and_version_only(self):
        (self.work.cache / "native.lib" / "2.0.0" / "runtimes/linux-arm64/native/libdemo.so").unlink()
        for change in ({"version": "1.9.0"}, {"libraries": ["other"]}, {"package": "Other.Lib"}):
            with self.subTest(change):
                self.accept(**change)
                errors = self.work.release()[0]
                self.assertEqual(2, len(errors), errors)
                self.assertError(errors, "demo is missing for linux-arm64")
                self.assertError(errors, "accepted gap", "remove it")

    def test_an_accepted_gap_needs_a_reason(self):
        (self.work.cache / "native.lib" / "2.0.0" / "runtimes/linux-arm64/native/libdemo.so").unlink()
        self.accept(reason=" ")
        self.assertError(self.work.release()[0], "Native.Lib 2.0.0", "no reason")

    def test_an_accepted_gap_that_is_closed_has_to_be_removed(self):
        self.accept()
        self.assertEqual(
            ["Native.Lib 2.0.0: the accepted gap of demo for linux-arm64 is none (any more); remove it from scripts/third-party-licences.json"],
            self.work.release()[0])

    def test_a_missing_optional_platform_is_only_a_note(self):
        for rid in engine.OPTIONAL_RIDS:
            next((self.work.cache / "native.lib" / "2.0.0" / "runtimes" / rid / "native").iterdir()).unlink()
        errors, notes = self.work.release()
        self.assertEqual([], errors)
        self.assertEqual([f"Native.Lib 2.0.0: the native library demo is missing for {rid} (optional)" for rid in engine.OPTIONAL_RIDS], notes)

    def test_a_universal_macos_file_covers_arm64(self):
        runtimes = self.work.cache / "native.lib" / "2.0.0" / "runtimes"
        (runtimes / "osx-arm64").rename(runtimes / "osx")
        universal = b"\xca\xfe\xba\xbe" + struct.pack(">I", 2) + b"".join(struct.pack(">5I", cpu, 0, 0, 0, 0) for cpu in (0x01000007, 0x0100000C))
        (runtimes / "osx/native/libdemo.dylib").write_bytes(universal)
        self.assertEqual([], self.work.release()[0])

    def test_a_file_for_another_processor_fails(self):
        (self.work.cache / "native.lib" / "2.0.0" / "runtimes/linux-arm64/native/libdemo.so").write_bytes(elf(62))
        self.assertError(self.work.release()[0], "linux-arm64/native/libdemo.so", "is built for x64")

    def test_a_package_with_an_old_natives_json_fails(self):
        self.work.release()
        (self.work.root / "natives.json").write_text('{"natives": []}', encoding="utf-8")
        self.assertError(self.work.check()[0], "Demo.1.0.0.nupkg", "pack again")

    def test_native_code_is_recognised_by_its_content(self):
        for data, expected in (
                (pe(0x8664, True), None), (pe(0xAA64, False), {"arm64"}), (elf(183), {"arm64"}), (elf(8), set()), (mach(0x01000007), {"x64"}),
                (b"\xca\xfe\xba\xbe\x00\x00\x00\x3d" + bytes(90), None), (b"!<arch>\nx", set()), (b"\0asm\1\0\0\0", set()), (b"MZ", None),
                (b"text", None), (b"", None)):
            with self.subTest(data[:12]):
                self.assertEqual(expected, engine.native_architectures(data))

    # Licences and notices

    def test_a_dependency_without_notice_fails(self):
        self.work.notices.pop()
        self.assertError(self.work.release()[0], "Other.Lib 3.0.0 is missing in THIRD-PARTY-NOTICES.md")

    def test_a_notice_with_another_version_or_licence_or_without_a_dependency_fails(self):
        self.work.notices = ["| Native.Lib | 1.9.0 | MIT | x | Demo |", "| Other.Lib | 3.0.0 | MIT | x | Demo |", "| Old.Lib | 1 | MIT | x | Demo |"]
        errors = self.work.release()[0]
        self.assertError(errors, "Native.Lib 2.0.0", "has version 1.9.0")
        self.assertError(errors, "Other.Lib 3.0.0", "the licence is Apache-2.0", "says MIT")
        self.assertError(errors, "lists Old.Lib, which no package depends on")

    def test_an_incompatible_licence_fails(self):
        self.work.third_party("Other.Lib", "3.0.0", '<license type="expression">GPL-3.0-only</license>', {})
        self.work.notices[1] = "| Other.Lib | 3.0.0 | GPL-3.0-only | x | Demo |"
        self.assertEqual(["Other.Lib 3.0.0: the licence GPL-3.0-only is not on the list of compatible licences"], self.work.release()[0])

    def test_an_unknown_licence_is_listed_for_a_person_until_it_is_reviewed(self):
        self.work.third_party("Other.Lib", "3.0.0", '<license type="file">L.txt</license>', {"L.txt": b"do what you want"})
        self.assertError(self.work.release()[0], "Other.Lib 3.0.0: unknown licence", "L.txt")
        digest = hashlib.sha256(b"do what you want").hexdigest()
        self.work.policy["reviewed"] = {"Other.Lib": {"licence": "Apache-2.0", "licenceFileSha256": digest}}
        self.assertEqual([], self.work.release()[0])
        self.work.third_party("Other.Lib", "3.0.0", '<license type="file">L.txt</license>', {"L.txt": b"changed"})
        self.assertError(self.work.release()[0], "Other.Lib 3.0.0: unknown licence")

    def test_a_licence_address_is_reviewed_for_one_version(self):
        self.work.third_party("Other.Lib", "3.0.0", "<licenseUrl>https://example.org/licence</licenseUrl>", {})
        self.work.policy["reviewed"] = {"Other.Lib": {"licence": "Apache-2.0", "version": "2.9.0"}}
        self.assertError(self.work.release()[0], "Other.Lib 3.0.0: unknown licence", "https://example.org/licence")
        self.work.policy["reviewed"]["Other.Lib"]["version"] = "3.0.0"
        self.assertEqual([], self.work.release()[0])

    def test_licence_expressions(self):
        allowed = {"MIT", "Apache-2.0"}
        for expression, expected in (
                ("MIT", True), ("GPL-2.0-only OR MIT", True), ("GPL-2.0-only AND MIT", False), ("(MIT OR X) AND Apache-2.0", True),
                ("MIT OR X AND X", True), ("Apache-2.0 WITH LLVM-exception", False), ("(MIT", False), ("", False), ("MIT MIT", False)):
            with self.subTest(expression):
                self.assertEqual(expected, engine.expression_allowed(expression, allowed))

    # Content

    # Icons

    def test_a_project_without_an_icon_file_of_its_own_fails_the_check_but_packs_with_the_generic_icon(self):
        (self.work.root / "docs" / "brand" / "icons" / "Demo.png").unlink()
        self.work.project("Demo", {"Demo.Core": "1.0.0", "Native.Lib": "2.0.0"})
        errors = self.work.check()[0]
        self.assertError(errors, "Demo: docs/brand/icons/Demo.png is missing")
        # The packed package itself is consistent: it has the generic icon, as the packing rule does for a project without a file.
        self.assertFalse([error for error in errors if "icon" in error and "is missing" not in error], errors)

    def test_a_package_with_another_icon_than_its_file_fails(self):
        (self.work.root / "docs" / "brand" / "icons" / "Demo.png").write_bytes(png(512, b"new"))
        self.assertError(self.work.check()[0], "Demo.1.0.0.nupkg", "icon Demo.png is not the file docs/brand/icons/Demo.png")
        self.assertEqual(([], []), self.work.release())

    def test_the_generic_icon_is_not_the_icon_of_a_package_that_has_its_own(self):
        icon = self.work.root / "docs" / "brand" / "icon-512.png"
        self.work.extra = {}
        with zipfile.ZipFile(self.work.packages / "Demo.1.0.0.nupkg") as archive:
            files = {name: archive.read(name) for name in archive.namelist()}
        files["Demo.nuspec"] = files["Demo.nuspec"].replace(b"<icon>Demo.png</icon>", b"<icon>icon-512.png</icon>")
        files["icon-512.png"] = icon.read_bytes()
        del files["Demo.png"]
        with zipfile.ZipFile(self.work.packages / "Demo.1.0.0.nupkg", "w") as archive:
            for name, data in files.items():
                archive.writestr(name, data)
        self.assertError(self.work.check()[0], "Demo.1.0.0.nupkg", "names the icon icon-512.png, expected Demo.png")

    def test_an_icon_that_is_not_in_the_package_fails(self):
        with zipfile.ZipFile(self.work.packages / "Demo.1.0.0.nupkg") as archive:
            files = {name: archive.read(name) for name in archive.namelist() if name != "Demo.png"}
        with zipfile.ZipFile(self.work.packages / "Demo.1.0.0.nupkg", "w") as archive:
            for name, data in files.items():
                archive.writestr(name, data)
        self.assertError(self.work.check()[0], "Demo.1.0.0.nupkg", "icon Demo.png named in the nuspec is not in the package")

    def test_a_small_a_large_and_a_wrong_icon_fail(self):
        icon = self.work.root / "docs" / "brand" / "icons" / "Demo.png"
        for data, message in ((png(64), "64 x 64 pixels"), (png(512, bytes(2 * 1024 * 1024)), "larger than 1 MB"), (b"GIF89a" + bytes(40), "not a PNG")):
            icon.write_bytes(data)
            self.work.pack()
            self.assertError(self.work.check()[0], "Demo.1.0.0.nupkg", message)

    def test_missing_and_unexpected_files_fail(self):
        self.work.extra = {"lib/net11.0/Copied.dll": pe(0x14C, True)}
        errors = self.work.release()[0]
        self.assertEqual(["Demo.1.0.0.nupkg: unexpected file lib/net11.0/Copied.dll"], errors)
        (self.work.packages / "Demo.1.0.0.snupkg").unlink()
        (self.work.packages / "Demo.Core.1.0.0.nupkg").unlink()
        errors = self.work.check()[0]
        self.assertError(errors, "no symbol package")
        self.assertError(errors, "differ from the projects")

    # Metadata, README and icon

    def release_with(self, **settings):
        for name, value in settings.items():
            setattr(self.work, name, value)
        return self.work.release()[0]

    def test_a_missing_field_icon_or_tag_fails(self):
        self.assertError(self.release_with(fields={"title": None}), "no title")
        self.assertError(self.release_with(fields={"description": None}), "no description")
        self.assertError(self.release_with(fields={"tags": None}), "no tags")
        self.assertError(self.release_with(fields={"tags": "a;b"}), "tags need contextindex")
        self.assertError(self.release_with(fields={"icon": None}), "no icon")
        self.assertError(self.release_with(fields={"icon": "i.png"}), "names the icon i.png, expected Demo.png")

    def test_a_weak_description_or_title_fails(self):
        self.assertError(self.release_with(fields={"description": "A package."}), "one real sentence")
        self.assertError(self.release_with(fields={"description": "TODO write a description for this package."}), "one real sentence")
        self.assertError(self.release_with(fields={"title": "Demo"}), "title must be a readable name")

    def test_the_icon_must_be_a_png_in_the_package_and_in_the_repository(self):
        self.assertError(self.release_with(icon=b"not a picture"), "not a PNG")
        (self.work.root / "docs" / "brand" / "icon-512.png").unlink()
        self.assertError(self.work.check()[0], "docs/brand/icon-512.png is missing")

    def test_a_readme_without_install_line_example_link_or_licence_fails(self):
        for part, message in (("dotnet add package", "install line"), ("```csharp", "C# example"), ("docs/PACKAGES.md", "PACKAGES.md"),
                              ("LICENSE.md", "licence")):
            with self.subTest(part):
                self.work.release()
                path = self.work.packages / "Demo.1.0.0.nupkg"
                broken = readme("Demo").replace(part, "x")
                self.work.project("Demo", {"Demo.Core": "1.0.0", "Native.Lib": "2.0.0"})
                self.assertIn(message, " ".join(check_packages.readme_problems(self._with_readme(path, broken))))

    def _with_readme(self, path, text):
        package = engine.read_package(path)
        package.files["README.md"] = text.encode("utf-8")
        return package

    def test_a_readme_with_a_placeholder_or_a_wrong_start_fails(self):
        self.assertError(self.release_with(readme_extra="\nTODO: write this.\n"), "placeholder")
        self.assertError(self.release_with(readme_extra="\nLorem ipsum dolor.\n"), "placeholder")
        package = self._with_readme(self.work.packages / "Demo.1.0.0.nupkg", "# Other\n\nText.\n")
        self.assertError(check_packages.readme_problems(package), "must start with the heading # Demo")


class MetaPackageTests(unittest.TestCase):
    """A meta-package (ContextIndex.Engine.Starter) has no code, only dependencies."""

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        patch = mock.patch.object(engine, "META_PACKAGES", ("Demo.Starter",))
        patch.start()
        self.addCleanup(patch.stop)
        self.work = Workspace(pathlib.Path(folder.name), meta=True)

    def assertError(self, errors, *parts):
        self.assertTrue(any(all(part in error for part in parts) for error in errors), f"{parts} not in {errors}")

    def test_a_meta_package_with_the_marker_and_its_dependencies_has_no_errors(self):
        self.assertEqual(([], []), self.work.release())
        package = engine.read_package(self.work.packages / "Demo.Starter.1.0.0.nupkg")
        self.assertEqual(b"", package.files["lib/net11.0/_._"])
        self.assertFalse((self.work.packages / "Demo.Starter.1.0.0.snupkg").exists())

    def test_the_sbom_of_a_meta_package_lists_what_its_dependencies_bring(self):
        self.work.release()
        sbom = json.loads((self.work.root / "sbom" / "Demo.Starter.1.0.0.spdx.json").read_bytes())
        self.assertEqual({"Demo.Starter", "Demo", "Demo.Core", "Native.Lib", "Other.Lib"}, {entry["name"] for entry in sbom["packages"]})

    def test_code_a_native_file_or_a_missing_marker_in_a_meta_package_fails(self):
        self.work.extra = {"lib/net11.0/Demo.Starter.dll": pe(0x14C, True)}
        self.assertError(self.work.release()[0], "a meta-package has no code", "Demo.Starter.dll")
        self.work.extra = {"runtimes/linux-x64/native/libx.so": elf(62)}
        self.assertError(self.work.release()[0], "a meta-package has no code", "libx.so")
        self.work.extra = {"lib/net11.0/_._": "not empty"}
        self.assertError(self.work.release()[0], "must be an empty file")
        self.work.extra = {}
        self.work.release()
        path = self.work.packages / "Demo.Starter.1.0.0.nupkg"
        package = engine.read_package(path)
        del package.files["lib/net11.0/_._"]
        self.assertError(check_packages.content_problems(package), "needs the empty marker")

    def test_a_symbol_package_of_a_meta_package_fails(self):
        self.work.release()
        (self.work.packages / "Demo.Starter.1.0.0.snupkg").write_bytes(b"")
        self.assertError(self.work.check()[0], "a meta-package has no symbol package")

    def test_the_dependencies_must_be_the_project_references_in_a_range_from_this_version(self):
        self.work.references = ("Demo",)
        self.assertError(self.work.release()[0], "depends on ['Demo', 'Demo.Core']", "references ['Demo']")
        self.work.references = ("Demo", "Demo.Core")
        self.work.release()
        package = engine.read_package(self.work.packages / "Demo.Starter.1.0.0.nupkg")
        package.files["Demo.Starter.nuspec"] = package.files["Demo.Starter.nuspec"].replace(b'id="Demo" version="[1.0.0, )"', b'id="Demo" version="[0.9.0, )"')
        package = engine.Package(package.path, package.id, package.version, engine.nuspec_fields(package.files["Demo.Starter.nuspec"]), package.files)
        self.assertError(check_packages.meta_problems(package, self.work.root), "Demo [0.9.0, )", "not a range from 1.0.0")

    def test_the_readme_names_every_dependency(self):
        self.work.release()
        package = engine.read_package(self.work.packages / "Demo.Starter.1.0.0.nupkg")
        package.files["README.md"] = b"# Demo.Starter\n\n`Demo` only.\n"
        self.assertError(check_packages.meta_problems(package, self.work.root), "does not name Demo.Core")

    def test_the_example_of_a_readme_is_found_with_the_line_breaks_of_windows_too(self):
        self.work.release()
        package = engine.read_package(self.work.packages / "Demo.Starter.1.0.0.nupkg")
        text = "# Demo.Starter\n\n```csharp\nusing Demo;\nRun();\n```\n"
        for packed in (text, text.replace("\n", "\r\n")):
            package.files["README.md"] = packed.encode("utf-8")
            self.assertEqual("using Demo;\nRun();\n", test_install.readme_example(package))

    def test_an_assembly_is_still_needed_in_every_other_package(self):
        self.work.release()
        package = engine.read_package(self.work.packages / "Demo.1.0.0.nupkg")
        for name in ("lib/net11.0/Demo.dll", "lib/net11.0/Demo.xml"):
            del package.files[name]
        self.assertError(check_packages.content_problems(package), "needs the assembly and its XML documentation")

    def test_the_icon_of_a_package_is_its_own_file_when_there_is_one(self):
        self.work.release()
        own = self.work.root / "docs" / "brand" / "icons" / "Demo.Starter.png"
        own.write_bytes(png(512, b"own"))
        self.assertError(self.work.check()[0], "Demo.Starter.1.0.0.nupkg", "docs/brand/icons/Demo.Starter.png", "pack again")
        self.work.icon = png(512, b"own")
        self.assertError(self.work.release()[0], "Demo.1.0.0.nupkg", "docs/brand/icons/Demo.png")
        self.work.icon = None
        self.assertEqual([], self.work.release()[0])


class SdkPackageTests(unittest.TestCase):
    """An MSBuild SDK package (ContextIndex.Engine.Natives.Sdk): SDK files and the props file of the repository, no code, no dependency."""

    PROPS = b"<Project>the choice</Project>"

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = pathlib.Path(folder.name)
        (self.root / "build").mkdir()
        (self.root / "build" / "ContextIndex.Engine.Natives.props").write_bytes(self.PROPS)
        patch = mock.patch.object(engine, "SDK_PACKAGES", ("Demo.Sdk",))
        patch.start()
        self.addCleanup(patch.stop)

    def package(self, files=None, types='<packageTypes><packageType name="MSBuildSdk" /></packageTypes>', dependencies=""):
        names = {"Sdk/Sdk.props": b"<Project />", "Sdk/Sdk.targets": b"<Project />", "Sdk/ContextIndex.Engine.Natives.props": self.PROPS}
        names.update(files or {})
        nuspec = f'<package xmlns="urn:x"><metadata><id>Demo.Sdk</id><version>1.0.0</version>{types}{dependencies}</metadata></package>'
        return engine.Package(pathlib.Path("Demo.Sdk.1.0.0.nupkg"), "Demo.Sdk", "1.0.0", engine.nuspec_fields(nuspec), names)

    def problems(self, package):
        package.files = {name: data for name, data in package.files.items() if data is not None}
        names = set(package.files)
        code = {name for name in names if name.startswith("lib/") or name.endswith(".so")}
        return check_packages.sdk_problems(package, self.root, names, code)

    def assertError(self, errors, *parts):
        self.assertTrue(any(all(part in error for part in parts) for error in errors), f"{parts} not in {errors}")

    def test_a_package_with_the_sdk_files_and_the_props_file_of_the_repository_has_no_errors(self):
        self.assertEqual([], self.problems(self.package()))

    def test_a_missing_sdk_file_fails(self):
        self.assertError(self.problems(self.package({"Sdk/Sdk.targets": None})), "the SDK file Sdk/Sdk.targets is missing")

    def test_code_in_an_sdk_package_fails(self):
        self.assertError(self.problems(self.package({"lib/net11.0/Demo.Sdk.dll": b"MZ"})), "has no code", "Demo.Sdk.dll")
        self.assertError(self.problems(self.package({"lib/net11.0/_._": b""})), "no lib or ref folder")

    def test_the_package_type_must_be_msbuild_sdk(self):
        self.assertError(self.problems(self.package(types="")), "package type must be MSBuildSdk")
        self.assertError(self.problems(self.package(types='<packageTypes><packageType name="Dependency" /></packageTypes>')), "MSBuildSdk")

    def test_a_dependency_fails(self):
        group = '<dependencies><group targetFramework="net11.0"><dependency id="X" version="1.0.0" /></group></dependencies>'
        self.assertError(self.problems(self.package(dependencies=group)), "has no dependency")

    def test_a_props_file_that_is_not_the_one_of_the_repository_fails(self):
        self.assertError(self.problems(self.package({"Sdk/ContextIndex.Engine.Natives.props": b"<Project>old</Project>"})), "pack again")

    def test_the_readme_shows_the_sdk_element_and_no_install_line(self):
        package = self.package()
        good = '# Demo.Sdk\n\nWhat it is.\n\n```xml\n<Sdk Name="Demo.Sdk" Version="1.0.0" />\n```\n\nSee [LICENSE.md](x) licence. [docs/PACKAGES.md](y)\n'
        package.files["README.md"] = good.encode("utf-8")
        self.assertEqual([], check_packages.readme_problems(package))
        package.files["README.md"] = good.replace('<Sdk Name="Demo.Sdk"', "<Sdk Name=\"Other\"").encode("utf-8")
        self.assertError(check_packages.readme_problems(package), "has no Sdk element")
        package.files["README.md"] = good.replace("```xml", "```text").encode("utf-8")
        self.assertError(check_packages.readme_problems(package), "no project file example")


if __name__ == "__main__":
    unittest.main()
