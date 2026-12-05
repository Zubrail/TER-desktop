#!/usr/bin/env python3
"""Wrap the already verified updater ZIP; never rebuild or modify its payload."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import subprocess
import tempfile
import zipfile

p = argparse.ArgumentParser()
p.add_argument('zip', type=Path)
p.add_argument('--version', required=True)
p.add_argument('--validate-only', action='store_true')
p.add_argument('--manifest-only', action='store_true')
p.add_argument('--register-manifest', action='store_true')
a = p.parse_args()
if not a.version or any(c not in '0123456789.' for c in a.version):
    p.error('numeric dotted version required')
archive = a.zip.resolve()
out = archive.with_name(f'TER-{a.version}-setup-x64.exe')
with tempfile.TemporaryDirectory(prefix='ter-nsis-') as td:
    root = Path(td)
    files = []
    seen = set()
    with zipfile.ZipFile(archive) as z:
        for item in z.infolist():
            path = PurePosixPath(item.filename)
            if not path.parts or path.parts[0] != 'TER' or '..' in path.parts or path.is_absolute():
                raise SystemExit('unexpected ZIP path')
            if (item.external_attr >> 16) & 0o170000 == 0o120000:
                raise SystemExit('symlinks are not allowed')
            if item.is_dir():
                continue
            rel = PurePosixPath(*path.parts[1:])
            if not rel.parts or any(c in str(rel) for c in '$"\r\n\\:') or any(part.endswith((' ', '.')) for part in rel.parts):
                raise SystemExit('unsafe ZIP filename')
            if str(rel).casefold() in seen:
                raise SystemExit('duplicate Windows payload filename')
            seen.add(str(rel).casefold())
            target = root / 'payload' / rel
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(z.read(item))
            files.append(str(rel).replace('/', '\\'))
    if 'TER.exe' not in files or 'NotStoreConfigHere.txt' not in files:
        raise SystemExit('not a TER updater package')
    if a.validate_only:
        print(f'Validated {len(files)} payload files; ZIP SHA256 {hashlib.sha256(archive.read_bytes()).hexdigest()}')
        raise SystemExit(0)
    manifest = json.dumps({'files': [{'path': f.replace('\\', '/'), 'sha256': hashlib.sha256((root / 'payload' / f.replace('\\', '/')).read_bytes()).hexdigest()} for f in sorted(files) if f != 'ter-owned-files.json']}, sort_keys=True, separators=(',', ':'))
    manifest_hash = hashlib.sha256(manifest.encode()).hexdigest()
    manifests = Path(__file__).with_name('manifests')
    manifests.mkdir(exist_ok=True)
    if a.register_manifest:
        (manifests / (manifest_hash + '.json')).write_text(manifest, encoding='utf-8')
    (root / 'payload' / 'ter-owned-files.json').write_text(manifest, encoding='utf-8')
    if a.manifest_only:
        print(manifest_hash)
        raise SystemExit(0)
    approved = ["'" + manifest_hash + "'"]
    for old in manifests.glob('*.json'):
        digest = hashlib.sha256(old.read_bytes()).hexdigest()
        if digest != old.stem:
            raise SystemExit('ownership manifest hash mismatch')
        approved.append("'" + digest + "'")
    legacy_source = Path(__file__).parent.parent.joinpath('termitus/overlay/ServiceLib/Services/TermitusWinProcessIdentity.cs').read_text(encoding='utf-8')
    cleanup = Path(__file__).with_name('cleanup-previous.ps1').read_text(encoding='utf-8').replace('@APPROVED_HASHES@', ','.join(approved)).replace('@LEGACY_PROCESS_SOURCE@', legacy_source)
    (root / 'cleanup-previous.ps1').write_text(cleanup, encoding='utf-8')
    template = Path(__file__).with_name('ter-windows.nsi').read_text(encoding='utf-8').replace('@CLEANUP@', str(root / 'cleanup-previous.ps1'))
    deletes = '\n'.join(f'  IfFileExists "$INSTDIR\\{name}" 0 +3\n  Delete "$INSTDIR\\{name}"\n  IfErrors uninstall_failed' for name in files if name != 'ter-owned-files.json')
    dirs = sorted({str(PurePosixPath(f.replace('\\', '/')).parent).replace('/', '\\') for f in files} - {'.'}, key=lambda s: (-s.count('\\'), s))
    deletes += '\n' + '\n'.join(f'  RMDir "$INSTDIR\\{name}"' for name in dirs)
    source = template.replace('@VERSION@', a.version).replace('@OUTPUT@', str(out)).replace('@PAYLOAD@', str(root / 'payload')).replace('@DELETE_PAYLOAD@', deletes)
    script = root / 'installer.nsi'
    # NSIS must decode localized safety messages consistently on every build host.
    script.write_text(source, encoding='utf-8-sig')
    subprocess.run(['makensis', '-V3', str(script)], check=True)
print(f'{hashlib.sha256(out.read_bytes()).hexdigest()}  {out.name}')
