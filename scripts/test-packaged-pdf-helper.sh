#!/usr/bin/env bash
# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
#
# Tests PdfHelperCommand.ThisApplication in packaged apps, on this computer (Git Bash on Windows):
#
#   bash scripts/test-packaged-pdf-helper.sh <runtime identifier>      for example linux-x64, osx-arm64, win-x64
#
# The test app (tests/ContextIndex.Engine.Analyzers.Pdf.HostApp) is published self-contained twice and started by HostAppTests:
#   1. as a single file;
#   2. packed with Velopack and unpacked as a user gets it: an AppImage on Linux (mounted with FUSE), an app bundle on macOS, the portable
#      folder on Windows. vpk has the version of the Velopack package in Directory.Packages.props.
# Work folder: artifacts/packaged-pdf-helper (removed at the start).
set -euo pipefail

rid=${1:-}
case "$rid" in
  linux-x64 | linux-arm64 | osx-x64 | osx-arm64 | win-x64 | win-arm64) ;;
  *)
    echo "usage: bash scripts/test-packaged-pdf-helper.sh linux-x64|linux-arm64|osx-x64|osx-arm64|win-x64|win-arm64" >&2
    exit 2
    ;;
esac

cd "$(dirname "$0")/.."
root=$(pwd -W 2>/dev/null || pwd) # a path that .NET understands, also in Git Bash
work=artifacts/packaged-pdf-helper
app=ContextIndex.Engine.Analyzers.Pdf.HostApp
project=tests/$app/$app.csproj
extension=
case "$rid" in win-*) extension=.exe ;; esac
velopack=$(sed -n 's/.*Include="Velopack" Version="\([0-9.]*\)".*/\1/p' Directory.Packages.props)

# The executable of the packaged app, and the Velopack version it must report (empty: not a Velopack app).
test_app() {
  CONTEXTINDEX_ENGINE_PDF_HOSTAPP="$root/$1" CONTEXTINDEX_ENGINE_PDF_HOSTAPP_VELOPACK="$2" \
    dotnet test --project tests/ContextIndex.Engine.Analyzers.Pdf.Tests -c Release --filter-class '*HostAppTests' \
    --minimum-expected-tests 2 --fail-skips on
}

# publish <single-file|velopack> <output folder>
publish() {
  dotnet publish "$project" -c Release -r "$rid" -p:Packaged="$1" -o "$2"
}

rm -rf "$work"

echo "== single file"
publish single-file "$work/single"
test_app "$work/single/$app$extension" ""

echo "== Velopack $velopack"
publish velopack "$work/folder"
dotnet tool install vpk --version "$velopack" --tool-path "$work/vpk"
case "$rid" in
  linux-*) options=(--icon docs/brand/icons/ContextIndex.Engine.Analyzers.Pdf.png) ;;
  *) options=(--noInst) ;; # no installer is needed here
esac
# vpk is built for an older .NET than the engine.
DOTNET_ROLL_FORWARD=Major "$work/vpk/vpk" pack --packId ContextIndexPdfHost --packVersion 1.0.0 --packDir "$work/folder" \
  --mainExe "$app$extension" --runtime "$rid" --outputDir "$work/releases" "${options[@]}"

mkdir -p "$work/unpacked"
case "$rid" in
  linux-*)
    packed=("$work"/releases/*.AppImage)
    chmod +x "${packed[0]}"
    ;;
  osx-*)
    ditto -x -k "$work"/releases/*-Portable.zip "$work/unpacked"
    packed=("$work"/unpacked/*.app/Contents/MacOS/"$app")
    ;;
  win-*)
    # The tar of Windows reads zip files; Git Bash has no unzip everywhere.
    "$SYSTEMROOT/System32/tar.exe" -xf "$work"/releases/*-Portable.zip -C "$work/unpacked"
    packed=("$work/unpacked/current/$app.exe")
    ;;
esac
test_app "${packed[0]}" 1.0.0
echo "== PdfHelperCommand.ThisApplication works as a single file and as a Velopack app on $rid"
