#!/usr/bin/env python3
"""Install a native Antigravity workspace plugin and the shared Unity Workbench."""
import argparse
import json
import os
from pathlib import Path
import sys

HOST_FILES = Path(__file__).resolve().parent
ROOT = HOST_FILES.parent
sys.path.insert(0, str(ROOT / 'tools'))
from install import apply_files, encoded, owned_path, plan_unity_payload, read, sha, unity_mcp_action, validate_project

STATE = '.avatar-workbench-antigravity'
PLUGIN = '.agents/plugins/vrchat-avatar-workbench'
MCP_CONFIG = '.agents/mcp_config.json'
SKILL = 'assemble-vrchat-avatar-antigravity'
FORMAT = 'avatar-workbench-antigravity-connection-v1'
MANAGED_FORMAT = 'avatar-workbench-antigravity-installation-v1'
SERVERS = ('awb_workbench', 'awb_unity')


def runtime_registry(root, config):
    python = root / 'runtime/python/python.exe'
    node = root / 'runtime/node/node.exe'
    unity = root / 'runtime/unity-mcp/build/index.js'
    bridge = root / 'adapter/workbench_mcp.py'
    for executable in (python, node, unity, bridge):
        if not executable.is_file():
            raise ValueError(f'OFFLINE_RUNTIME_MISSING: {executable}')
    return {
        SERVERS[0]: {'command': str(python), 'args': ['-B', str(bridge), '--config', str(config)],
                     'cwd': str(root), 'tools': {'workbench_status': {'eager': True}}},
        SERVERS[1]: {'command': str(node), 'args': [str(unity)], 'cwd': str(unity.parent),
                     'tools': {'list_unity_instances': {'eager': True}}},
    }


def plugin_files(root):
    metadata = read(root / 'antigravity/plugin.json')
    skill_root = root / 'skills/assemble-vrchat-avatar'
    skill_files = {'SKILL.md': (root / 'antigravity/skill.md').read_bytes(),
                   'VERSION.json': encoded({'version': metadata['version']})}
    for folder in ('references', 'scripts', 'templates'):
        for file in sorted((skill_root / folder).rglob('*')):
            if not file.is_file() or '__pycache__' in file.parts or file.suffix == '.pyc':
                continue
            path = file.relative_to(skill_root).as_posix()
            if path in ('references/codex-execution.md', 'references/dsh-execution.md', 'references/feedback-memory.md'):
                continue
            content = file.read_bytes()
            if path == 'references/review.md':
                content = content.replace(b'codex-execution.md', b'host.md').replace(b'Codex ', b'Antigravity ')
            elif path == 'references/preview-api.md':
                content = content.replace(b'Codex', b'Antigravity')
            skill_files[path] = content
    skill_files['references/host.md'] = (root / 'antigravity/host.md').read_bytes()
    for target, source in [('references/fit-review.md', 'fit-review.md'), ('scripts/fit_review.py', 'fit_review.py'),
                           ('templates/fit-sync.cs.txt', 'fit-sync.cs.txt'), ('templates/fit-elbows.cs.txt', 'fit-elbows.cs.txt')]:
        skill_files[target] = (root / 'antigravity' / source).read_bytes()
    for file in ('LICENSE', 'THIRD_PARTY_NOTICES.md', 'defaults.json'):
        skill_files[file] = (skill_root / file).read_bytes()
    return {
        'plugin.json': encoded(metadata),
        'README.md': (root / 'antigravity/START_HERE.md').read_bytes(),
        **{f'skills/{SKILL}/{path}': data for path, data in skill_files.items()},
    }


def row_digest(row):
    return sha(json.dumps(row, sort_keys=True, ensure_ascii=False).encode('utf-8'))


def merge_workspace_mcp(path, before, wanted, known):
    original = json.loads(before.decode('utf-8-sig')) if before is not None else {}
    if not isinstance(original, dict):
        raise ValueError(f'MCP_OBJECT_REQUIRED: {path}')
    servers = original.get('mcpServers', {})
    if not isinstance(servers, dict):
        raise ValueError(f'MCP_OBJECT_REQUIRED: {path}')
    for name, row in wanted.items():
        if name in servers and servers[name] != row and known.get(name) != row_digest(servers[name]):
            raise ValueError(f'MCP_NAME_CONFLICT: {name} in {path}')
    if all(servers.get(name) == row for name, row in wanted.items()):
        return None
    return encoded(dict(original, mcpServers={**servers, **wanted}))


