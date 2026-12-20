# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Builds and runs every project of samples/ and checks what it prints against the "Expect" block of its README.

The "Expect" block is a list of lines. A line must appear in the output of the sample, in the same order. A line that ends with `...`
only has to match up to that point (the sample cuts long texts there). Nothing else is compared, so a sample may print more.
SemanticSearch needs a model folder you provide: without the environment variable CONTEXTINDEX_SAMPLE_MODELS (a folder that holds
`multilingual-e5-small`) it is only run without arguments, to check the usage text and the exit code 2 its README promises.

Usage: python3 scripts/run-samples.py [--no-build] [--keep] [sample names...]
  --no-build  run what is built already
  --keep      keep bin and obj of the samples (default: delete them afterwards)
Runs on this machine only, with no network. Exit code 0 when every sample builds and prints what its README expects."""
from __future__ import annotations

import os
import pathlib
import re
import shutil
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
SAMPLES = ROOT / "samples"
TIMEOUT_SECONDS = 600
SEMANTIC = "SemanticSearch"


def expected_lines(readme: pathlib.Path) -> list[str]:
    """The lines of the fenced block that follows `**Expect:**` (none when the README has no such block)."""
    lines = readme.read_text(encoding="utf-8").splitlines()
    for index, line in enumerate(lines):
        if line.startswith("**Expect:**"):
            for start in range(index + 1, len(lines)):
                if lines[start].startswith("```"):
                    end = start + 1
                    while end < len(lines) and not lines[end].startswith("```"):
                        end += 1
                    return [text.rstrip() for text in lines[start + 1:end] if text.strip()]
                if lines[start].strip():
                    break
    return []


def missing(expected: list[str], output: str) -> list[str]:
    """The expected lines that do not appear, in order, in the output."""
    actual = [line.rstrip() for line in output.splitlines()]
    position = 0
    absent = []
    for wanted in expected:
        prefix = wanted[:-3] if wanted.endswith("...") else None
        for candidate in range(position, len(actual)):
            line = actual[candidate].strip()
            if (prefix is not None and line.startswith(prefix.strip())) or (prefix is None and line == wanted.strip()):
                position = candidate + 1
                break
        else:
            absent.append(wanted)
    return absent


def run(command: list[str], timeout: int = TIMEOUT_SECONDS) -> subprocess.CompletedProcess:
    environment = dict(os.environ, DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", PYTHONIOENCODING="utf-8")
    return subprocess.run(command, capture_output=True, text=True, encoding="utf-8", errors="replace", cwd=ROOT, timeout=timeout, env=environment)


def main() -> int:
    flags = {a for a in sys.argv[1:] if a.startswith("--")}
    names = [a for a in sys.argv[1:] if not a.startswith("--")]
    samples = sorted(p for p in SAMPLES.iterdir() if (p / f"{p.name}.csproj").exists())
    if names:
        samples = [p for p in samples if p.name in names]
    failures = 0
    for sample in samples:
        project = str(sample / f"{sample.name}.csproj")
        if "--no-build" not in flags:
            built = run(["dotnet", "build", project, "-c", "Release", "-m:2", "-nodeReuse:false", "-p:UseSharedCompilation=false", "-nologo", "-v:q", "-clp:NoSummary"])
            if built.returncode != 0:
                print(f"FAIL {sample.name}: build failed\n{built.stdout[-3000:]}{built.stderr[-1000:]}")
                failures += 1
                continue
        arguments: list[str] = []
        if sample.name == SEMANTIC:
            models = os.environ.get("CONTEXTINDEX_SAMPLE_MODELS")
            if models and (pathlib.Path(models) / "multilingual-e5-small").is_dir():
                arguments = [models]
        result = run(["dotnet", "run", "--no-build", "-c", "Release", "--project", project, "--", *arguments])
        output = result.stdout
        if sample.name == SEMANTIC and not arguments:
            ok = result.returncode == 2 and bool(output.strip() or result.stderr.strip())
            print(f"{'ok  ' if ok else 'FAIL'} {sample.name}: no model folder, usage printed, exit code {result.returncode} (2 expected); the run with a model is skipped")
            failures += 0 if ok else 1
            continue
        expected = expected_lines(sample / "README.md")
        absent = missing(expected, output)
        if result.returncode != 0 or absent or (not expected and sample.name != SEMANTIC):
            failures += 1
            print(f"FAIL {sample.name}: exit code {result.returncode}, {len(expected)} expected line(s), {len(absent)} missing")
            for line in absent:
                print(f"     missing: {line}")
            print("     output:\n" + "\n".join("       " + line for line in output.splitlines()[:40]))
            print(result.stderr[-1500:])
        else:
            print(f"ok   {sample.name}: exit code 0, {len(expected) or 'no'} expected line(s) found")
    if "--keep" not in flags:
        for sample in samples:
            for folder in ("bin", "obj"):
                shutil.rmtree(sample / folder, ignore_errors=True)
    print(f"{len(samples) - failures} of {len(samples)} sample(s) ok")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
