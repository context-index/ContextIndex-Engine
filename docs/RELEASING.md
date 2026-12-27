<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Releasing

Packages are published to nuget.org only by the workflow `publish-nuget.yml`, for a version tag that the maintainer pushes. This page explains
the release and its checks; [PUBLISHING.md](PUBLISHING.md) is the list of steps in their order.

## Before the tag

1. `VersionPrefix` and `VersionSuffix` in `Directory.Build.props` are the new version. All packages share it.
2. `CHANGELOG.md` has the version with its date, and "Index rebuild required" when the index format changed.
3. Stable versions only: `python3 scripts/check-public-api.py --freeze` moves the entries of `PublicAPI.Unshipped.txt` to `PublicAPI.Shipped.txt`
   in every package. A preview keeps them unshipped. The workflow checks this (`check-public-api.py --release`).
4. From the second stable release on, `PackageValidationBaselineVersion` in `src/Directory.Build.props` is the last released version
   (the workflow checks that too). The rules for breaking changes are in [API-COMPATIBILITY.md](API-COMPATIBILITY.md).
5. `natives.json` and `THIRD-PARTY-NOTICES.md` match the dependencies (see "When a dependency changed"). CI checks this.
6. CI is green on `main`.

## The release

```
git tag v0.1.0-preview.1 <commit on main>
git push origin v0.1.0-preview.1
```

The workflow checks that the tag matches the version and that the commit is on `main`, builds, tests, packs, adds an SBOM to every package
with `scripts/make-sbom.py`, and checks the packages with `scripts/check-packages.py`. The job `publish` then waits for approval in the
environment `nuget`. It uses nuget.org Trusted Publishing: GitHub's identity token is exchanged for a key that is valid for a short
time, so no API key is stored.

It publishes only when the repository is public and the repository variable `NUGET_PUBLISH_ENABLED` is `true`; until then a tag does nothing.
Started by hand on a branch (`gh workflow run publish-nuget.yml --ref main`) the workflow is a rehearsal: it builds, tests, packs and checks,
keeps the packages and the SBOMs as workflow artifacts, and never publishes.

A published version cannot be replaced or deleted on nuget.org, only unlisted. Fix a mistake with a new version.

## Pack locally

```
dotnet pack ContextIndex.Engine.slnx -c Release -o artifacts/packages
python scripts/make-sbom.py artifacts/packages artifacts/sbom
python scripts/check-packages.py artifacts/packages
python scripts/test-install.py artifacts/packages
python scripts/pack-sizes.py artifacts/packages --write
```

On a developer's machine, set the environment variable `CI` to `true` for the build and the pack. Otherwise the check finds local paths in
the assemblies. Use an empty folder: packages of an older version in it are an error. The scripts need Python 3.11 or newer and no network.

## What is checked about third parties

| File | Content | Made by |
|---|---|---|
| `_manifest/spdx_2.3/manifest.spdx.json` in every package | SPDX 2.3 SBOM: the files of the package with checksums, and every direct and transitive dependency with version, checksum, licence, source and commit | `make-sbom.py`, after every pack |
| `natives.json` in the repository and in every package | every native file that a package contains or brings through a dependency: platform, size, SHA-256, origin, licence | `make-natives.py`, after a dependency changed or a package was added (`broughtInBy` names every package that brings the file) |
| `THIRD-PARTY-NOTICES.md` | the notices for people | by hand |
| `scripts/third-party-licences.json` | the compatible licences, the licences a person has read (`reviewed`, `natives`), and the accepted gaps in native libraries (`acceptedNativeGaps`) | by hand |

`check-packages.py` fails when

- a package has no SBOM or one that does not describe it;
- `natives.json` lists a native file wrongly, not at all, or without a known origin and licence;
- a native library is missing for `win-x64`, `linux-x64`, `linux-arm64` or `osx-arm64`, or is built for another processor. A missing
  `win-arm64` or `osx-x64` is only reported as a note, and so is a gap under `acceptedNativeGaps`;
