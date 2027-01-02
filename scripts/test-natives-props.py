#!/usr/bin/env python3
# Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
# Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
# SPDX-FileCopyrightText: 2026-2027 Husam Ebish
# SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
"""Publishes a throwaway application for several platforms and checks the choice of native files, in both ways it is delivered.

For every platform and every case it publishes four versions of the same application:
  naive   the native packages added without any choice (what an application gets if it only adds the packages)
  inline  the choice written by hand in the project file (what an application had to copy before the choice was written once)
  props   the same choice made by importing build/ContextIndex.Engine.Natives.props by path (an application with the repository)
  sdk     the same choice made by the MSBuild SDK package ContextIndex.Engine.Natives.Sdk, packed into a local feed of the work folder
          and restored from there (an application that only has NuGet packages)
and requires that `props` and `sdk` publish exactly the files of `inline` (names and sizes), and no more than `naive`.
It prints the sizes. Needs the .NET SDK and nuget.org (or a warm package cache). Not part of dotnet test: it restores packages of
several hundred MB and starts one publish per row.

    python3 scripts/test-natives-props.py <work-folder> [--rids win-x64,linux-x64,host] [--cases cpu,gpu] [--keep]
                                          [--deliveries props,sdk]

The work folder must be new or empty: the script creates one project folder per case in it and deletes nothing else.
"""
import argparse
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PROPS = ROOT / "build" / "ContextIndex.Engine.Natives.props"
SDK_PROJECT = ROOT / "src" / "ContextIndex.Engine.Natives.Sdk" / "ContextIndex.Engine.Natives.Sdk.csproj"
SDK_ID = "ContextIndex.Engine.Natives.Sdk"
# A version of its own, so that the SDK in the NuGet cache of the machine (a release version) is never the one tested.
SDK_VERSION = "0.0.1-natives-test." + str(int(time.time()))

# case -> (value of ContextIndexOnnx, value of ContextIndexLlama)
CASES = {
    "cpu": ("Cpu", "Cpu"),
    "gpu": ("DirectML", "Cpu;Vulkan"),
}


def onnx_inline(flavour, rid):
    """The hand-written choice of ONNX Runtime for one platform: the lines an application had to copy."""
    win = rid.startswith("win")
    if flavour == "DirectML" and win:
        return ('<PackageReference Include="Microsoft.ML.OnnxRuntime.Managed" Version="1.24.4" />\n'
                '    <PackageReference Include="Microsoft.ML.OnnxRuntime.DirectML" Version="1.24.4" />')
    return ('<PackageReference Include="Microsoft.ML.OnnxRuntime.Managed" Version="1.32.0" />\n'
            '    <PackageReference Include="Microsoft.ML.OnnxRuntime" Version="1.32.0" />')


def llama_inline(flavours, rid):
    win = rid.startswith("win")
    lines = []
    packages = []
    names = [f.strip() for f in flavours.split(";") if f.strip()]
    if "Cpu" in names:
        packages.append(("LLamaSharp.Backend.Cpu", "LLamaSharp_Backend_Cpu"))
    if "Vulkan" in names and not rid.startswith("osx"):
        suffix = "Windows" if win else "Linux"
        packages.append(("LLamaSharp.Backend.Vulkan." + suffix, "LLamaSharp_Backend_Vulkan_" + suffix))
    for name, prop in packages:
        lines.append(f'<PackageReference Include="{name}" Version="1.1.2" GeneratePathProperty="true" ExcludeAssets="build;buildTransitive" />')
        lines.append(f'<Content Include="$(Pkg{prop})/LLamaSharpRuntimes/{rid}/**/*" Visible="false" CopyToOutputDirectory="PreserveNewest" '
                     f'Link="runtimes/{rid}/%(RecursiveDir)%(Filename)%(Extension)" />')
    return "\n    ".join(lines)


def naive(flavour, flavours, rid):
    """Every package a host could add, as plain references."""
    refs = ['<PackageReference Include="Microsoft.ML.OnnxRuntime.Managed" Version="1.32.0" />',
            '<PackageReference Include="Microsoft.ML.OnnxRuntime" Version="1.32.0" />',
            '<PackageReference Include="LLamaSharp.Backend.Cpu" Version="1.1.2" />']
    if "Vulkan" in flavours:
        suffix = "Windows" if rid.startswith("win") else "Linux"
        refs.append(f'<PackageReference Include="LLamaSharp.Backend.Vulkan.{suffix}" Version="1.1.2" />')
    return "\n    ".join(refs)


