#!/usr/bin/env python3
"""In-process backend service tests for native Avatar Workbench Desktop (no HTTP server)."""
from __future__ import annotations

import base64
import io
import json
import os
from pathlib import Path
import struct
import sys
import tarfile
import tempfile
import unittest
from unittest.mock import patch
import zipfile
import zlib

DESKTOP_DIR = Path(__file__).resolve().parents[1]
REPO_ROOT = DESKTOP_DIR.parent
sys.path.insert(0, str(DESKTOP_DIR))

from services import authoring_service, catalog_service, mesh_preview, ops_service, paths, workbench_service

TINY_PNG = base64.b64decode(
    "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP8z8DwnwEI/jMABQMACP8D/wE5S4AAAAAASUVORK5CYII="
)


def make_sample_obj(path: Path) -> None:
    path.write_text(
        "o TestCube\nusemtl ClothMat\n"
        "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\n"
        "v 0 0 1\nv 1 0 1\nv 1 1 1\nv 0 1 1\n"
        "f 1 2 3 4\nf 5 6 7 8\nf 1 5 8 4\nf 2 6 7 3\n",
        encoding="utf-8",
    )


def make_sample_ascii_fbx(path: Path) -> None:
    path.write_text(
        '; FBX 7.4.0 project file\n'
        'Objects:  {\n'
        '  Geometry: 100, "Geometry::DressMesh", "Mesh" {\n'
        '    Vertices: *12 { a: 0,0,0,1,0,0,1,1,0,0,1,0 }\n'
        '    PolygonVertexIndex: *4 { a: 0,1,2,-4 }\n'
        '  }\n'
        '  Model: 200, "Model::Spine", "LimbNode" {}\n'
        '  Deformer: 300, "Deformer::Smile", "BlendShapeChannel" {}\n'
        '  Material: 400, "Material::MainCloth", "" {}\n'
        '}\n',
        encoding="utf-8",
    )


def _fbx_node(name: str, props: list[bytes], children: list[bytes], offset: int) -> bytes:
    name_b = name.encode("ascii")
    prop_blob = b"".join(props)
    child_blob = b"".join(children)
    if children:
        child_blob += b"\x00" * 13
    end_offset = offset + 13 + len(name_b) + len(prop_blob) + len(child_blob)
    return struct.pack("<IIIB", end_offset, len(props), len(prop_blob), len(name_b)) + name_b + prop_blob + child_blob


def _fbx_arr_prop(type_code: str, values: list, fmt: str) -> bytes:
    raw = struct.pack(f"<{len(values)}{fmt}", *values)
    comp = zlib.compress(raw)
    return type_code.encode("ascii") + struct.pack("<III", len(values), 1, len(comp)) + comp


def _fbx_str_prop(text: str) -> bytes:
    b = text.encode("utf-8")
    return b"S" + struct.pack("<I", len(b)) + b


def make_sample_binary_fbx(path: Path) -> None:
    hdr = b"Kaydara FBX Binary  \x00\x1a\x00" + struct.pack("<I", 7400)
    verts_prop = _fbx_arr_prop("d", [0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.5, 1.0, 0.0], "d")
    polys_prop = _fbx_arr_prop("i", [0, 1, -3], "i")
    obj_start = len(hdr)
    g_props = [b"L" + struct.pack("<q", 10), _fbx_str_prop("Geometry::Tri\x00\x01Geometry"), _fbx_str_prop("Mesh")]
    v_start = obj_start + 20 + 13 + 8 + sum(len(x) for x in g_props)
    v_node = _fbx_node("Vertices", [verts_prop], [], v_start)
    p_node = _fbx_node("PolygonVertexIndex", [polys_prop], [], v_start + len(v_node))
    g_node = _fbx_node("Geometry", g_props, [v_node, p_node], obj_start + 20)
    m_props = [b"L" + struct.pack("<q", 20), _fbx_str_prop("Model::Hip\x00\x01Model"), _fbx_str_prop("LimbNode")]
    m_node = _fbx_node("Model", m_props, [], obj_start + 20 + len(g_node))
    objects_node = _fbx_node("Objects", [], [g_node, m_node], obj_start)
    path.write_bytes(hdr + objects_node + b"\x00" * 13)


def make_sample_unitypackage(path: Path) -> None:
    buf = io.BytesIO()
    with tarfile.open(fileobj=buf, mode="w:gz") as tf:
        def add(name: str, data: bytes) -> None:
            info = tarfile.TarInfo(name=name)
            info.size = len(data)
            tf.addfile(info, io.BytesIO(data))

        add("abcd1234/pathname", b"Assets/Outfit/Dress.prefab\n")
        add("abcd1234/preview.png", TINY_PNG)
        add("efgh5678/pathname", b"Assets/Outfit/Dress.fbx\n")
        add("ijkl9012/pathname", b"Assets/Outfit/Cloth.mat\n")
    path.write_bytes(buf.getvalue())


