<!-- Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine. -->
<!-- Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md. -->
<!-- SPDX-FileCopyrightText: 2026 Husam Ebish -->
<!-- SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0 -->
# Reporting a security vulnerability

Report suspected vulnerabilities privately through [GitHub private vulnerability reporting](https://github.com/context-index/ContextIndex-Engine/security/advisories/new). Include
the package and version or the commit, the platform, how your application uses the engine, and the impact you observed. A minimal example
with synthetic documents helps. Remove credentials, personal information and real document content from attachments.

If GitHub does not offer the reporting form, open a [question](https://github.com/context-index/ContextIndex-Engine/issues/new?template=question.yml) that only asks for a private
reporting channel. Keep the details private until you have that channel.

## Supported versions

The packages are previews. Security fixes are released in the newest version only.

## What the engine does and does not protect

- The engine runs inside your application's process with your application's rights. It is not a sandbox.
- The file-system connector only reads. It does not follow links out of a source unless the scan policy allows it.
- Index files contain the text of the indexed documents and are not encrypted. Protect them like the documents themselves, or use a store
  that encrypts.
- A sealed edition is protected against accidental changes only. A signed edition shows who published it and every later change, but only
  when your application calls `EditionVerifier`: opening a file checks only its schema. The
  [documentation](docs/PACKAGES.md#signed-editions) says what a signature proves.
- Threats a signed edition answers: a changed, shortened or exchanged file, a signature taken from another file, a file signed again by somebody else, a
  hidden or added passage, code in the database file (views, triggers, computed columns), changes in a journal beside the file.
- Threats it does not answer: a stolen private key until your trust list revokes it, an attacker who can change your trust list, your application or the file
  between check and opening, an older edition offered as the newest one, copying and reading.
- The engine never stores or logs a private key. Report a way to make `EditionVerifier` return `Valid` for a changed file as a vulnerability.
