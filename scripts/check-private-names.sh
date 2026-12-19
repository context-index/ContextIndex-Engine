#!/usr/bin/env bash
# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
#
# Private-name scan (design 5.1): fails when a name from the private word list appears in a tracked file, in any commit of the
# history (content, message, author) or in a branch or tag name. The list is NEVER committed: it is read from the environment
# variable ENGINE_PRIVATE_NAMES (one name per line; commas also separate), matched case-insensitively as fixed strings.
# The output never prints a matched name, only where it was found, so that CI logs stay clean once the repository is public.
# Without a list the scan warns and passes, unless ENGINE_PRIVATE_NAMES_REQUIRED=true.
set -euo pipefail

if [ -z "${ENGINE_PRIVATE_NAMES:-}" ]; then
  if [ "${ENGINE_PRIVATE_NAMES_REQUIRED:-}" = "true" ]; then
    echo "::error::ENGINE_PRIVATE_NAMES is not set; the private-name scan cannot run."
    exit 1
  fi
  echo "::warning::ENGINE_PRIVATE_NAMES is not set; the private-name scan was skipped."
  exit 0
fi

patterns=$(mktemp)
trap 'rm -f "$patterns"' EXIT
printf '%s\n' "$ENGINE_PRIVATE_NAMES" | tr ',' '\n' | sed 's/^[[:space:]]*//; s/[[:space:]]*$//' | grep -v '^$' >"$patterns" || true
if [ ! -s "$patterns" ]; then
  echo "::error::ENGINE_PRIVATE_NAMES contains no name."
  exit 1
fi
echo "Scanning for $(wc -l <"$patterns") private names."

found=0

# 1. Tracked files and their paths.
if files=$(git grep -I -i -l -F -f "$patterns" -- . 2>/dev/null); then
  while IFS= read -r file; do
    echo "::error file=$file::a private name appears in this file"
  done <<<"$files"
  found=1
fi
if git ls-files | grep -i -q -F -f "$patterns"; then
  echo "::error::a private name appears in a tracked file path"
  found=1
fi

# 2. Every commit reachable from any ref: patch, message and author/committer.
while IFS= read -r commit; do
  if git show --format='%an%n%ae%n%cn%n%ce%n%B' --patch --no-color "$commit" | grep -i -q -F -f "$patterns"; then
    echo "::error::a private name appears in commit $commit (content, message or author)"
    found=1
  fi
done < <(git rev-list --all)

# 3. Branch and tag names.
if git for-each-ref --format='%(refname)' | grep -i -q -F -f "$patterns"; then
  echo "::error::a private name appears in a branch or tag name"
  found=1
fi

if [ "$found" -ne 0 ]; then
  exit 1
fi
echo "No private name found."
