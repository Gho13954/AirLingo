#!/usr/bin/env python3
"""Use one persistent, local code-signing identity for every AirLingo build."""
import argparse
import json
import os
import pathlib
import plistlib
import secrets
import shlex
import subprocess
import sys
import tempfile

STATE = pathlib.Path.home() / "Library/Application Support/AirLingoBuild/signing"
IDENTITY = STATE / "identity.json"
KEYCHAIN = STATE / "AirLingo.keychain-db"
PASSWORD = STATE / "keychain-password"
BUNDLE_ID = "io.airlingo.desktop"


def run(*args, data=None):
    result = subprocess.run(args, input=data, capture_output=True, text=True)
    if result.returncode:
        # Never include command arguments: keychain operations contain a password.
        raise RuntimeError(f"{pathlib.Path(args[0]).name} failed: {result.stderr.strip()}")
    return result.stdout


def initialize():
    if IDENTITY.exists():
        return
    if STATE.exists() and any(STATE.iterdir()):
        raise RuntimeError(f"Signing state is incomplete. Recover the existing identity in {STATE}; do not generate a replacement.")
    STATE.mkdir(parents=True, mode=0o700, exist_ok=True)
    STATE.chmod(0o700)
    password = secrets.token_urlsafe(36)
    PASSWORD.write_text(password)
    PASSWORD.chmod(0o600)
    previous_keychains = run("security", "list-keychains", "-d", "user")
    try:
        with tempfile.TemporaryDirectory(prefix="identity-", dir=STATE) as temporary:
            temp = pathlib.Path(temporary)
            key = temp / "private.pem"
            cert = STATE / "certificate.pem"
            run("openssl", "req", "-x509", "-newkey", "rsa:3072", "-sha256", "-days", "7300", "-nodes",
                "-subj", "/CN=AirLingo Local Code Signing/O=AirLingo",
                "-addext", "basicConstraints=critical,CA:FALSE",
                "-addext", "keyUsage=critical,digitalSignature",
                "-addext", "extendedKeyUsage=critical,codeSigning",
                "-keyout", str(key), "-out", str(cert))
            key.chmod(0o600)
            # Keep an encrypted backup outside source and release directories.
            backup = STATE / "identity.p12"
            run("openssl", "pkcs12", "-export", "-inkey", str(key), "-in", str(cert),
                "-name", "AirLingo Local Code Signing", "-out", str(backup),
                "-passout", "file:" + str(PASSWORD), "-keypbe", "PBE-SHA1-3DES", "-certpbe", "PBE-SHA1-3DES", "-macalg", "sha1")
            backup.chmod(0o600)
            run("security", "create-keychain", "-p", password, str(KEYCHAIN))
            run("security", "set-keychain-settings", "-lut", "300", str(KEYCHAIN))
            run("security", "unlock-keychain", "-p", password, str(KEYCHAIN))
            run("security", "import", str(backup), "-k", str(KEYCHAIN), "-P", password, "-T", "/usr/bin/codesign")
            run("security", "set-key-partition-list", "-S", "apple-tool:,codesign:", "-s", "-k", password, str(KEYCHAIN))
            fingerprint = run("openssl", "x509", "-in", str(cert), "-noout", "-fingerprint", "-sha1").strip().split("=", 1)[1].replace(":", "")
            IDENTITY.write_text(json.dumps({"sha1": fingerprint, "bundle_id": BUNDLE_ID}, indent=2) + "\n")
            IDENTITY.chmod(0o600)
    finally:
        if KEYCHAIN.exists():
            run("security", "lock-keychain", str(KEYCHAIN))
        # Creating a keychain may add it to the search list; keep the user's list intact.
        run("security", "list-keychains", "-d", "user", "-s", *shlex.split(previous_keychains))


def sign_bundle(bundle):
    if sys.platform != "darwin":
        raise RuntimeError("macOS bundles must be signed on macOS.")
    if not all(path.exists() for path in (IDENTITY, KEYCHAIN, PASSWORD)):
        raise RuntimeError("Run python3 scripts/sign_macos.py --initialize once, or restore the existing signing identity. Ad-hoc signing is not used.")
    identity = json.loads(IDENTITY.read_text())
    with (bundle / "Contents/Info.plist").open("rb") as stream:
        bundle_id = plistlib.load(stream)["CFBundleIdentifier"]
    if bundle_id != identity["bundle_id"] or bundle_id != BUNDLE_ID:
        raise RuntimeError("Bundle identifier changed; refusing to change the app's permission identity.")
    password = PASSWORD.read_text()
    try:
        run("security", "unlock-keychain", "-p", password, str(KEYCHAIN))
        run("codesign", "--force", "--deep", "--timestamp=none", "--keychain", str(KEYCHAIN), "--sign", identity["sha1"], str(bundle))
        run("codesign", "--verify", "--deep", "--strict", str(bundle))
        info = subprocess.run(["codesign", "-d", "-r-", str(bundle)], capture_output=True, text=True, check=True)
        requirement = next(line.split("designated => ", 1)[1] for line in (info.stdout + info.stderr).splitlines() if "designated => " in line)
        if "cdhash" in requirement or identity["sha1"].lower() not in requirement.lower():
            raise RuntimeError("The signature does not use the persistent certificate identity.")
        if identity.get("requirement") not in (None, requirement):
            raise RuntimeError("Designated requirement changed; the existing release has not been replaced.")
        if "requirement" not in identity:
            identity["requirement"] = requirement
            IDENTITY.write_text(json.dumps(identity, indent=2) + "\n")
        print("Signed with persistent AirLingo identity: " + identity["sha1"])
    finally:
        run("security", "lock-keychain", str(KEYCHAIN))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", nargs="?", type=pathlib.Path)
    parser.add_argument("--initialize", action="store_true")
    args = parser.parse_args()
    os.umask(0o077)
    try:
        if args.initialize:
            initialize()
            print("Persistent signing identity: " + str(STATE))
        if args.bundle:
            sign_bundle(args.bundle.resolve())
    except (RuntimeError, OSError) as error:
        sys.exit(str(error))
