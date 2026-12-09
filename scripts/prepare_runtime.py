#!/usr/bin/env python3
"""Build portable inference runtimes. End users never need to install Python or packages."""
import argparse
import pathlib
import shutil
import subprocess

ROOT = pathlib.Path(__file__).resolve().parents[1]
PLATFORMS = {
    "osx-arm64": ("macos-aarch64-none", "aarch64-apple-darwin"),
    "osx-x64": ("macos-x86_64-none", "x86_64-apple-darwin"),
    "win-x64": ("windows-x86_64-none", "x86_64-pc-windows-msvc"),
    "linux-x64": ("linux-x86_64-gnu", "x86_64-unknown-linux-gnu"),
}
parser = argparse.ArgumentParser()
parser.add_argument("rid", choices=PLATFORMS)
parser.add_argument("--uv", default="uv")
args = parser.parse_args()
platform, wheel_platform = PLATFORMS[args.rid]
installation = "cpython-3.12.16-" + platform
build = ROOT / "artifacts/build-tools/python"
subprocess.run([args.uv, "python", "install", installation, "--install-dir", str(build), "--no-bin"], check=True)
target = ROOT / "artifacts/ct2-assets/runtime" / args.rid
shutil.copytree(build / installation, target, dirs_exist_ok=True, symlinks=True)
packages = target / ("Lib/site-packages" if args.rid.startswith("win-") else "lib/python3.12/site-packages")
subprocess.run([args.uv, "pip", "install", "--python-version", "3.12", "--python-platform", wheel_platform,
                "--only-binary", ":all:", "--target", str(packages),
                "ctranslate2==4.9.2", "sentencepiece==0.2.1", "opencc-python-reimplemented==0.1.7",
                "numpy==2.5.5", "pyyaml==6.0.4"], check=True)
print(target)
