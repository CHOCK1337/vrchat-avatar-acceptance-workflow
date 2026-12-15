#!/usr/bin/env python3
"""On-demand MCP bridge for existing Workbench files. Python 3.10+, stdlib only."""
import argparse
import base64
from collections import Counter
from datetime import datetime, timezone
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import sys
import tempfile
import time
import threading
from uuid import uuid4
sys.path.insert(0, str(Path(__file__).resolve().parent))
from workflow_context import WorkflowContext
from inbox_notifications import InboxNotifications


WORKFLOW_VERSION = "0.3.5-codex"
ANTIGRAVITY_FORMAT = "avatar-workbench-antigravity-connection-v1"

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('feedback', ROOT / 'unity/AvatarWorkbench/Tools/codex_feedback.py')
feedback = importlib.util.module_from_spec(spec)
spec.loader.exec_module(feedback)
finish_gate = feedback.finish_gate

def load(path, limit=32 * 1024 * 1024):
    path = Path(path)
    if path.stat().st_size > limit:
        raise ValueError('FILE_TOO_LARGE')
    return json.loads(path.read_text(encoding='utf-8-sig'))

def text_result(value):
    return {'content': [{'type': 'text', 'text': json.dumps(value, ensure_ascii=False, indent=2)}]}

def schema(properties=None, required=None):
    return {'type': 'object', 'properties': properties or {}, 'required': required or [], 'additionalProperties': False}

STRING = {'type': 'string'}
OBSERVATION = schema({'status': {'type': 'string', 'enum': list(feedback.OBSERVATION_STATUSES)},
                      'note': {'type': 'string', 'minLength': 1, 'maxLength': 2000}}, ['status', 'note'])
OBSERVATIONS = schema({'menu': OBSERVATION, 'appearance': OBSERVATION})
TOOLS = [
    ('context_select', 'Select the explicitly requested Unity project and its saved Workbench binding for THIS MCP process only. Optional explicit binding/storage root. Never rewrites profiles, tasks or feedback; re-read after switching.', schema({'project': STRING, 'binding': STRING, 'storage_root': STRING}, ['project'])),
    ('feedback_image', 'Return the original frozen PNG/JPEG pixels of already-read feedback, verifying its recorded SHA-256 and unchanged receipt. Does not acknowledge or approve the image.', schema({'id': STRING}, ['id'])),
    ('workbench_status', 'Read exact local binding, workflow paths and availability. Does not discover Unity or read secrets.', schema()),
    ('catalog_search', 'Search the EXISTING saved index only. Category/base filters, counts, paging; never scan source directories. Records from different sources are not deduplicated.', schema({'query': STRING, 'category': STRING, 'base': STRING, 'source_id': STRING, 'offset': {'type': 'integer', 'minimum': 0}, 'limit': {'type': 'integer', 'minimum': 1, 'maximum': 60}})),
    ('catalog_cover', 'Read an existing indexed local cover by item id. Returns pixels only if the file is an image. Explicit request only; this sends image content to the calling model.', schema({'source_id': STRING, 'item_id': STRING}, ['source_id', 'item_id'])),
    ('task_read', 'Read current QuickTask or legacy task without converting or changing it.', schema()),
    ('feedback_read', 'Read original frozen feedback once on task start/resume/resource completion. Reading does NOT acknowledge. Preserve its target/candidate/image identity.', schema({'id': STRING, 'include_addressed': {'type': 'boolean'}})),
    ('feedback_ack', 'Acknowledge only feedback read through this process; requires unchanged content and the actual Codex session id. waiting_user hands editing back to the user and releases your lease. Include the candidate, manual step and how to resume. addressed means replied, NOT avatar accepted. Optionally record observations with addressed or waiting_user on this feedback candidate: actual menu inputs and results, or inspected view/pose and results; NOT_RUN records a reason.', schema({'id': STRING, 'session': STRING, 'status': {'type': 'string', 'enum': list(feedback.ACK_STATUSES)}, 'note': STRING, 'observations': OBSERVATIONS}, ['id', 'session', 'status', 'note'])),
    ('consumer_lease', 'Connect/renew/busy/release the existing consumer lease. Reject another active consumer. Use busy for persistent Avatar writes. BEFORE temporary preview/menu controls set YOUR lease idle: active ownership remains, while busy would block controls and pause animation. Keep idle during settling/capture, disconnect at completion. No automatic polling or wakeup.', schema({'session': STRING, 'action': {'type': 'string', 'enum': ['connect', 'busy', 'idle', 'disconnect']}, 'seconds': {'type': 'integer', 'minimum': 10, 'maximum': 3600}}, ['session', 'action'])),
]

