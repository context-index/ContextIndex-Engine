#!/usr/bin/env bash
# Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
#
# Builds and tests the engine on Linux in a container, from any computer with Docker (on Windows: in Git Bash).
#
#   bash scripts/test-linux.sh                         build, all tests with a PostgreSQL server, pack, package check, install test
#   bash scripts/test-linux.sh --tests-only            without the packages
#   bash scripts/test-linux.sh --packages-only         without the tests
#   bash scripts/test-linux.sh --project <name>        one test project, for example ContextIndex.Engine.Tests; repeatable; no packages
#   bash scripts/test-linux.sh --filter <class>        only this test class (full name, * allowed); repeatable
#   bash scripts/test-linux.sh --together              the test projects at the same time, as `dotnet test --solution` in CI
#   bash scripts/test-linux.sh --platform linux/arm64  another processor, emulated when the computer has a different one
#   bash scripts/test-linux.sh --no-postgres           the tests that need a PostgreSQL server are skipped
#   bash scripts/test-linux.sh --clean                 removes the volumes and the image of this script
#   bash scripts/test-linux.sh --list                  lists the projects in tests/ that are tested and those that are skipped
#
# The container gets a Git checkout of HEAD plus the changes of the tracked and staged files. A mounted folder of a Windows computer would
# ignore upper and lower case in file names and have other line endings, so it would hide the errors this script looks for. Sources, build
# output and the NuGet cache stay in Docker volumes; only the results come back, to artifacts/test-linux. The tests run as a user without
# special rights. Limits: ENGINE_LINUX_MEMORY (default 7g), ENGINE_LINUX_CPUS (default 4) and ENGINE_LINUX_BUILD_JOBS (projects built at the
# same time, default 2); 3g is enough with one build job. The variables that name models for the tests with a real model
# (CONTEXTINDEX_TEST_MODELS_ROOT, CONTEXTINDEX_TEST_TOKENIZER_IDS, CONTEXTINDEX_SAMPLE_MODELS, CONTEXTINDEX_ENGINE_TEST_GGUF) work as outside:
# the container sees those folders and files read-only.
set -euo pipefail
export MSYS_NO_PATHCONV=1 # Git Bash would turn the paths of the container into Windows paths

POSTGRES_IMAGE=pgvector/pgvector:0.8.7-pg18
NAME=contextindex-engine-linux

# Only projects with <IsTestProject>true</IsTestProject> are tested. The other projects in tests/ are helpers that tests start, for example
# an application without the native ONNX Runtime package; `dotnet test` finds no test in them and fails.
is_test_project() { grep -qiE '<IsTestProject>[[:space:]]*true[[:space:]]*</IsTestProject>' "$1"; }

