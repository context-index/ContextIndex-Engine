<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Contributing to ContextIndex Engine

Use the [issue forms](https://github.com/context-index/ContextIndex-Engine/issues/new/choose) for bugs, feature requests and questions. For vulnerabilities, follow the
[security policy](SECURITY.md). The [code of conduct](CODE_OF_CONDUCT.md) applies to issues, pull requests and reviews.

## Licence and contributor agreement

The engine is distributed under the [ContextIndex Engine Source Available License 1.0](LICENSE.md). It is source-available, **not an
OSI-approved licence**.

External contributions are merged only after every rights holder has accepted the
[Contributor Copyright Assignment Agreement](CONTRIBUTOR_ASSIGNMENT.md) (CCA). It transfers the transferable economic rights in an
accepted contribution to Husam Ebish at the moment it is merged. Opening a pull request transfers nothing.

1. Open the pull request. The CCA check comments with a link to the agreement and one sentence.
2. Read the agreement, then post that sentence as a separate comment, exactly as written. It names the version and the SHA-256 of the text.
3. Tell us about employers, clients, co-authors and third-party material that may own rights in the work. The check cannot see them.

The agreement for the engine is separate from the one of the ContextIndex repository: accepting one does not cover the other. While the CCA
check is not running, external contributions are not merged.

## Making a change

1. For larger changes, open an issue first.
2. Work on a branch and open a pull request into `main`. Nobody pushes to `main` directly.
3. Add tests. Store features belong in the contract tests of `ContextIndex.Engine.Testing`, so that every store is checked.
4. Declare new public members in the `PublicAPI.Unshipped.txt` of the package; the build fails otherwise. Every public member has an XML
   documentation comment.
5. A new dependency needs an entry in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Copyleft dependencies are not accepted.
   `natives.json` is updated with it ([how](docs/RELEASING.md#when-a-dependency-changed)).
6. Note user-visible changes in [CHANGELOG.md](CHANGELOG.md).

## Setup

Install the .NET SDK named in `global.json` and Python 3.11 or newer (for the licence header tool), then enable the Git hooks once per
clone:

```
git config core.hooksPath scripts/git-hooks
```

| Hook | What it does |
|---|---|
| `pre-commit` | adds the four-line licence header to staged files that lack it |
| `commit-msg` | removes tool attribution lines from the commit message |

```
dotnet build ContextIndex.Engine.slnx
dotnet test --solution ContextIndex.Engine.slnx
bash scripts/check-headers.sh
python3 scripts/check-public-api.py
```

A new public type or member needs its line in `PublicAPI.Unshipped.txt` of the project (the build fails otherwise; the code fix of the IDE
adds it). What counts as a breaking change is in [docs/API-COMPATIBILITY.md](docs/API-COMPATIBILITY.md).

Files that cannot carry a comment are listed in `REUSE.toml`. `pipx run reuse lint` checks the licence data. Maintainers: the release
steps are in [docs/PUBLISHING.md](docs/PUBLISHING.md), the checks in [docs/RELEASING.md](docs/RELEASING.md).
