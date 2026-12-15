"""Regressions for installation and the Antigravity MCP route."""
import importlib.util
import json
from pathlib import Path
import shutil
import tempfile
import unittest
from unittest import mock

ROOT = Path(__file__).resolve().parents[1]


def module(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    instance = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(instance)
    return instance


installer = module('antigravity_installer', ROOT / 'antigravity/install.py')
bridge_module = module('antigravity_bridge', ROOT / 'adapter/workbench_mcp.py')


def value(response):
    return json.loads(response['content'][0]['text'])


class AntigravityTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.base = Path(self.temp.name)
        self.project = self.base / 'Unity Workspace'
        (self.project / 'Assets').mkdir(parents=True)
        (self.project / 'ProjectSettings').mkdir()
        (self.project / 'ProjectSettings/ProjectVersion.txt').write_text('m_EditorVersion: 2022.3.22f1')
        self.root = self.base / 'Workbench Package'
        for name in ('unity', 'dependencies', 'skills', 'antigravity', 'adapter'):
            shutil.copytree(ROOT / name, self.root / name, ignore=shutil.ignore_patterns('__pycache__'))
        for name in ('runtime/python/python.exe', 'runtime/node/node.exe', 'runtime/unity-mcp/build/index.js'):
            file = self.root / name
            file.parent.mkdir(parents=True, exist_ok=True)
            file.touch()
        self.config_path = self.project / installer.STATE / 'connection.json'
        self.plugin = self.project / installer.PLUGIN
        self.storage = self.base / 'isolated-storage'

    def plan(self):
        return installer.plan(self.project, self.root, self.storage)

    def install(self):
        files, report, expected = self.plan()
        return installer.apply_files(files, report, self.root, state_dir=installer.STATE, expected=expected)

    def test_antigravity_updates_its_owned_bridge_and_preserves_next_local_edit(self):
        import install as shared
        legacy = b'previous Antigravity embedded bridge'
        bridge = self.project / shared.EMBEDDED_BRIDGE
        with mock.patch.object(shared, 'LEGACY_BRIDGE_SHA', shared.sha(legacy)):
            files, report, expected = self.plan()
            self.assertEqual('EMBEDDED_INSTALL', report['unity_mcp'])
            self.assertIn(b'AssetDatabase.IsAssetImportWorkerProcess()', files[bridge])
            files[bridge] = legacy
            installer.apply_files(files, report, self.root, state_dir=installer.STATE, expected=expected)
            files, report, expected = self.plan()
            self.assertEqual('EMBEDDED_UPDATE', report['unity_mcp'])
            self.assertEqual(legacy, bridge.read_bytes())
            self.assertEqual([bridge], [p for p in files if self.project/'Packages' in p.parents])
            result = installer.apply_files(files, report, self.root, state_dir=installer.STATE, expected=expected)
            self.assertIn(b'AssetDatabase.IsAssetImportWorkerProcess()', bridge.read_bytes())
            self.assertEqual('EMBEDDED_UPDATE', result['unity_mcp'])
            bridge.write_bytes(b'artist changes')
            self.assertNotIn(bridge, self.plan()[0])
            self.assertEqual(b'artist changes', bridge.read_bytes())

    def test_workspace_install_and_repeat_preserve_existing_rules_skill_and_mcp(self):
        dot = self.project / '.agents'
        old_files = {
            dot / 'skills/assemble-vrchat-avatar/SKILL.md': b'user workflow',
            self.project / 'AGENTS.md': b'user workspace rules',
            self.project / '.codex/config.toml': b'model = "existing"',
        }
        for path, data in old_files.items():
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
        existing_mcp = dot / 'mcp_config.json'
        existing_mcp.write_text('{"mcpServers":{"existing":{"command":"keep-me"}},"custom":"preserved"}',
                                encoding='utf-8')
        self.assertGreater(self.plan()[1]['writes'], 0)
        self.assertFalse(self.config_path.exists())
        self.assertEqual(self.install()['status'], 'INSTALLED_NOT_UNITY_VERIFIED')
        self.assertEqual(self.install()['status'], 'UNCHANGED')
        self.assertEqual(installer.check_config(self.config_path)['servers'], list(installer.SERVERS))
        config = installer.read(self.config_path)
        self.assertTrue(Path(config['skill_path']).is_file())
        actual = installer.read(existing_mcp)
        self.assertEqual(actual['mcpServers']['existing'], {'command': 'keep-me'})
        self.assertEqual(actual['custom'], 'preserved')
        self.assertFalse((self.plugin / 'mcp_config.json').exists())
        self.assertTrue((self.plugin / 'skills' / installer.SKILL / 'references/optimization.md').is_file())
        for path, data in old_files.items():
            self.assertEqual(path.read_bytes(), data)

    def test_modified_plugin_settings_detected_and_preserved(self):
        self.install()
        config = self.project / installer.MCP_CONFIG
        original = installer.read(config)
        original['mcpServers']['awb_workbench'] = {'command': 'local-user-cli'}
        changed = installer.encoded(original)
        config.write_bytes(changed)
        with self.assertRaisesRegex(ValueError, 'ANTIGRAVITY_MCP_CHANGED'):
            installer.check_config(self.config_path)
        with self.assertRaisesRegex(ValueError, 'MCP_NAME_CONFLICT'):
            self.install()
        self.assertEqual(config.read_bytes(), changed)

    def test_config_change_between_preview_and_apply_keeps_user_update(self):
        config = self.project / installer.MCP_CONFIG
        config.parent.mkdir()
        config.write_bytes(b'{"mcpServers":{}}')
        files, report, expected = self.plan()
        user_change = b'{"mcpServers":{"user-added":{"command":"custom"}}}'
        config.write_bytes(user_change)
        with self.assertRaisesRegex(ValueError, 'FILE_CHANGED_DURING_INSTALL'):
            installer.apply_files(files, report, self.root, state_dir=installer.STATE, expected=expected)
        self.assertEqual(config.read_bytes(), user_change)
        self.assertFalse(self.config_path.exists())

    def test_route_keeps_legacy_records_separate_and_session_stays_local(self):
        self.install()
        bridge = bridge_module.Bridge(self.config_path)
        status = value(bridge.call('workbench_status', {}))
        session = status['consumer_session']
        self.assertEqual(status['host'], 'antigravity')
        self.assertTrue(status['routing_ready'])
        self.assertNotEqual(bridge_module.Bridge(self.config_path).session, session)
        codex_route = 'b' * 32
        own = 'a' * 32
        for item, route in ((own, 'antigravity'), (codex_route, 'codex')):
            path = bridge.feedback_path(item)
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(installer.encoded({'id': item, 'status': 'received', 'model_route': {'type': route}}))
        self.assertEqual([item['id'] for item in value(bridge.call('feedback_read', {}))['entries']], [own])
        with self.assertRaisesRegex(ValueError, 'FEEDBACK_HOST_MISMATCH'):
            bridge.call('feedback_read', {'id': codex_route})
        with self.assertRaisesRegex(ValueError, 'INVALID_ANTIGRAVITY_SESSION'):
            bridge.call('consumer_lease', {'session': 'foreign', 'action': 'connect'})
        with self.assertRaisesRegex(ValueError, 'ANTIGRAVITY_PROJECT_MISMATCH'):
            bridge.call('context_select', {'project': str(self.base / 'other')})
        bridge.call('consumer_lease', {'session': session, 'action': 'busy'})
        same_context = value(bridge.call('context_select', {'project': str(self.project)}))
        self.assertFalse(same_context['read_cache_cleared'])
        with self.assertRaisesRegex(ValueError, 'DISCONNECT_LEASE_BEFORE_CONTEXT_SWITCH'):
            bridge.call('context_select', {'project': str(self.project), 'binding': str(self.project / 'different.json')})
        receipt = value(bridge.call('feedback_ack', {
            'id': own, 'session': session, 'status': 'waiting_user', 'note': 'User edits the selected fixture.'
        }))
        self.assertEqual(receipt['status'], 'waiting_user')
        self.assertFalse(installer.read(bridge.space / 'consumer.json')['active'])
        codex_config = installer.read(self.config_path)
        codex_config['format'] = 'avatar-workbench-codex-connection-v1'
        old_config = self.base / 'codex.json'
        old_config.write_bytes(installer.encoded(codex_config))
        legacy = bridge_module.Bridge(old_config)
        self.assertEqual([item['id'] for item in value(legacy.call('feedback_read', {'include_addressed': True}))['entries']],
                         [codex_route])


class FitReviewTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.dir = Path(temp.name)
        self.audit = module('fit_review', ROOT / 'antigravity/fit_review.py').audit
        self.plan = dict(project="project", asset_path="Assets/Eku.prefab", dependency_hash="identity", outfit="Coat")
        self.probe = dict(renderer="coat", bone="rig/hem")
        pair = dict(body="body", body_key="Size", cloth="coat", cloth_key="Fit", cloth_at_body_0_100=[100,0])
        self.plan.update(controls=[dict(parameter="Dial", pairs=[pair], expected_pairs=[dict(pair)], samples=[])], motion=dict(probes=[self.probe], samples=["0.json","1.json"]))
        for i, v in enumerate((0, .5, 1)):
            file = str(i)+".json"
            self.plan["controls"][0]["samples"].append(dict(value=v, file=file))
            self.save(file, dict(**{k:self.plan[k] for k in ("project","asset_path","dependency_hash")}, ok=True,
                controls=dict(outfit="Coat", settled=True, physics_simulated=True, physics_running=True,
                    pose="stand", physics_stimulus="temporary_root_sway" if i else "none",
                    physics_engine="vrchat_sdk_native_physbone", physics_sample_time=v+1, physbone_chains=1),
                sample=dict(parameters=dict(Dial=v), renderers=[
                    dict(path="body",found=True,active=True,shapes=dict(Size=v*100)),
                    dict(path="coat",found=True,active=True,shapes=dict(Fit=100-v*100))],
                    probe_bindings=[dict(**self.probe,active=True,weighted=True,chains=["rig"],
                        local_position=[0,v*.005,0],local_rotation=[0,0,0,1])])))

    def save(self, name, data):
        (self.dir/name).write_text(json.dumps(data), encoding="utf-8")

    def test_reverse_remap_and_weighted_motion_keep_visual_review_open(self):
        result = self.audit(self.plan,self.dir)
        self.assertEqual("measured",result["shape_or_motion"])
        self.assertEqual("requires_original_image_review",result["appearance"])

    def test_stuck_shape_frozen_clock_and_unrelated_chain_do_not_pass(self):
        row = json.loads((self.dir/"1.json").read_text())
        row["sample"]["renderers"][1]["shapes"]["Fit"] = 100
        row["sample"]["probe_bindings"][0]["weighted"] = False
        row["controls"]["physics_sample_time"] = 1
        self.save("1.json",row)
        result = self.audit(self.plan,self.dir)
        self.assertEqual("defect",result["shape_or_motion"])
        self.assertEqual(2,len(result["gaps"]))
        self.assertIn("body 50",result["defects"][0])

    def test_omitted_pair_in_source_inventory_is_visible(self):
        self.plan["controls"][0]["pairs"] = []
        result = self.audit(self.plan,self.dir)
        self.assertTrue(any("omitted from plan" in gap for gap in result["gaps"]))

    def test_overlapping_chains_do_not_count_one_moving_bone_twice(self):
        self.plan["motion"]["probes"].append(dict(self.probe))
        for name in self.plan["motion"]["samples"]:
            row = json.loads((self.dir/name).read_text(encoding="utf-8"))
            hits = row["sample"]["probe_bindings"]
            hits.append(dict(hits[0]))
            self.save(name,row)
        result = self.audit(self.plan,self.dir)
        self.assertEqual(["rig/hem: shared probe cannot establish independent chain responses"],result["gaps"])

    def test_native_parameter_omitted_from_plan_keeps_cross_corners_open(self):
        for sample in self.plan["controls"][0]["samples"]:
            row = json.loads((self.dir/sample["file"]).read_text(encoding="utf8"))
            row["sample"]["parameters"].update(Second=.5, Wardrobe=1)
            row["controls"]["wardrobe_values"] = {"Wardrobe": 1}
            self.save(sample["file"], row)
        result = self.audit(self.plan, self.dir)
        self.assertEqual(["Dial", "Second"], result["fit_parameters"])
        self.assertEqual([], result["opposite_corners"][0]["verified"])
        self.assertEqual("incomplete", result["shape_or_motion"])
        self.assertTrue(any("Second" in gap and "omitted" in gap for gap in result["gaps"]))

    def test_sampled_stationary_probe_cannot_be_removed_from_final_plan(self):
        for name in self.plan["motion"]["samples"]:
            row = json.loads((self.dir/name).read_text(encoding="utf8"))
            hit = row["sample"]["probe_bindings"][0]
            row["sample"]["probe_bindings"].append(dict(hit, bone="rig/ankle", local_position=[0,0,0]))
            self.save(name, row)
        result = self.audit(self.plan, self.dir)
        self.assertEqual("incomplete", result["shape_or_motion"])
        self.assertTrue(any("rig/ankle: sampled probe omitted" in gap for gap in result["gaps"]))

    def test_elbow_needs_opposite_angles_and_matching_diagnostic_hashes(self):
        import hashlib
        self.plan["long_sleeves"] = ["left"]
        self.plan["views"] = []
        for i, yaw in enumerate((-30, -25, 30)):
            path = self.dir/f"picture{i}.png"
            hidden = self.dir/f"alternate{i}.png"
            path.write_bytes(bytes([i]))
            hidden.write_bytes(bytes([i+3]))
            row = json.loads((self.dir/"0.json").read_text(encoding="utf8"))
            row.update(stress_pose="elbow_left", view=dict(yaw=yaw, focus="上身"), image=str(path),
                       image_sha256=hashlib.sha256(path.read_bytes()).hexdigest(),
                       diagnostic=dict(renderer_hidden="body", image=str(hidden),
                                       image_sha256=hashlib.sha256(hidden.read_bytes()).hexdigest()))
            name = f"capture{i}.json"
            self.save(name, row)
            self.plan["views"].append({"receipt": name})
            result = self.audit(self.plan, self.dir)
            self.assertEqual(i < 2, bool(result["appearance_gaps"]))
        self.assertEqual("requires_original_image_review", result["appearance"])
        hidden.write_bytes(b"changed")
        self.assertTrue(self.audit(self.plan, self.dir)["appearance_gaps"])

    def test_mismatched_candidate_is_rejected(self):
        self.plan["dependency_hash"] = "rebaked"
        with self.assertRaisesRegex(ValueError, "Wrong candidate"):
            self.audit(self.plan,self.dir)

    def test_preview_install_contains_tools_referenced_by_skill(self):
        files=installer.plugin_files(ROOT)
        prefix="skills/" + installer.SKILL + "/"
        for path in ("references/fit-review.md","templates/fit-sync.cs.txt","templates/fit-elbows.cs.txt","scripts/fit_review.py"):
            self.assertIn(prefix+path,files)

if __name__ == '__main__':
    unittest.main()
