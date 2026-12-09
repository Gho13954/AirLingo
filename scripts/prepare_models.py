#!/usr/bin/env python3
"""Build-time only: download official OPUS weights and quantize for offline distribution."""
import concurrent.futures
import hashlib
import json
import pathlib
import shutil
import time
import urllib.request
import zipfile

ROOT = pathlib.Path(__file__).resolve().parents[1]
ASSETS = ROOT / "artifacts/ct2-assets"
SOURCES = {
    "zh-en": "Tatoeba-MT-models/zho-eng/opus-2020-07-17.zip",
    "en-zh": "Tatoeba-MT-models/eng-zho/opus-2020-07-17.zip",
    "ja-en": "OPUS-MT-models/ja-en/opus-2019-12-18.zip",
    "en-ja": "Tatoeba-MT-models/eng-jpn/opus+bt-2021-04-10.zip",
}
LOCK = json.loads((ROOT / "scripts/models.lock.json").read_text())


def verify(pair, archive):
    with archive.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != LOCK[pair]:
            raise RuntimeError("Official model archive SHA-256 mismatch: " + pair)


def download(pair, path):
    url = "https://object.pouta.csc.fi/" + path
    archive = ASSETS / "archives" / (pair + ".zip")
    archive.parent.mkdir(parents=True, exist_ok=True)
    if zipfile.is_zipfile(archive):
        verify(pair, archive)
        return archive
    part = archive.with_suffix(".part")
    if archive.exists():
        archive.replace(part)
    request = urllib.request.Request(url, headers={"Range": "bytes=0-0"})
    with urllib.request.urlopen(request, timeout=60) as response:
        size = int(response.headers["Content-Range"].split("/")[1])
    offset = part.stat().st_size if part.exists() else 0
    if offset >= size:
        raise RuntimeError("Invalid partial archive: " + str(part))
    chunks = ASSETS / "archives" / (pair + ".chunks")
    chunks.mkdir(exist_ok=True)
    ranges = [(i, min(i + 4 * 1024 * 1024, size) - 1) for i in range(offset, size, 4 * 1024 * 1024)]

    def fetch(bounds):
        start, end = bounds
        target = chunks / str(start)
        if target.exists() and target.stat().st_size == end - start + 1:
            return
        for attempt in range(5):
            try:
                request = urllib.request.Request(url, headers={"Range": f"bytes={start}-{end}"})
                with urllib.request.urlopen(request, timeout=90) as response:
                    if response.status != 206 or response.headers.get("Content-Range") != f"bytes {start}-{end}/{size}":
                        raise RuntimeError("Invalid HTTP range")
                    data = response.read()
                if len(data) != end - start + 1:
                    raise RuntimeError("Incomplete range")
                target.write_bytes(data)
                return
            except Exception:
                if attempt == 4:
                    raise
                time.sleep(attempt + 1)
    with concurrent.futures.ThreadPoolExecutor(8) as executor:
        list(executor.map(fetch, ranges))
    with part.open("ab") as output:
        for start, _ in ranges:
            with (chunks / str(start)).open("rb") as stream:
                shutil.copyfileobj(stream, output)
    with zipfile.ZipFile(part) as zipped:
        if zipped.testzip() is not None:
            raise RuntimeError("Archive CRC mismatch: " + pair)
    part.replace(archive)
    verify(pair, archive)
    shutil.rmtree(chunks)
    print("Downloaded", pair, archive.stat().st_size, flush=True)
    return archive


def convert(pair, archive):
    from ctranslate2.converters import OpusMTConverter
    destination = ASSETS / "models" / pair
    if (destination / "model.bin").exists() and (destination / "source.spm").exists():
        return
    unpacked = ASSETS / "original" / pair
    unpacked.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(archive) as zipped:
        for item in zipped.infolist():
            if not (unpacked / item.filename).resolve().is_relative_to(unpacked.resolve()):
                raise RuntimeError("Invalid archive path")
        zipped.extractall(unpacked)
    model_dir = next(unpacked.rglob("decoder.yml")).parent
    OpusMTConverter(str(model_dir)).convert(str(destination), quantization="int8", force=True)
    for name in ["source.spm", "target.spm"]:
        shutil.copy2(model_dir / name, destination / name)
    for file in model_dir.iterdir():
        if file.name.lower().startswith(("readme", "license")):
            shutil.copy2(file, destination / file.name)
    print("Converted", pair, flush=True)


if __name__ == "__main__":
    with concurrent.futures.ThreadPoolExecutor(4) as executor:
        downloaded = list(executor.map(lambda p: download(*p), SOURCES.items()))
    # Conversion is sequential: float32 source weights are build-only and memory intensive.
    for pair, archive in zip(SOURCES, downloaded):
        convert(pair, archive)
    manifest = {}
    for file in sorted((ASSETS / "models").rglob("*")):
        if file.is_file():
            with file.open("rb") as stream:
                manifest[str(file.relative_to(ASSETS))] = hashlib.file_digest(stream, "sha256").hexdigest()
    (ASSETS / "models.sha256.json").write_text(json.dumps(manifest, indent=2) + "\n")
