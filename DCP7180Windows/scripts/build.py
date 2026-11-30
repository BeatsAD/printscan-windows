#!/usr/bin/env python3
"""Cross-build a self-contained Windows x64 app and per-user GUI installer. No deletion/cleanup."""
import hashlib
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import time
import sys
import zipfile
import xml.etree.ElementTree as ET
from native_installer import build_native_installer

ROOT = Path(__file__).resolve().parent.parent
for parent in ROOT.parents:
    if (parent / 'scripts/build_workspace.py').is_file():
        sys.path.insert(0, str(parent / 'scripts')); break
from build_workspace import reusable_workspace
PROPS = ET.parse(ROOT / 'Directory.Build.props').getroot().find('PropertyGroup')
PRODUCT = PROPS.findtext('Product')
VERSION = PROPS.findtext('Version')
DOTNET = os.environ.get('PRINTSCAN_DOTNET') or shutil.which('dotnet') or str(ROOT / 'tools/dotnet/dotnet')
ENV = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_NOLOGO='1')

def run(*args, **kwargs):
    subprocess.run([str(x) for x in args], cwd=ROOT, env=kwargs.pop('env', ENV), check=True, **kwargs)

def build(payload_from=None, application_version=None):
    original = Path(payload_from).resolve() if payload_from else None
    with reusable_workspace(ROOT, 'windows', ('publish', 'install-check', 'native-setup')) as (workspace, moved, process_options):
        baseline_path = original
        if original:
            for old, new in moved.items():
                try:
                    baseline_path = Path(new) / original.relative_to(old)
                    break
                except ValueError:
                    continue
        return build_in_workspace(baseline_path, application_version, workspace, process_options)


def build_in_workspace(payload_from, application_version, workspace, process_options):
    assets = ROOT / 'assets'
    for name in ['SumatraPDF-COPYING.txt', 'AppIcon.ico', '使用说明.txt', 'ThirdPartyNotices.txt', 'QRCoder-LICENSE.txt', 'NSIS-LICENSE.txt']:
        if not (assets / name).is_file():
            raise RuntimeError('Missing checked-in build file: ' + name)
    stamp = time.strftime('%Y%m%d-%H%M%S')
    publish = workspace / 'publish'
    if payload_from:
        payload_from = Path(payload_from).resolve()
        baseline = json.loads((payload_from / 'manifest-sha256.json').read_text())
        actual = {str(p.relative_to(payload_from)) for p in payload_from.rglob('*') if p.is_file()}
        assert actual == set(baseline) | {'manifest-sha256.json'}, 'Baseline payload file list changed'
        for name, digest in baseline.items():
            source = (payload_from / name).resolve()
            assert source.is_relative_to(payload_from), 'Unsafe baseline path'
            assert hashlib.sha256(source.read_bytes()).hexdigest() == digest, name
        shutil.copytree(payload_from, publish)
    else:
        run(sys.executable, ROOT / 'scripts/fetch-print-helper.py', **process_options)
        run(sys.executable, ROOT.parent / 'scripts/sync-phone-web.py', **process_options)
        run('go', '-C', ROOT / 'remote-server', 'build', '-tags=' + ','.join(json.loads((ROOT / 'remote-server/build-config.json').read_text())['tags']), '-trimpath', '-ldflags=-s -w', '-o', assets / 'ScanBridge.exe', './cmd/scanbridge', env=dict(ENV, GOOS='windows', GOARCH='amd64', CGO_ENABLED='0'), **process_options)
        run(DOTNET, 'publish', 'src/PrintScan.App/PrintScan.App.csproj', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', publish, '-p:DebugType=None', '-p:DebugSymbols=false', **process_options)
    # Publish the verifier separately, then share every runtime file with the app.
    # Refuse a runtime mismatch rather than replacing the validated application.
    verifier = workspace / 'install-check'
    run(DOTNET, 'publish', 'src/PrintScan.NativeSetup/Verifier/PrintScan.InstallCheck.csproj', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', verifier, '-p:DebugType=None', '-p:DebugSymbols=false', **process_options)
    for path in sorted(verifier.rglob('*')):
        if not path.is_file():
            continue
        destination = publish / path.relative_to(verifier)
        if path.name.startswith('PrintScanInstallCheck.'):
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(path, destination)
        else:
            assert destination.is_file() and hashlib.sha256(destination.read_bytes()).digest() == hashlib.sha256(path.read_bytes()).digest(), 'Verifier runtime mismatch: ' + path.name
    shutil.copyfile(ROOT.parent / 'LICENSE', publish / 'Components/PrintScan-LICENSE.txt')
    shutil.copyfile(assets / 'NSIS-LICENSE.txt', publish / 'Components/NSIS-LICENSE.txt')
    shutil.copyfile(assets / '使用说明.txt', publish / 'Components/使用说明.txt')
    hashes = {str(p.relative_to(publish)): hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(publish.rglob('*')) if p.is_file() and p.relative_to(publish).as_posix() != 'manifest-sha256.json'}
    (publish / 'manifest-sha256.json').write_text(json.dumps(hashes, indent=2), encoding='utf-8')
    payload = ROOT / 'output/payload.zip'
    with zipfile.ZipFile(payload, 'w', zipfile.ZIP_DEFLATED, compresslevel=8) as z:
        for p in sorted(publish.rglob('*')):
            if p.is_file(): z.write(p, str(p.relative_to(publish)))
    installer = ROOT / 'output' / f'{PRODUCT}-Windows-{VERSION}-Setup.exe'
    installer_info = build_native_installer(ROOT, publish, installer, stamp, VERSION, ENV, setup_directory=workspace / 'native-setup', subprocess_options=process_options)
    readme = ROOT / 'output/Windows版使用说明.txt'; shutil.copyfile(assets / '使用说明.txt', readme)
    portable = ROOT / 'output' / f'{PRODUCT}-Windows-{VERSION}-便携版.zip'; shutil.copyfile(payload, portable)
    result = {'product': PRODUCT, 'version': VERSION, 'applicationVersion': application_version or VERSION, 'build': stamp, 'runtime': 'win-x64', 'publishDirectory': str(publish), 'baselinePayloadDirectory': str(payload_from) if payload_from else None, 'installer': installer_info, 'artifacts': {p.name: {'bytes': p.stat().st_size, 'sha256': hashlib.sha256(p.read_bytes()).hexdigest()} for p in [installer, portable, readme]}}
    (ROOT / 'output/build-result.json').write_text(json.dumps(result, ensure_ascii=False, indent=2))
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return result

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--payload-from', type=Path, help='Repackage a verified prior publish directory without rebuilding app code')
    parser.add_argument('--application-version', help='Version of the preserved application in --payload-from')
    args = parser.parse_args()
    build(args.payload_from, args.application_version)
