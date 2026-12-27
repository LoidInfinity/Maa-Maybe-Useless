"""Stage a local, offline OCR-only solver for regulation levels.

The two input archives are upstream releases, verified before any extraction.
No installation, driver setup, packet input or remote code download at runtime.
"""
import argparse
import hashlib
from pathlib import Path, PurePosixPath
from zipfile import ZipFile

SNAPSHOT = "0df9f8ab853593bb5dc1756fe7196aa39651d6f4"
SOURCE_SHA256 = "3f720a72b9d189d5667d853926197a5fb72c861cf1997f005a62d757e029971f"
PORTABLE_SHA256 = "3bcb1a7215dd14d77d416daf41dcb5601591c37f99443a5e743eaedd130b7ec5"


def source_file(name):
    if name in ("LICENSE","NOTICE.md","stronghold_maa/ui/index.html") or name.startswith("LICENSES/"):
        return True
    if not name.startswith(("stronghold_maa/", "stronghold_rl_ai/", "nana_placement/")):
        return False
    # This player is OCR only. Exclude the other backends and their utilities
    # even when the upstream source snapshot ships them alongside the OCR code.
    if name.startswith(("stronghold_maa/models/", "stronghold_maa/tests/", "stronghold_maa/packet_sidecar/",
                        "stronghold_maa/scripts/", "stronghold_maa/agent/packet_",
                        "stronghold_maa/native/", "stronghold_maa/frontend/")):
        return False
    if name in ("stronghold_maa/agent/stronghold_proto.py", "stronghold_maa/agent/battle_sim_regression.py",
                "stronghold_maa/desktop_app.py", "stronghold_maa/web_ui.py", "stronghold_maa/overlay_window.py"):
        return False
    return (name.endswith((".py",".json",".npz","LICENSE","requirements.txt"))
            or name.startswith(("stronghold_maa/resource/base/image/stronghold_flow/",
                                "stronghold_maa/alphaark/")))


def release_file(name):
    if name.startswith(("stronghold_maa/models/alphaark/", "stronghold_maa/resource/base/model/ocr/")):
        return True
    if not name.startswith("runtime/python/"):
        return False
    package = name.split("site-packages/")[-1].split("/")[0].lower()
    return not (package.startswith(("pyside6","shiboken6")) or "/__pycache__/" in name
                or "/tests/" in name or name.endswith(".pdb"))


def members(file, digest, select):
    with file.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != digest:
            raise ValueError(f"SHA-256 mismatch for {file.name}")
        stream.seek(0)
        with ZipFile(stream) as archive:
            for info in archive.infolist():
                if info.is_dir():
                    continue
                name = info.filename.partition("/")[2]
                if not name or not select(name):
                    continue
                path = PurePosixPath(name)
                if (path.is_absolute() or ".." in path.parts or str(path)!=name or ":" in name
                        or "\\" in name or info.file_size > 100_000_000):
                    raise ValueError(f"Unexpected file in package: {name}")
                yield name, archive.read(info)


def runtime(archives):
    yield from members(archives/"reference.zip", SOURCE_SHA256, source_file)
    yield from members(archives/"match-ai.zip", PORTABLE_SHA256, release_file)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("archives", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    dest = args.destination
    dest.mkdir(parents=True, exist_ok=False)
    size = 0
    for name, blob in runtime(args.archives):
        target = dest/name
        target.parent.mkdir(parents=True,exist_ok=True)
        with target.open("xb") as f:
            f.write(blob)
        size += len(blob)
    scripts = Path(__file__).resolve().parents[1]/"ProtocolRank"
    for script in [*scripts.glob("*.py"), scripts/"Markers.npz"]:
        (dest/script.name).write_bytes(script.read_bytes())
    print(f"Staged {size:,} bytes at {dest}")


if __name__ == "__main__":
    main()
