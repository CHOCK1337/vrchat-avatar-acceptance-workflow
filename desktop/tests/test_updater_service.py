#!/usr/bin/env python3
"""Unit tests for fail-closed SHA-256 updater_service (stdlib only)."""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import sys
import tempfile
import threading
import unittest

DESKTOP_DIR = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(DESKTOP_DIR))

from services import updater_service


class TestUpdaterService(unittest.TestCase):
    def setUp(self) -> None:
        self._tmp = tempfile.TemporaryDirectory()
        self.tmp = Path(self._tmp.name)
        self._orig = os.environ.get("AW_DESKTOP_DATA_ROOT")
        os.environ["AW_DESKTOP_DATA_ROOT"] = str(self.tmp / "desktop_data")

    def tearDown(self) -> None:
        if self._orig is None:
            os.environ.pop("AW_DESKTOP_DATA_ROOT", None)
        else:
            os.environ["AW_DESKTOP_DATA_ROOT"] = self._orig
        self._tmp.cleanup()

    def test_version_comparison(self) -> None:
        self.assertTrue(updater_service.is_newer("desktop-v2026.12.20.1", "2026.12.20"))
        self.assertFalse(updater_service.is_newer("desktop-v2026.12.20", "2026.12.20.1"))
        self.assertTrue(updater_service.is_newer("2026.12.20", "2026.12.15"))
        self.assertFalse(updater_service.is_newer("2026.12.15", "2026.12.15"))
        self.assertFalse(updater_service.is_newer("2026.12.14", "2026.12.15"))
        self.assertTrue(updater_service.is_newer("20261220", "2026.12.15"))
        self.assertTrue(updater_service.is_newer("0.1.0", "0.1.0-preview.5"))
        self.assertTrue(updater_service.is_newer("v0.2.0", "0.1.9"))

    def test_url_allowlist(self) -> None:
        updater_service.validate_update_url(updater_service.DEFAULT_UPDATE_FEED_URL)
        updater_service.validate_update_url("https://objects.githubusercontent.com/some-asset.exe")
        with self.assertRaises(updater_service.UpdateError):
            updater_service.validate_update_url("https://evil.example/update.exe")
        with self.assertRaises(updater_service.UpdateError):
            updater_service.validate_update_url("http://127.0.0.1:8000/manifest.json", allow_custom_feed=False)
        updater_service.validate_update_url("file:///D:/tmp/manifest.json", allow_custom_feed=True)
        updater_service.validate_update_url("http://127.0.0.1:8000/manifest.json", allow_custom_feed=True)

    def test_manifest_check_download_verify_and_handover(self) -> None:
        payload = b"MZ_FAKE_INSTALLER_PAYLOAD_FOR_UPDATE_TEST"
        digest = hashlib.sha256(payload).hexdigest()
        exe_src = self.tmp / "AvatarWorkbench_Setup_20261220_Win64.exe"
        exe_src.write_bytes(payload)
        manifest_path = self.tmp / "update-manifest.json"
        manifest_path.write_text(
            json.dumps({
                "format": updater_service.MANIFEST_FORMAT,
                "version": "2026.12.20",
                "release_date": "20261220",
                "channel": "stable",
                "published_at": "2026-12-20T00:00:00+08:00",
                "notes_md": "新增功能说明",
                "installer": {
                    "file": exe_src.name,
                    "url": exe_src.as_uri(),
                    "sha256": digest,
                    "bytes": len(payload),
                    "target": "unified",
                },
            }),
            encoding="utf-8",
        )

        info = updater_service.check_for_updates(
            "2026.12.15",
            feed_url=manifest_path.as_uri(),
            allow_custom_feed=True,
        )
        self.assertTrue(info["has_update"])
        self.assertEqual(info["latest_version"], "2026.12.20")
        self.assertEqual(info["installer"]["sha256"], digest)

        progress_calls: list[tuple[int, int, float]] = []
        dl = updater_service.download_update(
            info,
            allow_custom_feed=True,
            progress_cb=lambda d, t, s: progress_calls.append((d, t, s)),
        )
        self.assertTrue(Path(dl["path"]).is_file())
        self.assertEqual(dl["sha256"], digest)
        self.assertTrue(progress_calls)

        # Cached reuse
        dl2 = updater_service.download_update(info, allow_custom_feed=True)
        self.assertTrue(dl2["cached"])

        # Dry-run handover
        ho = updater_service.launch_installer_handover(
            dl["path"],
            digest,
            self.tmp / "installed_app",
            relaunch=True,
            dry_run=True,
        )
        self.assertFalse(ho["launched"])
        self.assertIn("/CLOSEAPPLICATIONS", ho["args"])
        self.assertIn("/LAUNCHAFTERUPDATE=1", ho["args"])

    def test_fail_closed_missing_and_mismatched_sha256(self) -> None:
        exe_src = self.tmp / "AvatarWorkbench_Setup_20261221_Win64.exe"
        exe_src.write_bytes(b"TAMPERED_BYTES")
        bad_manifest = self.tmp / "bad.json"
        bad_manifest.write_text(
            json.dumps({
                "format": updater_service.MANIFEST_FORMAT,
                "version": "2026.12.21",
                "installer": {"file": exe_src.name, "url": exe_src.as_uri(), "sha256": "0" * 64, "bytes": 14},
            }),
            encoding="utf-8",
        )
        info = updater_service.check_for_updates("2026.12.15", feed_url=bad_manifest.as_uri(), allow_custom_feed=True)
        with self.assertRaises(updater_service.UpdateVerificationError) as ctx:
            updater_service.download_update(info, allow_custom_feed=True)
        self.assertEqual(ctx.exception.code, "SHA256_MISMATCH")
        part = self.tmp / "desktop_data" / "updates" / (exe_src.name + ".part")
        self.assertFalse(part.exists())

        missing_manifest = self.tmp / "missing.json"
        missing_manifest.write_text(
            json.dumps({
                "format": updater_service.MANIFEST_FORMAT,
                "version": "2026.12.21",
                "installer": {"file": exe_src.name, "url": exe_src.as_uri()},
            }),
            encoding="utf-8",
        )
        with self.assertRaises(updater_service.UpdateVerificationError) as ctx2:
            updater_service.check_for_updates("2026.12.15", feed_url=missing_manifest.as_uri(), allow_custom_feed=True)
        self.assertEqual(ctx2.exception.code, "MISSING_SHA256")

    def test_download_cancel_and_settings(self) -> None:
        exe_src = self.tmp / "AvatarWorkbench_Setup_20261222_Win64.exe"
        exe_src.write_bytes(b"A" * 200000)
        digest = hashlib.sha256(exe_src.read_bytes()).hexdigest()
        ev = threading.Event()
        ev.set()
        info = {
            "latest_version": "2026.12.22",
            "installer": {"file": exe_src.name, "url": exe_src.as_uri(), "sha256": digest, "bytes": 200000},
        }
        with self.assertRaises(updater_service.UpdateCancelledError):
            updater_service.download_update(info, allow_custom_feed=True, cancel_event=ev)

        saved = updater_service.save_updater_settings({"auto_check_on_startup": False, "skipped_version": "2026.12.22"})
        self.assertFalse(saved["auto_check_on_startup"])
        self.assertEqual(updater_service.load_updater_settings()["skipped_version"], "2026.12.22")


if __name__ == "__main__":
    unittest.main()
