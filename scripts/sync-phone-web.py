#!/usr/bin/env python3
"""Restore locked PDF preview assets and generate the Windows bridge web directory."""
import argparse
import base64
import hashlib
import io
import json
from pathlib import Path
import shutil
import tarfile
import urllib.request

ROOT = Path(__file__).resolve().parent.parent
SOURCE = ROOT / "shared/phone-web"
WINDOWS = ROOT / "DCP7180Windows"
DESTINATION = WINDOWS / "remote-server/internal/bridge/web"


def restore_pdfjs(dependency):
    missing = {name: digest for name, digest in dependency["files"].items()
               if not (SOURCE / name).is_file()}
    if not missing:
        return

    archive_file = WINDOWS / "output/downloads" / f"pdfjs-dist-{dependency['version']}.tgz"
    if archive_file.is_file():
        data = archive_file.read_bytes()
    else:
        with urllib.request.urlopen(dependency["url"], timeout=90) as response:
            data = response.read()
    integrity = "sha512-" + base64.b64encode(hashlib.sha512(data).digest()).decode()
    if integrity != dependency["integrity"]:
        raise SystemExit("PDF.js archive does not match its locked integrity.")

    assets = {}
    with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as package:
        for name, expected in missing.items():
            relative = name.removeprefix("vendor/pdfjs/")
            if relative == "LICENSE.txt":
                relative = "LICENSE"
            elif relative in {"pdf.min.mjs", "pdf.worker.min.mjs"}:
                relative = "legacy/build/" + relative
            member = package.getmember("package/" + relative)
            if not member.isfile():
                raise SystemExit("PDF.js asset is not a regular file: " + relative)
            with package.extractfile(member) as stream:
                content = stream.read()
            if hashlib.sha256(content).hexdigest() != expected:
                raise SystemExit("PDF.js asset does not match its locked digest: " + name)
            assets[name] = content

    if not archive_file.exists():
        archive_file.parent.mkdir(parents=True, exist_ok=True)
        archive_file.write_bytes(data)
    for name, content in assets.items():
        target = SOURCE / name
        if target.is_symlink():
            raise SystemExit("Refusing symlink: " + str(target))
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(content)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true", help="Verify prepared files without downloads or writes")
    args = parser.parse_args()
    lock = json.loads((SOURCE / "dependency-lock.json").read_text(encoding="utf-8"))
    if not args.check:
        restore_pdfjs(lock["pdfjs"])

    files = {p.relative_to(SOURCE).as_posix(): p for p in SOURCE.rglob("*") if p.is_file() and not p.is_symlink()}
    if not {"index.html", "app.js", "ui.js", "style.css", "pdf-preview.mjs", "dependency-lock.json"} <= files.keys():
        raise SystemExit("Canonical phone web source incomplete")
    preview = files["pdf-preview.mjs"].read_text(encoding="utf-8")
    for name in ("vendor/pdfjs/pdf.min.mjs", "vendor/pdfjs/pdf.worker.min.mjs"):
        version = lock["pdfjs"]["files"][name][:16]
        if f'"/{name}?v={version}"' not in preview:
            raise SystemExit("PDF preview cache version differs from locked dependency: " + name)
    for dependency in lock.values():
        for name, digest in dependency["files"].items():
            if name not in files or hashlib.sha256(files[name].read_bytes()).hexdigest() != digest:
                raise SystemExit("Missing or changed locked asset: " + name)

    existing = {p.relative_to(DESTINATION).as_posix() for p in DESTINATION.rglob("*") if p.is_file()}
    extras = existing - files.keys()
    if extras:
        raise SystemExit("Unexpected files retained in the bridge: " + ", ".join(sorted(extras)))
    for name, source in files.items():
        target = DESTINATION / name
        if target.is_symlink():
            raise SystemExit("Refusing symlink: " + str(target))
        if target.is_file() and target.read_bytes() == source.read_bytes():
            continue
        if args.check:
            raise SystemExit("Out of sync: " + str(target))
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, target)
    print(f"Windows phone web assets verified: {len(files)} files")


if __name__ == "__main__":
    main()