def make_dummy_unity_project(root: Path) -> Path:
    (root / "Assets" / "AvatarWorkbenchAuthor" / "Projects" / "TestProj").mkdir(parents=True)
    (root / "Assets" / "AvatarWorkbenchAuthor" / "GarmentFits" / "DressFit").mkdir(parents=True)
    (root / "ProjectSettings").mkdir(parents=True)
    (root / "ProjectSettings" / "ProjectVersion.txt").write_text("m_EditorVersion: 2022.3.22f1\n", encoding="utf-8")
    (root / "Assets" / "AvatarWorkbenchAuthor" / "Projects" / "TestProj" / "manifest.json").write_text(
        json.dumps({"name": "TestProj", "sourceAvatar": "Manuka", "targetAvatar": "Shinano"}),
        encoding="utf-8",
    )
    (root / "Assets" / "AvatarWorkbenchAuthor" / "GarmentFits" / "DressFit" / "FitReport.json").write_text(
        json.dumps({
            "version": 2,
            "status": "needs_review",
            "sourceAvatar": "Manuka",
            "targetAvatar": "Shinano",
            "garment": "WinterDress",
            "builtMenuVerified": True,
            "physicsReferences": 4,
            "reboundPhysicsReferences": 4,
            "parts": [{"path": "Outfit/Skirt", "before": 120, "after": 8, "needsReview": True}],
        }),
        encoding="utf-8",
    )
    (root / "Assets" / "AvatarWorkbenchAuthor" / "GarmentFits" / "DressFit" / "before.png").write_bytes(TINY_PNG)
    (root / "Assets" / "AvatarWorkbenchAuthor" / "GarmentFits" / "DressFit" / "after.png").write_bytes(TINY_PNG)
    return root