class Bridge:
    def __init__(self, config):
        self.state_lock = threading.RLock()
        self.config = load(config)
        self.antigravity = self.config.get('format') == ANTIGRAVITY_FORMAT
        self.session = 'antigravity-' + uuid4().hex if self.antigravity else None
        self.context = (WorkflowContext.select(self.config, self.config['project'])
                        if self.antigravity else WorkflowContext(self.config))
        self.activate_context()

    def activate_context(self):
        self.binding = self.context.binding
        self.project = self.context.project
        self.space = feedback.location(self.binding, self.context.storage)
        self.index = self.context.index
        self.read_hashes = {}
        self.notification_baseline = set() if self.antigravity else {p.stem for p in (self.space / 'feedback').glob('*.json')}

    def notification_snapshot(self):
        with self.state_lock:
            return {'context_id': self.context.context_id, 'project': str(self.project),
                    'binding': str(self.binding), 'inbox': self.space / 'feedback',
                    'baseline': frozenset(self.notification_baseline),
                    'routing_ready': self.context.status()['routing_ready']}

    def feedback_path(self, identifier):
        if not re.fullmatch(r'[a-f0-9]{32}', identifier):
            raise ValueError('INVALID_FEEDBACK_ID')
        return self.space / 'feedback' / (identifier + '.json')

    def can_handle(self, entry):
        route = entry.get('model_route')
        routed = isinstance(route, dict) and route.get('type') == 'antigravity'
        return routed == self.antigravity

    def visible_feedback(self, entry):
        if not self.can_handle(entry):
            raise ValueError('FEEDBACK_HOST_MISMATCH: use the host recorded on this request')
        return entry

    def tools(self):
        if not self.antigravity:
            return TOOLS
        return [(name, desc.replace('the actual Codex session id', 'consumer_session from workbench_status'), shape)
                for name, desc, shape in TOOLS]

    def records(self):
        if not self.index or not self.index.is_file():
            return []
        data = load(self.index)
        return [(d, i) for d in data.get('directories', []) for i in d.get('items', []) if isinstance(i, dict)]

    def guard_consumer(self, session):
        return feedback.guard_consumer(self.space, session)

    def call(self, name, args):
        with self.state_lock:
            return self.call_locked(name, args)

    def call_locked(self, name, args):
        if name == 'context_select':
            if self.antigravity:
                if Path(args['project']).resolve() != self.context.project:
                    raise ValueError('ANTIGRAVITY_PROJECT_MISMATCH: open the requested Unity project in Antigravity')
                if args.get('storage_root') and Path(os.path.abspath(args['storage_root'])) != self.context.storage:
                    raise ValueError('ANTIGRAVITY_STORAGE_MISMATCH: use the installed storage root')
            next_context = WorkflowContext.select(self.config, args['project'], args.get('binding'), args.get('storage_root'))
            if self.antigravity and next_context.context_id == self.context.context_id:
                self.context = next_context
                return text_result(dict(self.context.status(), read_cache_cleared=False))
            lease_file = self.space / 'consumer.json'
            if lease_file.is_file():
                lease = feedback.read(lease_file)
                if self.antigravity and lease.get('active') and lease.get('session') == self.session:
                    expiry = feedback.lease_expiry(lease)
                    if expiry and expiry > datetime.now(timezone.utc):
                        raise ValueError('DISCONNECT_LEASE_BEFORE_CONTEXT_SWITCH')
                if lease.get('active') and lease.get('busy'):
                    expiry = datetime.fromisoformat(lease.get('expires_at', '').replace('Z', '+00:00'))
                    if expiry > datetime.now(timezone.utc):
                        raise ValueError('RELEASE_CURRENT_BUSY_LEASE_BEFORE_CONTEXT_SWITCH')
            self.context = next_context
            self.activate_context()
            return text_result(dict(self.context.status(), read_cache_cleared=True))
        if name == 'workbench_status':
            status = dict(self.context.status(),
                feedback_directory=str(self.space / 'feedback'), user_editing=feedback.user_editing(self.space),
                manual_handoff_guide=str(self.project / 'Assets/AvatarWorkbench/Tools/finish-check.md'),
                workflow=str(self.config.get('skill_path') or ROOT / 'skills/assemble-vrchat-avatar/SKILL.md'),
                bundled_workflow_version=WORKFLOW_VERSION,
                workflow_version=WORKFLOW_VERSION if not self.config.get('skill_path') or
                    Path(self.config['skill_path']).is_file() and Path(self.config['skill_path']).read_bytes()==(ROOT / 'skills/assemble-vrchat-avatar/SKILL.md').read_bytes() else 'EXISTING_SKILL_REUSED',
                quickflow=str(ROOT / 'skills/assemble-vrchat-avatar/scripts/quickflow.py'),
                optimization=str(ROOT / 'skills/assemble-vrchat-avatar/scripts/optimization.py'),
                ma_probe=str(ROOT / 'skills/assemble-vrchat-avatar/scripts/emit_ma_probe.py'),
                unity_state='Call mcp__unityMCP__list_unity_instances and match this exact project. Not checked here.',
                inbox_notifications='advisory_only', automatic_wakeup=False, upload_authorized=False, build_and_test_authorized=False)
            if self.antigravity:
                skill = Path(self.config['skill_path'])
                version_file = skill.with_name('VERSION.json')
                version = load(version_file).get('version') if version_file.is_file() else None
                status.update(host='antigravity', consumer_session=self.session, inbox_notifications='none',
                              workflow_version=version, bundled_workflow_version=version,
                              quickflow=str(skill.parent / 'scripts/quickflow.py'),
                              optimization=str(skill.parent / 'scripts/optimization.py'),
                              ma_probe=str(skill.parent / 'scripts/emit_ma_probe.py'),
                              unity_state='Call awb_unity list_unity_instances and match this exact project.')
            return text_result(status)
        if name == 'task_read':
            return text_result({'binding': str(self.binding), 'task': load(self.binding, 4 * 1024 * 1024) if self.binding.is_file() else None})
        if name == 'catalog_search':
            rows = self.records()
            source = args.get('source_id', '')
            scoped = [(d, i) for d, i in rows if not source or d.get('id') == source]
            cats = Counter(str(i.get('category') or i.get('kind') or '其他') for _, i in scoped)
            bases = Counter(b for _, i in scoped for b in i.get('bases', []) if isinstance(b, str))
            out = []
            fields = ['id', 'name', 'product_name', 'category', 'kind', 'bases', 'tags', 'bytes', 'state', 'full_path', 'path', 'thumbnail', 'covers', 'booth_id', 'booth_url', 'shop', 'metadata_source', 'category_source', 'origin_source', 'compatibility_status', 'member_paths']
            for d, i in scoped:
                if args.get('category') and args['category'] != str(i.get('category') or i.get('kind') or '其他'):
                    continue
                if args.get('base') and args['base'].casefold() not in [str(b).casefold() for b in i.get('bases', [])]:
                    continue
                query = args.get('query', '').strip().casefold()
                hay = json.dumps({k: i.get(k) for k in ['name', 'product_name', 'tags', 'bases', 'shop', 'full_path', 'booth_id']}, ensure_ascii=False).casefold()
                if query and not all(word in hay for word in query.split()):
                    continue
                out.append(dict({k: i[k] for k in fields if k in i}, source_id=d.get('id'), indexed_at=d.get('read_at')))
            offset = max(0, int(args.get('offset', 0)))
            limit = max(1, min(60, int(args.get('limit', 20))))
            return text_result({'index_exists': bool(self.index and self.index.is_file()), 'scanned_now': False, 'source_counts': dict(Counter(d.get('id', '') for d, _ in rows)), 'scope_categories': dict(cats), 'scope_bases': dict(bases), 'total_matches': len(out), 'offset': offset, 'items': out[offset:offset+limit]})
        if name == 'catalog_cover':
            item = next((i for d, i in self.records() if d.get('id') == args['source_id'] and i.get('id') == args['item_id']), None)
            if not item:
                raise ValueError('INDEXED_ITEM_NOT_FOUND')
            values = [item.get('thumbnail')] + list(item.get('covers', []))
            for value in values:
                if not isinstance(value, str) or not value or value.startswith(('http:', 'https:')):
                    continue
                path = Path(value)
                if not path.is_absolute():
                    path = self.project / path
                if not path.is_file() or path.stat().st_size > 8 * 1024 * 1024:
                    continue
                data = path.read_bytes()
                mime = 'image/png' if data.startswith(b'\x89PNG\r\n\x1a\n') else 'image/jpeg' if data.startswith(b'\xff\xd8\xff') else None
                if mime:
                    return {'content': [{'type': 'text', 'text': json.dumps({'item_id': args['item_id'], 'sha256': hashlib.sha256(data).hexdigest()}, ensure_ascii=False)}, {'type': 'image', 'mimeType': mime, 'data': base64.b64encode(data).decode('ascii')}]}
            raise ValueError('NO_EXISTING_LOCAL_PNG_JPEG_COVER: no download or rescan performed')
        if name == 'feedback_read':
            identifier = args.get('id')
            if identifier:
                entries = [self.visible_feedback(feedback.read(self.feedback_path(identifier)))]
            else:
                entries = [entry for entry in feedback.load_entries(self.space / 'feedback', bool(args.get('include_addressed')))
                           if self.can_handle(entry)]
            for entry in entries:
                path = self.feedback_path(str(entry.get('id', '')))
                self.read_hashes[entry['id']] = hashlib.sha256(path.read_bytes()).hexdigest()
            return text_result({'binding': str(self.binding), 'entries': entries, 'automatically_acknowledged': False})
        if name == 'feedback_image':
            path = self.feedback_path(args['id'])
            actual = hashlib.sha256(path.read_bytes()).hexdigest()
            if self.read_hashes.get(args['id']) != actual:
                raise ValueError('READ_FEEDBACK_FIRST_OR_CHANGED_SINCE_READ')
            entry = self.visible_feedback(feedback.read(path))
            image = entry.get('image')
            if not isinstance(image, dict) or not image.get('path'):
                raise ValueError('NO_FROZEN_FEEDBACK_IMAGE')
            image_path = Path(image['path'])
            if not image_path.is_absolute():
                raise ValueError('FROZEN_IMAGE_ABSOLUTE_PATH_REQUIRED')
            if not image_path.is_file() or image_path.stat().st_size > 8 * 1024 * 1024:
                raise ValueError('FROZEN_IMAGE_MISSING_OR_OVER_8_MIB: use the original local image viewer; do not silently resize')
            data = image_path.read_bytes()
            digest = hashlib.sha256(data).hexdigest()
            if not image.get('sha256') or digest != image['sha256'].lower():
                raise ValueError('FROZEN_IMAGE_HASH_MISMATCH')
            mime = 'image/png' if data.startswith(b'\x89PNG\r\n\x1a\n') else 'image/jpeg' if data.startswith(b'\xff\xd8\xff') else None
            if not mime:
                raise ValueError('FROZEN_IMAGE_PNG_JPEG_REQUIRED')
            metadata = {'id': args['id'], 'context_id': self.context.context_id,
                'candidate': entry.get('candidate'), 'target': entry.get('target'),
                'image': image, 'rect': entry.get('rect'), 'sha256_verified': digest,
                'visual_acceptance': 'NOT_EVALUATED_BY_BRIDGE'}
            return {'content': [{'type': 'text', 'text': json.dumps(metadata, ensure_ascii=False)},
                {'type': 'image', 'mimeType': mime, 'data': base64.b64encode(data).decode('ascii')}]}
        if name in ('feedback_ack', 'consumer_lease'):
            if self.antigravity and args['session'] != self.session:
                raise ValueError('INVALID_ANTIGRAVITY_SESSION: use consumer_session from workbench_status')
            # A disconnect remains available after drift so the old lease can always be released.
            if name != 'consumer_lease' or args.get('action') != 'disconnect':
                self.context.guard_write()

            with feedback.operation_lock(self.space):
                current = self.guard_consumer(args['session'])
                if name == 'feedback_ack':
                    path = self.feedback_path(args['id'])
                    actual = hashlib.sha256(path.read_bytes()).hexdigest()
                    if self.read_hashes.get(args['id']) != actual:
                        raise ValueError('READ_FEEDBACK_FIRST_OR_CHANGED_SINCE_READ')
                    entry = feedback.save_ack(self.space, path, self.visible_feedback(feedback.read(path)), args['status'],
                                              args['note'], args['session'], current, args.get('observations'))
                    self.read_hashes[args['id']] = hashlib.sha256(path.read_bytes()).hexdigest()
                    return text_result(entry)
                lease = feedback.save_lease(self.space, current, args['session'], args['action'], int(args.get('seconds', 300)))
                return text_result(lease)
        raise ValueError('UNKNOWN_TOOL')

