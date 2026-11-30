#!/usr/bin/env python3
"""Fetch the locked SumatraPDF release archive and install its verified executable."""
import hashlib
import io
import json
from pathlib import Path
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parents[1]


def verified(data, expected, name):
    if hashlib.sha256(data).hexdigest() != expected:
        raise RuntimeError(f"SHA-256 mismatch: {name}")
    return data


def main():
    entry, = json.loads((ROOT / "assets/dependency-lock.json").read_text(encoding="utf-8"))
    destination = ROOT / "assets" / entry["file"]
    if destination.is_file():
        verified(destination.read_bytes(), entry["sha256"], destination.name)
        return

    downloads = ROOT / "output/downloads"
    archive = downloads / (entry["url"].rsplit("/", 1)[-1])
    if archive.is_file():
        data = verified(archive.read_bytes(), entry["archiveSha256"], archive.name)
    else:
        with urllib.request.urlopen(entry["url"], timeout=60) as response:
            data = verified(response.read(), entry["archiveSha256"], archive.name)
        downloads.mkdir(parents=True, exist_ok=True)
        archive.write_bytes(data)

    with zipfile.ZipFile(io.BytesIO(data)) as package:
        binary = verified(package.read(entry["archiveMember"]), entry["sha256"], entry["file"])
    destination.write_bytes(binary)
    print(f"Verified SumatraPDF {entry['release']}")


if __name__ == "__main__":
    main()
