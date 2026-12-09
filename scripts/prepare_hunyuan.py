#!/usr/bin/env python3
"""Prepare pinned, verified llama.cpp binaries for the optional bundled HY model."""
import concurrent.futures
import hashlib
import pathlib
import shutil
import tarfile
import urllib.request
import zipfile

ROOT = pathlib.Path(__file__).resolve().parents[1]
ASSETS = ROOT / 'artifacts/hy-assets'
RELEASE = 'b13065'
RUNTIMES = {
    'osx-arm64': ('macos-arm64.tar.gz', '663f851fe4a5c9b0ecc33be0c6af136f1fd1c9c1aaba8a654c066157f388d2d2'),
    'osx-x64': ('macos-x64.tar.gz', '1457b3643a5776751c26c137250dc3a494766122453fd7461dea80787bf59d26'),
    'linux-x64': ('ubuntu-x64.tar.gz', 'e75f3303b42c92baaf5303e45aed39b25560cee5582c203d3222fd572d2034a4'),
    'win-x64': ('win-cpu-x64.zip', '27ae162bcf99e46403d6a4b9317014943ca6e378532b6123edafe2b2efdec948'),
}

def prepare(item):
    rid, (suffix, digest) = item
    archive = ASSETS / 'downloads' / suffix
    archive.parent.mkdir(parents=True, exist_ok=True)
    if not archive.exists():
        urllib.request.urlretrieve(f'https://github.com/ggml-org/llama.cpp/releases/download/{RELEASE}/llama-{RELEASE}-bin-{suffix}', archive)
    with archive.open('rb') as stream:
        assert hashlib.file_digest(stream, 'sha256').hexdigest() == digest, rid
    unpack = ASSETS / 'unpacked' / rid
    unpack.mkdir(parents=True, exist_ok=True)
    if suffix.endswith('.zip'):
        with zipfile.ZipFile(archive) as z:
            z.extractall(unpack)
    else:
        with tarfile.open(archive) as t:
            t.extractall(unpack, filter='data')
    name = 'llama-server.exe' if rid == 'win-x64' else 'llama-server'
    server = next(unpack.rglob(name))
    dest = ASSETS / 'runtime' / rid
    dest.mkdir(parents=True, exist_ok=True)
    for file in server.parent.iterdir():
        if file.is_file() and (file.name == name or '.dylib' in file.name or '.so' in file.name or file.suffix == '.dll' or file.suffix == '.metal'):
            if '-impl' in file.name and 'server-impl' not in file.name:
                continue
            target = dest / file.name
            if target.exists() or target.is_symlink():
                target.unlink()
            shutil.copy2(file, target, follow_symlinks=False)
    print('Verified', rid, flush=True)

def prepare_model():
    name = 'HY-MT1.5-1.8B-Q4_K_M.gguf'
    model = ASSETS / 'models' / name
    expected = '4383ac0c3c8e476de98ff979c2a3f069f8c4fb385e7860cf2d28da896cc477c7'
    model.parent.mkdir(parents=True, exist_ok=True)
    if model.exists():
        with model.open('rb') as stream:
            if hashlib.file_digest(stream, 'sha256').hexdigest() == expected:
                return
    temporary = model.with_suffix('.partial')
    with urllib.request.urlopen('https://huggingface.co/tencent/HY-MT1.5-1.8B-GGUF/resolve/main/' + name, timeout=60) as source, temporary.open('wb') as output:
        shutil.copyfileobj(source, output, 1024 * 1024)
    with temporary.open('rb') as stream:
        if hashlib.file_digest(stream, 'sha256').hexdigest() != expected:
            raise RuntimeError('HY model checksum mismatch')
    temporary.replace(model)
    print('Verified HY model', flush=True)


if __name__ == '__main__':
    prepare_model()
    with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
        list(pool.map(prepare, RUNTIMES.items()))
    for name, url in {
        'HY-License.txt': 'https://huggingface.co/tencent/HY-MT1.5-1.8B-GGUF/resolve/main/License.txt',
        'llama-LICENSE': f'https://raw.githubusercontent.com/ggml-org/llama.cpp/{RELEASE}/LICENSE',
    }.items():
        urllib.request.urlretrieve(url, ASSETS / name)
    (ASSETS / 'NOTICE').write_text('Tencent HY is licensed under the Tencent HY Community License Agreement, Copyright © 2025 Tencent. All Rights Reserved. The trademark rights of “Tencent HY” are owned by Tencent or its affiliate.\n\nAirLingo is an independent application. Tencent is not affiliated with, associated with, sponsoring, or endorsing AirLingo.\n', encoding='utf-8')
