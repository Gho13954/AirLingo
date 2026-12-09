#!/usr/bin/env python3
"""Extract the official x64 VC redistributables for app-local use; never run an installer."""
import argparse
import hashlib
import pathlib
import shutil
import struct
import subprocess
import urllib.request
import xml.etree.ElementTree as XML

ROOT = pathlib.Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument("--sevenzip", default=shutil.which("7zz") or shutil.which("7z") or "7zz")
args = parser.parse_args()
build = ROOT / "artifacts/build-tools/vcrt"
build.mkdir(parents=True, exist_ok=True)
redist = build / "vc_redist.x64.exe"
if not redist.exists():
    urllib.request.urlretrieve("https://aka.ms/vc14/vc_redist.x64.exe", redist)
data = redist.read_bytes()
if hashlib.sha256(data).hexdigest() != "9c02c9ed120f671b900e6b9471d890e3b2414117a7e53f4ae2e855466fa2b7c9":
    raise RuntimeError("Microsoft redistributable changed; verify and update its SHA-256 before packaging.")
offset = 0
containers = []
while (offset := data.find(b"MSCF", offset)) >= 0:
    length = struct.unpack_from("<I", data, offset + 8)[0]
    if 36 < length <= len(data) - offset:
        cab = build / f"container-{len(containers)}.cab"
        cab.write_bytes(data[offset:offset + length])
        containers.append(cab)
    offset += 4
for cab in containers:
    subprocess.run([args.sevenzip, "x", "-y", "-o" + str(build / cab.stem), str(cab)], check=True, stdout=subprocess.DEVNULL)
manifest = XML.parse(build / "container-0/0")
payload = next(e.attrib["SourcePath"] for e in manifest.getroot().iter()
               if e.tag.endswith("Payload") and e.attrib.get("FilePath", "").lower().endswith("vcruntimeminimum_amd64\\cab1.cab"))
subprocess.run([args.sevenzip, "x", "-y", "-o" + str(build / "native"), str(build / "container-1" / payload)], check=True, stdout=subprocess.DEVNULL)
destination = ROOT / "artifacts/ct2-assets/runtime/win-x64"
destination.mkdir(parents=True, exist_ok=True)
for file in (build / "native").glob("*.dll_amd64"):
    shutil.copy2(file, destination / file.name.removesuffix("_amd64"))
print(destination)
