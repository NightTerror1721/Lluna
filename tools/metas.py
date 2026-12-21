#!/usr/bin/env python3
"""Creates missing Unity .meta files (fresh GUIDs) under src/Lluna and deletes orphaned ones.
Run after adding or removing files in the package: python3 tools/metas.py"""
import os, sys, uuid

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'src', 'Lluna')
IMPORTERS = {
    '.cs': 'MonoImporter:\n  externalObjects: {}\n  serializedVersion: 2\n  defaultReferences: []\n  executionOrder: 0\n  icon: {instanceID: 0}\n',
    '.asmdef': 'AssemblyDefinitionImporter:\n  externalObjects: {}\n',
    '.json': 'PackageManifestImporter:\n  externalObjects: {}\n',
}
DEFAULT_FILE = 'TextScriptImporter:\n  externalObjects: {}\n'
FOLDER = 'folderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n'
TAIL = '  userData: \n  assetBundleName: \n  assetBundleVariant: \n'

def meta(path, is_dir):
    ext = os.path.splitext(path)[1]
    if ext == '.json' and os.path.basename(path) != 'package.json':
        ext = ''
    body = FOLDER if is_dir else IMPORTERS.get(ext, DEFAULT_FILE)
    return 'fileFormatVersion: 2\nguid: %s\n%s%s' % (uuid.uuid4().hex, body, TAIL)

created = removed = 0
for dirpath, dirnames, filenames in os.walk(ROOT):
    names = set(filenames) | set(dirnames)
    for n in sorted(names):
        if n.endswith('.meta'):
            if n[:-5] not in names:
                os.remove(os.path.join(dirpath, n)); removed += 1
            continue
        if n + '.meta' not in names:
            p = os.path.join(dirpath, n)
            with open(p + '.meta', 'w', newline='\n') as f:
                f.write(meta(p, os.path.isdir(p)))
            created += 1
print('metas created: %d, removed: %d' % (created, removed))
