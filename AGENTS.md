<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Rules for work in this repository

These rules apply to people and automated tools alike.

- **Licence header.** Every file starts with the four-line header. The pre-commit hook adds it; enable it once per clone with
  `git config core.hooksPath scripts/git-hooks`. Files without comment syntax go into `REUSE.toml`. Check with
  `bash scripts/check-headers.sh`.
- **Commit messages** describe the change. They carry no tool attribution lines; the commit-msg hook removes them.
- **Public API.** New public members need an XML comment and an entry in `PublicAPI.Unshipped.txt`. Removing or changing a member in
  `PublicAPI.Shipped.txt` is a breaking change.
- **Dependencies.** Core packages and the SQLite store never reference ASP.NET Core, EF Core, Npgsql or a ContextIndex product package
  (checked by tests). All packages restore from nuget.org. New dependencies go into `THIRD-PARTY-NOTICES.md`
  and their native files into `natives.json` (`docs/RELEASING.md`, "When a dependency changed").
- **Everything here is public.** No secrets, names of private projects, internal host names or paths of a developer's machine in files,
  branch names, commit messages or pull requests.
- **Copied code.** Code copied from ContextIndex gets a trailer `Imported-From: ContextIndex@<commit> <path>` and a row in
  `docs/PROVENANCE.md`.
- **Build.** Warnings are errors. Run the Debug tests before a pull request: `dotnet test --solution ContextIndex.Engine.slnx`.
