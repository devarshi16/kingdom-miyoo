#!/usr/bin/env python3
"""Create a deterministic BYOD archive; never walk the developer's game-data tree."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import zipfile

ROOT = Path(__file__).resolve().parents[1]
GAME = "Roms/PORTS/Games/KingdomNewLands/"
RUNTIME = ["knl.sh", "lib/libknlcore.so", "lib/libgssapi_krb5.so.2", "mono/bin/mono-sgen", "mono/COPYRIGHT",
           "mono/lib/libmono-native.so", "mono/etc/mono/config"]
RUNTIME += ["managed/" + n for n in ("UnityEngine.dll", "Rewired_Core.dll", "knl.dll")]
RUNTIME += ["mono/lib/mono/4.5/" + n + ".dll" for n in
            ("mscorlib", "System", "System.Core", "System.Xml", "System.Configuration", "Mono.Security")]
RUNTIME += ["lib/libknlimport.so"]
RUNTIME += ["importer/" + n for n in ("NativeImporter.exe", "Mono.Cecil.dll", "unity2017.knlt",
                                   "supported_build.json", "supported_build_steam.json", "supported_build_steam_windows.json", "build-id.txt", "runtime.json")]
RUNTIME += ["importer/licenses/" + n for n in ("Mono.Cecil-LICENSE", "Pillow-LICENSE", "UnityPy-LICENSE",
             "libogg-COPYING", "libvorbis-COPYING", "vgmstream-COPYING")]
PORT_NOTICES = {
    "THIRD_PARTY_NOTICES.md": "THIRD_PARTY_NOTICES.md",
    "licenses/GCC-COPYING3": "licenses/GCC-COPYING3",
    "licenses/GCC-COPYING.RUNTIME": "licenses/GCC-COPYING.RUNTIME",
}


# Each variant ships the same runtime and only the verified game-build profiles for its store.
VARIANTS = {"epic": ["supported_build.json"], "steam": ["supported_build_steam.json", "supported_build_steam_windows.json"]}


def build_variant(variant, payload, args, version, commit, dirty):
    profiles = VARIANTS[variant]
    payload = dict(payload)
    for names in VARIANTS.values():
        for name in names:
            payload.pop(GAME + "importer/" + name, None)
    for name in profiles:
        payload[GAME + "importer/" + name] = (ROOT / "tools" / name).read_bytes()
    manifest = {"version": version, "variant": variant, "profiles": profiles, "source_commit": commit,
                "source_modified": dirty, "files": {n: hashlib.sha256(b).hexdigest() for n, b in sorted(payload.items())}}
    payload[GAME + "release-manifest.json"] = (json.dumps(manifest, indent=2) + "\n").encode()
    args.out.mkdir(parents=True, exist_ok=True)
    destination = args.out / ("KingdomNewLands-MiyooMini-" + version + "-" + variant + ".zip")
    temporary = destination.with_suffix(".zip.tmp")
    try:
        with zipfile.ZipFile(temporary, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
            for name, data in sorted(payload.items()):
                info = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
                info.create_system = 3
                mode = 0o755 if name.endswith((".sh", ".port", "mono-sgen")) else 0o644
                info.external_attr = (0o100000 | mode) << 16
                archive.writestr(info, data, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
        with zipfile.ZipFile(temporary) as archive:
            if archive.testzip():
                raise ValueError("Archive verification failed")
        temporary.replace(destination)
    finally:
        temporary.unlink(missing_ok=True)
    sha = hashlib.sha256(destination.read_bytes()).hexdigest()
    destination.with_suffix(".zip.sha256").write_text(sha + "  " + destination.name + "\n")
    print("Candidate: " + str(destination))
    print("SHA256: " + sha)
    return destination


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--build", type=Path, default=ROOT / "engine/build-miyoo")
    ap.add_argument("--out", type=Path, default=ROOT / "dist")
    ap.add_argument("--variant", choices=sorted(VARIANTS), action="append",
                    help="Game-build variant to package (repeat for several). Default: all.")
    args = ap.parse_args()
    version = (ROOT / "VERSION").read_text().strip()
    payload = {}
    for name in RUNTIME:
        payload[GAME + name] = (args.build / GAME / name).read_bytes()
    shortcut = "Roms/PORTS/Shortcuts/Strategy/Kingdom New Lands.port"
    payload[shortcut] = (ROOT / "engine/miyoo/Kingdom New Lands.port").read_bytes()
    for src, dst in PORT_NOTICES.items():
        payload[GAME + dst] = (ROOT / src).read_bytes()
    payload[GAME + "COPY_GAME_FILES_HERE.txt"] = b"Copy your complete original Kingdom_Data folder here, beside knl.sh. Launch Kingdom New Lands in Ports; first launch prepares the game files. See README.md.\n"
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    dirty = bool(subprocess.check_output(["git", "status", "--porcelain", "--untracked-files=no"], cwd=ROOT))
    for variant in args.variant or sorted(VARIANTS):
        build_variant(variant, payload, args, version, commit, dirty)
    if dirty:
        print("Source tree has uncommitted changes; commit before publishing.")


if __name__ == "__main__":
    main()
