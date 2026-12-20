# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""History scan before the repository becomes public: every version of every file on every branch and tag, the file paths, the commit and
tag messages, the author data and the ref names. Read-only, no network, no dependencies.

Looks for secrets, private names, e-mail addresses, paths of a developer's machine, machine names, private network addresses, tool
attribution lines in commit messages, and large files. The output shows commit, path, line and rule, and of the match only its first four
characters; of a private name it shows nothing.

Private names come from the environment variable ENGINE_PRIVATE_NAMES (separated by commas or lines), machine names from
ENGINE_MACHINE_NAMES; the name of this computer is always added. Neither list is ever written to a file.

A finding that a person has looked at and accepted is listed in accepted-findings.json next to this script, with its id and the reason.
Private names and tokens of a known form cannot be accepted: replace a fake token in a test with one that does not look real.

Usage: python3 scripts/public-readiness/scan-history.py [--report FILE.md] [--require-names]
Exit code: 0 no open finding, 1 open findings, 2 the scan could not run."""
import argparse
import dataclasses
import hashlib
import json
import math
import os
import pathlib
import re
import socket
import subprocess
import sys

REPOSITORY = pathlib.Path(__file__).resolve().parents[2]
ACCEPTED = pathlib.Path(__file__).resolve().with_name("accepted-findings.json")
LARGE_FILE = 1024 * 1024
LARGE_BINARY = 200 * 1024
NAME_RULES = ("private-name", "machine-name")
# Rules that also match test data and harmless text.
ACCEPTABLE_SECRETS = ("connection-string", "url-credentials", "assigned-secret")

# Rules that always mean a credential. A named group "value" is the secret part; without it the whole match is.
SECRET_RULES = {
    "private-key": r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----",
    "github-token": r"\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,})",
    "cloudflare-token": r"\bcfut_[A-Za-z0-9_-]{20,}",
    "huggingface-token": r"\bhf_[A-Za-z0-9]{30,}",
    "stripe-key": r"\b(?:sk|rk|pk)_(?:live|test)_[A-Za-z0-9]{16,}",
    "ai-service-key": r"\bsk-[A-Za-z0-9_-]{32,}",
    "aws-key": r"\b(?:AKIA|ASIA)[A-Z0-9]{16}\b",
    "google-key": r"\bAIza[A-Za-z0-9_-]{35}",
    "slack-token": r"\bxox[abeoprs]-[A-Za-z0-9-]{10,}",
    "npm-token": r"\bnpm_[A-Za-z0-9]{36}\b",
    "nuget-key": r"\boy2[a-z0-9]{43}\b",
    "azure-key": r"(?i)\b(?:AccountKey|SharedAccessKey)=(?P<value>[A-Za-z0-9+/]{30,}={0,2})",
    "json-web-token": r"\beyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}",
    "connection-string": r"(?i)(?:^|[;\"'\s])(?:password|pwd)\s*=\s*(?P<value>(?!\w+\()[^;\"'\s{}$<>]{3,})\s*(?=[;\"'])",
    "url-credentials": r"(?i)\b[a-z][a-z0-9+.-]*://[^\s/:@\"'{}<>]+:(?P<value>[^\s/@\"'{}<>]{3,})@",
}
# A quoted value assigned to something that is named like a credential; reported when the value looks random.
ASSIGNMENT = re.compile(r"(?i)[\w.-]*(?:password|passwd|secret|token|api[_-]?key|access[_-]?key|credential)[\w.-]*[\"']?\s*(?:=>|:=|=|:)\s*"
                        r"[\"'](?P<value>[^\"'\s]{12,})[\"']")
PERSONAL_RULES = {
    "email-address": r"(?<![\w.+-])[A-Za-z0-9][\w.+-]*@(?:[A-Za-z0-9-]+\.)+[A-Za-z]{2,}\b",
    "user-path": r"(?i)(?:\b[a-z]:[\\/]{1,2}users[\\/]{1,2}|(?<![\w.])/(?:home|users)/|/mnt/[a-z]/users/)(?P<value>[\w.-]+)",
    "absolute-path": r"(?<![\w/\\:.])[D-Zd-z]:(?:\\{1,2}|/)(?!/)(?P<value>[\w.-]{2,})",
    "private-address": r"(?<![\d.])(?:10\.\d{1,3}|192\.168|172\.(?:1[6-9]|2\d|3[01]))\.\d{1,3}\.\d{1,3}(?![\d.])",
    "internal-host": r"(?i)(?<![\w.-])[a-z][a-z0-9-]*\.(?:lan|internal|corp|intranet)\b(?![\w(-])",
}
ATTRIBUTION = re.compile(r"(?im)^(?:co-authored-by:|claude-session:|.*generated with \[?claude).*")
BOT_MAIL = re.compile(r"(?i)(?:@users\.noreply\.github\.com|^(?:noreply|support)@github\.com|@(?:[\w-]+\.)*example(?:\.(?:com|org|net))?|\.(?:example|test|invalid))$")
PLACEHOLDER_USERS = {"me", "user", "users", "username", "you", "name", "runner", "public", "default", "someone", "tester", "alice", "bob"}


@dataclasses.dataclass
class Finding:
    rule: str
    commit: str
    path: str
    line: int
    value: str = dataclasses.field(repr=False)
    versions: int = 1
    current: bool = False

    @property
    def id(self):
        """Stable id of rule, path and value. None for what must not be accepted; the id of a private name could be guessed back."""
        if not self.acceptable:
            return None
        return hashlib.sha256(f"{self.rule}|{self.path}|{self.value}".encode()).hexdigest()[:12]

    @property
    def acceptable(self):
        return self.rule in PERSONAL_RULES or self.rule in ACCEPTABLE_SECRETS or self.rule in ("large-file", "attribution-line")

    @property
    def shown(self):
        if self.rule in NAME_RULES:
            return "(hidden)"
        return self.value if self.rule == "large-file" else self.value[:4] + "..."


def words(variable):
    return [word.strip() for word in re.split(r"[,\n]", os.environ.get(variable, "")) if word.strip()]


def name_pattern(names, whole_word=False):
    if not names:
        return None
    joined = "|".join(re.escape(name) for name in sorted(names, key=len, reverse=True))
    return re.compile(rf"(?<![\w-])(?:{joined})(?![\w-])" if whole_word else joined, re.IGNORECASE)


def entropy(value):
    return -sum(n / len(value) * math.log2(n / len(value)) for n in (value.count(c) for c in set(value)))


def looks_random(value):
    return entropy(value) >= 3.5 and re.search(r"\d", value) is not None and re.search(r"[A-Za-z]", value) is not None \
        and not re.search(r"[{}$<>()\\]|\.\.\.|example|placeholder", value, re.IGNORECASE)


class Scanner:
    def __init__(self, private_names=(), machine_names=()):
        self.rules = [(name, re.compile(rule, re.MULTILINE)) for name, rule in (SECRET_RULES | PERSONAL_RULES).items()]
        self.private = name_pattern(private_names)
        self.machines = name_pattern(machine_names, whole_word=True)

    def matches(self, text, binary=False):
        """(rule, value, offset) of everything found in a text. Of binary content only secrets and names are meaningful."""
        for name, rule in self.rules:
            if binary and name in PERSONAL_RULES:
                continue
            for match in rule.finditer(text):
                value = match.group("value") if "value" in rule.groupindex else match.group()
                if name == "email-address" and BOT_MAIL.search(value):
                    continue
                if name == "user-path" and value.lower() in PLACEHOLDER_USERS:
                    continue
                yield name, value, match.start()
        if not binary:
            for match in ASSIGNMENT.finditer(text):
                if looks_random(match["value"]):
                    yield "assigned-secret", match["value"], match.start()
        for name, rule in (("private-name", self.private), ("machine-name", self.machines)):
            if rule:
                for match in rule.finditer(text):
                    yield name, match.group().lower(), match.start()

    def hide(self, text):
        """Takes private names and machine names out of a path or ref name before it is printed."""
        for rule in (self.private, self.machines):
            text = rule.sub("(hidden)", text) if rule else text
        return text


def decode(content):
    """(text, is binary)"""
    for mark, encoding in ((b"\xff\xfe", "utf-16-le"), (b"\xfe\xff", "utf-16-be")):
        if content.startswith(mark):
            return content[2:].decode(encoding, "replace"), False
    if b"\0" in content[:8000]:
        return content.decode("latin-1"), True
    return content.decode("utf-8", "replace"), False


def git(*arguments, repository=REPOSITORY, data=None):
    return subprocess.run(["git", "-C", str(repository), *arguments], input=data, stdout=subprocess.PIPE, check=True).stdout


def file_versions(repository):
    """(blob, path) -> the first commit that has it; every commit of every ref is compared with every parent."""
    versions = {}
    log = git("log", "--all", "--reverse", "--topo-order", "--root", "-m", "--raw", "--no-abbrev", "--no-renames", "-z", "--format=%x01%H", repository=repository)
    commit, blob = None, None
    for field in log.split(b"\0"):
        field = field.lstrip(b"\n")
        if field.startswith(b"\x01"):
            commit, _, field = field[1:].partition(b"\n")
            commit = commit.decode()
        if field.startswith(b":"):
            modes_and_blobs = field.split(b" ")
            submodule = modes_and_blobs[1] == b"160000"
            blob = None if submodule else modes_and_blobs[3].decode()
        elif field and blob and blob.strip("0"):
            versions.setdefault((blob, field.decode("utf-8", "replace")), commit)
    return versions


def read_blobs(blobs, repository):
    process = subprocess.Popen(["git", "-C", str(repository), "cat-file", "--batch"], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
    with process:
        for blob in blobs:
            process.stdin.write(blob.encode() + b"\n")
            process.stdin.flush()
            header = process.stdout.readline().split()
            if len(header) != 3:
                raise RuntimeError(f"object {blob} cannot be read")
            content = process.stdout.read(int(header[2]))
            process.stdout.read(1)
            yield blob, content


def scan(repository=REPOSITORY, private_names=(), machine_names=()):
    """All findings, and what was scanned. The same value in several versions of a file is one finding with its first commit."""
    if git("rev-parse", "--is-shallow-repository", repository=repository).strip() == b"true":
        raise RuntimeError("the clone is shallow; fetch the whole history first")
    scanner = Scanner(private_names, machine_names)
    findings = {}

    def add(rule, commit, path, line, value, current=False):
        key = (rule, path, value)
        if key in findings:
            findings[key].versions += 1
            findings[key].current |= current
        else:
            findings[key] = Finding(rule, commit, path, line, value, 1, current)

    versions = file_versions(repository)
    places = {}
    for (blob, path), commit in versions.items():
        places.setdefault(blob, []).append((path, commit))
    tree = git("ls-tree", "-r", "-z", "HEAD", repository=repository).split(b"\0")
    current = {(entry.split(b"\t")[0].split()[2].decode(), entry.split(b"\t", 1)[1].decode("utf-8", "replace")) for entry in tree if entry}

    for blob, content in read_blobs(places, repository):
        text, binary = decode(content)
        found = {}
        for rule, value, offset in scanner.matches(text, binary):
            found.setdefault((rule, value), offset)
        if len(content) > (LARGE_BINARY if binary else LARGE_FILE):
            found[("large-file", f"{len(content) // 1024} KB")] = 0
        for (rule, value), offset in found.items():
            line = 0 if binary or rule == "large-file" else text.count("\n", 0, offset) + 1
            for path, commit in places[blob]:
                add(rule, commit, path, line, value, (blob, path) in current)

    first_commit = {}
    for (_, path), commit in versions.items():
        first_commit.setdefault(path, commit)
    current_paths = {path for _, path in current}
    for path, commit in first_commit.items():
        for rule, value, _ in scanner.matches(path):
            add(rule, commit, path, 0, value, path in current_paths)

    commits = [record.strip("\n") for record in
               git("log", "--all", "--format=%H%n%an <%ae>%n%cn <%ce>%n%B%x00", repository=repository).decode("utf-8", "replace").split("\0")]
    commits = [record for record in commits if record]
    for record in commits:
        commit, author, committer, message = (record.split("\n", 3) + [""])[:4]
        for place, text in (("(author)", f"{author}\n{committer}"), ("(commit message)", message)):
            for rule, value, _ in scanner.matches(text):
                add(rule, commit, place, 0, value)
        for match in ATTRIBUTION.finditer(message):
            add("attribution-line", commit, "(commit message)", 0, match.group())

    refs = git("for-each-ref", "--format=%(objectname) %(objecttype) %(refname)", repository=repository).decode("utf-8", "replace").splitlines()
    for target, kind, ref in (line.split(" ", 2) for line in refs):
        texts = [(f"(ref) {ref}", ref)]
        if kind == "tag":
            texts.append((f"(tag message) {ref}", git("cat-file", "tag", target, repository=repository).decode("utf-8", "replace")))
        for place, text in texts:
            for rule, value, _ in scanner.matches(text):
                add(rule, target, place, 0, value)

    for finding in findings.values():
        finding.path = scanner.hide(finding.path)
    scanned = {"refs": len(refs), "commits": len(commits), "file versions": len(versions)}
    return sorted(findings.values(), key=lambda f: (f.rule, f.path, f.line)), scanned


def load_accepted(path=ACCEPTED):
    entries = json.loads(path.read_text(encoding="utf-8"))["accepted"] if path.is_file() else []
    for entry in entries:
        if not entry.get("ids") or not entry.get("reason", "").strip():
            raise RuntimeError(f"{path.name}: every entry needs ids and a reason")
    return {identifier: entry["reason"] for entry in entries for identifier in entry["ids"]}


def table(findings):
    lines = ["| Rule | First commit | Path | Line | Match | Versions | In this tree | Id |", "|---|---|---|---|---|---|---|---|"]
    for f in findings:
        shown = f.shown.replace("|", "\\|").replace("`", "'").replace("\n", " ")
        path = f.path.replace("|", "\\|")
        lines.append(f"| {f.rule} | {f.commit[:9]} | {path} | {f.line or ''} | `{shown}` | {f.versions} | {'yes' if f.current else 'no'} | {f.id or 'cannot be accepted'} |")
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser(description="Scans the whole git history before the repository becomes public.")
    parser.add_argument("--report", type=pathlib.Path, help="also write the result to this Markdown file")
    parser.add_argument("--require-names", action="store_true", help="fail when ENGINE_PRIVATE_NAMES is not set")
    arguments = parser.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")
    names = words("ENGINE_PRIVATE_NAMES")
    if arguments.require_names and not names:
        print("ERROR: ENGINE_PRIVATE_NAMES is not set; private names were not looked for.")
        return 2
    try:
        accepted = load_accepted()
        findings, scanned = scan(private_names=names, machine_names={*words("ENGINE_MACHINE_NAMES"), socket.gethostname()})
    except (RuntimeError, ValueError, KeyError, subprocess.CalledProcessError) as error:
        print(f"ERROR: {error}")
        return 2
    opened = [f for f in findings if f.id not in accepted]
    output = ["Scanned: " + ", ".join(f"{count} {what}" for what, count in scanned.items()) + ".",
              f"Private names: {len(names)} looked for." if names else "Private names: NOT looked for (ENGINE_PRIVATE_NAMES is not set).",
              f"Findings: {len(opened)} open, {len(findings) - len(opened)} accepted."]
    unused = set(accepted) - {f.id for f in findings}
    if unused:
        output.append("Accepted entries without a finding: " + ", ".join(sorted(unused)) + ".")
    if opened:
        output += ["", table(opened)]
    text = "\n".join(output) + "\n"
    print(text, end="")
    if arguments.report:
        arguments.report.write_text("# History scan\n\n" + text, encoding="utf-8", newline="\n")
    return 1 if opened else 0


if __name__ == "__main__":
    sys.exit(main())
