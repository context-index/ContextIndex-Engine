# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Tests of check-public-api.py with small made-up repositories.
Run: python3 -m unittest discover -s scripts/tests"""
import contextlib
import importlib
import io
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
public_api = importlib.import_module("check-public-api")

EDITORCONFIG = "".join(f"dotnet_diagnostic.{rule}.severity = error\n" for rule in public_api.RULES)
PROPS = "<Project><PropertyGroup><VersionPrefix>0.2.0</VersionPrefix></PropertyGroup></Project>"
PREVIEW = "<Project><PropertyGroup><VersionPrefix>0.1.0</VersionPrefix><VersionSuffix>preview.1</VersionSuffix></PropertyGroup></Project>"


def make_repository(root, shipped=("A.One",), unshipped=("A.Two",), editorconfig=EDITORCONFIG, props=PROPS):
    """One project `Demo` under src with its two API files."""
    folder = root / "src" / "Demo"
    folder.mkdir(parents=True)
    (folder / "Demo.csproj").write_text("<Project />", encoding="utf-8")
    header = "#nullable enable\n"
    (folder / "PublicAPI.Shipped.txt").write_text(header + "".join(f"{line}\n" for line in shipped), encoding="utf-8")
    (folder / "PublicAPI.Unshipped.txt").write_text(header + "".join(f"{line}\n" for line in unshipped), encoding="utf-8")
    (root / ".editorconfig").write_text(editorconfig, encoding="utf-8")
    (root / "src" / "Directory.Build.props").write_text(props, encoding="utf-8")
    return root


class PublicApiTests(unittest.TestCase):
    def setUp(self):
        self._folder = tempfile.TemporaryDirectory()
        self.addCleanup(self._folder.cleanup)
        self.root = pathlib.Path(self._folder.name)

    def folder(self):
        return self.root / "src" / "Demo"

    def test_consistent_files_are_fine(self):
        make_repository(self.root)
        self.assertEqual([], public_api.check(self.root))

    def test_a_missing_file_is_a_problem(self):
        make_repository(self.root)
        (self.folder() / "PublicAPI.Shipped.txt").unlink()
        self.assertTrue(any("PublicAPI.Shipped.txt is missing" in problem for problem in public_api.check(self.root)))

    def test_a_file_without_the_nullable_header_is_a_problem(self):
        make_repository(self.root)
        (self.folder() / "PublicAPI.Unshipped.txt").write_text("A.Two\n", encoding="utf-8")
        self.assertTrue(any("must start with '#nullable enable'" in problem for problem in public_api.check(self.root)))

    def test_duplicates_and_overlap_are_problems(self):
        make_repository(self.root, shipped=("A.One", "A.One"), unshipped=("A.One",))
        problems = "\n".join(public_api.check(self.root))
        self.assertIn("lists twice: A.One", problems)
        self.assertIn("in both files", problems)

    def test_a_removal_needs_a_shipped_entry(self):
        make_repository(self.root, unshipped=("*REMOVED*A.Gone",))
        self.assertTrue(any("removes an entry that is not in PublicAPI.Shipped.txt" in problem for problem in public_api.check(self.root)))
        make_repository(self.root / "second", shipped=("A.Gone",), unshipped=("*REMOVED*A.Gone",))
        self.assertEqual([], public_api.check(self.root / "second"))

    def test_the_rules_must_stay_errors(self):
        make_repository(self.root, editorconfig=EDITORCONFIG.replace("RS0016.severity = error", "RS0016.severity = suggestion"))
        problems = "\n".join(public_api.check(self.root))
        self.assertIn("must set dotnet_diagnostic.RS0016.severity = error", problems)
        self.assertIn("lowers the severity", problems)

    def test_nothing_may_switch_a_rule_off(self):
        make_repository(self.root)
        (self.folder() / "Demo.csproj").write_text("<Project><PropertyGroup><NoWarn>$(NoWarn);RS0017</NoWarn></PropertyGroup></Project>", encoding="utf-8")
        (self.folder() / "Code.cs").write_text("#pragma warning disable RS0036\nclass C {}\n", encoding="utf-8")
        problems = "\n".join(public_api.check(self.root))
        self.assertIn("Demo.csproj switches off", problems)
        self.assertIn("Code.cs disables with #pragma", problems)

    def test_other_rules_may_be_tuned(self):
        make_repository(self.root, editorconfig=EDITORCONFIG + "dotnet_diagnostic.CA2007.severity = none\n")
        (self.folder() / "Demo.csproj").write_text("<Project><PropertyGroup><NoWarn>$(NoWarn);CS1591</NoWarn></PropertyGroup></Project>", encoding="utf-8")
        self.assertEqual([], public_api.check(self.root))

    def test_a_release_needs_frozen_files(self):
        make_repository(self.root)
        problems = public_api.check(self.root, release=True, tags=[])
        self.assertTrue(any("still in PublicAPI.Unshipped.txt" in problem for problem in problems))

    def test_a_release_after_an_earlier_one_needs_a_baseline(self):
        make_repository(self.root, unshipped=())
        problems = public_api.check(self.root, release=True, tags=["v0.1.0"])
        self.assertTrue(any("PackageValidationBaselineVersion is not set" in problem for problem in problems))
        props = "<Project><PropertyGroup><VersionPrefix>0.2.0</VersionPrefix><PackageValidationBaselineVersion>0.1.0</PackageValidationBaselineVersion></PropertyGroup></Project>"
        make_repository(self.root / "second", unshipped=(), props=props)
        self.assertEqual([], public_api.check(self.root / "second", release=True, tags=["v0.1.0", "v0.2.0"]))

    def test_a_preview_has_no_extra_checks_and_is_no_baseline(self):
        make_repository(self.root, props=PREVIEW)
        self.assertEqual([], public_api.check(self.root, release=True, tags=["v0.0.9-preview.2"]))
        make_repository(self.root / "second", unshipped=())
        self.assertEqual([], public_api.check(self.root / "second", release=True, tags=["v0.1.0-preview.1"]))

    def test_the_first_release_needs_no_baseline(self):
        make_repository(self.root, shipped=(), unshipped=())
        self.assertEqual([], public_api.check(self.root, release=True, tags=["v0.2.0"]))

    def test_freeze_moves_entries_and_removals(self):
        make_repository(self.root, shipped=("A.Gone", "B.Two"), unshipped=("*REMOVED*A.Gone", "A.New", "B.Two"))
        self.assertEqual(3, public_api.freeze(self.folder()))
        self.assertEqual("#nullable enable\nA.New\nB.Two\n", (self.folder() / "PublicAPI.Shipped.txt").read_text(encoding="utf-8"))
        self.assertEqual("#nullable enable\n", (self.folder() / "PublicAPI.Unshipped.txt").read_text(encoding="utf-8"))
        self.assertEqual([], public_api.check(self.root, release=True, tags=[]))

    def test_freeze_refuses_a_removal_without_a_shipped_entry(self):
        make_repository(self.root, shipped=(), unshipped=("*REMOVED*A.Gone",))
        with self.assertRaises(ValueError):
            public_api.freeze(self.folder())

    def test_main_reports_problems_with_a_non_zero_exit_code(self):
        make_repository(self.root, unshipped=("A.One",))
        errors = io.StringIO()
        with contextlib.redirect_stderr(errors):
            self.assertEqual(1, public_api.main([], repository=self.root))
        self.assertIn("in both files", errors.getvalue())
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(2, public_api.main(["--unknown"], repository=self.root))


if __name__ == "__main__":
    unittest.main()