class TestDesktopServices(unittest.TestCase):
    def setUp(self) -> None:
        self._tmp = tempfile.TemporaryDirectory()
        self.tmp = Path(self._tmp.name)
        self.storage = self.tmp / "storage"
        self.desktop_data = self.tmp / "desktop_data"
        self.unity_proj = make_dummy_unity_project(self.tmp / "UnityProj")
        self.assets_dir = self.tmp / "AssetsLib"
        self.assets_dir.mkdir(parents=True)
        make_sample_obj(self.assets_dir / "coat.obj")
        make_sample_ascii_fbx(self.assets_dir / "dress.fbx")
        make_sample_binary_fbx(self.assets_dir / "sleeve_bin.fbx")
        make_sample_unitypackage(self.assets_dir / "manuka_outfit.unitypackage")
        make_sample_unitypackage(self.assets_dir / "no_companion_dress.unitypackage")
        (self.assets_dir / "cover_test.png").write_bytes(TINY_PNG)
        (self.assets_dir / "Sample.prefab").write_text(
            "%YAML 1.1\n--- !u!1 &1\nGameObject:\n  m_Name: Root\n"
            "--- !u!137 &2\nSkinnedMeshRenderer:\n  m_Mesh: {fileID: 1}\n  m_Materials:\n  - {fileID: 2}\n",
            encoding="utf-8",
        )
        self._orig_env = {
            "AW_STORAGE_ROOT": os.environ.get("AW_STORAGE_ROOT"),
            "AW_DESKTOP_DATA_ROOT": os.environ.get("AW_DESKTOP_DATA_ROOT"),
        }
        os.environ["AW_STORAGE_ROOT"] = str(self.storage)
        os.environ["AW_DESKTOP_DATA_ROOT"] = str(self.desktop_data)
        self.allowlist = paths.MediaAllowlist()
        self.editions, _ = paths.discover_editions(REPO_ROOT)

    def tearDown(self) -> None:
        for k, v in self._orig_env.items():
            if v is None:
                os.environ.pop(k, None)
            else:
                os.environ[k] = v
        self._tmp.cleanup()

    def test_frozen_guards_and_url_allowlist(self) -> None:
        with patch.object(sys, "frozen", True, create=True):
            with self.assertRaises(FileNotFoundError):
                paths.find_bundled_python({})
            with patch.object(sys, "executable", str(self.tmp / "app" / "AvatarWorkbench.exe")):
                self.assertEqual(paths.resolve_app_root(), self.tmp)

        self.assertTrue(paths.is_allowed_external_url("https://booth.pm/ja/items/123456"))
        self.assertTrue(paths.is_allowed_external_url("https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow"))
        self.assertFalse(paths.is_allowed_external_url("https://evil.example/booth.pm"))
        self.assertFalse(paths.is_allowed_external_url("file:///C:/Windows/System32/cmd.exe"))

    def test_workbench_image_bytes_feedback_lease_export(self) -> None:
        res = workbench_service.set_lease(str(self.unity_proj), "takeover")
        self.assertEqual(res["lease"]["owner"], "user")

        shot = workbench_service.import_screenshot(
            str(self.unity_proj),
            self.allowlist,
            image_bytes=TINY_PNG,
            title="袖口标注",
        )["screenshot"]
        self.assertTrue(Path(shot["path"]).is_file())

        fb = workbench_service.create_feedback(
            str(self.unity_proj),
            self.allowlist,
            message="袖口轻穿模，请调整",
            host="dsh",
            fit_mode="manual_fit",
            screenshot=shot["path"],
            rect={"x": 0.1, "y": 0.2, "w": 0.3, "h": 0.4},
            pixel_rect={"x": 10, "y": 20, "w": 30, "h": 40},
        )
        self.assertEqual(fb["entry"]["status"], "waiting_dsh")
        state = workbench_service.get_workbench_state(str(self.unity_proj), self.allowlist)
        self.assertEqual(len(state["feedback"]), 1)
        self.assertEqual(len(state["screenshots"]), 1)

        out_zip = self.tmp / "fb.zip"
        exp = workbench_service.export_feedback_zip(str(self.unity_proj), str(out_zip))
        self.assertEqual(exp["count"], 1)
        with zipfile.ZipFile(out_zip) as zf:
            self.assertTrue(any(n.startswith("feedback/") for n in zf.namelist()))
            self.assertTrue(any(n.startswith("images/") for n in zf.namelist()))

        res2 = workbench_service.set_lease(str(self.unity_proj), "return_ai")
        self.assertEqual(res2["lease"]["owner"], "none")

    def test_catalog_eager_thumb_inspect_and_meshes(self) -> None:
        scan = catalog_service.scan_directory(str(self.assets_dir), self.allowlist, recursive=True)
        self.assertGreaterEqual(scan["added_items"], 5)

        cat = catalog_service.query_catalog(str(self.unity_proj), self.allowlist, category="衣服")
        names = {it["name"] for it in cat["items"]}
        self.assertIn("manuka_outfit.unitypackage", names)
        self.assertIn("no_companion_dress.unitypackage", names)
        for it in cat["items"]:
            if it["name"] == "no_companion_dress.unitypackage":
                self.assertTrue(it["thumbnail_path"] and Path(it["thumbnail_path"]).is_file())

        img_info = catalog_service.inspect_asset(str(self.assets_dir / "cover_test.png"), self.allowlist)
        self.assertEqual(img_info["image"]["path"], str(self.assets_dir / "cover_test.png"))
        self.assertEqual((img_info["image"]["width"], img_info["image"]["height"]), (2, 2))

        up = catalog_service.inspect_asset(str(self.assets_dir / "manuka_outfit.unitypackage"), self.allowlist)["unitypackage"]
        self.assertEqual(up["asset_count"], 3)
        self.assertEqual(up["breakdown"]["Prefabs"], 1)
        self.assertEqual(len(up["preview_paths"]), 1)

        obj = mesh_preview.parse_mesh_file(self.assets_dir / "coat.obj")
        self.assertEqual((obj["format"], obj["stats"]["triangles"]), ("obj", 8))
        afbx = mesh_preview.parse_mesh_file(self.assets_dir / "dress.fbx")
        self.assertEqual((afbx["format"], afbx["stats"]["bones"], afbx["stats"]["blendshapes"]), ("fbx-ascii", 1, 1))
        bfbx = mesh_preview.parse_mesh_file(self.assets_dir / "sleeve_bin.fbx")
        self.assertEqual((bfbx["format"], bfbx["stats"]["triangles"], bfbx["stats"]["bones"]), ("fbx-binary", 1, 1))

        prefab = catalog_service.inspect_asset(str(self.assets_dir / "Sample.prefab"), self.allowlist)["prefab"]
        self.assertEqual(prefab["game_objects"], 1)

    def test_authoring_and_projects(self) -> None:
        ov = authoring_service.get_authoring_overview(str(self.unity_proj), self.allowlist)
        self.assertTrue(ov["author_root_exists"])
        self.assertEqual(len(ov["fit_reports"]), 1)
        self.assertEqual(len(ov["snapshots"]), 2)

        listing = ops_service.list_projects(self.editions, default_project=str(self.unity_proj))
        self.assertEqual(len(listing["projects"]), 1)
        self.assertEqual(listing["projects"][0]["unity_version"], "2022.3.22f1")
        ops_service.set_project_host(str(self.unity_proj), "antigravity")
        self.assertEqual(ops_service.list_projects(self.editions)["projects"][0]["active_host"], "antigravity")
        rem = ops_service.remove_project(self.editions, str(self.unity_proj))
        self.assertEqual(len(rem["projects"]), 0)


if __name__ == "__main__":
    unittest.main()
