# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
param([switch]$Check)

Push-Location (Join-Path $PSScriptRoot '..')
try {
    $arguments = @('tools/release/licence_headers.py')
    if ($Check) { $arguments += '--check' }
    $python = if ($env:OS -eq 'Windows_NT') { 'python' } else { 'python3' }
    & $python @arguments
    exit $LASTEXITCODE
} finally {
    Pop-Location
}