- an accepted gap has no reason, or is no gap any more;
- the platform lists in `natives.json` are not the checked ones;
- a dependency is missing in the notices, or its version or licence there is wrong, or the notices list a dependency that is gone;
- a licence is unknown or not on the list of compatible licences;
- the metadata is incomplete or weak: title, description (one real sentence), at least four tags with `contextindex`, authors, copyright,
  project and release-notes address, repository address, branch `main` and commit, the licence file, the icon (a PNG of at least 128 x 128
  pixels and at most 1 MB, the file `docs/brand/icons/<package id>.png`), or a symbol package;
- the README does not start with the heading of the package and a sentence on what it is, lacks the install line, a C# example, the link
  to `docs/PACKAGES.md` or the licence, or still contains a placeholder (`TODO`, `lorem`, ...).

**Meta-packages and icons.** `ContextIndex.Engine.Starter` has no code: no assembly, only the empty marker `lib/net11.0/_._`, no symbol
package, and as dependencies exactly the packages its project references (`check-packages.py` compares them, and the README has to name
each). The packages in `scripts/engine_packages.py` under `META_PACKAGES` are checked like this. `ContextIndex.Engine.Natives.Sdk` is an MSBuild SDK
(`SDK_PACKAGES`): package type `MSBuildSdk`, no assembly, no dependency, no symbol package, the three files `Sdk/Sdk.props`, `Sdk/Sdk.targets` and
`Sdk/ContextIndex.Engine.Natives.props` (which must be `build/ContextIndex.Engine.Natives.props` byte for byte; pack again after changing it), and a README
with the `<Sdk>` element instead of an install line. `python3 scripts/test-natives-props.py <new folder>` is the test of its delivery; run it when the props file
or the SDK changed, and `test-install.py` restores the packed SDK. Every package has
`docs/brand/icons/<package id>.png` in its root, and the check compares the bytes. A new project without that file packs the generic
`docs/brand/icon-512.png`, and the check fails until the file is there.

`test-install.py` restores every package from the folder (third-party dependencies from nuget.org) into a throw-away console project for
every target framework the package claims, builds it, and runs a few lines that use one public type. It also checks that the restored
closure is the one of the closure tests: the engine packages of the project references only (the core pulls in no optional package), no
banned package, and no third-party package where `PACKAGES.md` lists none. A framework without an installed runtime is only built.
`pack-sizes.py` writes the table of pack sizes into `PACKAGES.md`. For the meta-package it restores only that package and runs the
C# example of its README on a text, a Markdown and a C# file; the packages it brings are the engine packages of its project references and the
third-party packages of those, and no others.

The versions come from the restore result of the build, so run the scripts on the machine that packed. An application can get a newer
version of a dependency when it asks for one itself.

## When a dependency changed

1. Update the table in `THIRD-PARTY-NOTICES.md`.
2. Build and pack, then run `python scripts/make-natives.py artifacts/packages`. Read the difference in `natives.json` and commit it.
3. Pack again, because every package contains `natives.json`, then run `make-sbom.py` and `check-packages.py`.

**Unknown licence:** the package has only a licence file or an address instead of an SPDX expression. Read it, then add an entry to
`reviewed` in `scripts/third-party-licences.json` with the SPDX identifier and the reason. The entry holds for that licence file
(`licenceFileSha256`, printed by the check), or with an address only for that `version`.

**Missing native library:** add it to `acceptedNativeGaps` in the same file only when no package uses it, with the reason. An entry holds for
the named libraries and platforms of one `version`, so every other gap still fails, and a new version has to be looked at again.

**Incompatible licence:** do not add it to `allowed` to make the check pass. Copyleft dependencies are not accepted; anything else is the
maintainer's decision.

**A native file in a package of the engine itself:** add its file name to `natives` in `scripts/third-party-licences.json` with `version`,
`source`, `commit` and `licence`.

## Signing

nuget.org signs every package it accepts (repository signature). The packages carry no author signature: that needs a code-signing
certificate.

## Contributor agreement check

`cla.yml` runs on pull requests with the repository's own token (`pull_request_target`), because it has to comment on pull requests from
forks. It must never check out or run code from the pull request. `scripts/check-workflows.py` enforces this in CI. The check is active
when the repository variable `CCA_ENABLED` is `true`.
