# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Workflow policy check (no dependencies):
- every action is pinned to a full commit SHA with a version comment, and every workflow declares top-level permissions;
- no workflow triggered by pull_request or pull_request_target runs on self-hosted runners: code from pull requests must
  never reach a machine that keeps state. A workflow with no pull_request trigger at all (workflow_dispatch, push to a
  protected branch's own tag, schedule) may use a specific self-hosted runner label (SELF_HOSTED_ALLOWED_LABELS below),
  since nothing external can reach it there.
- no workflow uses workflow_run or pull_request_target, with one exception: cla.yml (the contributor agreement check) may use
  pull_request_target while it has exactly one pinned action step and no checkout, run step or reference to the pull request's head;
- write permissions are limited to the scopes in WRITE_SCOPES; publish-nuget.yml starts only from version tags or by hand, does nothing
  without the variable NUGET_PUBLISH_ENABLED except a rehearsal by hand, and its one write scope is id-token in the protected environment
  nuget, in a job that runs only for version tags;
- no script contains an expression with a value from outside (a branch name or a title could end the command): it goes through 'env';
- no checkout leaves its token in the repository folder, where every later step and tool could read it;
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
# The same keys in any notation of YAML: in quotation marks or inside { }.
any_uses = re.compile(r"""(?<![\w-])["']?uses["']?\s*:(?:\s|$)""")
any_write = re.compile(r"""(?<![\w-])["']?([a-z-]+)["']?\s*:\s*["']?write\b""")
script_key = re.compile(r"^(\s*(?:-\s+)?)(?:run|script):(.*)$")
odd_script_key = re.compile(r"""["'](?:run|script)["']\s*:|[{,]\s*(?:run|script)\s*:\s""")
expression = re.compile(r"\$\{\{(.*?)\}\}", re.DOTALL)
# Values that nobody outside the repository chooses.
SAFE_EXPRESSION = re.compile(r"(?:matrix\.[\w-]+|runner\.[\w-]+|github\.(?:sha|run_id|run_number|workspace|repository))")
CLA_ACTION = re.compile(r"contributor-assistant/github-action@[0-9a-f]{40}")
WRITE_SCOPES = {
    "cla.yml": {"actions", "pull-requests", "statuses"},
    "codeql.yml": {"security-events"},
    "publish-nuget.yml": {"id-token"},
}

# Runner labels a workflow with NO pull_request/pull_request_target trigger may use. workflow_dispatch and a tag push both
# need write access to the repository to trigger at all (unlike pull_request, triggerable by anyone who can open a PR, a
# fork included), so this is safe on a public repository too: the boundary is who can trigger the workflow, not whether
# the repository is public. Keep this list to runners actually provisioned and named in network-map.md.
SELF_HOSTED_ALLOWED_LABELS = {"zenbook-temp-linux"}


def jobs_of(text):
    """Splits the 'jobs:' section into {job id: text of the job} (jobs are indented by two spaces)."""
    section = text.split("\njobs:\n", 1)
    if len(section) < 2:
        return {}
    parts = re.split(r"^  ([A-Za-z_][\w-]*):[ \t]*$", section[1], flags=re.MULTILINE)
    return {parts[i]: parts[i + 1] for i in range(1, len(parts) - 1, 2)}


def indent_of(line):
    return len(line) - len(line.lstrip())


def block_behind(lines, start, indent):
    """The lines below lines[start] that are indented deeper than 'indent'."""
    block = []
    for line in lines[start + 1:]:
        if line.strip() and indent_of(line) <= indent:
            break
        block.append(line)
    return block


def script_problems(lines):
    """Expressions are replaced before the shell sees the script, so their text becomes a part of it."""
    for number, line in enumerate(lines, 1):
        match = script_key.match(line)
        if match:
            script = "\n".join([match.group(2), *block_behind(lines, number - 1, len(match.group(1)))])
            for found in expression.findall(script):
                if not SAFE_EXPRESSION.fullmatch(found.strip()):
                    yield f"{number}: the script contains '{found.strip()}'; pass the value through 'env'"
        elif odd_script_key.search(line):
            yield f"{number}: write the script as a plain 'run:' key, so that it can be checked"


def checkout_problems(lines):
    for number, line in enumerate(lines, 1):
        if not re.search(r"""uses:\s*["']?actions/checkout@""", line):
            continue
        first = number - 1
        while first > 0 and not (lines[first].lstrip().startswith("- ") and (first == number - 1 or indent_of(lines[first]) < indent_of(line))):
            first -= 1
        step = [lines[first], *block_behind(lines, first, indent_of(lines[first]))]
        if not any(re.fullmatch(r"\s*persist-credentials:\s*false\s*(#.*)?", part) for part in step):
            yield f"{number}: the checkout needs 'persist-credentials: false'"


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


# The exact conditions of the two jobs: a looser one could publish from a branch or before the owner switched publishing on.
PACK_CONDITION = "    if: vars.NUGET_PUBLISH_ENABLED == 'true' || github.event_name == 'workflow_dispatch'\n"
PUBLISH_CONDITION = ("    if: vars.NUGET_PUBLISH_ENABLED == 'true' && startsWith(github.ref, 'refs/tags/v') "
                     "&& !github.event.repository.private\n")


def publish_problems(code):
    """Why publish-nuget.yml could publish something that the owner did not release."""
    problems = []
    trigger = code.split("\npermissions:", 1)[0]
    events = set(re.findall(r"^  ([A-Za-z_]+):", trigger.split("\non:", 1)[-1], re.MULTILINE))
    if events != {"push", "workflow_dispatch"} or not re.search(r"^  push:\n    tags: \[\"v\*\"\]\n  workflow_dispatch:\s*\Z", trigger, re.MULTILINE):
        problems.append("it must start only from version tags (v*) and by hand, without inputs")
    for job, body in jobs_of(code).items():
        if any_write.search(body):
            if not ("    environment: nuget\n" in body and PUBLISH_CONDITION in body and "actions/checkout" not in body):
                problems.append(f"job '{job}' has write permissions without the environment nuget, its exact condition, or with a checkout")
        elif PACK_CONDITION not in body:
            problems.append(f"job '{job}' must do nothing for a tag until NUGET_PUBLISH_ENABLED is 'true'")
        elif "nuget push" in body:
            problems.append(f"job '{job}' must not push packages")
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
            if not line.lstrip().startswith("#") and any_uses.search(line):
                errors.append(f"{workflow.name}:{number}: write 'uses: owner/action@<commit SHA> # vX.Y.Z' on one line; this is not pinned")
            continue
        target, comment = match.groups()
        if not re.fullmatch(r"[\w.-]+/[\w./-]+@[0-9a-f]{40}", target):
            errors.append(f"{workflow.name}:{number}: '{target}' is not pinned to a full commit SHA")
        elif not comment or not re.search(r"v\d", comment):
            errors.append(f"{workflow.name}:{number}: pinned action without a '# vX.Y.Z' comment")
    plain = ["" if line.lstrip().startswith("#") else line for line in text.splitlines()]
    errors.extend(f"{workflow.name}:{problem}" for problem in [*script_problems(plain), *checkout_problems(plain)])
    if "self-hosted" in code:
        has_pr_trigger = re.search(r"\bpull_request\b|\bpull_request_target\b", code) is not None
        labels_used = set(re.findall(r"runs-on:\s*\[([^\]]*)\]", code))
        labels_used = {label.strip() for group in labels_used for label in group.split(",")}
        unknown = (labels_used & {"self-hosted"} and labels_used - SELF_HOSTED_ALLOWED_LABELS - {"self-hosted", "Linux", "X64", "linux", "x64"})
        if has_pr_trigger:
            errors.append(f"{workflow.name}: self-hosted runners are not allowed on a workflow with a pull_request trigger")
        elif unknown:
            errors.append(f"{workflow.name}: self-hosted runner label(s) {sorted(unknown)} are not in SELF_HOSTED_ALLOWED_LABELS")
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
    if workflow.name == "publish-nuget.yml":
        errors.extend(f"publish-nuget.yml: {problem}" for problem in publish_problems(code))
for error in errors:
    print("ERROR:", error)
if errors:
    sys.exit(1)
print(f"{len(list(root.glob('*.y*ml')))} workflows OK")
