#!/usr/bin/env python3
"""Prepare the single, offline SenseVoice INT8 model and portable media runtime."""
import argparse
import hashlib
import os
import pathlib
import subprocess

ROOT = pathlib.Path(__file__).resolve().parents[1]
DEST = ROOT / "artifacts/speech-assets"
BASE = "https://huggingface.co/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/2365baeacb507f821a0c8120fcee3d484dba7a07/"
RESOURCES = {
    "model.int8.onnx": (BASE + "model.int8.onnx", "c71f0ce00bec95b07744e116345e33d8cbbe08cef896382cf907bf4b51a2cd51"),
    "tokens.txt": (BASE + "tokens.txt", "f449eb28dc567533d7fa59be34e2abca8784f771850c78a47fb731a31429a1dc"),
    "silero_vad.onnx": ("https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx", "9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6"),
    "SenseVoice-LICENSE": ("https://raw.githubusercontent.com/modelscope/FunASR/main/MODEL_LICENSE", "7dba975a2069691db4992b0592d70828b330d2f8a30a71450f4e152a554e84f8"),
    "Silero-LICENSE": ("https://raw.githubusercontent.com/snakers4/silero-vad/master/LICENSE", "2e63e9a38b6e8fc0c7bc37ce174caca1862870856c6daf5697cfb785e925520b"),
    "sherpa-onnx-LICENSE": ("https://raw.githubusercontent.com/k2-fsa/sherpa-onnx/v2.0.3/LICENSE", "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30"),
    "FFmpeg-LGPLv3": ("https://raw.githubusercontent.com/FFmpeg/FFmpeg/n9.0.2/COPYING.LGPLv3", "da7eabb7bafdf7d3ae5e9f223aa5bdc1eece45ac569dc21b3b037520b4464768"),
    "FFmpeg-GPLv3": ("https://raw.githubusercontent.com/FFmpeg/FFmpeg/n9.0.2/COPYING.GPLv3", "8ceb4b9ee5adedde47b31e975c1d90c73ad27b6b165a1dcd80c7c545eb65b903"),
}
PLATFORMS = {"osx-arm64": "aarch64-apple-darwin", "osx-x64": "x86_64-apple-darwin", "win-x64": "x86_64-pc-windows-msvc"}
PACKAGES = ["sherpa-onnx==2.0.3", "sherpa-onnx-core==2.0.3", "av==19.0.2", "sounddevice==0.5.6", "cffi==2.1.1", "pycparser==2.23"]


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=PLATFORMS)
    parser.add_argument("--uv", default="uv")
    args = parser.parse_args()
    runtime = ROOT / "artifacts/ct2-assets/runtime" / args.rid
    if not runtime.exists():
        parser.error("Prepare the shared Python runtime with prepare_runtime.py first.")
    DEST.mkdir(parents=True, exist_ok=True)
    for name, (url, checksum) in RESOURCES.items():
        target = DEST / name
        if target.exists() and digest(target) == checksum:
            continue
        partial = target.with_name(name + ".partial")
        # Interrupted transfers can be resumed without downloading the model again.
        subprocess.run(["curl", "--http1.1", "-fLSs", "-C", "-", "--connect-timeout", "30", "--max-time", "1800", url, "-o", str(partial)], check=True)
        if digest(partial) != checksum:
            raise ValueError("Speech resource SHA-256 mismatch: " + name)
        partial.replace(target)
    packages = runtime / ("Lib/site-packages" if args.rid == "win-x64" else "lib/python3.12/site-packages")
    subprocess.run([args.uv, "pip", "install", "--python-version", "3.12", "--python-platform", PLATFORMS[args.rid],
                    "--only-binary", ":all:", "--no-deps", "--target", str(packages), *PACKAGES],
                   env={**os.environ, "MACOSX_DEPLOYMENT_TARGET": "14.0"}, check=True)
    print(DEST)


if __name__ == "__main__":
    main()
