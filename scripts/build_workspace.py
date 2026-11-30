"""One locked working directory per platform. Retire generated results by move only."""
from contextlib import contextmanager
from datetime import datetime
import json
import os
from pathlib import Path
import shutil
import subprocess
import uuid

PENDING_ROOT = Path.home() / 'Desktop/待删除文件'
PLATFORMS = {'windows': 'DCP7180Windows'}


def canonical_project(source):
    if configured := os.environ.get("PRINTSCAN_BUILD_ROOT"):
        return Path(configured).resolve(strict=True)
    result = subprocess.run(['git', '-C', str(source), 'rev-parse', '--path-format=absolute', '--git-common-dir'],
                            capture_output=True, text=True)
    return Path(result.stdout.strip()).resolve().parent if result.returncode == 0 else Path(source).resolve().parent


def ensure_unused(paths):
    if not paths or os.name == 'nt':
        return  # Windows refuses renaming an in-use build directory.
    executable = shutil.which('lsof')
    if not executable:
        raise RuntimeError('无法核对工作结果占用：缺少 lsof；不会移动已有目录。')
    result = subprocess.run([executable, '-nP', '-Fn'], capture_output=True, text=True)
    if result.returncode not in (0, 1):
        raise RuntimeError('无法核对工作结果占用；不会移动已有目录。')
    for line in result.stdout.splitlines():
        if line.startswith('n') and any(line[1:] == str(p) or line[1:].startswith(str(p) + '/') for p in paths):
            raise RuntimeError('工作结果仍被进程使用，请结束使用后重试；未终止进程或删除文件。')


@contextmanager
def reusable_workspace(source, platform, reset=()):
    project = canonical_project(source)
    output = project / PLATFORMS[platform] / 'output'
    output.mkdir(parents=True, exist_ok=True)
    workspace = output / 'current'
    # Keep the lock file: replacing it would permit locking two different inodes.
    with (output / '.working-build.lock').open('a+b') as lock:
        if os.name == 'nt':
            import msvcrt
            lock.seek(0, 2)
            if lock.tell() == 0:
                lock.write(b'0'); lock.flush()
            lock.seek(0)
            try:
                msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
            except OSError:
                raise RuntimeError('同平台已有构建运行，请等其完成；不创建第二套工作目录。') from None
        else:
            import fcntl
            try:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                raise RuntimeError('同平台已有构建运行，请等其完成；不创建第二套工作目录。') from None
        workspace.mkdir(exist_ok=True)
        marker = workspace / '.workspace-owner.json'
        owner = {'schema': 1, 'platform': platform, 'project': str(project)}
        if marker.exists():
            if json.loads(marker.read_text()) != owner:
                raise RuntimeError('工作目录归属不匹配，保留原目录。')
        elif any(workspace.iterdir()):
            raise RuntimeError('current 中存在未登记资料，保留原目录，请先核对归属。')
        else:
            marker.write_text(json.dumps(owner, ensure_ascii=False, indent=2))
        if any(name not in ('publish', 'install-check', 'native-setup') for name in reset):
            raise ValueError('只能移交已登记的生成结果目录')
        old = [workspace / name for name in reset if (workspace / name).exists()]
        # Adopt the last successful legacy generation on the first fixed-slot build.
        # Only known generated siblings named by our build receipt are eligible.
        if reset and platform == 'windows':
            receipt = output / 'build-result.json'
            if receipt.is_file():
                previous = json.loads(receipt.read_text())
                published = Path(previous.get('publishDirectory', '')).resolve()
                if published.parent == output and published.name.startswith('publish-'):
                    suffix = published.name[len('publish-'):]
                    if suffix and all(c.isdigit() or c == '-' for c in suffix):
                        old += [p for p in [published, output / ('install-check-' + suffix), output / ('native-setup-' + suffix)] if p.exists()]
        if any(p.is_symlink() or not p.is_dir() for p in old):
            raise RuntimeError('工作结果不是普通目录，保留并停止。')
        ensure_unused(old)
        moved = {}
        if old:
            batch = PENDING_ROOT / (datetime.now().strftime('%Y-%m-%d-%H%M%S') + '-' + platform + '-旧工作结果-' + uuid.uuid4().hex[:6])
            batch.mkdir(parents=True)
            record = {'platform': platform, 'source': str(source), 'moved': [], 'deleted': False}
            journal = batch / '移动记录.json'
            for path in old:
                if path.stat().st_dev != batch.stat().st_dev:
                    raise RuntimeError('工作结果与待删除目录不在同一卷；不会跨盘复制或删除。')
                destination = batch / path.name
                assert not os.path.lexists(destination)
                inode = path.stat().st_ino
                entry = {'source': str(path), 'destination': str(destination), 'inode': inode, 'phase': 'prepared'}
                record['moved'].append(entry)
                journal.write_text(json.dumps(record, ensure_ascii=False, indent=2))
                os.rename(path, destination)
                assert destination.stat().st_ino == inode
                entry['phase'] = 'verified'
                journal.write_text(json.dumps(record, ensure_ascii=False, indent=2))
                moved[str(path)] = str(destination)
            (batch / '请先阅读.md').write_text('上一轮可重建工作结果，仅移动未删除；当前构建将复用固定目录。请自行核对并删除。恢复前确认原位置未生成新文件。\n')
            print('上一轮工作结果已移交：' + str(batch), flush=True)
        options = {'pass_fds': (lock.fileno(),)} if os.name != 'nt' else {}
        yield workspace, moved, options
