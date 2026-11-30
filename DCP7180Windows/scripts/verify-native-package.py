"""Validate the native envelope and self-contained Windows payload."""
import argparse
from datetime import datetime
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import zipfile

ROOT = Path(__file__).resolve().parents[1]


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def pe_info(path):
    data = path.read_bytes()
    u16 = lambda offset: struct.unpack_from('<H', data, offset)[0]
    u32 = lambda offset: struct.unpack_from('<I', data, offset)[0]
    pe = u32(60)
    assert data[pe:pe + 4] == b'PE\0\0'
    optional = pe + 24
    magic = u16(optional)
    assert magic in (0x10b, 0x20b)
    directories = optional + (112 if magic == 0x20b else 96)
    sections = optional + u16(pe + 20)
    section_end = max(u32(sections + i * 40 + 20) + u32(sections + i * 40 + 16) for i in range(u16(pe + 6)))

    def offset(rva):
        for i in range(u16(pe + 6)):
            entry = sections + i * 40
            address = u32(entry + 12)
            if address <= rva < address + max(u32(entry + 8), u32(entry + 16)):
                return u32(entry + 20) + rva - address
        raise AssertionError('Unmapped RVA')

    resource = offset(u32(directories + 16))

    def entries(relative):
        directory = resource + relative
        for i in range(u16(directory + 12) + u16(directory + 14)):
            yield struct.unpack_from('<II', data, directory + 16 + i * 8)

    child = next(child for name, child in entries(0) if name == 16)
    while child & 0x80000000:
        child = next(entries(child & 0x7fffffff))[1]
    start = offset(u32(resource + child))
    blob = data[start:start + u32(resource + child + 4)]
    version = {}
    for key in ['ProductName', 'ProductVersion', 'FileDescription']:
        needle = (key + '\0').encode('utf-16le')
        position = blob.index(needle)
        length = struct.unpack_from('<H', blob, position - 4)[0]
        value = (position + len(needle) + 3) & ~3
        version[key] = blob[value:value + length * 2].decode('utf-16le').rstrip('\0')
    return {'machine': u16(pe + 4), 'clrRva': u32(directories + 14 * 8),
            'nativeSectionBytes': section_end, 'version': version}


def verify(build_path, evidence, sevenzip):
    build = json.loads(build_path.read_text())
    assert build['installer']['format'] == 'native-nsis'
    version = build['version']
    checks = []
    for name, record in build['artifacts'].items():
        path = ROOT / 'output' / name
        assert path.stat().st_size == record['bytes'] and sha(path) == record['sha256'], name
    checks.append('PASS delivery files SHA-256')
    installer = ROOT / 'output' / f'{build["product"]}-Windows-{version}-Setup.exe'
    portable = ROOT / 'output' / f'{build["product"]}-Windows-{version}-便携版.zip'
    native = pe_info(installer)
    assert native['machine'] == 0x14c and native['clrRva'] == 0
    assert native['nativeSectionBytes'] < 1024 * 1024
    assert native['version'] == {'ProductName': build['product'], 'ProductVersion': version,
                                 'FileDescription': build['product'] + ' 安装程序'}
    checks.append('PASS native x86 Unicode installer; CLR directory absent; native header under 1 MiB')
    with zipfile.ZipFile(portable) as archive:
        manifest = json.loads(archive.read('manifest-sha256.json'))
        assert set(archive.namelist()) == set(manifest) | {'manifest-sha256.json'}
        assert hashlib.sha256(archive.read('manifest-sha256.json')).hexdigest() == build['installer']['manifestSha256']
        for name, digest in manifest.items():
            assert hashlib.sha256(archive.read(name)).hexdigest() == digest, name
        runtime_names = ['coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'clrjit.dll',
                         'System.Private.CoreLib.dll', 'System.Windows.Forms.dll']
        for name in runtime_names:
            assert [x for x in archive.namelist() if Path(x).name.lower() == name.lower()] == [name]
        for app in ['PrintScan', 'PrintScanInstallCheck']:
            config = json.loads(archive.read(app + '.runtimeconfig.json'))['runtimeOptions']
            assert 'framework' not in config and 'frameworks' not in config
            assert {x['name'] for x in config['includedFrameworks']} == {'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App'}
        assert len([n for n in manifest if n.startswith('Components/Icons/') and n.endswith('.png')]) == 64
        assert all('Components/' + name in manifest for name in ['ScanBridge.exe', 'SumatraPDF.exe', 'NSIS-LICENSE.txt', 'FluentSystemIcons-LICENSE.txt'])
        assert archive.read('Components/PrintScan-LICENSE.txt') == (ROOT.parent / 'LICENSE').read_bytes()
    checks.append(f'PASS portable manifest: {len(manifest)} files; one complete app-local .NET/Desktop runtime')
    published = Path(build['publishDirectory'])
    assert pe_info(published / 'PrintScan.exe')['machine'] == 0x8664
    assert pe_info(published / 'PrintScan.exe')['version']['ProductVersion'].split('+', 1)[0] == build['applicationVersion']
    assert pe_info(published / 'PrintScanInstallCheck.exe')['machine'] == 0x8664
    report = {'build': build['build'], 'installerBytes': installer.stat().st_size,
              'nativePe': native, 'payloadFiles': len(manifest), 'checks': checks}
    if sevenzip:
        extracted = evidence / ('extracted-' + datetime.now().strftime('%Y%m%d-%H%M%S'))
        assert not extracted.exists()
        result = subprocess.run([sevenzip, 'x', '-y', '-o' + str(extracted), str(installer)],
                                capture_output=True, text=True)
        (evidence / 'installer-extraction.log').write_text(result.stdout + result.stderr, encoding='utf-8')
        assert result.returncode == 0, result.stderr
        apps = list(extracted.rglob('PrintScan.exe'))
        assert len(apps) == 1
        installed = apps[0].parent
        assert sha(installed / 'manifest-sha256.json') == build['installer']['manifestSha256']
        for name, digest in manifest.items():
            assert sha(installed / name) == digest, name
        for name in runtime_names:
            assert len(list(extracted.rglob(name))) == 1, name
        checks.append('PASS installer extraction: all delivered files match the portable payload')
        report['extractedDirectory'] = str(extracted)
    (evidence / 'package-check.json').write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n')
    (evidence / 'package-check.txt').write_text('\n'.join(checks) + '\n')
    print('\n'.join(checks))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--build-result', type=Path, default=ROOT / 'output/build-result.json')
    parser.add_argument('--evidence', type=Path, default=ROOT / 'output/package-verification')
    parser.add_argument('--sevenzip', help='Optional path to 7zz or 7z for independent installer extraction')
    args = parser.parse_args()
    args.evidence.mkdir(parents=True, exist_ok=True)
    verify(args.build_result, args.evidence, args.sevenzip)
