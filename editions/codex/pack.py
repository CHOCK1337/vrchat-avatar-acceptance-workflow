#!/usr/bin/env python3
"""Allowlisted source/full export. Never includes user profiles, tasks or avatar assets."""
import argparse
import re
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
import shutil
import zipfile

ROOT = Path(__file__).resolve().parent
ALLOWED = {'adapter', 'skills', 'unity', 'dependencies', 'licenses', 'verification', 'tools', 'docs', 'examples', 'config'}
ROOT_FILES = {'README.md','START_HERE.md','开始使用.txt','AGENTS.md','CODEX_RULES.md','LICENSE',
              'THIRD_PARTY_NOTICES.md','MIGRATION.md','PREREQUISITES.md',
              'Setup.cmd','Setup.ps1','Doctor.cmd','Rollback.cmd','Rollback.ps1',
              'Verify-Package.cmd','pack.py'}
CHECK_FILES = {'test_workflow.py','test_notifications.py','test_distribution.py','test_version.py','test_finish_gate.py','DISTRIBUTION_VERIFIED.md'}
SKIP_DIRS = {'local', 'runtime', 'node_modules', '__pycache__', '.git', 'Library', 'Temp', 'tests'}
SKIP_FILES = {'LOCAL_UPDATE.json', 'MANIFEST.sha256', 'LOCAL_CONTEXT.md', 'MANIFEST.json'}

def payload(full=False, antigravity=False):
    paths = [ROOT/name for name in sorted(ROOT_FILES)]
    allowed = ALLOWED | ({'antigravity'} if antigravity else set())
    checks = CHECK_FILES | ({'test_antigravity.py'} if antigravity else set())
    for name in sorted(allowed):
        for folder, directories, filenames in os.walk(ROOT / name, followlinks=False):
            directories[:] = [d for d in directories if d not in SKIP_DIRS]
            paths.extend(Path(folder) / f for f in filenames)
    for path in sorted(paths):
        rel = path.relative_to(ROOT)
        if any(part in SKIP_DIRS for part in rel.parts) or path.name in SKIP_FILES:
            continue
        if rel.parts[0] == 'verification' and path.name not in checks:
            continue
        if rel.parts[0] == 'adapter' and path.name not in {'workbench_mcp.py','workflow_context.py','inbox_notifications.py'}:
            continue
        if rel.parts[:2] == ('dependencies','dsh-runtime'):
            continue
        if not path.is_file() or path.suffix.lower() in {'.pyc', '.png', '.jpg', '.jpeg', '.zstd', '.zip'}:
            continue
        if len(rel.parts)>1 and rel.parts[0] not in allowed:
            continue
        yield path, rel
    if full:
        for component in ('node','python','unity-mcp','setup'):
            base=ROOT/'runtime'/component
            if not base.is_dir():
                raise ValueError('Run tools/prepare_runtime.py first: '+component)
            for folder, dirs, names in os.walk(base,followlinks=False):
                dirs[:]=[d for d in dirs if d not in {'.git','__pycache__'}]
                for name in sorted(names):
                    p=Path(folder)/name
                    if p.suffix=='.pyc' or p.is_symlink():
                        continue
                    if component=='unity-mcp' and not p.relative_to(base).parts[0] in {'build','node_modules','package.json','package-lock.json'}:
                        continue
                    yield p,p.relative_to(ROOT)
        p=ROOT/'runtime/PROVENANCE.json'
        yield p,p.relative_to(ROOT)

