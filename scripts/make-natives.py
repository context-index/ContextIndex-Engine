# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Writes natives.json: every native file that the packed packages bring to an application, in the packages themselves or through a
dependency. Run it after a dependency changed, then pack again, because every package contains natives.json. No network access.
Usage: python3 scripts/make-natives.py <folder with .nupkg files>"""
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import engine_packages as engine  # noqa: E402


def make(folder, repository=engine.REPOSITORY):
    policy = engine.load_policy(repository)
    packages = engine.read_packages(folder)
    if not packages:
        raise engine.PackageError(f"no packages in {folder}")
    closures = {package.id: engine.closure(package, repository, policy) for package in packages}
    natives = engine.collect_natives(packages, closures, policy)
    (repository / "natives.json").write_bytes(engine.natives_text(natives).encode("utf-8"))
    return natives


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    try:
        print(f"natives.json: {len(make(pathlib.Path(sys.argv[1])))} native files")
    except engine.PackageError as error:
        sys.exit(f"ERROR: {error}")
