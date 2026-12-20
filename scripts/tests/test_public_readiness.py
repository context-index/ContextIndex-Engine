# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Tests of scripts/public-readiness with small made-up repositories. Anything that looks like a secret is put together at run time, so that
no scanner finds it in this file. Run: python3 -m unittest discover -s scripts/tests"""
import importlib.util
import pathlib
import subprocess
import sys
import tempfile
import unittest

FOLDER = pathlib.Path(__file__).resolve().parents[1] / "public-readiness"
specification = importlib.util.spec_from_file_location("check_before_public", FOLDER / "check-before-public.py")
checks = importlib.util.module_from_spec(specification)
specification.loader.exec_module(checks)
scanner = checks.scanner

GITHUB_TOKEN = "gh" + "p_" + "a1B2" * 9
MAIL = "jane" + "@" + "company.org"


def rules(text, **names):
    return {rule for rule, _, _ in scanner.Scanner(**names).matches(text)}


class Rules(unittest.TestCase):
    def test_finds_each_kind(self):
        samples = {
            "private-key": "-----BEGIN " + "RSA PRIVATE KEY-----",
            "github-token": GITHUB_TOKEN,
            "huggingface-token": "hf" + "_" + "aB3d" * 9,
            "stripe-key": "sk" + "_live_" + "aB3d" * 5,
            "cloudflare-token": "cf" + "ut_" + "aB3d" * 6,
            "aws-key": "AK" + "IA" + "ABCD1234" * 2,
            "nuget-key": "oy" + "2" + "a" * 43,
            "azure-key": "Account" + "Key=" + "aB3d" * 12 + "==",
            "json-web-token": ".".join(["ey" + "JhbGciOiJIUzI1", "ey" + "JzdWIiOiIxMjM0", "c2lnbmF0dXJl"]),
            "connection-string": "Host=db;User" + "name=x;Pass" + "word=abc123;",
            "url-credentials": "https://joe:" + "pass1" + "@host/",
            "assigned-secret": "api" + "_key = \"" + "q8Zx71LmP0aRt5Vw" + "\"",
            "email-address": f"write to {MAIL}.",
            "user-path": "C:" + "\\Users\\" + "jane\\x and /ho" + "me/jane/x",
            "absolute-path": "in D:" + "\\work\\x",
            "private-address": "at 192.168" + ".7.8 now",
            "internal-host": "host build1" + ".lan is",
        }
        for rule, text in samples.items():
            with self.subTest(rule):
                self.assertIn(rule, rules(text))

    def test_leaves_harmless_text_alone(self):
        for text in ("12345+joe@users.noreply.github.com", "user@example.com", "var password = Password(options);", "Password={0};",
                     "https://example.com:443/a@b", "var token = \"CancellationToken\"", "version 10.0.1", "/home/runner/work"):
            with self.subTest(text):
                self.assertEqual(set(), rules(text))

    def test_names_ignore_case_and_machine_names_are_whole_words(self):
        self.assertEqual({"private-name"}, rules("the ACMEtool", private_names=["acme"]))
        self.assertEqual({"machine-name"}, rules("on BOX1.", machine_names=["box1"]))
        self.assertEqual(set(), rules("inbox12", machine_names=["box1"]))

    def test_utf16_is_text(self):
        text, binary = scanner.decode("\ufeff".encode("utf-16-le") + GITHUB_TOKEN.encode("utf-16-le"))
        self.assertFalse(binary)
        self.assertIn("github-token", rules(text))


class History(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.repository = pathlib.Path(folder.name)
        self.git("init", "-q", "-b", "main")
        self.git("config", "user.name", "Test")
        self.git("config", "user.email", "test@example.com")
        self.git("config", "core.hooksPath", "none")
        self.git("config", "core.autocrlf", "false")

    def git(self, *arguments):
        return subprocess.run(["git", "-C", str(self.repository), *arguments], check=True, capture_output=True, text=True).stdout.strip()

    def commit(self, files, message="change"):
        for name, content in files.items():
            path = self.repository / name
            path.parent.mkdir(exist_ok=True)
            path.write_bytes(content) if isinstance(content, bytes) else path.write_text(content, encoding="utf-8", newline="\n")
        self.git("add", "-A")
        self.git("commit", "-q", "-m", message)
        return self.git("rev-parse", "HEAD")

    def scan(self, **names):
        return scanner.scan(self.repository, **names)[0]

    def test_removed_secret_is_found_with_its_first_commit_and_is_not_printed(self):
        self.commit({"a.txt": "clean"})
        first = self.commit({"a.txt": f"one\ntwo {GITHUB_TOKEN}\n"})
        self.commit({"a.txt": f"one\ntwo {GITHUB_TOKEN}\nthree\n"})
        self.commit({"a.txt": "clean again"})
        finding, = self.scan()
        self.assertEqual(("github-token", first, "a.txt", 2, 2, False),
                         (finding.rule, finding.commit, finding.path, finding.line, finding.versions, finding.current))
        self.assertIsNone(finding.id)
        self.assertNotIn(GITHUB_TOKEN[:8], scanner.table([finding]) + repr(finding))

    def test_other_branches_tags_messages_and_merges_are_scanned(self):
        self.commit({"a.txt": "base"})
        self.git("checkout", "-q", "-b", "side")
        self.commit({"side.txt": MAIL})
        self.git("checkout", "-q", "main")
        self.commit({"b.txt": "b"}, "fix\n\nCo-Authored" + "-By: Tool <tool@example.com>")
        self.git("merge", "-q", "--no-ff", "--no-commit", "side")
        self.commit({"merge.txt": "from 192.168" + ".7.8"}, "merge")
        self.git("tag", "-a", "v1", "-m", f"made by {MAIL}")
        found = {(f.rule, f.path) for f in self.scan()}
        self.assertEqual({("email-address", "side.txt"), ("attribution-line", "(commit message)"), ("private-address", "merge.txt"),
                          ("email-address", "(tag message) refs/tags/v1")}, found)

    def test_private_names_are_found_everywhere_and_never_printed(self):
        self.commit({"Acme/x.txt": "x", "b.txt": "for acme"}, "acme work")
        self.git("branch", "acme-fix")
        findings = self.scan(private_names=["Acme"])
        self.assertEqual({"(hidden)/x.txt", "b.txt", "(commit message)", "(ref) refs/heads/(hidden)-fix"}, {f.path for f in findings})
        self.assertNotIn("acme", scanner.table(findings).lower())
        self.assertTrue(all(f.id is None for f in findings))

    def test_large_files(self):
        self.commit({"big.bin": b"\0" * (scanner.LARGE_BINARY + 1), "small.bin": b"\0" * 100, "big.txt": b"a\n" * scanner.LARGE_FILE})
        self.assertEqual([("large-file", "big.bin"), ("large-file", "big.txt")], [(f.rule, f.path) for f in self.scan()])

    def test_accepted_entries_need_a_reason(self):
        path = self.repository / "accepted.json"
        path.write_text('{"accepted": [{"ids": ["1", "2"], "reason": "test data"}]}', encoding="utf-8")
        self.assertEqual({"1": "test data", "2": "test data"}, scanner.load_accepted(path))
        path.write_text('{"accepted": [{"ids": ["1"], "reason": " "}]}', encoding="utf-8")
        with self.assertRaises(RuntimeError):
            scanner.load_accepted(path)


class Checks(unittest.TestCase):
    def test_a_missing_secret_needs_a_switch(self):
        workflow = "on: push\njobs:\n  one:\n{0}    steps:\n      - run: x\n        env:\n          A: ${{{{ secrets.DEPLOY }}}}\n"
        self.assertEqual(1, len(checks.secret_problems("x.yml", workflow.format(""))))
        self.assertEqual(1, len(checks.secret_problems("x.yml", workflow.format("    if: github.event_name == 'push'\n"))))
        self.assertEqual([], checks.secret_problems("x.yml", workflow.format("    if: >-\n      vars.ON == 'true' &&\n      true\n")))
        self.assertEqual([], checks.secret_problems("x.yml", workflow.format(""), {"DEPLOY"}))
        self.assertEqual([], checks.secret_problems("x.yml", workflow.format("").replace("DEPLOY", "GITHUB_TOKEN")))

    def test_metadata(self):
        values = dict.fromkeys(checks.PROPERTIES, "x") | {
            "PackageId": "P", "Authors": checks.AUTHORS, "RepositoryUrl": checks.REPOSITORY_URL, "RepositoryType": "git",
            "PackageProjectUrl": checks.REPOSITORY_URL, "PackageLicenseExpression": "", "PackageLicenseFile": "LICENSE.md",
            "PackageReadmeFile": "README.md", "PackageIcon": "icon.png"}
        packed = {"LICENSE.md", "README.md", "icon.png"}
        self.assertEqual([], checks.metadata_problems("P", values, packed))
        self.assertEqual(1, len(checks.metadata_problems("P", values, packed - {"icon.png"})))
        self.assertEqual(1, len(checks.metadata_problems("P", values | {"Authors": "P"}, packed)))
        self.assertEqual(1, len(checks.metadata_problems("P", values | {"PackageLicenseExpression": "MIT"}, packed)))

    def test_missing_files_and_placeholders(self):
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            for name in checks.REQUIRED_FILES[1:]:
                (root / name).parent.mkdir(parents=True, exist_ok=True)
                (root / name).write_text("text\n", encoding="utf-8")
            (root / "SECURITY.md").write_text("a\nwrite to [INS" + "ERT CONTACT]\n", encoding="utf-8")
            self.assertEqual(["README.md is missing", "SECURITY.md:2 has an open placeholder"], checks.check_files(root))
            (root / ".gitattributes").write_text("\n".join(checks.GIT_ATTRIBUTES[:-1]), encoding="utf-8")
            self.assertEqual(1, len(checks.check_gitattributes(root)))


if __name__ == "__main__":
    unittest.main()