def nuget_config(feed):
    """Only the local feed (for the SDK package) and nuget.org, so that the SDK is certainly restored from the package that was just packed."""
    return ('<?xml version="1.0" encoding="utf-8"?>\n<configuration>\n  <packageSources>\n    <clear />\n'
            f'    <add key="local" value="{feed}" />\n    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />\n'
            '  </packageSources>\n  <packageSourceMapping>\n    <packageSource key="local"><package pattern="' + SDK_ID + '" /></packageSource>\n'
            '    <packageSource key="nuget.org"><package pattern="*" /></packageSource>\n  </packageSourceMapping>\n</configuration>\n')


def pack_sdk(work):
    """Packs the SDK package into <work>/feed and returns the folder."""
    feed = work / "feed"
    feed.mkdir()
    env = dict(os.environ, MSBUILDDISABLENODEREUSE="1", DOTNET_CLI_USE_MSBUILD_SERVER="0", DOTNET_CLI_TELEMETRY_OPTOUT="1")
    result = subprocess.run(["dotnet", "pack", str(SDK_PROJECT), "-c", "Release", "-o", str(feed), "-m:1", "-nodeReuse:false", "-v:m", "-nologo",
                             f"-p:Version={SDK_VERSION}"], env=env, capture_output=True, text=True)
    if result.returncode != 0 or not (feed / f"{SDK_ID}.{SDK_VERSION}.nupkg").is_file():
        print(result.stdout[-4000:])
        print(result.stderr[-4000:])
        raise SystemExit("packing the SDK failed")
    return feed


def project(kind, case, rid, cpm):
    onnx, llama = CASES[case]
    head = ('<Project Sdk="Microsoft.NET.Sdk">\n'
            + (f'  <Sdk Name="{SDK_ID}" Version="{SDK_VERSION}" />\n' if kind == "sdk" else '') +
            '  <PropertyGroup>\n'
            '    <OutputType>Exe</OutputType>\n'
            '    <TargetFramework>net11.0</TargetFramework>\n'
            '    <ImplicitUsings>enable</ImplicitUsings>\n'
            '    <Nullable>enable</Nullable>\n')
    if kind in ("props", "sdk"):
        head += f'    <ContextIndexOnnx>{onnx}</ContextIndexOnnx>\n    <ContextIndexLlama>{llama}</ContextIndexLlama>\n'
    head += '  </PropertyGroup>\n'
    refs = ('  <ItemGroup>\n'
            f'    <ProjectReference Include="{ROOT}/src/ContextIndex.Engine.Embeddings.Onnx/ContextIndex.Engine.Embeddings.Onnx.csproj" />\n'
            f'    <ProjectReference Include="{ROOT}/src/ContextIndex.Engine.Chat.LlamaCpp/ContextIndex.Engine.Chat.LlamaCpp.csproj" />\n'
            '  </ItemGroup>\n')
    if kind == "props":
        body = f'  <Import Project="{PROPS}" />\n'
    elif kind == "sdk":
        body = ""
    else:
        items = naive(onnx, llama, rid) if kind == "naive" else onnx_inline(onnx, rid) + "\n    " + llama_inline(llama, rid)
        body = f'  <ItemGroup>\n    {items}\n  </ItemGroup>\n'
    if cpm and kind not in ("props", "sdk"):
        # Central package management: the versions are in Directory.Packages.props, so a reference carries none.
        # The DirectML package needs the older managed part, which is not the central version.
        body = body.replace('Managed" Version="1.24.4"', 'Managed" VersionOverride="1.24.4"')
        body = body.replace(' Version="1.32.0"', '').replace(' Version="1.24.4"', '').replace(' Version="1.1.2"', '')
    return head + refs + body + '</Project>\n'


def central_versions():
    return ('<Project>\n  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>'
            '<CentralPackageTransitivePinningEnabled>false</CentralPackageTransitivePinningEnabled></PropertyGroup>\n'
            '  <ItemGroup>\n'
            '    <PackageVersion Include="Microsoft.ML.OnnxRuntime.Managed" Version="1.32.0" />\n'
            '    <PackageVersion Include="Microsoft.ML.OnnxRuntime" Version="1.32.0" />\n'
            '    <PackageVersion Include="Microsoft.ML.OnnxRuntime.DirectML" Version="1.24.4" />\n'
            '    <PackageVersion Include="LLamaSharp.Backend.Cpu" Version="1.1.2" />\n'
            '    <PackageVersion Include="LLamaSharp.Backend.Vulkan.Windows" Version="1.1.2" />\n'
            '    <PackageVersion Include="LLamaSharp.Backend.Vulkan.Linux" Version="1.1.2" />\n'
            '  </ItemGroup>\n</Project>\n')


