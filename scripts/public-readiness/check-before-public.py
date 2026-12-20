# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Everything that can be checked in files before the repository becomes public, in one command. Prints PASS or FAIL per check and changes
nothing. It does not contact GitHub; the settings there are in README.md next to this script. Needs git, Python 3.11, the .NET SDK and
`reuse` (pipx install reuse). gitleaks is used too when it is installed.

ENGINE_PRIVATE_NAMES must hold the private names, separated by commas or lines; without it the check of the names fails.

Usage: python3 scripts/public-readiness/check-before-public.py [--report FILE.md] [--secrets NAME,NAME]
  --report   the history scan also writes its findings to this file
  --secrets  the secrets that exist in the repository settings (only names), so that workflows may use them
Exit code: 0 all checks passed, 1 at least one failed."""
import argparse
import concurrent.futures
import importlib.util
import json
import os
import pathlib
import re
import shutil
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent
REPOSITORY = HERE.parents[1]
REPOSITORY_URL = "https://github.com/context-index/ContextIndex-Engine"
AUTHORS = "Husam Ebish"

REQUIRED_FILES = (
    "README.md", "LICENSE.md", "LICENSES/LicenseRef-ContextIndex-Engine-1.0.md", "REUSE.toml", "THIRD-PARTY-NOTICES.md", "CHANGELOG.md",
    "SECURITY.md", "CONTRIBUTING.md", "CONTRIBUTOR_ASSIGNMENT.md", "CODE_OF_CONDUCT.md", "AGENTS.md", ".gitattributes", ".github/CODEOWNERS",
    ".github/pull_request_template.md", ".github/dependabot.yml", ".github/ISSUE_TEMPLATE/bug.yml", ".github/ISSUE_TEMPLATE/feature.yml",
    ".github/ISSUE_TEMPLATE/config.yml", ".github/workflows/ci.yml", ".github/workflows/cla.yml", ".github/workflows/codeql.yml",
    ".github/workflows/publish-nuget.yml")
PLACEHOLDER = re.compile(r"\bTODO\b|\bTBD\b|\[INSERT|\bFIXME\b")
GIT_ATTRIBUTES = ("*.md linguist-documentation", "*.mdx linguist-documentation", "docs/** linguist-documentation",
                  "docs-site/** linguist-documentation", "*.md linguist-detectable=false")
# Secrets a workflow handles by itself when they are missing.
OPTIONAL_SECRETS = {"GITHUB_TOKEN": "always there", "ENGINE_PRIVATE_NAMES": "scripts/check-private-names.sh warns and passes without it"}
PROPERTIES = ("PackageId", "PackageVersion", "Authors", "Description", "RepositoryUrl", "RepositoryType", "PackageProjectUrl",
              "PackageLicenseExpression", "PackageLicenseFile", "PackageReadmeFile", "PackageIcon", "PackageTags")


def load_scanner():
    specification = importlib.util.spec_from_file_location("scan_history", HERE / "scan-history.py")
    module = importlib.util.module_from_spec(specification)
    sys.modules["scan_history"] = module
    specification.loader.exec_module(module)
    return module


scanner = load_scanner()


def run(*command):
    """(exit code, output) of a command in the repository."""
    environment = os.environ | {"MSBUILDDISABLENODEREUSE": "1", "DOTNET_CLI_USE_MSBUILD_SERVER": "0", "DOTNET_NOLOGO": "1", "PYTHONIOENCODING": "utf-8"}
    result = subprocess.run(command, cwd=REPOSITORY, env=environment, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    return result.returncode, result.stdout.decode("utf-8", "replace").strip()


def command_problems(*command):
    code, output = run(*command)
    return [] if code == 0 else [line for line in output.splitlines() if line.strip()][-15:] or [f"exit code {code}"]


def git_lines(*arguments):
    return [item for item in scanner.git(*arguments, "-z", repository=REPOSITORY).decode("utf-8", "replace").split("\0") if item]


# ---- The checks: each returns its problems, an empty list means PASS.

def check_state():
    """What is checked is what becomes public: a clean working tree on the commit of origin/main."""
    problems = []
    if scanner.git("status", "--porcelain", repository=REPOSITORY).strip():
        problems.append("the working tree has uncommitted changes")
    code, main = run("git", "rev-parse", "--verify", "--quiet", "origin/main")
    if code != 0 or main != run("git", "rev-parse", "HEAD")[1]:
        problems.append("HEAD is not origin/main; the default branch is what visitors see")
    return problems


def check_history(report=None):
    command = [sys.executable, str(HERE / "scan-history.py"), *(["--report", str(report.resolve())] if report else [])]
    code, output = run(*command)
    return [] if code == 0 else output.splitlines()


def check_gitleaks():
    return command_problems("gitleaks", "git", ".", "--redact", "--no-banner", "--exit-code", "1", "--log-opts=--all")


def check_files(root=REPOSITORY):
    problems = []
    for name in REQUIRED_FILES:
        path = root / name
        if not path.is_file():
            problems.append(f"{name} is missing")
            continue
        for number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
            if PLACEHOLDER.search(line):
                problems.append(f"{name}:{number} has an open placeholder")
    return problems


def check_names(names):
    """Tracked and new files of the working tree; the history scan covers everything committed."""
    if not names:
        return ["ENGINE_PRIVATE_NAMES is not set, so nothing was looked for"]
    pattern = scanner.name_pattern(names)
    problems = []
    for name in git_lines("ls-files", "--cached", "--others", "--exclude-standard"):
        path = REPOSITORY / name
        shown = pattern.sub("(hidden)", name)
        if pattern.search(name):
            problems.append(f"{shown}: a private name is in the path")
        if path.is_file():
            match = pattern.search(text := scanner.decode(path.read_bytes())[0])
            if match:
                problems.append(f"{shown}:{text.count(chr(10), 0, match.start()) + 1}: a private name is in the file")
    return problems


def check_gitattributes(root=REPOSITORY):
    lines = {" ".join(line.split()) for line in (root / ".gitattributes").read_text(encoding="utf-8").splitlines()}
    return [f"the line '{line}' is missing" for line in GIT_ATTRIBUTES if line not in lines]


def secret_problems(name, text, configured=()):
    """Secrets that a workflow uses although they do not exist and nothing switches the job off."""
    code = "\n".join(line for line in text.splitlines() if not line.lstrip().startswith("#")) + "\n"
    head, *rest = code.split("\njobs:\n", 1)
    parts = re.split(r"^  ([A-Za-z_][\w-]*):[ \t]*$", rest[0], flags=re.MULTILINE) if rest else [""]
    problems = []
    for job, body in [("(workflow)", head), *zip(parts[1::2], parts[2::2])]:
        condition = re.search(r"^    if:(.*(?:\n      +.*)*)", body, re.MULTILINE)
        switched = condition is not None and re.search(r"vars\.\w+ == 'true'(?! \|\|)", condition[1]) is not None
        used = set(re.findall(r"\bsecrets\.(\w+)", body)) | set(re.findall(r"\bsecrets\[['\"](\w+)['\"]\]", body))
        for secret in sorted(used - OPTIONAL_SECRETS.keys() - set(configured)):
            if not switched:
                problems.append(f"{name}: job '{job}' needs the secret {secret}, and no repository variable switches the job off")
    return problems


def check_workflows(configured):
    problems = command_problems(sys.executable, "scripts/check-workflows.py")
    for workflow in sorted((REPOSITORY / ".github" / "workflows").glob("*.y*ml")):
        problems += secret_problems(workflow.name, workflow.read_text(encoding="utf-8"), configured)
    return problems


def metadata_problems(project, values, packed):
    """Problems of the evaluated package properties of one project; packed: the file names it puts into the package."""
    expected = {"PackageId": project, "Authors": AUTHORS, "RepositoryUrl": REPOSITORY_URL, "RepositoryType": "git", "PackageProjectUrl": REPOSITORY_URL}
    problems = [f"{project}: {name} is '{values[name]}', not '{value}'" for name, value in expected.items() if values[name] != value]
    problems += [f"{project}: {name} is empty" for name in ("PackageVersion", "Description", "PackageTags", "PackageReadmeFile", "PackageIcon") if not values[name]]
    if values["Description"] == "Package Description":
        problems.append(f"{project}: Description is the default of the SDK")
    # The licence is not on the SPDX list, and NuGet accepts only listed licences as an expression: the package carries the file.
    if values["PackageLicenseExpression"] or values["PackageLicenseFile"] != "LICENSE.md":
        problems.append(f"{project}: the licence must be the file LICENSE.md, without a licence expression")
    problems += [f"{project}: {values[name]} ({name}) is not packed"
                 for name in ("PackageLicenseFile", "PackageReadmeFile", "PackageIcon") if values[name] and values[name] not in packed]
    return problems


def project_metadata(project):
    code, output = run("dotnet", "msbuild", str(project), "-nodeReuse:false", f"-getProperty:{','.join(('IsPackable', *PROPERTIES))}", "-getItem:None")
    if code != 0:
        return [f"{project.stem}: cannot be evaluated: {output.splitlines()[-1] if output else code}"]
    data = json.loads(output[output.index("{"):])
    if data["Properties"]["IsPackable"].lower() != "true":
        return [f"{project.stem}: is under src but not packable"]
    packed = {item["Filename"] + item["Extension"] for item in data["Items"]["None"]
              if item.get("Pack", "").lower() == "true" and pathlib.Path(item["FullPath"]).is_file()}
    return metadata_problems(project.stem, data["Properties"], packed)


def check_metadata():
    projects = sorted((REPOSITORY / "src").glob("*/*.csproj"))
    if not projects:
        return ["no project under src"]
    # Each evaluation is its own process: few at a time, so that the computer stays usable.
    with concurrent.futures.ThreadPoolExecutor(3) as pool:
        return [problem for problems in pool.map(project_metadata, projects) for problem in problems]


def check_licence():
    """The same as scripts/check-headers.sh, without a shell, so that it also runs on Windows."""
    problems = command_problems(sys.executable, "tools/release/licence_headers.py", "--check")
    if (REPOSITORY / "LICENSE.md").read_bytes() != (REPOSITORY / "LICENSES" / "LicenseRef-ContextIndex-Engine-1.0.md").read_bytes():
        problems.append("LICENSE.md and its copy in LICENSES/ differ")
    if shutil.which("reuse"):
        return problems + command_problems("reuse", "lint", "--quiet")
    if importlib.util.find_spec("reuse"):
        return problems + command_problems(sys.executable, "-m", "reuse", "lint", "--quiet")
    return [*problems, "reuse is not installed, so the REUSE data was not checked (pipx install reuse)"]


def check_script_tests():
    return command_problems(sys.executable, "-m", "unittest", "discover", "-s", "scripts/tests")


def main():
    parser = argparse.ArgumentParser(description="Runs all checks before the repository becomes public.")
    parser.add_argument("--report", type=pathlib.Path)
    parser.add_argument("--secrets", default="")
    arguments = parser.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")
    configured = {name.strip() for name in arguments.secrets.split(",") if name.strip()}
    names = scanner.words("ENGINE_PRIVATE_NAMES")
    checks = [
        ("clean checkout of main", check_state),
        ("history: secrets, names, personal data, large files", lambda: check_history(arguments.report)),
        ("files of a public repository, without placeholders", check_files),
        ("private names in the working tree", lambda: check_names(names)),
        (".gitattributes: documentation is not code", check_gitattributes),
        ("workflow policy and secrets", lambda: check_workflows(configured)),
        ("package metadata", check_metadata),
        ("licence headers and REUSE data", check_licence),
        ("tests of the scripts", check_script_tests),
    ]
    if shutil.which("gitleaks"):
        checks.insert(2, ("history: gitleaks", check_gitleaks))
    failed = 0
    for title, check in checks:
        try:
            problems = check()
        except Exception as error:  # a check that cannot run has not passed
            problems = [f"the check could not run: {type(error).__name__}: {error}"]
        print(f"{'FAIL' if problems else 'PASS'}  {title}", flush=True)
        for problem in problems:
            print(f"      {problem}")
        failed += bool(problems)
    if not shutil.which("gitleaks"):
        print("NOTE  gitleaks is not installed; CI runs it over the whole history")
    others = [ref for ref in scanner.git("for-each-ref", "--format=%(refname:lstrip=3)", "refs/remotes/origin", repository=REPOSITORY).decode().split()
              if ref not in ("HEAD", "main")]
    if others:
        print(f"NOTE  {len(others)} other branches on origin become public too")
    print(f"{len(checks) - failed} of {len(checks)} checks passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
