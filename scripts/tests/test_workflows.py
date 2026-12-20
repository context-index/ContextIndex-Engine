# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Tests of check-workflows.py with small made-up workflows.
Run: python3 -m unittest discover -s scripts/tests"""
import pathlib
import shutil
import subprocess
import sys
import tempfile
import unittest

SCRIPTS = pathlib.Path(__file__).resolve().parent.parent
SHA = "0123456789abcdef0123456789abcdef01234567"
GOOD = f"""name: Demo
on:
  pull_request:
permissions:
  contents: read
jobs:
  build:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@{SHA} # v7.0.1
        with:
          persist-credentials: false
      - run: echo "$TITLE"
        env:
          TITLE: ${{{{ github.event.pull_request.title }}}}
      - if: github.event.pull_request.draft
        run: |
          echo "${{{{ matrix.os }}}}"
          echo two
"""


class WorkflowTests(unittest.TestCase):
    def check(self, text, name="demo.yml"):
        """The output of the check for one workflow, empty when it is accepted."""
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            (root / "scripts").mkdir()
            shutil.copy(SCRIPTS / "check-workflows.py", root / "scripts")
            (root / ".github" / "workflows").mkdir(parents=True)
            (root / ".github" / "workflows" / name).write_text(text, encoding="utf-8")
            done = subprocess.run(
                [sys.executable, str(root / "scripts" / "check-workflows.py")], capture_output=True, text=True, check=False)
            self.assertIn(done.returncode, (0, 1), done.stderr)
            self.assertEqual("", done.stderr)
            return "" if done.returncode == 0 else done.stdout

    def refuse(self, expected, old, new):
        self.assertEqual(1, GOOD.count(old), old)
        self.assertIn(expected, self.check(GOOD.replace(old, new)))

    def test_a_good_workflow_is_accepted(self):
        self.assertEqual("", self.check(GOOD))

    def test_write_permissions_are_found_in_every_notation(self):
        for new in ("permissions: {contents: write}\n", "permissions: { actions: read, contents: 'write' }\n",
                    "permissions:\n  contents: \"write\"\n", "permissions:\n  'contents': write\n", "permissions: write-all\n"):
            with self.subTest(new):
                self.refuse("write permissions", "permissions:\n  contents: read\n", new)

    def test_unpinned_actions_are_found_in_every_notation(self):
        step = f"      - uses: actions/checkout@{SHA} # v7.0.1\n        with:\n          persist-credentials: false\n"
        for new in ("      - uses: actions/setup-node@v4\n", "      - {uses: actions/setup-node@v4}\n",
                    "      - { name: x, uses: 'actions/setup-node@v4' }\n", "      - 'uses': actions/setup-node@v4\n",
                    "      - \"uses\" : actions/setup-node@v4\n", "      - uses:\n          actions/setup-node@v4\n"):
            with self.subTest(new):
                self.refuse("pinned", step, new)

    def test_text_of_other_people_never_becomes_a_part_of_a_script(self):
        for value in ("github.event.pull_request.title", "github.head_ref", "github.event.issue.body", "github.ref_name",
                      "format('{0}', github.event.comment.body)", "inputs.name", "toJSON(github)", "github['head_ref']",
                      "github.event.pull_request.head.ref"):
            with self.subTest(value):
                self.refuse("script", 'echo "$TITLE"', 'echo "${{ ' + value + ' }}"')
                self.refuse("script", "echo two", "echo ${{" + value + "}}")

    def test_the_token_never_stays_in_the_checked_out_repository(self):
        self.refuse("persist-credentials", "          persist-credentials: false\n", "          fetch-depth: 1\n")
        self.refuse("persist-credentials", "          persist-credentials: false\n", "          persist-credentials: true\n")
        self.refuse("persist-credentials", "        with:\n          persist-credentials: false\n", "")

    def test_publishing_stays_switched_off_until_the_owner_switches_it_on(self):
        name = "publish-nuget.yml"
        good = (SCRIPTS.parent / ".github" / "workflows" / name).read_text(encoding="utf-8")
        self.assertEqual("", self.check(good, name))
        self.assertIn("write permissions", self.check(good, "other.yml"))
        flag = "vars.NUGET_PUBLISH_ENABLED == 'true'"
        for expected, old, new in (
                ("only from version tags", '    tags: ["v*"]\n', '    tags: ["v*"]\n    branches: [main]\n'),
                ("only from version tags", '    tags: ["v*"]\n', '    tags: ["**"]\n'),
                ("only from version tags", "  workflow_dispatch:\n", "  workflow_dispatch:\n  schedule:\n    - cron: '0 0 * * *'\n"),
                ("only from version tags", "  workflow_dispatch:\n", "  workflow_dispatch:\n    inputs:\n      version:\n"),
                ("without the environment", "    environment: nuget\n", ""),
                ("without the environment", "    environment: nuget\n", "    environment: nuget.org\n"),
                ("without the environment", f"{flag} && ", ""),
                ("without the environment", "startsWith(github.ref, 'refs/tags/v') && ", ""),
                ("without the environment", " && !github.event.repository.private", ""),
                ("do nothing for a tag", f"    if: {flag} || github.event_name == 'workflow_dispatch'\n", ""),
                ("must not push", "dotnet restore ContextIndex.Engine.slnx", "dotnet nuget push x.nupkg"),
                ("stored secrets", "${{ vars.NUGET_USER }}\n        run", "${{ secrets.NUGET_USER }}\n        run")):
            with self.subTest(old=old, new=new):
                self.assertEqual(1, good.count(old), old)
                self.assertIn(expected, self.check(good.replace(old, new), name))


if __name__ == "__main__":
    unittest.main()
