#!/usr/bin/env bash
# Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026-2027 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
#
# Licence header check: every tracked file carries the four-line licence header or is covered by REUSE.toml. With `reuse` installed
# (pipx install reuse) the REUSE data is checked too. Add missing headers with: python3 tools/release/licence_headers.py
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
python=
for candidate in python3 python py; do
  if "$candidate" -c "import sys; sys.exit(0 if sys.version_info >= (3, 11) else 1)" >/dev/null 2>&1; then python="$candidate"; break; fi
done
[ -n "$python" ] || { echo "Python 3.11 or newer is needed for the licence header tool." >&2; exit 1; }
"$python" tools/release/licence_headers.py --check
cmp LICENSE.md LICENSES/LicenseRef-ContextIndex-Engine-1.0.md || { echo "LICENSE.md and its copy in LICENSES/ differ." >&2; exit 1; }
if command -v reuse >/dev/null 2>&1; then reuse lint; else echo "reuse is not installed: REUSE data not checked."; fi
