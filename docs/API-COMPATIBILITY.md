<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# API compatibility

What an application can rely on when it updates a package, and what guards it. All packages share one version (lockstep): a breaking
change in one package raises the version of all.

## What counts as the public API

- Every public type and member of a package, as listed in its `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`.
- The error codes (`EngineMessageCodes`): a code is never renamed, reused or given another meaning.
- The names and meaning of the settings that `ContextIndex.Engine.Hosting` reads from the configuration.
- The target frameworks of a package: dropping one is a breaking change.
- The behaviour that the documentation promises (for example the order of results, what a store does when it is full, what an event
  reports). A change of such a promise is a breaking change even when no signature changes.
- Not part of it: internal types, the on-disk layout of an index (an earlier one is upgraded in place when it is opened,
  [Store schema changes](design/STORE-MIGRATION-POLICY.md); the [changelog](../CHANGELOG.md) says when), the text of exception messages and log messages, and the helper process protocol
  of `ContextIndex.Engine.Analyzers.Pdf` (the helper and the package always have the same version).

## What is a breaking change

Breaking, binary or source:

- removing or renaming a public type or member, moving a type to another namespace or package, changing a parameter or a return type;
- adding a required parameter, or removing or changing the default value of an optional one (callers carry the old value);
- adding an abstract member to a public class, or a member without a default body to an interface that applications implement
  (`IndexStoreBase` and its `…CoreAsync` members, `IChatModel`, `IRunJournal`, `IRunConsent` and the other ports);
- sealing a class, making a member non-virtual, changing an enum value, removing an enum member, changing a `struct` to a `class`;
- making a nullable annotation stricter on a return value or a parameter in a way that gives callers new warnings: the annotation
  (`!`, `?`) is part of each line of the API files, so a change shows as a changed line and is always decided on purpose;
- a type of another library in the public API (`NpgsqlDataSource`, `IConfiguration`, `IServiceCollection`, `TimeProvider`): moving to a new
  major version of that library is a breaking change of the package.

Not breaking: a new type, a new member of a sealed class, a new optional member of a record, a new enum member at the end (applications must
handle unknown members of `switch` expressions), a new virtual member with a default body, a new overload that does not make an
existing call ambiguous, a new error code, a new setting with a default that keeps the old behaviour, a faster or leaner implementation.

## Versions

| Versions | What may change |
|---|---|
| `0.1.0-preview.n` | Everything may change between previews. The API files are tracked, but no promise and no package validation. |
| `0.1.0` | The first stable version. Its API is frozen into `PublicAPI.Shipped.txt`; this is the baseline of the next release. |
| `0.y.0` (minor) | May break, as SemVer allows for `0.x`. Each break is listed under "Breaking changes" of the changelog with the replacement. |
| `0.y.z` (patch) | No break: fixes only, and new API only when a fix needs it. |
| `1.0.0` and later: major | May break. Announced one minor version earlier with `[Obsolete("…", DiagnosticId = …)]` and the replacement, at least until the next major version. |
| `1.y.0` (minor) | Additive only: new API, no removal. |
| `1.y.z` (patch) | Fixes only, no new public API. |

A deprecation keeps working and keeps its tests. Between `1.0` and the next major version nothing that is public is removed, whether
or not it was marked obsolete.

## How it is enforced

1. **Public API analyzer.** `Microsoft.CodeAnalysis.PublicApiAnalyzers` (`src/Directory.Build.props`) compares the public surface of every
   package with its two files: `RS0016` (public but not listed, or listed with another signature or annotation), `RS0017` (listed but gone),
   `RS0036` and `RS0037` (the nullable annotations of the API files are missing or not tracked) are errors in every configuration. A new public member is a new line in `PublicAPI.Unshipped.txt` in the same commit; the
   code fix of the IDE writes it. A removal of a member from `PublicAPI.Shipped.txt` is written as `*REMOVED*<line>` in
   `PublicAPI.Unshipped.txt`, so a break is visible in the diff of the pull request and needs a reviewer.
2. **`scripts/check-public-api.py`** (CI job "workflow policy and script tests"): both files exist in every project, start with
   `#nullable enable`, have no duplicate and no overlap, and nothing lowers or suppresses the four rules (not `.editorconfig`, not
   `NoWarn`, not `#pragma`, not `SuppressMessage`).
3. **Package validation.** `EnablePackageValidation` is on for every package. It compares the target frameworks of a package with each
   other (`ContextIndex.Engine.Abstractions` has `net10.0` and `net11.0`: the same API on both). With `PackageValidationBaselineVersion`
   it compares the package with the last stable release, in every `dotnet pack`, and a break fails the pack. There is no baseline
   yet, because nothing is released.
4. **Release check.** The release workflow runs `check-public-api.py --release`: for a stable version the unshipped files are empty
   (frozen), and when a stable version was released before, the baseline is set.

## Releasing a stable version

1. `python3 scripts/check-public-api.py --freeze` moves the entries of every `PublicAPI.Unshipped.txt` into `PublicAPI.Shipped.txt`
   (and applies the `*REMOVED*` lines). Commit the result with the version change.
2. After the release, set `PackageValidationBaselineVersion` in `src/Directory.Build.props` to the released version. Run
   `dotnet pack -c Release` locally: a break that is meant (`0.y.0`, a major version) is accepted with
   `dotnet pack -p:ApiCompatGenerateSuppressionFile=true`, which writes `CompatibilitySuppressions.xml` next to the project. Review that
   file like code; delete it after the release it belongs to, because the next baseline is the new release.
3. Name every accepted break under "Breaking changes" in the changelog.

## When an API has to change

- Prefer adding to changing: a new overload or a new optional member next to the old one, which stays with `[Obsolete]` after `1.0`.
- A new member on an interface that applications implement gets a default body or a new interface (`IFoo2`), never a new abstract member.
- A new option goes into the options record with a default that keeps today's behaviour; the options are validated where they are used.
- A type that is not meant to be used by applications is `internal`. A type is public only when an application needs to create,
  implement, pass or read it. Unsealing a class later is not a break; sealing it is, so classes are sealed unless they are extension points.
