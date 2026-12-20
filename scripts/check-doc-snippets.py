# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Compiles the C# code blocks of the documentation, so that a stranger who copies one finds it builds.

It reads the fenced ```csharp blocks of docs/GETTING-STARTED.md, README.md and the README.md of every package, writes one method per
block into a throwaway project (artifacts/doc-snippets) that references every package project, and builds it. Compiler errors are
printed with the file and line of the Markdown, not of the generated code.

A block is compiled as the body of an async method (Task, or Task<int> when it returns a value) with the parameters `string[] args` and `CancellationToken cancellationToken`, so a
program with top-level statements and a few lines of a longer program both work. A comment line before the block changes that:

    <!-- snippet: params IndexEngine engine, Guid sourceId -->   more parameters: things the text says "you have" (an open engine, a path)
    <!-- snippet: types -->                                       the block declares types (classes, records): compiled as members of a namespace
    <!-- snippet: skip <reason> -->                               not compiled (a fragment that cannot stand alone); listed in the output

`using` lines of a block are moved to the top of the generated file. Warnings of the generated project are not errors (the
packages themselves build with warnings as errors); only compiler errors fail the check.

Usage: python3 scripts/check-doc-snippets.py [--generate-only] [--keep] [files...]
  --generate-only  write artifacts/doc-snippets and stop (no build, so no build lock is needed)
  --keep           keep artifacts/doc-snippets afterwards (otherwise bin and obj are deleted; the sources stay in artifacts, which is ignored)
       python3 scripts/check-doc-snippets.py --run-getting-started <folder> "<search text>"   builds and runs the first program of the guide twice
Exit code 0 when every compiled block builds; 1 otherwise; 2 on a malformed marker."""
from __future__ import annotations

import pathlib
import re
import shutil
import subprocess
import sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
ROOT = pathlib.Path(__file__).resolve().parent.parent
WORK = ROOT / "artifacts" / "doc-snippets"
MARKER = re.compile(r"^\s*<!--\s*snippet:\s*(.*?)\s*-->\s*$")
FENCE = re.compile(r"^```(\w*)\s*$")
ERROR = re.compile(r"^(?P<file>.+?)\((?P<line>\d+),(?P<column>\d+)\): (?P<kind>error|warning) (?P<code>[A-Z]+\d+): (?P<message>.*?)(?: \[.*\])?$")
# Warnings that a snippet cannot avoid: a variable that is only shown, an async method without await, an unused parameter.
NO_WARN = "CS0219;CS0168;CS1998;CS8321;CS0162;CA1822;IDE0059;CS8019;CS0105"


class Snippet:
    def __init__(self, path: pathlib.Path, line: int, mode: str, parameters: str, reason: str, body: list[str]):
        self.path, self.line, self.mode, self.parameters, self.reason, self.body = path, line, mode, parameters, reason, body


def relative(path: pathlib.Path) -> str:
    try:
        return path.relative_to(ROOT).as_posix()
    except ValueError:
        return path.as_posix()


def documents(arguments: list[str]) -> list[pathlib.Path]:
    if arguments:
        return [pathlib.Path(a).resolve() for a in arguments]
    found = [ROOT / "docs" / "GETTING-STARTED.md", ROOT / "README.md"]
    found += sorted((ROOT / "src").glob("*/README.md"))
    return [p for p in found if p.exists()]


def read_snippets(path: pathlib.Path) -> list[Snippet]:
    lines = path.read_text(encoding="utf-8").splitlines()
    snippets: list[Snippet] = []
    index = 0
    previous_marker: str | None = None
    while index < len(lines):
        line = lines[index]
        marker = MARKER.match(line)
        if marker:
            previous_marker = marker.group(1)
            index += 1
            continue
        fence = FENCE.match(line)
        if fence and fence.group(1) == "csharp":
            start = index + 1
            end = start
            while end < len(lines) and not lines[end].startswith("```"):
                end += 1
            mode, parameters, reason = "program", "", ""
            if previous_marker is not None:
                head, _, rest = previous_marker.partition(" ")
                if head == "params":
                    parameters = rest
                elif head == "types":
                    mode = "types"
                elif head == "skip":
                    mode, reason = "skip", rest
                else:
                    print(f"{path}:{index}: unknown snippet marker '{previous_marker}'", file=sys.stderr)
                    sys.exit(2)
            snippets.append(Snippet(path, start + 1, mode, parameters, reason, lines[start:end]))
            previous_marker = None
            index = end + 1
            continue
        if line.strip():
            previous_marker = None
        index += 1
    return snippets


def hoist(body: list[str]) -> tuple[list[str], list[str]]:
    usings, rest = [], []
    for line in body:
        text = line.strip()
        if re.match(r"^using\s+(static\s+)?[\w.]+\s*;$", text) or re.match(r"^using\s+\w+\s*=\s*[\w.]+\s*;$", text):
            usings.append(text)
        else:
            rest.append(line)
    return usings, rest


