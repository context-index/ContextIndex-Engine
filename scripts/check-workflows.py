# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Workflow policy check (no dependencies):
- every action is pinned to a full commit SHA with a version comment, and every workflow declares top-level permissions;
- no workflow runs on self-hosted runners: code from pull requests must never reach a machine that keeps state;
- no workflow uses workflow_run or pull_request_target, with one exception: cla.yml (the contributor agreement check) may use
  pull_request_target while it has exactly one pinned action step and no checkout, run step or reference to the pull request's head;
- write permissions are limited to the scopes in WRITE_SCOPES; release.yml starts only from tags, and its one write scope is id-token in
  the protected environment nuget.org;
- cla.yml names the version and the SHA-256 of CONTRIBUTOR_ASSIGNMENT.md.
Usage: python3 scripts/check-workflows.py"""
import hashlib
import pathlib
import re
import sys

repository = pathlib.Path(__file__).resolve().parent.parent
root = repository / ".github" / "workflows"
errors = []
uses = re.compile(r"^\s*(?:-\s*)?uses:\s*([^\s#]+)\s*(#.*)?$")
any_write = re.compile(r"^\s*([a-z-]+):\s*write\b", re.MULTILINE)
CLA_ACTION = re.compile(r"contributor-assistant/github-action@[0-9a-f]{40}")
WRITE_SCOPES = {
    "cla.yml": {"actions", "pull-requests", "statuses"},
    "codeql.yml": {"security-events"},
    "release.yml": {"id-token"},
}


def jobs_of(text):
    """Splits the 'jobs:' section into {job id: text of the job} (jobs are indented by two spaces)."""
    section = text.split("\njobs:\n", 1)
    if len(section) < 2:
        return {}
    parts = re.split(r"^  ([A-Za-z_][\w-]*):[ \t]*$", section[1], flags=re.MULTILINE)
    return {parts[i]: parts[i + 1] for i in range(1, len(parts) - 1, 2)}


def cla_exception_problems(name, code):
    """Why a workflow may NOT use pull_request_target (empty list: the narrow cla.yml exception applies).
    The exception holds only while the workflow can never fetch or execute code from the pull request."""
    if name != "cla.yml":
        return ["only cla.yml may use it (contributor agreement check)"]
    problems = []
    trigger = code.split("\npermissions:", 1)[0]
    events = set(re.findall(r"^  ([A-Za-z_]+):", trigger.split("\non:", 1)[-1], re.MULTILINE))
    if not events <= {"issue_comment", "pull_request_target"}:
        problems.append(f"only the triggers issue_comment and pull_request_target are allowed, found {sorted(events)}")
    if "actions/checkout" in code:
        problems.append("it must not use actions/checkout")
    if re.search(r"^\s*(?:-\s*)?run:", code, re.MULTILINE):
        problems.append("it must not have run steps")
    if re.search(r"github\.(event\.pull_request\.head|head_ref)|merge_commit_sha", code):
        problems.append("it must not reference the pull request's head")
    if re.search(r"contents:\s*write", code):
        problems.append("it must not have contents: write")
    if len(jobs_of(code)) != 1:
        problems.append("it must have exactly one job")
    if any(value.strip() != "ubuntu-latest" for value in re.findall(r"^\s*runs-on:(.*)$", code, re.MULTILINE)):
        problems.append("it must run on ubuntu-latest")
    steps = re.findall(r"^\s*-\s+(?:name|uses|run|id|if|with|env):", code, re.MULTILINE)
    actions = [m.group(1) for m in (uses.match(line) for line in code.splitlines()) if m]
    if len(steps) != 1 or len(actions) != 1 or not CLA_ACTION.fullmatch(actions[0]):
        problems.append("it must have exactly one step: contributor-assistant/github-action pinned to a commit SHA")
    return problems


def agreement_problems(code):
    """The acceptance sentence must name the current agreement text."""
    text = (repository / "CONTRIBUTOR_ASSIGNMENT.md").read_bytes().replace(b"\r\n", b"\n")
    version = re.search(rb"\*\*Version:\*\* (\d+\.\d+)", text).group(1).decode()
    sentence = f"Agreement {version} (SHA-256 {hashlib.sha256(text).hexdigest()}) and I hereby accept it."
    problems = []
    if code.count(sentence) != 2:
        problems.append("the acceptance sentence (in 'if' and in custom-pr-sign-comment) does not name the current agreement and its hash")
    if f"signatures/engine-cca-{version}/" not in code:
        problems.append("the signatures folder is not the one of the current agreement version")
    return problems


def release_problems(code):
    problems = []
    trigger = code.split("\npermissions:", 1)[0]
    if re.search(r"\b(branches|pull_request|schedule|workflow_dispatch)\b", trigger) or "tags:" not in trigger:
        problems.append("it must start only from tags")
    for job, body in jobs_of(code).items():
        if any_write.search(body) and not (
                "    environment: nuget.org\n" in body and "vars.NUGET_PUBLISH_ENABLED == 'true'" in body and "actions/checkout" not in body):
            problems.append(f"job '{job}' has write permissions outside the guarded environment nuget.org")
    if "secrets." in code:
        problems.append("it must not use stored secrets")
    return problems


for workflow in sorted(root.glob("*.y*ml")):
    text = workflow.read_text(encoding="utf-8")
    code = "\n".join(line for line in text.splitlines() if not line.lstrip().startswith("#")) + "\n"
    if not re.search(r"^permissions:", text, re.MULTILINE):
        errors.append(f"{workflow.name}: no top-level 'permissions:' (default token permissions are too broad)")
    for number, line in enumerate(text.splitlines(), 1):
        match = uses.match(line)
        if not match:
            continue
        target, comment = match.groups()
        if not re.fullmatch(r"[\w.-]+/[\w./-]+@[0-9a-f]{40}", target):
            errors.append(f"{workflow.name}:{number}: '{target}' is not pinned to a full commit SHA")
        elif not comment or not re.search(r"v\d", comment):
            errors.append(f"{workflow.name}:{number}: pinned action without a '# vX.Y.Z' comment")
    if "self-hosted" in code:
        errors.append(f"{workflow.name}: self-hosted runners are not allowed")
    if re.search(r"\bworkflow_run\b", code):
        errors.append(f"{workflow.name}: workflow_run runs untrusted code with privileges and is not allowed")
    if re.search(r"\bpull_request_target\b", code):
        for problem in cla_exception_problems(workflow.name, code):
            errors.append(f"{workflow.name}: pull_request_target runs with the repository's privileges; {problem}")
    extra = set(any_write.findall(code)) - WRITE_SCOPES.get(workflow.name, set())
    if extra or re.search(r"write-all", code):
        errors.append(f"{workflow.name}: write permissions {sorted(extra)} are not allowed (WRITE_SCOPES)")
    if workflow.name == "cla.yml":
        errors.extend(f"cla.yml: {problem}" for problem in agreement_problems(code))
    if workflow.name == "release.yml":
        errors.extend(f"release.yml: {problem}" for problem in release_problems(code))
for error in errors:
    print("ERROR:", error)
if errors:
    sys.exit(1)
print(f"{len(list(root.glob('*.y*ml')))} workflows OK")