# ---------------------------------------------------------------------------------------------------------------- inside the container
inside() {
  local failed=0 project name code
  mkdir -p /work/src /tmp/results
  cd /work/src
  if [ ! -d .git ]; then
    git init -q .
    git remote add origin https://github.com/context-index/ContextIndex-Engine.git # Source Link reads it; nothing is fetched from it
  fi
  git fetch -q /in/source.bundle HEAD
  git checkout -q --force --detach FETCH_HEAD
  git clean -fdq
  if [ -s /in/changes.patch ]; then git apply --index /in/changes.patch; fi
  echo "== $(. /etc/os-release; echo "$PRETTY_NAME"), $(uname -m), glibc $(getconf GNU_LIBC_VERSION | cut -d' ' -f2), SDK $(dotnet --version), user $(id -un), commit $(git rev-parse --short HEAD)"

  if [ "$TESTS" = 1 ]; then
    local targets=() arguments=() filter
    # The whole solution, also for one project: the tests of the package closures read the restore results of all packages.
    dotnet restore ContextIndex.Engine.slnx -v:q -nologo
    if [ -n "$PROJECTS" ]; then
      for name in $PROJECTS; do targets+=("tests/$name/$name.csproj"); done
    else
      targets=(ContextIndex.Engine.slnx)
    fi
    for project in "${targets[@]}"; do
      echo "== build $project"
      dotnet build "$project" -c Debug "-m:$BUILD_JOBS" -nodeReuse:false -v:q -nologo
    done
    dotnet build-server shutdown >/dev/null 2>&1 || true # the compiler server would keep its memory during the tests
    for filter in $FILTERS; do arguments+=(--filter-class "$filter"); done
    if [ "$TOGETHER" = 1 ]; then
      # No result files: projects that start at the same moment would give them the same name. The test run prints its own summary.
      dotnet test --solution ContextIndex.Engine.slnx -c Debug --no-build "${arguments[@]}" || failed=1
    else
      for project in tests/*/*.csproj; do
        name=$(basename "$project" .csproj)
        if [ -n "$PROJECTS" ] && ! grep -qxF "$name" <<<"${PROJECTS// /$'\n'}"; then continue; fi
        if ! is_test_project "$project"; then echo "== skip $name, not a test project"; continue; fi
        echo "== test $name"
        code=0
        timeout 1800 dotnet test --project "$project" -c Debug --no-build --results-directory /tmp/results \
          "${arguments[@]}" --report-xunit-trx --report-xunit-trx-filename "$name.trx" >"/tmp/results/$name.log" 2>&1 || code=$?
        # 8: no test was run, which a filter causes in the other projects.
        if [ "$code" != 0 ] && ! { [ "$code" = 8 ] && [ -n "$FILTERS" ]; }; then
          failed=1
          echo "exit code $code"
          [ -f "/tmp/results/$name.trx" ] || tail -n 60 "/tmp/results/$name.log"
        fi
      done
      python3 /in/test-linux-summary.py /tmp/results || failed=1
    fi
  fi

  if [ "$PACKAGES" = 1 ]; then
    echo "== pack"
    rm -rf /work/packages
    dotnet build ContextIndex.Engine.slnx -c Release "-m:$BUILD_JOBS" -nodeReuse:false -v:q -nologo
    dotnet pack ContextIndex.Engine.slnx -c Release --no-build -nodeReuse:false -v:q -nologo -o /work/packages
    python3 scripts/make-sbom.py /work/packages
    python3 scripts/check-packages.py /work/packages || failed=1
    if [ -f scripts/test-install.py ]; then
      echo "== install test"
      python3 scripts/test-install.py /work/packages || failed=1
    else
      echo "== install test: NOT RUN, this commit has no scripts/test-install.py"
    fi
  fi
  return "$failed"
}

if [ "${1:-}" = --inside ]; then
  inside
  exit
fi

# ------------------------------------------------------------------------------------------------------------------- on the computer
cd "$(git -C "$(dirname "${BASH_SOURCE[0]}")" rev-parse --show-toplevel)"
platform='' projects='' filters='' tests=1 packages=1 together=0 postgres=1 clean=0 list=0
while [ $# -gt 0 ]; do
  case "$1" in
    --platform) platform=$2; shift ;;
    --project) projects="$projects $2"; packages=0; shift ;;
    --filter) filters="$filters $2"; packages=0; shift ;;
    --tests-only) packages=0 ;;
    --packages-only) tests=0 ;;
    --together) together=1 ;;
    --no-postgres) postgres=0 ;;
    --clean) clean=1 ;;
    --list) list=1 ;;
    *) sed -n '7,19s/^# \{0,1\}//p' "${BASH_SOURCE[0]}" >&2; exit 2 ;;
  esac
  shift
done
if [ "$list" = 1 ]; then
  for project in tests/*/*.csproj; do
    if is_test_project "$project"; then echo "test $(basename "$project" .csproj)"; else echo "skip $(basename "$project" .csproj)"; fi
  done
  exit
fi
[ "$tests" = 1 ] || postgres=0
[ -n "$platform" ] || platform=linux/$(docker version --format '{{.Server.Arch}}')
architecture=${platform##*/}
name=$NAME-$architecture
image=$NAME:$architecture

if [ "$clean" = 1 ]; then
  docker rm -f "$name" "$name-postgres" >/dev/null 2>&1 || true
  docker volume rm -f "$name-work" "$name-nuget" >/dev/null
  docker image rm -f "$image" >/dev/null 2>&1 || true
  exit
fi

host_path() { if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else printf '%s' "$1"; fi; }
temporary=$(mktemp -d)
finish() {
  docker rm -f "$name" "$name-postgres" >/dev/null 2>&1 || true
  docker network rm "$name" >/dev/null 2>&1 || true
  rm -rf "$temporary"
}
trap finish EXIT
finish_old() { docker rm -f "$name" "$name-postgres" >/dev/null 2>&1 || true; docker network rm "$name" >/dev/null 2>&1 || true; }
finish_old

mkdir "$temporary/in"
git bundle create -q "$(host_path "$temporary/in/source.bundle")" HEAD
git diff --binary HEAD >"$temporary/in/changes.patch"
cp scripts/test-linux.sh scripts/test-linux-summary.py "$temporary/in/"

postgres_pull=
if [ "$postgres" = 1 ] && ! docker image inspect "$POSTGRES_IMAGE" >/dev/null 2>&1; then
  docker pull -q "$POSTGRES_IMAGE" >/dev/null &
  postgres_pull=$!
fi

# The SDK of global.json, the OpenMP runtime that llama.cpp needs, Python for the package scripts, and the .NET 10 runtime for the net10.0 build of the Abstractions package.
sdk=$(sed -n 's/.*"version": *"\([0-9][^"]*\)".*/\1/p' global.json)
mkdir "$temporary/image"
cat >"$temporary/image/Dockerfile" <<DOCKERFILE
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS net10
FROM mcr.microsoft.com/dotnet/sdk:$sdk
RUN apt-get update -qq && apt-get install -y -qq --no-install-recommends libgomp1 python3 >/dev/null && rm -rf /var/lib/apt/lists/*
COPY --from=net10 /usr/share/dotnet/shared/Microsoft.NETCore.App/ /usr/share/dotnet/shared/Microsoft.NETCore.App/
RUN useradd --create-home tester && mkdir -p /in /work /home/tester/.nuget/packages && chown -R tester:tester /work /home/tester
USER tester
DOCKERFILE
docker build -q --platform "$platform" -t "$image" "$(host_path "$temporary/image")" >/dev/null

docker network create "$name" >/dev/null
connection=
if [ "$postgres" = 1 ]; then
  if [ -n "$postgres_pull" ]; then wait "$postgres_pull"; fi
  # Reachable only from the test container. The data is not kept, so nothing has to be written through to the disk.
  docker run -d --name "$name-postgres" --network "$name" --memory 1g --cpus 2 --shm-size 256m \
    -e POSTGRES_HOST_AUTH_METHOD=trust "$POSTGRES_IMAGE" -c fsync=off -c max_connections=200 >/dev/null
  connection="Host=$name-postgres;Username=postgres"
  for attempt in $(seq 60); do
    if docker exec "$name-postgres" pg_isready -q -h 127.0.0.1 -U postgres; then break; fi
    if [ "$attempt" = 60 ]; then echo "The PostgreSQL server did not start." >&2; docker logs "$name-postgres" >&2; exit 1; fi
    sleep 1
  done
fi

models=()
for variable in CONTEXTINDEX_TEST_MODELS_ROOT CONTEXTINDEX_TEST_TOKENIZER_IDS CONTEXTINDEX_SAMPLE_MODELS CONTEXTINDEX_ENGINE_TEST_GGUF; do
  if [ -n "${!variable:-}" ]; then
    target=/models/$variable/$(basename "${!variable//\\//}")
    models+=(-v "$(host_path "${!variable}"):$target:ro" -e "$variable=$target")
  fi
done

memory=${ENGINE_LINUX_MEMORY:-7g}
docker create --name "$name" --platform "$platform" --network "$name" --init --memory "$memory" --memory-swap "$memory" \
  --cpus "${ENGINE_LINUX_CPUS:-4}" -v "$name-work:/work" -v "$name-nuget:/home/tester/.nuget/packages" \
  -e CI=true -e DOTNET_NOLOGO=1 -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_CLI_USE_MSBUILD_SERVER=0 -e MSBUILDDISABLENODEREUSE=1 \
  -e BUILD_JOBS="${ENGINE_LINUX_BUILD_JOBS:-2}" -e TESTS="$tests" -e PACKAGES="$packages" -e TOGETHER="$together" -e PROJECTS="${projects# }" -e FILTERS="${filters# }" \
  -e CONTEXTINDEX_TEST_POSTGRES="$connection" ${models[@]+"${models[@]}"} "$image" bash /in/test-linux.sh --inside >/dev/null
docker cp -q "$(host_path "$temporary/in")/." "$name:/in"
result=0
docker start -a "$name" || result=$?
if [ "$tests" = 1 ]; then
  rm -rf artifacts/test-linux
  mkdir -p artifacts/test-linux
  docker cp -q "$name:/tmp/results/." "$(host_path "$PWD/artifacts/test-linux")" || true
fi
exit "$result"
