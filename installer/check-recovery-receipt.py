"""Exercise the actual failure receipt branch against isolated synthetic files."""
import argparse
import hashlib
import os
import pathlib
import subprocess
import tempfile

p = argparse.ArgumentParser()
p.add_argument('--pwsh', required=True)
a = p.parse_args()
source = pathlib.Path(__file__).with_name('cleanup-previous.ps1').read_text(encoding='utf-8')
legacy = pathlib.Path(__file__).parent.parent.joinpath('termitus/overlay/ServiceLib/Services/TermitusWinProcessIdentity.cs').read_text(encoding='utf-8')
approved_manifest = b'{"files":[{"path":"TER.exe","sha256":"synthetic"}]}'
source = source.replace('@LEGACY_PROCESS_SOURCE@', legacy).replace('@APPROVED_HASHES@', "'" + hashlib.sha256(approved_manifest).hexdigest() + "'")
for case in ['exact', 'repeat', 'collision', 'reparse_parent', 'reparse_backup', 'missing_snapshot', 'approved_manifest', 'modified_manifest']:
    with tempfile.TemporaryDirectory(prefix='ter-recovery-receipt-') as td:
        base = pathlib.Path(td).resolve()
        private = base / 'private'; private.mkdir()
        local = base / 'local'; local.mkdir()
        expected = {'registration-state.json': b'{"synthetic":true}', 'registration-0.bak': b'old uninstaller', 'registration-1.bak': b'old shortcut', 'registration-2.bak': b'old shortcut2'}
        if case in ['approved_manifest', 'modified_manifest']:
            expected['ter-owned-files.json'] = approved_manifest
        for name, value in expected.items():
            (private / name).write_bytes(value)
        (private / 'unrelated-profile.txt').write_text('must never be copied or removed', encoding='utf-8')
        if case == 'modified_manifest':
            (private / 'ter-owned-files.json').write_bytes(b'modified must not be copied')
        script = base / 'receipt.ps1'
        code = source
        if case == 'collision':
            code = code.replace("[Guid]::NewGuid().ToString('N')", "'synthetic-fixed'")
            retained = local / 'TER-Installer' / 'Recovery-synthetic-fixed'; retained.mkdir(parents=True)
            (retained / 'keep.txt').write_text('keep', encoding='utf-8')
        if case == 'reparse_parent':
            (local / 'TER-Installer').symlink_to(private, target_is_directory=True)
        if case == 'reparse_backup':
            (private / 'registration-1.bak').unlink()
            (private / 'registration-1.bak').symlink_to(private / 'unrelated-profile.txt')
        if case == 'missing_snapshot':
            (private / 'registration-state.json').unlink()
        script.write_text(code, encoding='utf-8')
        env = dict(os.environ, LOCALAPPDATA=str(local), TER_INSTALLER_STATE_MODE='retain', TER_INSTALLER_STATE_ROOT=str(private))
        count = 2 if case == 'repeat' else 1
        for _ in range(count):
            result = subprocess.run([a.pwsh, '-NoProfile', '-NonInteractive', '-File', str(script)], env=env, text=True, capture_output=True)
            if case in ['exact', 'repeat', 'approved_manifest']:
                assert result.returncode == 0 and result.stdout.startswith('TER-RECOVERY-SAVED: '), result
                receipt = pathlib.Path(result.stdout.strip().split(': ', 1)[1])
                assert set(x.name for x in receipt.iterdir()) == set(expected)
                for name, value in expected.items():
                    assert (receipt / name).read_bytes() == value
            else:
                assert result.returncode == 1 and result.stdout.startswith('TER-RECOVERY-SAVE-FAILED: '), result
            assert not result.stderr.strip(), result.stderr
        assert (private / 'unrelated-profile.txt').read_text(encoding='utf-8') == 'must never be copied or removed'
        if case == 'modified_manifest':
            assert (private / 'ter-owned-files.json').read_bytes() == b'modified must not be copied'
            assert not list((local / 'TER-Installer').rglob('ter-owned-files.json'))
        if case == 'repeat':
            assert len(list((local / 'TER-Installer').iterdir())) == 2
        if case == 'collision':
            assert (retained / 'keep.txt').read_text(encoding='utf-8') == 'keep'
            assert list(retained.iterdir()) == [retained / 'keep.txt']
        print(case, 'PASS')
print('Eight actual receipt-branch cases PASS on host PowerShell; native Windows remains a separate gate')
