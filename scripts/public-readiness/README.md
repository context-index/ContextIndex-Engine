<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Making the repository public

The order matters. Steps marked **script** are one command; **gh** steps are commands for the maintainer, run from the repository root with
the GitHub CLI; **by hand** steps have no command. Nothing in this folder changes GitHub by itself. The `gh` commands are written from the
GitHub documentation and have not been run against this repository yet: read the answer of each one.

```
repo=context-index/ContextIndex-Engine
```

## Before the switch

1. **by hand** The licence (`LICENSE.md`, copy in `LICENSES/`) and the agreement (`CONTRIBUTOR_ASSIGNMENT.md`) have had their legal review. A
   changed agreement needs its new SHA-256 in `cla.yml`; the script of step 6 reports it.
2. **by hand** Everything that is to be published is merged into `main`, and the Debug tests pass there:
   `dotnet test --solution ContextIndex.Engine.slnx`
3. **by hand** Read the texts and comments of all pull requests and issues; they become public too. GitHub keeps the old version of an edited
   text: open "edited" and delete the old revision. `gh pr list -R $repo --state all --limit 200 --json number,title,body`
4. **gh** Delete merged branches and old workflow runs; branches and logs become public.

   ```
   git fetch --prune origin && git branch -r --merged origin/main
   git push origin --delete <branch>
   gh run list -R $repo --status failure --limit 200
   gh run delete -R $repo <run id>
   ```

5. **gh** Description and topics:

   ```
   gh repo edit $repo --description "In-process .NET library for indexing and hybrid search of documents" \
     --add-topic dotnet,search,vector-search,sqlite,rag
   ```

6. **script** All checks, in a clean checkout of `main` with all branches and tags fetched. Every line must say PASS.

   ```
   ENGINE_PRIVATE_NAMES="<names, separated by commas>" python3 scripts/public-readiness/check-before-public.py --report ../history-scan.md
   ```

7. **gh** The word list for CI. The first command asks for the list, so it does not get into the history of the shell:

   ```
   gh secret set ENGINE_PRIVATE_NAMES -R $repo
   gh variable set ENGINE_PRIVATE_NAMES_REQUIRED -R $repo --body true
   ```

## The switch

8. **by hand** Settings, General, Danger Zone, Change visibility, Public.

## Directly after, in this order

9. **gh** Security features:

   ```
   gh api -X PUT repos/$repo/private-vulnerability-reporting
   gh api -X PUT repos/$repo/vulnerability-alerts
   gh api -X PUT repos/$repo/automated-security-fixes
   gh repo edit $repo --enable-secret-scanning --enable-secret-scanning-push-protection
   ```

10. **gh** Rulesets for branches and release tags. Look at the list first, so that none is created twice:

    ```
    gh api repos/$repo/rulesets --jq '.[].name'
    gh api -X POST repos/$repo/rulesets --input scripts/public-readiness/rulesets/branches.json
    gh api -X POST repos/$repo/rulesets --input scripts/public-readiness/rulesets/release-tags.json
    ```

11. **gh** The workflow token only reads. **by hand** Settings, Actions, General: require approval for all outside contributors.

    ```
    gh api -X PUT repos/$repo/actions/permissions/workflow -f default_workflow_permissions=read -F can_approve_pull_request_reviews=false
    ```

12. **gh** Code scanning and the first full run. Fix what fails, update the platform table in the README, then make the green jobs required
    checks of the branch ruleset.

    ```
    gh variable set CODE_SCANNING_ENABLED -R $repo --body true
    gh workflow run ci.yml -R $repo --ref main
    gh workflow run codeql.yml -R $repo --ref main
    ```

13. **gh** Contributor agreement: a fine-grained token with Contents read and write on the signature repository only. Test it with a pull request
    from a second account, then make `cca` a required check. Merge no outside contribution before that.

    ```
    gh secret set PERSONAL_ACCESS_TOKEN -R $repo
    gh variable set CCA_ENABLED -R $repo --body true
    ```

## First preview on nuget.org, only when step 12 is green

14. **by hand** nuget.org: an account with two-factor login and a Trusted Publishing policy for owner `context-index`, repository
    `ContextIndex-Engine`, workflow `publish-nuget.yml`, environment `nuget`.
15. **by hand** GitHub: the environment `nuget` with the maintainer as required reviewer, for tags `v*` only. **gh** Then, last of all:

    ```
    gh variable set NUGET_USER -R $repo --body <profile name on nuget.org>
    gh variable set NUGET_PUBLISH_ENABLED -R $repo --body true
    ```

16. **by hand** The release, as described in [docs/PUBLISHING.md](../../docs/PUBLISHING.md).
17. **by hand** Ask nuget.org to reserve the prefix `ContextIndex.*`.

## Findings of the history scan

`scan-history.py` also runs alone. A finding is one of three things:

| Finding | What to do |
|---|---|
| a real secret | revoke it first; then decide whether the history is rewritten |
| a private name or a fake token that looks real | change the file; whether the history is rewritten is the maintainer's decision |
| test data or harmless text | add its id with the reason to `accepted-findings.json` |
