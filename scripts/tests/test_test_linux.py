# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Tests of the project discovery of test-linux.sh (--list) in a small made-up repository. Needs bash and git; no Docker.
Run: python3 -m unittest discover -s scripts/tests"""
import pathlib
import shutil
import subprocess
import tempfile
import unittest

SCRIPTS = pathlib.Path(__file__).resolve().parent.parent
PROJECTS = {
    "Demo.Tests": "<IsTestProject>true</IsTestProject>",
    "Demo.Upper.Tests": "<IsTestProject> True </IsTestProject>",
    "Demo.BareApp": "<OutputType>Exe</OutputType>",
    "Demo.NotTests": "<IsTestProject>false</IsTestProject>",
}


@unittest.skipUnless(shutil.which("bash") and shutil.which("git"), "needs bash and git")
class TestLinuxListTests(unittest.TestCase):
    def test_only_test_projects_are_tested(self):
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            subprocess.run(["git", "init", "-q", str(root)], check=True)
            (root / "scripts").mkdir()
            shutil.copy(SCRIPTS / "test-linux.sh", root / "scripts" / "test-linux.sh")
            for name, property in PROJECTS.items():
                (root / "tests" / name).mkdir(parents=True)
                (root / "tests" / name / f"{name}.csproj").write_text(
                    f'<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup>\n    {property}\n  </PropertyGroup>\n</Project>\n',
                    encoding="utf-8")
            result = subprocess.run(["bash", "scripts/test-linux.sh", "--list"], cwd=root, capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(sorted(result.stdout.split("\n")[:-1]),
                             ["skip Demo.BareApp", "skip Demo.NotTests", "test Demo.Tests", "test Demo.Upper.Tests"])


if __name__ == "__main__":
    unittest.main()
