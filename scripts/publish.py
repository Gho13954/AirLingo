#!/usr/bin/env python3
"""Build complete self-contained offline bundles from prepared, checksum-verified assets."""
import argparse
import hashlib
import json
import pathlib
import plistlib
import shutil
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument("rid", choices=["osx-arm64", "osx-x64", "win-x64", "linux-x64"])
parser.add_argument("--offline-assets", type=pathlib.Path, default=ROOT / "artifacts/ct2-assets")
parser.add_argument("--output-root", type=pathlib.Path, default=ROOT.parent / "LocalServer/AirLingo")
args = parser.parse_args()
assets = args.offline_assets.resolve()
manifest = assets / "models.sha256.json"
if not manifest.exists():
    sys.exit("Run scripts/prepare_models.py before publishing.")
checksums = json.loads(manifest.read_text())
for pair in ["zh-en", "en-zh", "ja-en", "en-ja"]:
    for name in ["model.bin", "config.json", "shared_vocabulary.json", "source.spm", "target.spm", "LICENSE"]:
        key = f"models/{pair}/{name}"
        file = assets / key
        if not file.exists() or key not in checksums:
            sys.exit("Missing bundled resource or checksum: " + key)
for name, expected in checksums.items():
    with (assets / name).open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != expected:
            sys.exit("Resource SHA-256 mismatch: " + name)
runtime = assets / "runtime" / args.rid
python = runtime / ("python.exe" if args.rid == "win-x64" else "bin/python3.12")
if not python.exists():
    sys.exit("Run scripts/prepare_runtime.py " + args.rid)
if args.rid == "win-x64" and not (runtime / "msvcp140.dll").exists():
    sys.exit("Bundle the Microsoft Visual C++ app-local runtime with scripts/prepare_windows_vcrt.py.")
hy = ROOT / "artifacts/hy-assets"
hy_model = hy / "models/HY-MT1.5-1.8B-Q4_K_M.gguf"
with hy_model.open("rb") as stream:
    if hashlib.file_digest(stream, "sha256").hexdigest() != "4383ac0c3c8e476de98ff979c2a3f069f8c4fb385e7860cf2d28da896cc477c7":
        sys.exit("Bundled HY model SHA-256 mismatch.")
hy_runtime = hy / "runtime" / args.rid
if not (hy_runtime / ("llama-server.exe" if args.rid == "win-x64" else "llama-server")).exists():
    sys.exit("Run scripts/prepare_hunyuan.py before publishing.")
output = args.output_root.resolve() / args.rid
stage = output / ".staging"
if stage.exists():
    shutil.rmtree(stage)
bundle = stage / ("AirLingo.app" if args.rid.startswith("osx-") else "AirLingo")
binary = bundle / "Contents/MacOS" if args.rid.startswith("osx-") else bundle
binary.mkdir(parents=True, exist_ok=True)
subprocess.run(["dotnet", "publish", str(ROOT / "src/AirLingo.Desktop"), "-c", "Release", "-r", args.rid,
                "--artifacts-path", str(args.output_root.resolve() / ".build" / args.rid),
                "--self-contained", "true", "-p:PublishTrimmed=false", "-p:PublishSingleFile=false", "-m:1", "-nr:false", "-o", str(binary)], check=True)
destination = (bundle / "Contents/Resources" if args.rid.startswith("osx-") else binary) / "offline"
for pair in ["zh-en", "en-zh", "ja-en", "en-ja"]:
    shutil.copytree(assets / "models" / pair, destination / "models" / pair)
shutil.copytree(runtime, destination / "runtime", symlinks=True,
                ignore=shutil.ignore_patterns("__pycache__", "*.pyc", "test", "tests", "include", "share", "idlelib", "tkinter", "_tkinter*", "tcl*", "tk*"))
shutil.copy2(ROOT / "src/AirLingo.Inference/worker.py", destination / "worker.py")
shutil.copy2(manifest, destination / manifest.name)
shutil.copytree(hy_runtime, destination / "hunyuan/runtime", symlinks=True)
shutil.copy2(hy_model, destination / "hunyuan" / hy_model.name)
for name in ["HY-License.txt", "llama-LICENSE", "NOTICE"]:
    shutil.copy2(hy / name, destination / "hunyuan" / name)
if args.rid == "win-x64":
    for file in runtime.glob("*.dll"):
        if file.name.startswith(("msvcp", "vcruntime", "concrt")):
            shutil.copy2(file, destination / "hunyuan/runtime" / file.name)
shutil.copy2(ROOT / "THIRD_PARTY_NOTICES.md", binary / "THIRD_PARTY_NOTICES.md")
if args.rid.startswith("osx-"):
    resources = bundle / "Contents/Resources"
    resources.mkdir(parents=True, exist_ok=True)
    shutil.copy2(ROOT / "src/AirLingo.Desktop/Assets/airlingo.icns", resources / "airlingo.icns")
    with (bundle / "Contents/Info.plist").open("wb") as stream:
        plistlib.dump({"CFBundleName": "AirLingo", "CFBundleDisplayName": "AirLingo", "CFBundleExecutable": "AirLingo",
                      "CFBundleIdentifier": "io.airlingo.desktop", "CFBundleVersion": "1.2.0", "CFBundleShortVersionString": "1.2.0",
                      "CFBundlePackageType": "APPL", "CFBundleIconFile": "airlingo.icns", "NSHighResolutionCapable": True,
                      "LSMinimumSystemVersion": "12.0"}, stream)
    if sys.platform == "darwin":
        subprocess.run(["codesign", "--force", "--deep", "--sign", "-", str(bundle)], check=True)
else:
    shutil.copy2(ROOT / "src/AirLingo.Desktop/Assets/airlingo.png", binary / "airlingo.png")
final = output / bundle.name
if final.exists():
    shutil.rmtree(final)
bundle.rename(final)
shutil.rmtree(stage)
build = args.output_root.resolve() / ".build" / args.rid
if build.exists():
    shutil.rmtree(build)
if build.parent.exists() and not any(build.parent.iterdir()):
    build.parent.rmdir()
print(final)