def generate(snippets: list[Snippet]) -> list[Snippet]:
    shutil.rmtree(WORK, ignore_errors=True)
    WORK.mkdir(parents=True)
    projects = sorted((ROOT / "src").glob("*/*.csproj"))
    references = "\n".join(f'    <ProjectReference Include="{p.as_posix()}" />' for p in projects)
    (WORK / "DocSnippets.csproj").write_text(
        f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Library</OutputType>
    <IsPackable>false</IsPackable>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
    <NoWarn>$(NoWarn);{NO_WARN}</NoWarn>
  </PropertyGroup>
  <ItemGroup>
{references}
    <PackageReference Include="Microsoft.Extensions.Hosting" />
  </ItemGroup>
</Project>
""", encoding="utf-8")
    compiled = []
    for number, snippet in enumerate((s for s in snippets if s.mode != "skip"), start=1):
        usings, rest = hoist(snippet.body)
        # Lines of the block keep their Markdown line number: #line points the compiler at the document.
        directive = f'#line {snippet.line} "{snippet.path.as_posix()}"'
        header = "\n".join(sorted(set(usings)))
        if snippet.mode == "types":
            text = f"{header}\nnamespace DocSnippets.S{number};\n{directive}\n" + "\n".join(rest) + "\n"
        else:
            parameters = "string[] args, CancellationToken cancellationToken" + (", " + snippet.parameters if snippet.parameters else "")
            # A program that returns an exit code (`return 2;`) becomes Task<int>; one that only stops (`return;`) or never returns, Task.
            returns_value = any(re.match(r"^return\s+[^;\s]", line) for line in rest)
            result_type = "Task<int>" if returns_value else "Task"
            text = (f"{header}\nnamespace DocSnippets;\ninternal static class Snippet{number}\n{{\n"
                    f"    internal static async {result_type} Run({parameters})\n    {{\n{directive}\n" + "\n".join(rest) + "\n#line default\n    }\n}\n")
        (WORK / f"Snippet{number}.cs").write_text("#nullable enable\n" + text, encoding="utf-8")
        compiled.append(snippet)
    return compiled


def build() -> list[str]:
    command = ["dotnet", "build", str(WORK / "DocSnippets.csproj"), "-c", "Release", "-m:2", "-nodeReuse:false",
               "-p:UseSharedCompilation=false", "-nologo", "-v:q", "-clp:NoSummary;ForceNoAlign"]
    result = subprocess.run(command, capture_output=True, text=True, encoding="utf-8", errors="replace", cwd=ROOT)
    return (result.stdout + "\n" + result.stderr).splitlines()


def check_readmes() -> list[str]:
    """Every package README has what a newcomer looks for: the install line, a C# example, what the package needs, the packages that go
    with it (each a package of src) and the link to docs/PACKAGES.md."""
    packages = {p.parent.name for p in (ROOT / "src").glob("*/*.csproj")}
    problems = []
    for readme in sorted((ROOT / "src").glob("*/README.md")):
        name, text = readme.parent.name, readme.read_text(encoding="utf-8")
        where = relative(readme)
        if f"dotnet add package {name} --prerelease" not in text:
            problems.append(f"{where}: no install line")
        if "```csharp" not in text:
            problems.append(f"{where}: no C# example")
        for heading in ("## What it needs", "## Related packages"):
            if heading not in text:
                problems.append(f"{where}: no section '{heading}'")
        if "docs/PACKAGES.md" not in text:
            problems.append(f"{where}: no link to docs/PACKAGES.md")
        related = text.split("## Related packages", 1)[-1].split("## ", 1)[0]
        for linked in re.findall(r"\[`(ContextIndex\.Engine[\w.]*)`\]", related):
            if linked not in packages:
                problems.append(f"{where}: the related package {linked} is not in src")
    return problems


def check_package_table() -> list[str]:
    """docs/PACKAGES.md: the "at a glance" table has one row for every package of src, and its sizes are those of the generated table."""
    text = (ROOT / "docs" / "PACKAGES.md").read_text(encoding="utf-8")

    def rows(begin: str, end: str) -> dict[str, list[str]]:
        block = text.split(begin, 1)[1].split(end, 1)[0]
        found = {}
        for line in block.splitlines():
            cells = [cell.strip() for cell in line.strip().strip("|").split("|")]
            match = re.match(r"^`(ContextIndex\.Engine[\w.]*)`", cells[0]) if cells else None
            if match:
                found[match.group(1)] = cells
        return found

    glance = rows("<!-- at-a-glance:begin -->", "<!-- at-a-glance:end -->")
    sizes = rows("<!-- pack-sizes:begin -->", "<!-- pack-sizes:end -->")
    problems = []
    packages = {p.parent.name for p in (ROOT / "src").glob("*/*.csproj")}
    for missing in sorted(packages - glance.keys()):
        problems.append(f"docs/PACKAGES.md: package {missing} has no row in the at-a-glance table")
    for extra in sorted(glance.keys() - packages):
        problems.append(f"docs/PACKAGES.md: the at-a-glance table has a row for {extra}, which is not in src")
    for name, cells in glance.items():
        if name in sizes:
            expected = f"{sizes[name][1]} / {sizes[name][5]}"
            if cells[-1] != expected:
                problems.append(f"docs/PACKAGES.md: {name}: download is '{cells[-1]}' but the pack-sizes table says '{expected}'")
    return problems


def run_getting_started(folder: str, search: str) -> int:
    """Builds the first program of docs/GETTING-STARTED.md as a console project that references the six projects of the Starter, runs it
    twice on a folder and prints both outputs: the guide says what the second run prints."""
    document = ROOT / "docs" / "GETTING-STARTED.md"
    first = next(s for s in read_snippets(document) if s.mode == "program")
    work = ROOT / "artifacts" / "doc-run"
    shutil.rmtree(work, ignore_errors=True)
    work.mkdir(parents=True)
    names = ["ContextIndex.Engine", "ContextIndex.Engine.Store.Sqlite", "ContextIndex.Engine.Analyzers.Documents", "ContextIndex.Engine.Analyzers.Code",
             "ContextIndex.Engine.Analyzers.Pdf", "ContextIndex.Engine.Hosting"]
    references = "\n".join(f'    <ProjectReference Include="{(ROOT / "src" / n / (n + ".csproj")).as_posix()}" />' for n in names)
    (work / "FindIt.csproj").write_text(
        f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <IsPackable>false</IsPackable>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
{references}
  </ItemGroup>
</Project>
""", encoding="utf-8")
    (work / "Program.cs").write_text("\n".join(first.body) + "\n", encoding="utf-8")
    built = subprocess.run(["dotnet", "build", str(work / "FindIt.csproj"), "-c", "Release", "-m:2", "-nodeReuse:false", "-p:UseSharedCompilation=false", "-nologo", "-v:q", "-clp:NoSummary"],
                           capture_output=True, text=True, encoding="utf-8", errors="replace", cwd=ROOT)
    if built.returncode != 0:
        print(built.stdout[-3000:], built.stderr[-1000:])
        return 1
    status = 0
    for attempt in ("first run", "second run"):
        ran = subprocess.run(["dotnet", "run", "--no-build", "-c", "Release", "--project", str(work / "FindIt.csproj"), "--", folder, search],
                             capture_output=True, text=True, encoding="utf-8", errors="replace", cwd=work)
        print(f"-- {attempt}, exit code {ran.returncode}")
        print(ran.stdout.rstrip())
        print(ran.stderr[-1500:].rstrip())
        status |= ran.returncode
    for name in ("bin", "obj"):
        shutil.rmtree(work / name, ignore_errors=True)
    return status


