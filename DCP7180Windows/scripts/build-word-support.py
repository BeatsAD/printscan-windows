#!/usr/bin/env python3
"""Package the verified Windows LibreOffice administrative image. Never deletes files."""
import argparse
import hashlib
import json
from pathlib import Path
import zipfile

VERSION = '26.8.3'
SOURCE_SHA256 = '0e6918c273eabbdbbd800ee0dacbbf130a14c13c2e4cec861b06dd59e015bf94'
SOURCE_URL = 'https://download.documentfoundation.org/libreoffice/stable/26.8.3/win/x86_64/LibreOffice_26.8.3_Win_x86-64.msi'

def digest(path):
    with path.open('rb') as stream:
        value = hashlib.sha256()
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            value.update(block)
        return value.hexdigest().upper()

def build(msi, admin, output, record):
    assert digest(msi).lower() == SOURCE_SHA256, 'Official MSI SHA-256 mismatch'
    runtime = admin / 'LibreOffice'
    assert (runtime / 'program/soffice.com').is_file()
    assert (runtime / 'program/soffice.bin').is_file()
    sources = {}
    for path in sorted(runtime.rglob('*')):
        if path.is_file():
            assert not path.is_symlink(), path
            sources['runtime/' + path.relative_to(runtime).as_posix()] = path
    # The official MSI installs the VC runtime outside LibreOffice. Keep it app-local
    # for the private runtime; no system registration or global DLL replacement.
    for path in sorted((admin / 'System64').glob('*.dll')):
        sources['runtime/program/' + path.name] = path
    for path in sorted((admin / 'Fonts').rglob('*')):
        if path.is_file():
            sources.setdefault('runtime/share/fonts/truetype/' + path.name, path)
    files = {name: digest(path) for name, path in sources.items()}
    manifest = dict(version=VERSION, sourceSha256=SOURCE_SHA256, files=files)
    output.parent.mkdir(parents=True, exist_ok=True)
    # Exclusive creation keeps a prior candidate intact.
    with zipfile.ZipFile(output, 'x', zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for name, path in sources.items():
            archive.write(path, name)
        archive.writestr('manifest.json', json.dumps(manifest, ensure_ascii=False, indent=2))
    result = dict(version=VERSION, sourceUrl=SOURCE_URL, sourceSha256=SOURCE_SHA256,
                  sourceBytes=msi.stat().st_size, fileCount=len(files), unpackedBytes=sum(p.stat().st_size for p in sources.values()),
                  package=output.name, packageBytes=output.stat().st_size, packageSha256=digest(output),
                  licensing='Unmodified upstream runtime and bundled license/readme files; official MSI VC runtime kept app-local.',
                  preparation='Full LibreOffice directory, official System64 VC DLLs and Fonts; no DLL trimming or system registration.')
    record.parent.mkdir(parents=True, exist_ok=True)
    record.write_text(json.dumps(result, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(result, ensure_ascii=False, indent=2), flush=True)

if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--msi', required=True, type=Path)
    parser.add_argument('--admin-root', required=True, type=Path)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--record', required=True, type=Path)
    args = parser.parse_args()
    build(args.msi, args.admin_root, args.output, args.record)
