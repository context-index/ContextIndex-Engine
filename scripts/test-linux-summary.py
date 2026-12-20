# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Prints the result of every test project from its .trx file, then the skipped tests with their reasons and the failed tests.
Fails when a test failed, a file cannot be read or no test ran. Used by scripts/test-linux.sh.
Usage: python3 scripts/test-linux-summary.py <folder with .trx files>"""
import collections
import datetime
import pathlib
import sys
import xml.etree.ElementTree as xml

SPACE = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"


def seconds(times):
    start, finish = (datetime.datetime.fromisoformat(times.get(name)) for name in ("start", "finish"))
    return (finish - start).total_seconds()


def read(path):
    """(project, counts by outcome, seconds, [(outcome, test, message)]) of a .trx file."""
    root = xml.parse(path).getroot()
    project = pathlib.PurePath(root.find(f".//{SPACE}TestMethod").get("codeBase", path.stem).replace("\\", "/")).stem
    counts, notes = collections.Counter(), []
    for result in root.iter(f"{SPACE}UnitTestResult"):
        outcome = {"Passed": "passed", "Failed": "failed"}.get(result.get("outcome"), "skipped")
        counts[outcome] += 1
        if outcome != "passed":
            message = result.find(f".//{SPACE}Message")
            output = result.find(f"{SPACE}Output/{SPACE}StdOut")
            text = next((item.text for item in (message, output) if item is not None and item.text), "")
            trace = result.find(f".//{SPACE}StackTrace")
            notes.append((outcome, result.get("testName"), text.strip(), (trace.text or "").strip() if trace is not None else ""))
    return project, counts, seconds(root.find(f"{SPACE}Times")), notes


def main():
    rows, notes, broken = [], [], 0
    for path in sorted(pathlib.Path(sys.argv[1]).glob("**/*.trx")):
        try:
            project, counts, duration, more = read(path)
        except (xml.ParseError, AttributeError, TypeError, ValueError) as error:
            print(f"ERROR: {path.name}: {error}")
            broken += 1
            continue
        rows.append((project, counts, duration))
        notes.extend((project, *note) for note in more)
    print(f"\n{'Test project':<46}{'total':>7}{'passed':>8}{'failed':>8}{'skipped':>9}{'seconds':>9}")
    total = collections.Counter()
    for project, counts, duration in rows:
        total.update(counts)
        print(f"{project:<46}{counts.total():>7}{counts['passed']:>8}{counts['failed']:>8}{counts['skipped']:>9}{duration:>9.1f}")
    print(f"{'All':<46}{total.total():>7}{total['passed']:>8}{total['failed']:>8}{total['skipped']:>9}{sum(row[2] for row in rows):>9.1f}\n")
    skipped = collections.Counter((project, text.splitlines()[0] if text else "no reason") for project, outcome, _, text, _ in notes if outcome == "skipped")
    for (project, reason), number in sorted(skipped.items()):
        print(f"SKIPPED {number} in {project}: {reason}")
    for project, outcome, name, text, trace in notes:
        if outcome == "failed":
            print(f"FAILED {name}\n{text[:2000]}\n{trace[:1500]}\n")
    return 1 if broken or total["failed"] or not total else 0


if __name__ == "__main__":
    sys.exit(main())