def main() -> int:
    if "--run-getting-started" in sys.argv:
        rest = [a for a in sys.argv[1:] if a != "--run-getting-started"]
        return run_getting_started(rest[0], rest[1])
    arguments = [a for a in sys.argv[1:] if not a.startswith("--")]
    flags = {a for a in sys.argv[1:] if a.startswith("--")}
    problems = check_package_table() + check_readmes()
    for problem in problems:
        print(problem)
    snippets = [s for path in documents(arguments) for s in read_snippets(path)]
    skipped = [s for s in snippets if s.mode == "skip"]
    compiled = generate(snippets)
    per_file: dict[str, int] = {}
    for s in snippets:
        per_file[relative(s.path)] = per_file.get(relative(s.path), 0) + 1
    for name, count in per_file.items():
        print(f"{name}: {count} block(s)")
    print(f"{len(snippets)} csharp block(s): {len(compiled)} to compile, {len(skipped)} skipped")
    for s in skipped:
        print(f"  skipped {relative(s.path)}:{s.line}: {s.reason or '(no reason given)'}")
    if "--generate-only" in flags:
        return 1 if problems else 0
    output = build()
    errors, warnings = [], 0
    seen = set()
    for line in output:
        match = ERROR.match(line.strip())
        if not match:
            continue
        if match["kind"] == "warning":
            warnings += 1
            continue
        key = (match["file"], match["line"], match["code"])
        if key in seen:
            continue
        seen.add(key)
        location = match["file"]
        try:
            location = pathlib.Path(location).resolve().relative_to(ROOT).as_posix()
        except (ValueError, OSError):
            pass
        errors.append(f"{location}:{match['line']}: {match['code']} {match['message']}")
    if "--keep" not in flags:
        for folder in ("bin", "obj"):
            shutil.rmtree(WORK / folder, ignore_errors=True)
    if errors:
        print(f"{len(errors)} compiler error(s):")
        print("\n".join(errors))
        if not any("error" in line for line in output):
            print("\n".join(output[-20:]))
        return 1
    if any("error" in line.lower() and "MSB" in line for line in output):
        print("\n".join(output[-30:]))
        return 1
    print(f"OK: {len(compiled)} block(s) compile ({warnings} warning(s) not counted)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
