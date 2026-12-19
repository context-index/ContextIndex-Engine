<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Releasing

Packages are published to nuget.org only by the workflow `release.yml`, started by a version tag that the maintainer pushes.

## Before the tag

1. `VersionPrefix` and `VersionSuffix` in `Directory.Build.props` are the new version. All packages share it.
2. `CHANGELOG.md` has the version with its date, and "Index rebuild required" when the index format changed.
3. The entries of `PublicAPI.Unshipped.txt` move to `PublicAPI.Shipped.txt` in every package.
4. From the second release on, `PackageValidationBaselineVersion` in `src/Directory.Build.props` is the last released version.
5. CI is green on `main`.

## The release

```
git tag v0.1.0-preview.1 <commit on main>
git push origin v0.1.0-preview.1
```

The workflow checks that the tag matches the version and that the commit is on `main`, builds, tests, packs, and checks the packages with
`scripts/check-packages.py`. The job `publish` then waits for approval in the environment `nuget.org`. It uses nuget.org Trusted
Publishing: GitHub's identity token is exchanged for a key that is valid for a short time, so no API key is stored.

It publishes only when the repository is public and the repository variable `NUGET_PUBLISH_ENABLED` is `true`. Otherwise the run ends
after the checks and keeps the packages as a workflow artifact.

A published version cannot be replaced or deleted on nuget.org, only unlisted. Fix a mistake with a new version.

## Pack locally

```
dotnet pack ContextIndex.Engine.slnx -c Release -o artifacts/packages
python scripts/check-packages.py artifacts/packages
```

## Signing

nuget.org signs every package it accepts (repository signature). The packages carry no author signature: that needs a code-signing
certificate.

## Contributor agreement check

`cla.yml` runs on pull requests with the repository's own token (`pull_request_target`), because it has to comment on pull requests from
forks. It must never check out or run code from the pull request. `scripts/check-workflows.py` enforces this in CI. The check is active
when the repository variable `CCA_ENABLED` is `true`.
