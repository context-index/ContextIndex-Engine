# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Checks and freezes the public API files of the packages (docs/API-COMPATIBILITY.md).

Every project under src has PublicAPI.Shipped.txt (released API) and PublicAPI.Unshipped.txt (API since the last release). The compiler
(Microsoft.CodeAnalysis.PublicApiAnalyzers) compares both with the code; this script guards what the compiler cannot see:
- both files exist in every project, start with `#nullable enable`, have no duplicate line and no line in both files;
- a `*REMOVED*` entry names an entry of the shipped file;
- the analyzer rules RS0016, RS0017, RS0036 and RS0037 are errors in .editorconfig, and nothing turns them off (no lower severity, no NoWarn,
  no #pragma, no SuppressMessage, no .globalconfig);
- `--release`: for a stable version (no VersionSuffix) the unshipped files are empty (frozen), and from the second stable release on a
  baseline version is set for package validation. A preview has no extra checks.

`--freeze` moves the entries of every unshipped file to the shipped file (the release step).
Usage: python3 scripts/check-public-api.py [--release | --freeze]"""
import pathlib
import re
import subprocess
import sys

REPOSITORY = pathlib.Path(__file__).resolve().parent.parent
HEADER = "#nullable enable"
REMOVED = "*REMOVED*"
RULES = ("RS0016", "RS0017", "RS0036", "RS0037")
SOURCE_TYPES = ("*.cs", "*.csproj", "*.props", "*.targets", "*.editorconfig", ".editorconfig", "*.globalconfig", ".globalconfig")
IGNORED_FOLDERS = ("obj", "bin")


def projects(repository):
    """The project folders (those with a .csproj file) directly under src."""
    return sorted(path.parent for path in (repository / "src").glob("*/*.csproj"))


def read_entries(path):
    """The lines of an API file without the header, empty lines and comments; None when the file is missing."""
    if not path.is_file():
        return None
    text = path.read_text(encoding="utf-8-sig")
    return [line.strip() for line in text.splitlines() if line.strip() and not line.startswith("//")]


def file_problems(folder):
    """Problems of one project: missing or malformed files, duplicates, shipped and unshipped overlap, unmatched removals."""
    name = folder.name
    problems = []
    entries = {}
    for kind in ("Shipped", "Unshipped"):
        path = folder / f"PublicAPI.{kind}.txt"
        lines = read_entries(path)
        if lines is None:
            problems.append(f"{name}: PublicAPI.{kind}.txt is missing")
            continue
        if not lines or lines[0] != HEADER:
            problems.append(f"{name}: PublicAPI.{kind}.txt must start with '{HEADER}'")
        body = [line for line in lines if line != HEADER]
        for line in sorted({line for line in body if body.count(line) > 1}):
            problems.append(f"{name}: PublicAPI.{kind}.txt lists twice: {line}")
        entries[kind] = body
    if len(entries) == 2:
        shipped = set(entries["Shipped"])
        for line in entries["Unshipped"]:
            if line.startswith(REMOVED):
                target = line[len(REMOVED):]
                if target not in shipped:
                    problems.append(f"{name}: {line} removes an entry that is not in PublicAPI.Shipped.txt")
            elif line in shipped:
                problems.append(f"{name}: in both files (Shipped and Unshipped): {line}")
        for line in entries["Shipped"]:
            if line.startswith(REMOVED):
                problems.append(f"{name}: {REMOVED} belongs in PublicAPI.Unshipped.txt only: {line}")
    return problems


def severity_problems(repository):
    """The analyzer rules must stay errors: .editorconfig sets them, and no file lowers or disables them."""
    problems = []
    config = repository / ".editorconfig"
    config_text = config.read_text(encoding="utf-8-sig") if config.is_file() else ""
    for rule in RULES:
        if not re.search(rf"^\s*dotnet_diagnostic\.{rule}\.severity\s*=\s*error\b", config_text, re.MULTILINE):
            problems.append(f".editorconfig must set dotnet_diagnostic.{rule}.severity = error")
    rule_names = "|".join(RULES)
    lowered = re.compile(rf"dotnet_diagnostic\.(?:{rule_names})\.severity\s*=\s*(?!error\b)\S+")
    nowarn = re.compile(rf"<(?:NoWarn|WarningsNotAsErrors|WarningsAsMessages)\b[^>]*>[^<]*(?:{rule_names})")
    pragma = re.compile(rf"#pragma\s+warning\s+(?:disable|restore)\s+[^\r\n]*(?:{rule_names})")
    suppress = re.compile(rf"SuppressMessage\(\s*\"[^\"]*\"\s*,\s*\"(?:{rule_names})")
    patterns = ((lowered, "lowers the severity of"), (nowarn, "switches off"), (pragma, "disables with #pragma"), (suppress, "suppresses"))
    for pattern in SOURCE_TYPES:
        for path in repository.rglob(pattern):
            relative = path.relative_to(repository)
            if any(part in IGNORED_FOLDERS or part.startswith(".git") and part != ".github" for part in relative.parts):
                continue
            text = path.read_text(encoding="utf-8-sig", errors="replace")
            for expression, action in patterns:
                match = expression.search(text)
                if match:
                    problems.append(f"{relative.as_posix()} {action} a public API rule: {match.group(0).strip()[:100]}")
    return problems


def release_tags(repository):
    """The release tags (v*) of the repository, or None when git cannot tell."""
    try:
        result = subprocess.run(["git", "tag", "--list", "v*"], cwd=repository, capture_output=True, text=True, check=True)
    except (OSError, subprocess.CalledProcessError):
        return None
    return [tag for tag in result.stdout.split() if tag]


def project_property(repository, name):
    """A property of src/Directory.Build.props or the root Directory.Build.props (None when not set or empty)."""
    for path in (repository / "src" / "Directory.Build.props", repository / "Directory.Build.props"):
        if path.is_file():
            match = re.search(rf"<{name}>\s*([^<\s][^<]*?)\s*</{name}>", path.read_text(encoding="utf-8-sig"))
            if match:
                return match.group(1)
    return None


def release_problems(repository, tags):
    """Extra checks for the release commit of a stable version (a preview may still change its API, so it has none): the API files are
    frozen, and from the second stable release on a baseline version is set for package validation."""
    version = project_property(repository, "VersionPrefix")
    suffix = project_property(repository, "VersionSuffix")
    if suffix:
        return []
    problems = []
    for folder in projects(repository):
        entries = read_entries(folder / "PublicAPI.Unshipped.txt") or []
        open_entries = [line for line in entries if line != HEADER]
        if open_entries:
            problems.append(f"{folder.name}: {len(open_entries)} entries are still in PublicAPI.Unshipped.txt; run scripts/check-public-api.py --freeze")
    earlier = [tag for tag in tags or [] if "-" not in tag and tag != f"v{version}"]
    if earlier and not project_property(repository, "PackageValidationBaselineVersion"):
        problems.append(
            f"PackageValidationBaselineVersion is not set in src/Directory.Build.props, but {earlier[-1]} was released before: set it to the last released version")
    return problems


def freeze(folder):
    """Moves the entries of the unshipped file to the shipped file. Returns how many entries were added (removals count too)."""
    shipped_path = folder / "PublicAPI.Shipped.txt"
    unshipped_path = folder / "PublicAPI.Unshipped.txt"
    shipped = [line for line in read_entries(shipped_path) or [] if line != HEADER]
    unshipped = [line for line in read_entries(unshipped_path) or [] if line != HEADER]
    moved = 0
    for line in unshipped:
        if line.startswith(REMOVED):
            target = line[len(REMOVED):]
            if target not in shipped:
                raise ValueError(f"{folder.name}: {line} removes an entry that is not in PublicAPI.Shipped.txt")
            shipped.remove(target)
        elif line not in shipped:
            shipped.append(line)
        moved += 1
    newline = "\r\n" if b"\r\n" in unshipped_path.read_bytes() or b"\r\n" in shipped_path.read_bytes() else "\n"
    shipped_path.write_text(HEADER + newline + "".join(f"{line}{newline}" for line in sorted(shipped, key=lambda line: line.lstrip("~"))),
                            encoding="utf-8", newline="")
    unshipped_path.write_text(HEADER + newline, encoding="utf-8", newline="")
    return moved


def check(repository, release=False, tags=None):
    """All problems of the repository (empty list: fine)."""
    problems = []
    folders = projects(repository)
    if not folders:
        problems.append("no project under src")
    for folder in folders:
        problems.extend(file_problems(folder))
    problems.extend(severity_problems(repository))
    if release:
        problems.extend(release_problems(repository, tags))
    return problems


def main(arguments, repository=REPOSITORY):
    if any(argument not in ("--release", "--freeze") for argument in arguments) or len(arguments) > 1:
        print(__doc__.split("Usage:")[1].strip(), file=sys.stderr)
        return 2
    if "--freeze" in arguments:
        try:
            for folder in projects(repository):
                print(f"{folder.name}: {freeze(folder)} entries moved to PublicAPI.Shipped.txt")
        except ValueError as error:
            print(f"ERROR {error}", file=sys.stderr)
            return 1
        return 0
    release = "--release" in arguments
    problems = check(repository, release=release, tags=release_tags(repository) if release else None)
    for problem in problems:
        print(f"ERROR {problem}", file=sys.stderr)
    if not problems:
        total = sum(len(read_entries(folder / "PublicAPI.Shipped.txt")) + len(read_entries(folder / "PublicAPI.Unshipped.txt")) - 2
                    for folder in projects(repository))
        print(f"public API files fine: {len(projects(repository))} projects, {total} entries")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
