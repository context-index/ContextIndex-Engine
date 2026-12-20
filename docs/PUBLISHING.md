<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Publishing to nuget.org

All steps in their order, from the settings to a published and verified package. [RELEASING.md](RELEASING.md) explains the checks and scripts.

Every step says who does it:

- **Owner only**: needs the owner's accounts on GitHub or nuget.org, or is a decision.
- **Anyone**: can be prepared by anyone with a clone; it publishes nothing.
- **Automatic**: the workflow `publish-nuget.yml` does it.

A version on nuget.org can never be replaced or deleted, only unlisted. Until the approval in step 17 nothing is public on nuget.org and every
step can be repeated.

## What the workflow needs

| Name | Kind | Where | Needed for |
|---|---|---|---|
| `nuget` | environment with a required reviewer | GitHub, repository settings | the approval before the upload |
| trusted publishing policy | workflow file `publish-nuget.yml`, environment `nuget` | nuget.org, account menu, "Trusted Publishing" | exchanges GitHub's identity token for a key that is valid for one hour |
| `NUGET_USER` | repository variable: the nuget.org profile name of the person who created the policy, not the e-mail address and not the organisation | GitHub, repository settings | the sign-in of the job `publish` |
| `NUGET_PUBLISH_ENABLED` | repository variable, exactly `true` | GitHub, repository settings | **the switch, set last**: without it a tag does nothing |

There is no API key to create, and the workflow uses no stored secret. Start by what:

| Start | Without the switch | With the switch |
|---|---|---|
| tag `v*` pushed | nothing runs | build, test, pack, check, then upload after approval |
| by hand on a branch | rehearsal: build, test, pack, check | the same rehearsal, no upload |
| by hand on a tag `v*` | build, test, pack, check, no upload | like the push of the tag |

In a private repository the upload never runs.

## Once, before the first release

1. **Owner only:** the licence text (`LICENSE.md`) and the contributor agreement are final. Every package carries the licence file, and a
   published version keeps the text it was published with.
2. **Owner only:** the repository is ready to be public ([the list](../scripts/public-readiness/README.md)): the scan of the whole history is
   clean, the secret `ENGINE_PRIVATE_NAMES` and the variable `ENGINE_PRIVATE_NAMES_REQUIRED` = `true` are set, and CI is green on `main`.
3. **Owner only:** make the repository public. The links in every package lead here.
4. **Owner only:** protect the tags `v*` with a ruleset, so that only the owner can create, move or delete them.
5. **Owner only:** create the environment `nuget`: required reviewer = the owner; deployment branches and tags = the tag pattern `v*` only. Do
   this after step 3: the plan of the organisation may not offer reviewers for private repositories. GitHub creates a missing environment by
   itself **without** a reviewer, so a forgotten environment means an upload without approval.
6. **Owner only:** on nuget.org, turn on two-factor sign-in, then create or correct the trusted publishing policy:

   | Field | Value |
   |---|---|
   | Package owner | the organisation `context-index` (it owns the packages from the first upload on) |
   | Repository owner | `context-index` |
   | Repository | `ContextIndex-Engine` |
   | Workflow file | `publish-nuget.yml` (the name only, no path) |
   | Environment | `nuget` |
   | Scope | new packages and new versions, package pattern `ContextIndex.Engine*` |

   The first release creates all ids, so the scope must allow new packages. A policy that names another file or environment refuses the
   sign-in. A policy made while the repository is private is active for 7 days only; restart it on the same page. It becomes permanent with the
   first successful upload.
7. **Owner only, recommended:** ask nuget.org to reserve the id prefix `ContextIndex.` for the organisation: an e-mail to account@nuget.org with
   the owner's display name and the prefix.
8. **Owner only:** set the variable `NUGET_USER`. It switches nothing on by itself.

## Every release: prepare, on a branch

9. **Anyone:** do the steps of "Before the tag" in [RELEASING.md](RELEASING.md): version, public API files, `natives.json`, notices. Set the
   heading in `CHANGELOG.md` to `## <version> (YYYY-MM-DD)`; the workflow refuses a heading without a date.
10. **Anyone, first release only:** change the sentences that say the packages are not on nuget.org yet (`README.md`, sections "Status" and
    "Install"; `docs/PACKAGES.md`, introduction).
11. **Anyone:** rehearse on one machine, with the environment variable `CI` set to `true` and an empty `artifacts` folder:

    ```
    dotnet build ContextIndex.Engine.slnx -c Release -m:2
    dotnet test --solution ContextIndex.Engine.slnx -c Release --no-build
    dotnet pack ContextIndex.Engine.slnx -c Release --no-build -o artifacts/packages
    python scripts/make-sbom.py artifacts/packages artifacts/sbom
    python scripts/check-packages.py artifacts/packages
    python scripts/test-install.py artifacts/packages
    ```

    Then write the sizes into `docs/PACKAGES.md`: `python scripts/pack-sizes.py artifacts/packages --write` updates the table under "Pack sizes";
    copy the sizes into the column "Download" of the overview table by hand.

    Run the PostgreSQL tests too (`CONTEXTINDEX_TEST_POSTGRES`, see [PACKAGES.md](PACKAGES.md)): without a server they are skipped, also in the
    workflow.