def main():
    out = ROOT.parent / 'deliverables'
    out.mkdir(exist_ok=True)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--version', help='Override the export directory and ZIP name')
    parser.add_argument('--antigravity', action='store_true', help='Export the Google Antigravity host instead of the Codex entry points')
    parser.add_argument('--full',action='store_true',help='Include pinned portable Win64 runtimes and compiled MCP')
    args = parser.parse_args()
    for required in ['README.md','START_HERE.md','Setup.cmd','Setup.ps1','Doctor.cmd','Rollback.cmd',
                     'tools/install.py','tools/doctor.mjs','tools/check_config.py','tools/rollback.py',
                     'docs/USER_GUIDE.md','docs/AGENT_GUIDE.md','docs/EXAMPLES.md',
                     'verification/DISTRIBUTION_VERIFIED.md']:
        if not (ROOT/required).is_file(): raise ValueError('REQUIRED_RELEASE_FILE_MISSING: '+required)
    ag_version = json.loads((ROOT/'antigravity/plugin.json').read_text(encoding='utf-8'))['version'] if args.antigravity else None
    default_name = f'AvatarWorkbench_Antigravity_Full_v{ag_version}_Win64_{datetime.now():%Y%m%d}' if ag_version else 'AvatarWorkbench_Codex_Full_v0.1.9_Win64_20261215'
    version = args.version or default_name
    if not re.fullmatch(r'[A-Za-z0-9_.-]{1,100}', version) or version in {'.', '..'}:
        raise ValueError('Invalid package name')
    clean = out / version
    if clean.exists():
        raise ValueError('Clean export already exists; inspect before replacing.')
    clean.mkdir()
    manifest = {'format': 'avatar-workbench-codex-full-v1' if args.full else 'avatar-workbench-codex-source-v1',
                'created': datetime.now().astimezone().isoformat(timespec='seconds'), 'distribution_version':'0.1.9',
                'workflow': '0.3.5-codex', 'workbench': '0.2.19-codex', 'adapter': '0.2.3-codex',
                'platform':'win32-x64' if args.full else 'source', 'codex_desktop_included':False,
                'model_assembly_acceptance':'NOT_RUN: package connection tests do not certify avatar appearance',
                'excluded': ['private local configuration', 'credentials', 'sessions', 'task and feedback data',
                             'private images', 'paid models', 'Library/Temp'], 'files': {}}
    overlays = {}
    if args.antigravity:
        manifest.update(format='avatar-workbench-antigravity-full-v1' if args.full else 'avatar-workbench-antigravity-source-v1',
                        distribution_version=ag_version, workflow=ag_version, host='antigravity')
        manifest.pop('codex_desktop_included')
        manifest['antigravity_app_included'] = False
        overlays = {'START_HERE.md': 'START_HERE.md', 'README.md': 'START_HERE.md', '开始使用.txt': 'START_HERE.md',
                    'Setup.ps1': 'Setup.ps1', 'Doctor.cmd': 'Doctor.cmd', 'Rollback.ps1': 'Rollback.ps1'}
    for source, rel in payload(args.full, args.antigravity):
        replacement = overlays.get(rel.as_posix())
        if replacement:
            source = ROOT/'antigravity'/replacement
        data = source.read_bytes()
        public_npmrc = rel.as_posix() == 'runtime/node/node_modules/npm/.npmrc'
        if public_npmrc and re.search(rb'(?:_auth|token|password)\s*=', data, re.I):
            raise ValueError('CREDENTIAL_IN_NPM_DEFAULTS')
        if rel.parts[0] in {'local','Library','Temp'} or source.name == '.credentials.yaml' or (source.name=='.npmrc' and not public_npmrc):
            raise ValueError('PRIVATE_PAYLOAD_FORBIDDEN: '+str(rel))
        dest = clean / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
        manifest['files'][rel.as_posix()] = hashlib.sha256(data).hexdigest()
    inventory=[]
    if args.full:
        for p in sorted((clean/'runtime').rglob('package.json')):
            if 'node_modules' not in p.parts:
                continue
            item=json.loads(p.read_text(encoding='utf-8-sig'))
            if not item.get('name') or not item.get('version'):
                continue
            inventory.append({'path':p.parent.relative_to(clean).as_posix(),'name':item['name'],
                              'version':item['version'],'license':item.get('license'),'repository':item.get('repository')})
    inv=clean/'DEPENDENCY_INVENTORY.json'
    for name,license_name in [('UnityMCP-VRC/UnityMCPPlugin','CC BY-NC 4.0'),
                              ('com.unity.nuget.newtonsoft-json','Unity Companion License and bundled third-party notices')]:
        p=clean/'dependencies'/name/'package.json'
        item=json.loads(p.read_text(encoding='utf-8-sig'))
        inventory.append({'path':p.parent.relative_to(clean).as_posix(),'name':item['name'],
                          'version':item['version'],'license':license_name})
    inv.write_text(json.dumps({'packages':inventory},ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    manifest['files'][inv.name]=hashlib.sha256(inv.read_bytes()).hexdigest()
    wm=json.loads((clean/'unity/AVATAR_WORKBENCH_MANIFEST.json').read_text(encoding='utf-8'))
    for name,expected in wm['payload_files'].items():
        actual=clean/'unity/AvatarWorkbench'/name
        if not actual.is_file() or hashlib.sha256(actual.read_bytes()).hexdigest()!=expected:
            raise ValueError('WORKBENCH_MANIFEST_MISMATCH: '+name)
    (clean / 'MANIFEST.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2)+'\n', encoding='utf-8')
    archive = out / (version + '.zip')
    with zipfile.ZipFile(archive, 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as zipped:
        for path in sorted(clean.rglob('*')):
            if path.is_file():
                zipped.write(path, path.relative_to(clean).as_posix())
    with zipfile.ZipFile(archive) as zipped:
        if zipped.testzip():
            raise ValueError('ZIP CRC failed')
        for name, expected in manifest['files'].items():
            if hashlib.sha256(zipped.read(name)).hexdigest()!=expected:
                raise ValueError('Hash mismatch: '+name)
    sha = hashlib.sha256(archive.read_bytes()).hexdigest()
    archive.with_suffix('.zip.sha256').write_text(sha+'  '+archive.name+'\n', encoding='utf-8')
    print(json.dumps({'source': str(clean), 'zip': str(archive), 'bytes': archive.stat().st_size, 'sha256': sha, 'zip_integrity': 'passed'}, ensure_ascii=False, indent=2))

if __name__=='__main__':
    import sys
    sys.stdout.reconfigure(encoding='utf-8')
    main()
