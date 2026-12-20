<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Release-day checklist

The exact order for a release of all packages to nuget.org. [RELEASING.md](RELEASING.md) explains the checks and scripts. **Owner** marks
steps that need the owner's accounts; everything else can be prepared by anyone with a clone.

A version on nuget.org can never be replaced or deleted, only unlisted. Until step 15 nothing is public on nuget.org and every step can be
repeated.

## What the release workflow needs

| Name | Kind | Where | Needed for |
|---|---|---|---|
| `nuget.org` | environment with a required reviewer | GitHub, repository settings | the approval before the upload |
| `NUGET_USER` | repository variable: the nuget.org profile name, not the e-mail address | GitHub, repository settings | the sign-in of the job `publish` |
| `NUGET_PUBLISH_ENABLED` | repository variable, `true` | GitHub, repository settings | switches the job `publish` on |
| `contextindex-engine-release` | trusted publishing policy | nuget.org, account | exchanges GitHub's identity token for a key that is valid for one hour |

The workflow uses no stored secret. `ci.yml`, `codeql.yml` and `cla.yml` read `ENGINE_PRIVATE_NAMES` and `PERSONAL_ACCESS_TOKEN` (secrets),
`ENGINE_PRIVATE_NAMES_REQUIRED`, `CODE_SCANNING_ENABLED` and `CCA_ENABLED` (variables); the release does not.

## Once, before the first release

1. **Owner:** GitHub Actions can run (billing in order, or the repository is public). CI is green on `main`, on all six platforms.
2. **Owner:** set the secret `ENGINE_PRIVATE_NAMES` and the variable `ENGINE_PRIVATE_NAMES_REQUIRED` = `true`, and let the private-name scan
   pass on `main`. The whole history becomes public in the next step.
3. **Owner:** make the repository public. `publish` does not run from a private repository, and the links in every package lead here.
4. **Owner:** create the environment `nuget.org`: required reviewer = the owner; deployment branches and tags = the tag pattern `v*` only. Do
   this after step 3: the plan of the organisation may not offer reviewers for private repositories. GitHub creates a missing environment by
   itself **without** a reviewer, so a forgotten environment means an upload without approval.
5. **Owner:** protect the tags `v*` with a ruleset, so that only the owner can create, move or delete them.
6. **Owner:** on nuget.org, turn on two-factor sign-in and create the trusted publishing policy `contextindex-engine-release`: package owner = the
   account or organisation that will own the packages, repository owner `context-index`, repository `ContextIndex-Engine`, workflow file
   `release.yml` (the name only, no path), environment `nuget.org`. Its scope must allow new packages, because the first release creates every
   id. A policy made while the repository is private expires after 7 days without a release; it can be restarted on the same page.
7. **Owner:** set the variable `NUGET_USER`. Leave `NUGET_PUBLISH_ENABLED` unset for now.
8. **Owner, optional:** ask nuget.org to reserve the id prefix `ContextIndex.` (e-mail to account@nuget.org with the owner's display name and
   the prefix).

## Every release: prepare, on a branch

9. Do the steps of "Before the tag" in [RELEASING.md](RELEASING.md): version, public API files, `natives.json`, notices. Set the heading
   in `CHANGELOG.md` to `## <version> (YYYY-MM-DD)`; the workflow refuses a heading without a date.
10. First release only: change the sentences that say the packages are not on nuget.org yet (`README.md`, sections "Status" and "Install";
    `docs/PACKAGES.md`, introduction).
11. Rehearse on one machine, with the environment variable `CI` set to `true` and an empty `artifacts` folder:

    ```
    dotnet build ContextIndex.Engine.slnx -c Release -m:2
    dotnet test --solution ContextIndex.Engine.slnx -c Release --no-build
    dotnet pack ContextIndex.Engine.slnx -c Release --no-build -o artifacts/packages
    python scripts/make-sbom.py artifacts/packages artifacts/sbom
    python scripts/check-packages.py artifacts/packages
    python scripts/test-install.py artifacts/packages
    ```

    Run the PostgreSQL tests too (`CONTEXTINDEX_TEST_POSTGRES`, see [PACKAGES.md](PACKAGES.md)): without a server they are skipped, also in the
    release workflow.
12. Merge the branch into `main` and wait until CI is green on that commit.

## Every release: publish

13. **Owner:** set `NUGET_PUBLISH_ENABLED` to `true`. Without it the run in step 14 only builds, checks and keeps the packages, which is a
    useful last rehearsal: then set the variable and start the run again ("Re-run all jobs").
14. **Owner:** tag the commit on `main` and push the tag. This starts the workflow.

    ```
    git fetch origin
    git tag v<version> <commit on main>
    git push origin v<version>
    ```

15. **Owner:** when the job "build, test and pack" is green, download its artifact `packages`: one `.nupkg` file for each folder in `src`, all
    with the new version, and one `.snupkg` file for each except the Starter, which has no code. Then approve the environment
    `nuget.org`. **This is the step that cannot be undone.**
16. If the upload stops in the middle, use "Re-run failed jobs". Packages that are already there are skipped (`--skip-duplicate`).

## After the upload

17. nuget.org checks and indexes every package, usually in less than 15 minutes, and sends an e-mail for each. Wait for all of them: until
    then a package can miss a dependency that is not indexed yet.
18. In an empty folder, with an empty package cache and only nuget.org as source, follow the README of the Starter: install it and run its
    example.
19. Look at one package page: README, icon, licence, repository link, symbols ("Download symbols").
20. **Owner:** set `NUGET_PUBLISH_ENABLED` to `false`, so that a tag pushed by mistake publishes nothing.
21. Create the GitHub release from the tag with the changelog section, and raise the version in `Directory.Build.props` for the next one.

**A broken package:** unlist the version on nuget.org (**owner**), fix it and release a new version. Never move or reuse a tag.

## Author signature (later, optional)

nuget.org signs every package itself. An author signature additionally needs a code-signing certificate from a public certificate authority;
nuget.org refuses self-signed ones. Once there is one, the owner registers its public part (`.cer`, DER) on nuget.org (account settings,
Certificates). From then on nuget.org expects every new package of the account to be signed with it.

Sign **after** `make-sbom.py` and the checks, because a signed package must not change any more (`make-sbom.py` refuses it), and before
the upload. The `.snupkg` files are not signed.

```
dotnet nuget sign "artifacts/packages/*.nupkg" --certificate-fingerprint <SHA-256 of the certificate> \
  --timestamper <address of the authority's RFC 3161 server> --output artifacts/signed
dotnet nuget verify --all "artifacts/signed/*.nupkg" --certificate-fingerprint <SHA-256 of the certificate>
```

`--certificate-fingerprint` takes the certificate from the certificate store, as it is needed for keys on a hardware token. Certificates from
public authorities come only on such tokens or as a signing service, so the private key is never a file or a secret of the repository.
