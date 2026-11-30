"""Create a native NSIS envelope around exactly one self-contained app payload."""
import hashlib
import os
from pathlib import Path
import shutil
import subprocess


def nsis_tools(root):
    executable = os.environ.get('PRINTSCAN_MAKENSIS') or shutil.which('makensis')
    if not executable:
        executable = str(root / 'tools/native-tools/makensis/3.13/bin/makensis')
    executable = Path(shutil.which(executable) or executable).resolve()
    if not executable.is_file():
        raise RuntimeError('NSIS compiler missing. Set PRINTSCAN_MAKENSIS to makensis.')
    default_data = executable.parent if os.name == 'nt' else executable.parent.parent / 'share/nsis'
    data = Path(os.environ.get('NSISDIR', str(default_data)))
    if not (data / 'Stubs/lzma_solid-x86-unicode').is_file():
        raise RuntimeError('NSIS Unicode stub missing. Set NSISDIR to the NSIS data directory.')
    return executable, data


def quote_nsis(text):
    return str(text).replace('$', '$$').replace('"', '$\\"')


def build_native_installer(root, publish, installer, stamp, version, env, setup_directory=None, subprocess_options=None):
    compiler, data = nsis_tools(root)
    setup = Path(setup_directory) if setup_directory is not None else root / 'output/current/native-setup'
    setup.mkdir(parents=True, exist_ok=True)
    files = sorted(p for p in publish.rglob('*') if p.is_file())
    lines = ['; Generated explicit file list; no wildcard installs or file removal.']
    previous = None
    names = set()
    for path in files:
        relative = path.relative_to(publish)
        if path.is_symlink() or relative.is_absolute() or '..' in relative.parts:
            raise RuntimeError('Unsafe installer source: ' + str(relative))
        folded = str(relative).replace('\\', '/').casefold()
        if folded in names:
            raise RuntimeError('Duplicate Windows filename: ' + str(relative))
        names.add(folded)
        parent = str(relative.parent).replace('/', '\\')
        if parent != previous:
            destination = '$INSTDIR' + ('\\' + quote_nsis(parent) if parent != '.' else '')
            lines.append('SetOutPath "' + destination + '"')
            previous = parent
        lines.append('File "/oname=' + quote_nsis(path.name) + '" "' + quote_nsis(path) + '"')
    file_list = setup / 'Files.nsh'
    file_list.write_text('\n'.join(lines) + '\n', encoding='utf-8-sig')
    manifest_hash = hashlib.sha256((publish / 'manifest-sha256.json').read_bytes()).hexdigest()
    max_target = 248 - max(len(str(p.relative_to(publish))) for p in files)
    flag = '/' if os.name == 'nt' else '-'
    args = [str(compiler), flag + 'V3', flag + 'WX',
            flag + 'DAPP_VERSION=' + version, flag + 'DSETUP_OUTPUT=' + str(installer),
            flag + 'DAPP_ICON=' + str(root / 'assets/AppIcon.ico'),
            flag + 'DFILE_LIST=' + str(file_list), flag + 'DMANIFEST_SHA256=' + manifest_hash,
            flag + 'DMAX_TARGET_LENGTH=' + str(max_target),
            str(root / 'src/PrintScan.NativeSetup/Installer.nsi')]
    subprocess.run(args, cwd=root, env=dict(env, NSISDIR=str(data)), check=True, **(subprocess_options or {}))
    return {'format': 'native-nsis', 'compiler': 'NSIS 3.13',
            'installerArchitecture': 'x86 Unicode (native Windows; x64 app)',
            'manifestSha256': manifest_hash, 'applicationRuntimeCopies': 1,
            'fileCount': len(files), 'generatedFileList': str(file_list)}
