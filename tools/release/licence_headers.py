# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Apply or check the four-line project notice. Run from the repository root (Python 3.11+)."""

import argparse
import codecs
import collections
import datetime
import os
from pathlib import Path
import re
import subprocess
import tomllib

# The licence version of new and refreshed headers. Earlier notices (the neutral line, the notice of the main ContextIndex repository in
# imported files) are recognized and replaced.
LICENCE_VERSION = "1.0"
LICENCE_IDENTIFIER = f"LicenseRef-ContextIndex-Engine-{LICENCE_VERSION}"
NEUTRAL_LINE = b"Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public."
# REUSE-IgnoreStart
IDENTIFIER_LINE = re.compile(rb"SPDX-License-Identifier: (?:LicenseRef-ContextIndex-Engine-\d+\.\d+|LicenseRef-CISAL-\d+\.\d+)(?![\w.-])")
# REUSE-IgnoreEnd


def git(*args):
    return subprocess.check_output(["git", *args])


def paths(*args):
    return [os.fsdecode(name) for name in git(*args).split(b"\0") if name]


def history():
    if git("rev-parse", "--is-shallow-repository").strip() == b"true":
        raise SystemExit("Licence years require the full Git history. Fetch the history before checking.")
    # Read the history once, including changes relative to merge parents.
    records = git("log", "-m", "--name-only", "--no-renames", "--format=%x00%aI", "-z").split(b"\0\0")
    years = {}
    for record in records:
        date, _, names = record.lstrip(b"\0").partition(b"\0")
        if not date:
            continue
        year = int(date[:4])
        for raw in names.removeprefix(b"\n").split(b"\0"):
            if raw:
                name = os.fsdecode(raw)
                first, last = years.get(name, (year, year))
                years[name] = min(first, year), max(last, year)
    # Follow renamed files across calendar years. The common case needs no per-file Git processes.
    if len({year for pair in years.values() for year in pair}) > 1:
        renames = paths("log", "--format=", "--name-only", "--diff-filter=R", "-M", "-z")
        for name in {path.lstrip("\n") for path in renames} & years.keys():
            dates = git("log", "--follow", "--format=%aI", "--", name).splitlines()
            if dates:
                values = [int(date[:4]) for date in dates]
                years[name] = min(values), max(values)
    return years


def pattern_regex(pattern):
    # REUSE paths are rooted. A single star matches within a component.
    parts = re.split(r"(\*\*/|\*\*|\*)", pattern)
    special = {"**/": "(?:.*/)?", "**": ".*", "*": "[^/]*"}
    return "".join(special.get(part, re.escape(part)) for part in parts)


def comment_style(path):
    ext = path.suffix.lower()
    if ext in {".cs", ".js", ".ts", ".tsx", ".cjs", ".mjs", ".go", ".dart", ".alloy"}:
        return "// ", ""
    if ext == ".css":
        return "/* ", " */"
    if ext == ".razor":
        return "@* ", " *@"
    if ext == ".mdx" or (ext == ".md" and path.parts[:2] in {("docs-site", "docs"), ("docs-site", "i18n")}):
        return "{/* ", " */}"
    if ext in {".md", ".html", ".svg", ".xml", ".csproj", ".props", ".targets", ".slnx", ".config", ".resx", ".plist", ".mobileconfig", ".wxs", ".admx", ".adml"}:
        return "<!-- ", " -->"
    if ext == ".sql":
        return "-- ", ""
    if (ext in {".sh", ".py", ".ps1", ".yaml", ".yml", ".toml", ".ini", ".service", ".desktop", ".sln", ".spec"}
            or path.name in {".gitignore", ".git-blame-ignore-revs", ".dockerignore", ".gitattributes", ".npmrc", ".editorconfig", "CODEOWNERS", "Dockerfile", "pre-commit", "commit-msg"}):
        return "# ", ""
    raise ValueError(f"{path}: choose a comment style or record its licence in REUSE.toml")


def notice(style, years, newline):
    first, last = years
    span = str(first) if first == last else f"{first}-{last}"
    # REUSE-IgnoreStart
    lines = [
        f"Copyright (c) {span} Husam Ebish. Part of ContextIndex Engine.",
        f"Licensed under the ContextIndex Engine Source Available License {LICENCE_VERSION}. See LICENSE.md.",
        f"SPDX-FileCopyrightText: {span} Husam Ebish",
        f"SPDX-License-Identifier: {LICENCE_IDENTIFIER}",
    ]
    # REUSE-IgnoreEnd
    start, end = style
    return b"".join((start + line + end).encode("ascii") + newline for line in lines)


