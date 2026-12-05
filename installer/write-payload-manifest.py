#!/usr/bin/env python3
"""Write stable, exact-file ownership metadata before ZIP packaging."""
import argparse
import hashlib
import json
from pathlib import Path
p = argparse.ArgumentParser()
p.add_argument('directory', type=Path)
a = p.parse_args()
files = []
for item in sorted(a.directory.rglob('*')):
    if item.is_symlink():
        raise SystemExit('symlink in program payload')
    if item.is_file() and item.name != 'ter-owned-files.json':
        files.append({'path': item.relative_to(a.directory).as_posix(), 'sha256': hashlib.sha256(item.read_bytes()).hexdigest()})
manifest = json.dumps({'files': files}, sort_keys=True, separators=(',', ':'))
(a.directory / 'ter-owned-files.json').write_text(manifest, encoding='utf-8')
