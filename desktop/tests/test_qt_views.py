"""Offscreen Qt6 unit tests for native PySide6 widgets and all 5 studio views."""
from __future__ import annotations

import json
import os
from pathlib import Path
import sys
import tarfile
import tempfile
import time
import unittest

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

REPO_ROOT = Path(__file__).resolve().parents[2]
DESKTOP_ROOT = REPO_ROOT / "desktop"
if str(DESKTOP_ROOT) not in sys.path:
    sys.path.insert(0, str(DESKTOP_ROOT))

from PySide6.QtCore import QCoreApplication, QEventLoop, QTimer  # noqa: E402
from PySide6.QtGui import QColor, QImage  # noqa: E402
from PySide6.QtWidgets import QApplication, QFrame  # noqa: E402

from qt_app.state import AppState  # noqa: E402
from qt_app.theme import build_stylesheet  # noqa: E402
from qt_app.views import (  # noqa: E402
    AuthoringView,
    BoothView,
    LibraryView,
    ProjectsView,
    WorkbenchView,
)
from qt_app.widgets import (  # noqa: E402
    ImageCompareWidget,
    MeshViewer3DWidget,
    ScreenshotAnnotatorWidget,
)
from qt_app.widgets.update_dialog import UpdateDialog  # noqa: E402


def _pump(ms: int = 250) -> None:
    loop = QEventLoop()
    QTimer.singleShot(ms, loop.quit)
    loop.exec()


def _make_png(path: Path, width: int, height: int, color: QColor) -> None:
    img = QImage(width, height, QImage.Format.Format_ARGB32)
    img.fill(color)
    assert img.save(str(path), "PNG")


def _make_obj(path: Path) -> None:
    path.write_text(
        "v -1 0 -1\nv 1 0 -1\nv 1 0 1\nv -1 0 1\nv 0 2 0\n"
        "f 1 2 5\nf 2 3 5\nf 3 4 5\nf 4 1 5\nf 1 3 2\nf 1 4 3\n",
        encoding="utf-8",
    )


def _make_unitypackage(path: Path, png_path: Path) -> None:
    with tarfile.open(path, "w:gz") as tf:
        gid = "abcdef0123456789abcdef0123456789"
        asset_bytes = b"Assets/TestOutfit/Coat.prefab"
        import io
        ti = tarfile.TarInfo(f"{gid}/pathname")
        ti.size = len(asset_bytes)
        tf.addfile(ti, io.BytesIO(asset_bytes))
        tf.add(png_path, arcname=f"{gid}/preview.png")


class QtViewsTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.app = QApplication.instance() or QApplication([])
        cls.app.setStyleSheet(build_stylesheet())

    def setUp(self) -> None:
        self._tmp = tempfile.TemporaryDirectory()
        self.tmp = Path(self._tmp.name)
        self._old_storage = os.environ.get("AW_STORAGE_ROOT")
        self._old_desktop = os.environ.get("AW_DESKTOP_DATA_ROOT")
        os.environ["AW_STORAGE_ROOT"] = str(self.tmp / "storage")
        os.environ["AW_DESKTOP_DATA_ROOT"] = str(self.tmp / "desktop")

        # Build isolated Unity fixture
        self.proj = self.tmp / "unity_proj"
        (self.proj / "Assets" / "AvatarWorkbenchAuthor" / "GarmentFits" / "coat").mkdir(parents=True)
        (self.proj / "ProjectSettings").mkdir(parents=True)
        (self.proj / "ProjectSettings" / "ProjectVersion.txt").write_text("m_EditorVersion: 2022.3.22f1\n", encoding="utf-8")

        self.before_png = self.proj / "Assets" / "AvatarWorkbenchAuthor" / "GarmentFits" / "coat" / "before_view.png"
        self.after_png = self.proj / "Assets" / "AvatarWorkbenchAuthor" / "GarmentFits" / "coat" / "after_view.png"
        _make_png(self.before_png, 320, 240, QColor("#384a62"))
        _make_png(self.after_png, 320, 240, QColor("#5d7f6e"))
        (self.proj / "Assets" / "AvatarWorkbenchAuthor" / "GarmentFits" / "coat" / "FitReport.json").write_text(
            json.dumps({
                "status": "ok",
                "sourceBody": "Manuka",
                "targetBody": "Shinano",
                "garment": "WinterCoat",
                "parts": [{"path": "Coat/Body", "sourceMesh": "BodyMesh", "before": 12, "after": 0, "needsReview": False}],
            }),
            encoding="utf-8",
        )

        # Asset library fixture
        self.assets = self.tmp / "assets"
        self.assets.mkdir()
        self.obj_path = self.assets / "dress_preview.obj"
        _make_obj(self.obj_path)
        self.pkg_png = self.tmp / "pkg_cover.png"
        _make_png(self.pkg_png, 128, 128, QColor("#ec946f"))
        self.pkg_path = self.assets / "manuka_outfit.unitypackage"
        _make_unitypackage(self.pkg_path, self.pkg_png)

        self.state = AppState(app_root=REPO_ROOT, default_project=str(self.proj))

    def tearDown(self) -> None:
        if self._old_storage is None:
            os.environ.pop("AW_STORAGE_ROOT", None)
        else:
            os.environ["AW_STORAGE_ROOT"] = self._old_storage
        if self._old_desktop is None:
            os.environ.pop("AW_DESKTOP_DATA_ROOT", None)
        else:
            os.environ["AW_DESKTOP_DATA_ROOT"] = self._old_desktop
        self._tmp.cleanup()

    def test_studio_project_navigation_and_maintenance(self) -> None:
        from qt_app.main_window import MainWindow
        from qt_app.studio import Pattern
        w = MainWindow(self.state, icon_path=None, auto_check_updates=False)
        self.addCleanup(w.close)
        w.resize(1280, 720)
        w.show()
        _pump(100)
        self.assertIs(w.stack.currentWidget(), w._views["home"])
        landing = w.findChild(Pattern)
        self.assertFalse(landing.photo.isNull())
        self.assertEqual(landing.head.text(), self.proj.name)
        self.assertLess(w.unity_pill.height(), 40)
        w.resize(1040, 662)
        _pump(80)
        self.assertEqual(w._nav_buttons["projects"].accessibleName(), "工程管理")
        self.assertFalse(w._nav_buttons["projects"].text())
        landing.launch.click()
        self.assertEqual(w.heading.text(), "改模工作台")
        _pump(80)
        self.assertTrue(all(b.width() == 22 for b in w._views["workbench"]._color_buttons.values()))
        w.resize(1280, 720)
        _pump(80)
        self.assertEqual(w._nav_buttons["projects"].text().strip(), "工程管理")
        self.assertIs(w.stack.currentWidget(), w._views["workbench"])
        w._nav_buttons["projects"].click()
        project = w._views["projects"]
        self.assertFalse(project.advanced.isVisible())
        self.assertTrue(project._op_buttons["setup_prev"].isVisible())
        project.more_options.click()
        self.assertTrue(project._op_buttons["verify"].isVisible())
        project._ed_combo.setCurrentIndex(project._ed_combo.findData("dsh"))
        self.assertTrue(project._dsh_row.isVisible())
        self.assertFalse(project._op_buttons["rb_apply"].isVisible())
        project.more_options.click()
        self.assertFalse(project._dsh_row.isVisible())

    def test_annotator_draw_and_export_png(self) -> None:
        w = ScreenshotAnnotatorWidget()
        w.resize(640, 480)
        self.assertTrue(w.set_image(str(self.before_png)))
        w.add_normalized_shape("rect", 0.1, 0.2, 0.3, 0.4, "#f3a481")
        norm, pix = w.get_primary_rects()
        self.assertIsNotNone(norm)
        self.assertIsNotNone(pix)
        assert norm is not None and pix is not None
        self.assertAlmostEqual(norm["x"], 0.1, places=3)
        self.assertEqual(pix["w"], 96)
        png = w.export_annotated_png_bytes()
        self.assertIsNotNone(png)
        assert png is not None
        self.assertTrue(png.startswith(b"\x89PNG\r\n\x1a\n"))
        w.undo()
        self.assertEqual(w.annotation_count(), 0)
        w.redo()
        self.assertEqual(w.annotation_count(), 1)

    def test_viewer3d_renders_non_blank_image(self) -> None:
        from services import mesh_preview
        w = MeshViewer3DWidget()
        w.resize(480, 360)
        md = mesh_preview.parse_mesh_file(self.obj_path, 60000)
        w.set_mesh(md)
        for mode in ("shaded", "wireframe", "normal"):
            w.set_render_mode(mode)
            img = w.render_to_image(320, 240)
            self.assertFalse(img.isNull())
            bg = QColor("#111419").rgb()
            non_bg = sum(1 for y in range(0, 240, 4) for x in range(0, 320, 4) if img.pixel(x, y) != bg)
            self.assertGreater(non_bg, 50, f"3D viewer rendered blank in mode={mode}")

    def test_compare_slider_paints_both_modes(self) -> None:
        w = ImageCompareWidget()
        w.resize(480, 300)
        w.set_images(str(self.before_png), str(self.after_png), "before_view.png", "after_view.png")
        for mode in ("curtain", "side_by_side"):
            w.set_mode(mode)
            w.set_split_ratio(0.42)
            pm = w.grab()
            self.assertFalse(pm.isNull())

    def test_all_five_views_instantiate_and_refresh(self) -> None:
        wb = WorkbenchView(self.state)
        lib = LibraryView(self.state)
        booth = BoothView(self.state)
        auth = AuthoringView(self.state)
        projs = ProjectsView(self.state)

        for v in (wb, lib, booth, auth, projs):
            v.resize(1200, 780)
            v.on_activated()
        _pump(450)
        QCoreApplication.processEvents()

        # Verify authoring table populated FitReport row incl. crossing delta column
        self.assertEqual(auth._parts_table.columnCount(), 9)
        self.assertEqual(auth._parts_table.rowCount(), 1)
        self.assertEqual(auth._parts_table.item(0, 4).text(), "12 → 0")
        self.assertEqual(auth._kpi_vals["counts"].text(), "1 / 0")
        # Verify projects list contains our isolated Unity fixture
        self.assertTrue(any(p["project_path"] == str(self.proj) for p in self.state.projects))
        # Ensure workbench fits mode label mapping never exposes raw id
        self.assertEqual(wb._fit_combo.itemText(0), "按本次需求")
        # Ensure Booth showcase presets are populated before searching
        self.assertGreaterEqual(len(booth.findChildren(QFrame, "PresetCard")), 5)

        # Scan local fixture folder into Library and confirm eager .unitypackage thumbnail + 3D mesh load
        from services import catalog_service
        catalog_service.scan_directory(str(self.assets), self.state.allowlist, recursive=True)
        lib.refresh()
        _pump(450)
        QCoreApplication.processEvents()
        items = lib._data.get("items") or []
        self.assertEqual(len(items), 2)
        pkg_item = next(i for i in items if i["ext"] == ".unitypackage")
        self.assertTrue(pkg_item.get("thumbnail_path"), "Expected eager .unitypackage thumbnail")
        self.assertTrue(Path(pkg_item["thumbnail_path"]).is_file())
        self.assertIsNotNone(lib.viewer3d._mesh)

    def test_update_dialog_states(self) -> None:
        dlg = UpdateDialog(self.state, auto_check=False)
        dlg.apply_check_result({
            "has_update": True,
            "current_version": "2026.12.14",
            "latest_version": "2026.12.20",
            "notes_md": "- 全新工作室 UI\n- 强制 SHA-256 自动更新",
            "installer": {
                "file": "AvatarWorkbench_Setup_20261220_Win64.exe",
                "url": "file:///tmp/setup.exe",
                "sha256": "a" * 64,
                "bytes": 62000000,
                "target": "unified",
            },
        })
        self.assertIn("2026.12.20", dlg._headline.text())
        self.assertTrue(dlg._btn_primary.isEnabled())
        self.assertEqual(dlg._btn_primary.text(), "下载并校验更新")

        # Missing SHA-256 must fail closed (button disabled)
        dlg.apply_check_result({
            "has_update": True,
            "current_version": "2026.12.14",
            "latest_version": "2026.12.21",
            "notes_md": "",
            "installer": {"file": "x.exe", "url": "file:///x.exe", "sha256": "", "bytes": 100},
        })
        self.assertFalse(dlg._btn_primary.isEnabled())
        self.assertIn("禁止安装", dlg._sha_pill.text())

        # Up-to-date state
        dlg.apply_check_result({
            "has_update": False,
            "current_version": "2026.12.15",
            "latest_version": "2026.12.15",
            "notes_md": "",
            "installer": {},
        })
        self.assertIn("最新", dlg._headline.text())
        dlg.close()


if __name__ == "__main__":
    unittest.main()
