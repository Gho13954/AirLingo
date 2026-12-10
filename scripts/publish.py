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
import xml.etree.ElementTree as ET

sys.dont_write_bytecode = True

ROOT = pathlib.Path(__file__).resolve().parents[1]
VERSION = ET.parse(ROOT / "Directory.Build.props").findtext("PropertyGroup/Version")
parser = argparse.ArgumentParser()
parser.add_argument("rid", choices=["osx-arm64", "osx-x64", "win-x64", "linux-x64"])
parser.add_argument("--offline-assets", type=pathlib.Path, default=ROOT / "artifacts/ct2-assets")
parser.add_argument("--output-root", type=pathlib.Path, default=ROOT.parent / "LocalServer/AirLingo")
args = parser.parse_args()
assets = args.offline_assets.resolve()
ocr = ROOT / "artifacts/ocr-assets"
sys.path.insert(0, str(ROOT / "scripts"))
from prepare_ocr import MODELS as OCR_MODELS
from prepare_speech import RESOURCES as SPEECH_RESOURCES, PACKAGES as SPEECH_PACKAGES
speech = ROOT / "artifacts/speech-assets"
hy = ROOT / "artifacts/hy-assets"
hy_model = hy / "models/HY-MT1.5-1.8B-Q4_K_M.gguf"
hy_runtime = hy / "runtime" / args.rid
if not hy_model.exists() or not (hy_runtime / ("llama-server.exe" if args.rid == "win-x64" else "llama-server")).exists():
    sys.exit("Run scripts/prepare_hunyuan.py before publishing.")
with hy_model.open("rb") as stream:
    if hashlib.file_digest(stream, "sha256").hexdigest() != "4383ac0c3c8e476de98ff979c2a3f069f8c4fb385e7860cf2d28da896cc477c7":
        sys.exit("HY model SHA-256 mismatch.")
for name in ["HY-License.txt", "llama-LICENSE", "NOTICE"]:
    if not (hy / name).exists():
        sys.exit("Missing HY license or notice: " + name)
for name, (_, expected) in SPEECH_RESOURCES.items():
    file = speech / name
    if not file.exists():
        sys.exit("Run scripts/prepare_speech.py " + args.rid + " before publishing.")
    with file.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != expected:
            sys.exit("Speech resource SHA-256 mismatch: " + name)
for name, (_, expected) in OCR_MODELS.items():
    file = ocr / name
    if not file.exists():
        sys.exit("Run scripts/prepare_ocr.py before publishing.")
    with file.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != expected:
            sys.exit("OCR resource SHA-256 mismatch: " + name)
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
packages = runtime / ("Lib/site-packages" if args.rid == "win-x64" else "lib/python3.12/site-packages")
for package in SPEECH_PACKAGES:
    name, version = package.split("==")
    if not (packages / (name.replace("-", "_") + "-" + version + ".dist-info")).exists():
        sys.exit("Run scripts/prepare_speech.py " + args.rid + ": missing " + package)
if args.rid == "win-x64" and not (runtime / "msvcp140.dll").exists():
    sys.exit("Bundle the Microsoft Visual C++ app-local runtime with scripts/prepare_windows_vcrt.py.")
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
# Import libraries belong to the SDK, not to the runnable application.
for file in binary.glob("onnxruntime*.lib"):
    file.unlink()
destination = (bundle / "Contents/Resources" if args.rid.startswith("osx-") else binary) / "offline"
shutil.copytree(hy_runtime, destination / "hunyuan/runtime", symlinks=True)
shutil.copy2(hy_model, destination / "hunyuan" / hy_model.name)
for name in ["HY-License.txt", "llama-LICENSE", "NOTICE"]:
    shutil.copy2(hy / name, destination / "hunyuan" / name)
shutil.copytree(ocr, destination / "ocr")
onnx_package = pathlib.Path.home() / ".nuget/packages/microsoft.ml.onnxruntime/1.32.0"
for name in ["LICENSE", "ThirdPartyNotices.txt"]:
    shutil.copy2(onnx_package / name, destination / "ocr" / ("ONNXRuntime-" + name))
for pair in ["zh-en", "en-zh", "ja-en", "en-ja"]:
    shutil.copytree(assets / "models" / pair, destination / "models" / pair)
shutil.copytree(runtime, destination / "runtime", symlinks=True,
                ignore=shutil.ignore_patterns("__pycache__", "*.pyc", "test", "tests", "include", "share", "idlelib", "tkinter", "_tkinter*", "tcl*", "tk*"))
shutil.copy2(ROOT / "src/AirLingo.Inference/worker.py", destination / "worker.py")
shutil.copy2(ROOT / "src/AirLingo.Inference/speech_worker.py", destination / "speech_worker.py")
shutil.copy2(ROOT / "src/AirLingo.Inference/speech_cpu.config", destination / "speech_cpu.config")
speech_destination = destination / "models/speech"
speech_destination.mkdir(parents=True, exist_ok=True)
for name in SPEECH_RESOURCES:
    shutil.copy2(speech / name, speech_destination / name)
shutil.copy2(manifest, destination / manifest.name)
if args.rid == "win-x64":
    for file in runtime.glob("*.dll"):
        if file.name.startswith(("msvcp", "vcruntime", "concrt")):
            shutil.copy2(file, destination / "hunyuan/runtime" / file.name)
            shutil.copy2(file, binary / file.name)  # ONNX Runtime's app-local C++ dependencies.
shutil.copy2(ROOT / "THIRD_PARTY_NOTICES.md", binary / "THIRD_PARTY_NOTICES.md")
if args.rid.startswith("osx-"):
    resources = bundle / "Contents/Resources"
    resources.mkdir(parents=True, exist_ok=True)
    shutil.copy2(ROOT / "src/AirLingo.Desktop/Assets/airlingo.icns", resources / "airlingo.icns")
    with (bundle / "Contents/Info.plist").open("wb") as stream:
        plistlib.dump({"CFBundleName": "AirLingo", "CFBundleDisplayName": "AirLingo", "CFBundleExecutable": "AirLingo",
                      "CFBundleIdentifier": "io.airlingo.desktop", "CFBundleVersion": VERSION, "CFBundleShortVersionString": VERSION,
                      "CFBundlePackageType": "APPL", "CFBundleIconFile": "airlingo.icns", "NSHighResolutionCapable": True,
                      "LSMinimumSystemVersion": "14.0",
                      "LSUIElement": True,
                      "NSMicrophoneUsageDescription": "使用麦克风在本机离线识别语音，不采集系统声音。"}, stream)
    if sys.platform == "darwin":
        from sign_macos import sign_bundle
        sign_bundle(bundle)
    else:
        sys.exit("Build the Mac release on macOS so its persistent signing identity can be verified.")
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
shutil.copy2(ROOT / "README.md", args.output_root / "README.md")
print(final)