HOST_RID = "win-x64" if os.name == "nt" else ("osx-arm64" if sys.platform == "darwin" else "linux-x64")


def publish(folder, rid):
    out = folder / "out"
    env = dict(os.environ, MSBUILDDISABLENODEREUSE="1", DOTNET_CLI_USE_MSBUILD_SERVER="0", DOTNET_CLI_TELEMETRY_OPTOUT="1")
    # "host" publishes without -r: no RuntimeIdentifier is set, the case where the native packages copy the files of every platform.
    cmd = ["dotnet", "publish", str(folder / "App.csproj"), "-c", "Release", "--no-self-contained", "-o", str(out),
           "-m:1", "-nodeReuse:false", "-v:m", "-nologo"] + ([] if rid == "host" else ["-r", rid])
    result = subprocess.run(cmd, cwd=folder, env=env, capture_output=True, text=True)
    if result.returncode != 0:
        print(result.stdout[-4000:])
        print(result.stderr[-4000:])
        raise SystemExit(f"publish failed: {folder} {rid}")
    return {str(p.relative_to(out)).replace("\\", "/"): p.stat().st_size
            for p in out.rglob("*") if p.is_file() and p.suffix not in (".pdb",) and p.name != "App.deps.json"}, result.stdout


def native_only(files):
    return {n: s for n, s in files.items() if n.startswith("runtimes/") or n.lower().endswith((".dll", ".so", ".dylib")) and "/" in n}


def mib(n):
    return f"{n / 1048576:.1f} MiB"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("work")
    ap.add_argument("--rids", default="win-x64,linux-x64")
    ap.add_argument("--cases", default="cpu,gpu")
    ap.add_argument("--keep", action="store_true")
    ap.add_argument("--deliveries", default="props,sdk", help="how the choice reaches the application: props (import by path), sdk (NuGet package)")
    args = ap.parse_args()
    work = Path(args.work).resolve()
    if work.exists() and any(work.iterdir()):
        raise SystemExit("the work folder must be new or empty")
    work.mkdir(parents=True, exist_ok=True)
    deliveries = [d for d in args.deliveries.split(",") if d]
    feed = pack_sdk(work) if "sdk" in deliveries else None
    failures = 0
    print(f"{'rid':<12}{'case':<6}{'cpm':<5}{'naive':>12}{'inline':>12}" + "".join(f"{d:>12}" for d in deliveries) + "  result")
    for rid in args.rids.split(","):
        real = HOST_RID if rid == "host" else rid
        for case in args.cases.split(","):
            for cpm in (False, True):
                if cpm and case != "gpu":
                    continue  # one central-management row is enough
                sizes = {}
                files = {}
                for kind in ("naive", "inline", *deliveries):
                    folder = work / f"{kind}-{case}-{rid}{'-cpm' if cpm else ''}"
                    folder.mkdir()
                    (folder / "App.csproj").write_text(project(kind, case, real, cpm), encoding="utf-8")
                    (folder / "Program.cs").write_text("Console.WriteLine(\"x\");\n", encoding="utf-8")
                    if kind == "sdk":
                        (folder / "nuget.config").write_text(nuget_config(feed), encoding="utf-8")
                    if cpm:
                        (folder / "Directory.Packages.props").write_text(central_versions(), encoding="utf-8")
                    files[kind], _ = publish(folder, rid)
                    sizes[kind] = sum(files[kind].values())
                verdict = "OK"
                for kind in deliveries:
                    if files[kind] != files["inline"] or sizes[kind] > sizes["naive"]:
                        verdict = "FAIL"
                        failures += 1
                        print(f"  {kind}: only there: {sorted(set(files[kind]) - set(files['inline']))[:10]}\n"
                              f"  {kind}: only in inline: {sorted(set(files['inline']) - set(files[kind]))[:10]}")
                print(f"{rid:<12}{case:<6}{'yes' if cpm else 'no':<5}{mib(sizes['naive']):>12}{mib(sizes['inline']):>12}"
                      + "".join(f"{mib(sizes[d]):>12}" for d in deliveries) + f"  {verdict}")
    if not args.keep:
        shutil.rmtree(work, ignore_errors=True)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