def serve(bridge):
    _out = threading.Lock()

    def emit(payload, ensure_ascii=True):
        """Serialize every stdout write so the request loop and the watcher never interleave."""
        with _out:
            sys.stdout.write(json.dumps(payload, ensure_ascii=ensure_ascii) + "\n")
            sys.stdout.flush()

    def watch_inbox():
        """Low-frequency inbox watcher: notify the host about NEW codex-routed requests only.

        Notifications are advisory; the host decides whether the model ever sees them.
        Existing records are treated as already known, so a restart never re-announces old work.
        """
        watcher = InboxNotifications()
        while True:
            try:
                for event in watcher.scan(bridge.notification_snapshot(), load):
                    emit({'jsonrpc': '2.0', 'method': 'notifications/message',
                          'params': {'level': 'info', 'logger': 'avatar-workbench', 'data': event}},
                         ensure_ascii=False)
            except Exception:
                pass
            time.sleep(3)

    if not bridge.antigravity:
        threading.Thread(target=watch_inbox, daemon=True).start()

    for line in sys.stdin.buffer:
        request = None
        try:
            if len(line) > 4 * 1024 * 1024:
                raise ValueError('REQUEST_TOO_LARGE')
            request = json.loads(line)
            if 'id' not in request:
                continue
            method = request.get('method')
            if method == 'initialize':
                result = {'protocolVersion': '2024-11-05', 'capabilities': {'tools': {}}, 'serverInfo': {'name': 'avatar-workbench', 'version': '0.2.3-codex'}}
                if bridge.antigravity:
                    result['instructions'] = ('Use this MCP in the configured Unity project and only for Antigravity-routed requests. '
                                              'Call workbench_status for the consumer_session. Verify the exact Unity instance via awb_unity.')
            elif method == 'ping':
                result = {}
            elif method == 'tools/list':
                result = {'tools': [{'name': n, 'description': d, 'inputSchema': s} for n, d, s in bridge.tools()]}
            elif method == 'tools/call':
                try:
                    result = bridge.call(request['params']['name'], request['params'].get('arguments') or {})
                except Exception as error:
                    result = dict(text_result({'error': str(error)}), isError=True)
            else:
                emit({'jsonrpc': '2.0', 'id': request['id'], 'error': {'code': -32601, 'message': 'Method not supported'}})
                continue
            emit({'jsonrpc': '2.0', 'id': request['id'], 'result': result}, ensure_ascii=False)
        except Exception as error:
            emit({'jsonrpc': '2.0', 'id': request.get('id') if isinstance(request, dict) else None, 'error': {'code': -32603, 'message': str(error)}})

if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    sys.stderr.reconfigure(encoding='utf-8')
    parser = argparse.ArgumentParser()
    parser.add_argument('--config', required=True, type=Path)
    parser.add_argument('--call', choices=[t[0] for t in TOOLS])
    parser.add_argument('--args', default='{}')
    options = parser.parse_args()
    bridge = Bridge(options.config)
    if options.call:
        print(json.dumps(bridge.call(options.call, json.loads(options.args)), ensure_ascii=False, indent=2))
    else:
        serve(bridge)
