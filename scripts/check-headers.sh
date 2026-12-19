#!/usr/bin/env bash
# Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.
#
# Every tracked file starts with the neutral copyright header within its first three lines. JSON files and the PublicAPI files
# of the public API analyzer (every line is an API entry) cannot carry comments and are exempt. (The licence text, SPDX ids and REUSE tooling are added before the repository becomes public.)
set -euo pipefail
header='Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.'
missing=0
while IFS= read -r file; do
  case "$file" in
    *.json | */PublicAPI.Shipped.txt | */PublicAPI.Unshipped.txt) continue ;;
  esac
  if ! head -n 3 "$file" | grep -q -F "$header"; then
    echo "::error file=$file::missing the copyright header"
    missing=1
  fi
done < <(git ls-files)
if [ "$missing" -ne 0 ]; then
  exit 1
fi
echo "All files carry the header."
