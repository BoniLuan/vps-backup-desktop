#!/usr/bin/env python3
"""Package only the clean dotnet publish directory; never include local profiles."""
import argparse
import hashlib
import json
from pathlib import Path
import zipfile

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('publish', type=Path)
p.add_argument('output', type=Path)
args = p.parse_args()
root = args.publish.resolve()
files = sorted(f.relative_to(root).as_posix() for f in root.rglob('*') if f.is_file() and f.name != 'distribution-files.json')
if 'BackupDesk.exe' not in files:
    p.error('Not a Windows publish directory')
for name in files:
    path = root / name
    if path.is_symlink() or path.suffix.lower() in ['.age', '.pem', '.key', '.pub'] or path.name in ['settings.json', 'state.json'] or path.name.startswith('connection'):
        p.error('Unexpected private file in publish directory: ' + name)
(root / 'distribution-files.json').write_text(json.dumps(files, indent=2) + '\n')
args.output.parent.mkdir(parents=True, exist_ok=True)
with zipfile.ZipFile(args.output, 'w', zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
    for name in [*files, 'distribution-files.json']:
        archive.write(root / name, 'BackupDesk/' + name)
digest = hashlib.sha256(args.output.read_bytes()).hexdigest()
args.output.with_suffix(args.output.suffix + '.sha256').write_text(digest + '  ' + args.output.name + '\n')
print(args.output.name, args.output.stat().st_size, 'bytes', 'sha256', digest)