12. **Owner only:** merge the branch into `main` and wait until CI is green on that commit.
13. **Owner only:** rehearse on GitHub: `gh workflow run publish-nuget.yml --ref main`. The run builds, tests, packs and checks, and publishes
    nothing.

## Every release: publish

14. **Owner only, the last setting:** set the switch.

    ```
    gh variable set NUGET_PUBLISH_ENABLED --body true
    ```

15. **Owner only:** tag the commit on `main` and push the tag. The tag is `v` and the version in `Directory.Build.props`.

    ```
    git fetch origin
    git tag v<version> <commit on main>
    git push origin v<version>
    ```

    If the tag was pushed before the switch was set, start the workflow on it: `gh workflow run publish-nuget.yml --ref v<version>`.
16. **Automatic:** the job "build, test and pack" checks the settings, the tag, the changelog and the public API files, builds, runs the tests,
    packs, adds the SBOMs and runs `check-packages.py` and `test-install.py`. If it fails, nothing was published: fix the cause on `main`. If that
    needs a new commit, raise the version too; a tag is never moved.
17. **Owner only:** when the job is green, download its artifact `packages`: one `.nupkg` file for each folder in `src`, all with the new version,
    and one `.snupkg` file for each except the Starter, which has no code. Then approve the environment `nuget`. **This is the step that cannot
    be undone.**
18. **Automatic:** the job "publish to nuget.org" gets the key for one hour and uploads the packages with their symbol packages. If the upload
    stops in the middle, use "Re-run failed jobs": it asks for approval again, gets a new key and skips the packages that are already there
    (`--skip-duplicate`).

## Verify the published packages

19. **Automatic:** nuget.org checks and indexes every package, usually in less than 15 minutes, and sends an e-mail for each. Wait for all of
    them: until then a package can miss a dependency that is not indexed yet.
20. **Anyone:** every package has the new version. In a clone, in Bash:

    ```
    for project in src/*/; do
      id=$(basename "$project" | tr '[:upper:]' '[:lower:]')
      curl -sf "https://api.nuget.org/v3-flatcontainer/$id/index.json" | grep -qF '"<version>"' && echo "ok $id" || echo "MISSING $id"
    done
    ```

21. **Anyone:** in an empty folder, with an empty package cache and only nuget.org as source, follow the README of the Starter: install it and
    run its example.
22. **Anyone:** download one package and check its signature: `dotnet nuget verify --all <file>.nupkg` names nuget.org as the repository and
    `context-index` as the owner. The file is not byte for byte the one of step 17, because nuget.org adds this signature.
23. **Anyone:** look at one package page: owner, README, icon, licence, repository link, symbols ("Download symbols").
24. **Owner only:** set the switch back, so that a tag pushed by mistake publishes nothing:
    `gh variable set NUGET_PUBLISH_ENABLED --body false`.
25. **Owner only:** create the GitHub release from the tag with the changelog section. **Anyone:** raise the version in `Directory.Build.props`
    for the next one.

## Unlist a broken version

**Owner only.** A version cannot be deleted. Unlisting hides it from the search and from new users; whoever names the exact version still gets it.

1. nuget.org, account menu, "Manage packages", the package, section "Listing": choose the version, clear "List in search results", save.
2. Do it for **all packages** of that version: they are released together, and a listed package would bring the broken one as its dependency.
3. Deprecate the version on the same page with the reason and the version to use. NuGet shows this to everyone who already has it.
4. Fix the mistake and release a new version. Never move or reuse a tag.

Malware or a leaked secret in a package is different: revoke the secret first, unlist, then write to nuget.org ("Contact support" on the package
page). Only their team can remove a package.

## Rotate or withdraw access

There is no key to rotate: each upload gets its own, valid for one hour. What can be changed (all **owner only**):

| Case | What to do |
|---|---|
| Stop all publishing at once | `NUGET_PUBLISH_ENABLED` = `false`, and deactivate or delete the trusted publishing policy on nuget.org |
| A key of a run may have leaked | delete the policy, wait one hour, look at the packages for versions you did not publish, create the policy again |
| Another person publishes | that person is a member of the organisation on nuget.org and creates the policy; change `NUGET_USER` and the reviewer of the environment. A policy stops working when the person who created it leaves the organisation |
| The workflow file, the environment or the repository is renamed | change the policy and `scripts/check-workflows.py` in the same step |
| A new version of `NuGet/login` | a pull request that changes the pinned commit; read the difference, it handles the sign-in |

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