def plan(project, root=ROOT, storage_root=None):
    root = root.resolve()
    project = validate_project(project, ('.agents', STATE))
    config = owned_path(project, f'{STATE}/connection.json')
    receipt = owned_path(project, f'{STATE}/installation.json')
    plugin = owned_path(project, PLUGIN)
    mcp_config = owned_path(project, MCP_CONFIG)
    previous = read(receipt) if receipt.is_file() else {}
    known = previous.get('files', {})
    known_servers = previous.get('servers', {})
    if previous and (previous.get('format') != MANAGED_FORMAT or not isinstance(known, dict) or not isinstance(known_servers, dict)):
        raise ValueError(f'UNRECOGNIZED_PROJECT_INSTALL_RECORD: {receipt}')

    servers = runtime_registry(root, config)
    files, manifest, existing = plan_unity_payload(root, project)
    before_mcp = mcp_config.read_bytes() if mcp_config.is_file() else None
    updated_mcp = merge_workspace_mcp(mcp_config, before_mcp, servers, known_servers)
    if updated_mcp is not None:
        files[mcp_config] = updated_mcp
    plugin_items = {owned_path(plugin, path): data for path, data in plugin_files(root).items()}
    skill = owned_path(plugin, f'skills/{SKILL}/SKILL.md')
    version = read(root / 'antigravity/plugin.json')['version']
    storage = Path(os.path.abspath(storage_root or Path(os.getenv('LOCALAPPDATA', Path.home())) / 'AvatarWorkbench'))
    editor = storage / 'editor' / sha(str(project).encode())[:20]
    window = read(editor / 'window.json') if (editor / 'window.json').is_file() else {}
    task = Path(window.get('task_path') or editor / 'selection.json')
    binding = Path(os.path.abspath(task if task.is_absolute() else project / task))
    plugin_items[config] = encoded({
        'format': FORMAT, 'project': str(project), 'binding': str(binding),
        'storage_root': str(storage), 'skill_path': str(skill), 'package_root': str(root),
        'mcp_servers': servers, 'mcp_config': str(mcp_config),
        'python': servers[SERVERS[0]]['command'], 'distribution_version': version,
    })

    hashes = {}
    for path, data in plugin_items.items():
        key = path.relative_to(project).as_posix()
        digest = sha(data)
        if path.exists() and (not path.is_file() or sha(path.read_bytes()) not in (digest, known.get(key))):
            raise ValueError(f'LOCAL_EDIT_CONFLICT: {path}')
        hashes[key] = digest
        files[path] = data

    files[receipt] = encoded({'format': MANAGED_FORMAT, 'version': version, 'files': hashes,
                              'servers': {name: row_digest(row) for name, row in servers.items()}})
    files[owned_path(root, 'local/last-antigravity-install.json')] = encoded(
        {'project': str(project), 'config': str(config)})
    writes = {path: data for path, data in files.items() if not path.is_file() or path.read_bytes() != data}
    report = {
        'status': 'PREVIEW_ONLY', 'project': str(project), 'distribution': version,
        'workbench': manifest['version'], 'writes': len(writes), 'plugin': str(plugin),
        'mcp_config': str(mcp_config), 'skill': str(skill),
        'unity_mcp': unity_mcp_action(project, writes, existing),
        'next': 'Open this same folder in Antigravity and Unity. Check the workspace plugin and run Doctor.cmd.',
    }
    return writes, report, {mcp_config: before_mcp}


def check_config(path):
    path = path.resolve()
    config = read(path)
    if config.get('format') != FORMAT:
        raise ValueError('WRONG_INSTALL: use the Antigravity connection.json created by Setup')
    project = Path(config['project'])
    plugin = owned_path(project, PLUGIN)
    if path != owned_path(project, f'{STATE}/connection.json'):
        raise ValueError('CONNECTION_PATH_CHANGED: run Setup in the selected Unity project')
    required = runtime_registry(Path(config['package_root']), path)
    mcp_path = owned_path(project, MCP_CONFIG)
    if Path(config['mcp_config']) != mcp_path:
        raise ValueError('ANTIGRAVITY_MCP_PATH_CHANGED: run Setup for this project')
    mcp = read(mcp_path)
    if not isinstance(mcp.get('mcpServers'), dict) or config['mcp_servers'] != required or any(
            mcp['mcpServers'].get(name) != row for name, row in required.items()):
        raise ValueError('ANTIGRAVITY_MCP_CHANGED: review the project MCP registrations')
    skill = owned_path(plugin, f'skills/{SKILL}/SKILL.md')
    if Path(config['skill_path']) != skill or not skill.is_file() or read(plugin / 'plugin.json').get('name') != 'vrchat-avatar-workbench':
        raise ValueError('ANTIGRAVITY_PLUGIN_MISSING: run Setup for this project')
    return {'status': 'PASS', 'plugin': str(plugin), 'servers': list(required)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    target = parser.add_mutually_exclusive_group(required=True)
    target.add_argument('--project', type=Path)
    target.add_argument('--check-config', type=Path)
    parser.add_argument('--storage-root', type=Path, help=argparse.SUPPRESS)
    parser.add_argument('--apply', action='store_true')
    args = parser.parse_args()
    if args.check_config:
        report = check_config(args.check_config)
    else:
        writes, report, expected = plan(args.project, storage_root=args.storage_root)
        if args.apply:
            report = apply_files(writes, report, state_dir=STATE, expected=expected)
    print(json.dumps(report, ensure_ascii=False, indent=2))


if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    sys.stderr.reconfigure(encoding='utf-8')
    try:
        main()
    except (ValueError, OSError, KeyError) as error:
        print(str(error), file=sys.stderr)
        sys.exit(2)