def preamble(path, content):
    offset = len(codecs.BOM_UTF8) if content.startswith(codecs.BOM_UTF8) else 0
    body = content[offset:]
    if path.suffix in {".md", ".mdx"} and re.match(rb"---\r?\n", body):
        front = re.match(rb"---\r?\n.*?^(?:---|\.\.\.)[ \t]*\r?\n", body, re.M | re.S)
        if not front:
            raise ValueError(f"{path}: unclosed front matter")
        return offset + front.end()
    if path.suffix == ".sln":
        signature = re.match(rb"(?:\r?\n)*Microsoft Visual Studio Solution File,[^\n]*\n(?:# Visual Studio Version[^\n]*\n)?", body)
        if not signature:
            raise ValueError(f"{path}: unrecognized solution signature")
        return offset + signature.end()
    if path.suffix == ".html":
        doctype = re.match(rb"<!doctype\s+html[^>]*>[ \t]*(?:\r?\n)?", body, re.I)
        if doctype:
            return offset + doctype.end()
    prefix = re.match(rb"<\?xml\b.*?\?>[ \t]*(?:\r?\n)?", body, re.S)
    if prefix:
        return offset + prefix.end()
    lines = body.splitlines(keepends=True)[:2]
    if path.suffix == ".py":
        for index, line in enumerate(lines):
            if re.match(rb"[ \t\f]*#.*?coding[:=][ \t]*[-\w.]+", line):
                return offset + sum(map(len, lines[:index + 1]))
            if not re.match(rb"[ \t\f]*(?:#|[\r\n])", line):
                break
    for line in lines:
        if line.startswith(b"#!") or path.name == "Dockerfile" and re.match(rb"#\s*(syntax|escape|check)=", line):
            offset += len(line)
        else:
            break
    return offset


def notice_length(lines):
    """Bytes of this project's notice at the start of the given lines (any year range, current or earlier wording); 0 when there is none."""
    if lines and NEUTRAL_LINE in lines[0]:
        return len(lines[0])
    if not (len(lines) == 4 and b"Husam Ebish. Part of ContextIndex" in lines[0] and b"SPDX-FileCopyrightText:" in lines[2]):
        return 0
    if b"Source Available License" in lines[1] and IDENTIFIER_LINE.search(lines[3]) is not None:
        return sum(map(len, lines))
    return 0


def fix(given, args, excluded):
    """Add or refresh the notice of the given files (default: the staged files). Prints `fixed: <path>` per rewritten file."""
    today = datetime.date.today().year
    if given:
        names = [os.path.relpath(path).replace(os.sep, "/") for path in given]
    else:
        names = paths("diff", "--cached", "--name-only", "--diff-filter=ACMR", "-z")
    errors = 0
    for name in names:
        path = Path(name)
        if name.startswith("LICENSES/") or excluded.fullmatch(name) or not path.is_file():
            continue
        try:
            body = path.read_bytes()
            style = comment_style(path)
            offset = preamble(path, body)
        except (ValueError, OSError) as error:
            print(f"{name}: cannot add the licence header: {error}")
            errors += 1
            continue
        newline = b"\r\n" if body.partition(b"\n")[0].endswith(b"\r") else b"\n"
        existing = body[offset:]
        lines = existing.splitlines(keepends=True)[:4]
        years = (today, today)
        length = notice_length(lines)
        if length:
            match = re.search(rb"Copyright \(c\) (\d{4})(?:-(\d{4}))?", lines[0])
            first = int(match.group(1))
            years = (first, max(int(match.group(2) or first), today))
            wanted = notice(style, years, newline)
            if existing.startswith(wanted):
                continue
            existing = existing[length:]
        path.write_bytes(body[:offset] + notice(style, years, newline) + existing)
        print(f"fixed: {name}")
    return int(errors > 0)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--fix", nargs="*", metavar="PATH",
                        help="add or refresh the header of the given files (no path: the staged files); never touches excluded files")
    args = parser.parse_args()
    given = [os.path.abspath(path) for path in args.fix or []]
    os.chdir(os.fsdecode(git("rev-parse", "--show-toplevel").rstrip(b"\r\n")))
    with open("REUSE.toml", "rb") as stream:
        annotations = tomllib.load(stream)["annotations"]
    patterns = []
    for annotation in annotations:
        value = annotation["path"]
        patterns.extend(value if isinstance(value, list) else [value])
    excluded = re.compile("|".join(pattern_regex(pattern) for pattern in patterns))
    if args.fix is not None:
        given = [os.path.relpath(path).replace(os.sep, "/") for path in given]
        return fix(given, args, excluded)
    years = history()
    changes = iter(paths("diff", "--name-status", "-M", "-z", "HEAD"))
    dirty = set()
    for status in changes:
        name = next(changes)
        if status.startswith("R"):
            old, name = name, next(changes)
            if old in years:
                years[name] = years[old]
        dirty.add(name)
    today = datetime.date.today().year
    counts = collections.Counter()
    errors = 0
    for name in sorted(set(paths("ls-files", "--cached", "--others", "--exclude-standard", "-z"))):
        path = Path(name)
        if name.startswith("LICENSES/") or excluded.fullmatch(name) or not path.is_file():
            continue
        body = path.read_bytes()
        style = comment_style(path)
        offset = preamble(path, body)
        newline = b"\r\n" if body.partition(b"\n")[0].endswith(b"\r") else b"\n"
        first, last = years.get(name, (today, today))
        if name in dirty:
            last = max(last, today)
        expected = notice(style, (first, last), newline)
        existing = body[offset:]
        counts[path.suffix or path.name] += 1
        if existing.startswith(expected):
            continue
        if args.check:
            print(f"{name}: missing or incorrect licence header (expected {first} to {last})")
            errors += 1
            continue
        # Replace only this project's recognizable notice. Preserve every following byte.
        lines = existing.splitlines(keepends=True)[:4]
        existing = existing[notice_length(lines):]
        path.write_bytes(body[:offset] + notice(style, (first, max(last, today)), newline) + existing)
    print("Header files:", sum(counts.values()), dict(sorted(counts.items())))
    return int(errors > 0)


if __name__ == "__main__":
    raise SystemExit(main())
