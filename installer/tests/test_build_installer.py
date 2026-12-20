#!/usr/bin/env python3
"""Unit tests for installer build orchestrator and Inno Setup assets."""
from __future__ import annotations

import importlib.util
import json
from pathlib import Path
import re
import tempfile
import unittest

INSTALLER_DIR = Path(__file__).resolve().parents[1]
REPO_ROOT = INSTALLER_DIR.parent
BUILD_SCRIPT = INSTALLER_DIR / "build_installer.py"
ZH_ISL = INSTALLER_DIR / "languages" / "ChineseSimplified.isl"
LICENSE_TXT = INSTALLER_DIR / "assets" / "LICENSE_NOTICE_ZH.txt"
PREINSTALL_TXT = INSTALLER_DIR / "assets" / "PREINSTALL_INFO_ZH.txt"
ISS_FILE = INSTALLER_DIR / "avatar_workbench.iss"

SPEC = importlib.util.spec_from_file_location("build_installer", BUILD_SCRIPT)
assert SPEC is not None and SPEC.loader is not None
build_installer = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(build_installer)


def parse_isl_keys(path: Path) -> dict[str, set[str]]:
    sections: dict[str, set[str]] = {}
    current: str | None = None
    for raw_line in path.read_text(encoding="utf-8-sig").splitlines():
        line = raw_line.strip()
        if not line or line.startswith(";"):
            continue
        if line.startswith("[") and line.endswith("]"):
            current = line[1:-1]
            sections.setdefault(current, set())
            continue
        if current and "=" in line:
            key = line.split("=", 1)[0].strip()
            sections[current].add(key)
    return sections


def parse_isl_values(path: Path) -> dict[tuple[str, str], str]:
    values: dict[tuple[str, str], str] = {}
    current: str | None = None
    for raw_line in path.read_text(encoding="utf-8-sig").splitlines():
        line = raw_line.strip()
        if not line or line.startswith(";"):
            continue
        if line.startswith("[") and line.endswith("]"):
            current = line[1:-1]
            continue
        if current and "=" in line:
            key, val = line.split("=", 1)
            values[(current, key.strip())] = val
    return values


class TestBuildInstaller(unittest.TestCase):
    def test_extract_versions_from_repo(self) -> None:
        codex_ver = build_installer.extract_distribution_version(REPO_ROOT / "editions" / "codex" / "pack.py")
        dsh_ver = build_installer.extract_distribution_version(REPO_ROOT / "editions" / "dsh" / "pack.py")
        ag_ver = build_installer.extract_antigravity_version(
            REPO_ROOT / "editions" / "codex" / "antigravity" / "plugin.json"
        )
        self.assertRegex(codex_ver, r"^\d+\.\d+\.\d+$")
        self.assertRegex(dsh_ver, r"^\d+\.\d+\.\d+$")
        self.assertRegex(ag_ver, r"^\d+\.\d+\.\d+(?:-[A-Za-z0-9.]+)?$")
        self.assertEqual(codex_ver, "0.1.9")
        self.assertEqual(dsh_ver, "0.3.8")
        self.assertEqual(ag_ver, "0.1.0-preview.5")

    def test_resolve_release_date_from_metadata(self) -> None:
        self.assertEqual(build_installer.resolve_release_date(REPO_ROOT), "20261215")
        self.assertEqual(build_installer.resolve_release_date(REPO_ROOT, "20270102"), "20270102")
        with self.assertRaises(ValueError):
            build_installer.resolve_release_date(REPO_ROOT, "2026-12-15")

    def test_same_day_desktop_revision(self) -> None:
        rev = build_installer.resolve_release_date(REPO_ROOT, "20261220.1")
        spec = build_installer.resolve_target_spec("unified", rev, {})
        self.assertEqual(spec[1:4], ("2026.12.20.1", "2026.12.20.1", "AvatarWorkbench_Setup_20261220.1_Win64"))
        for invalid in ("20261220.0", "20261220.01", "20261220.65536"):
            with self.assertRaises(ValueError):
                build_installer.resolve_release_date(REPO_ROOT, invalid)

    def test_to_pe_version(self) -> None:
        self.assertEqual(build_installer.to_pe_version("20261215"), "2026.12.15.0")
        self.assertEqual(build_installer.to_pe_version("0.1.9"), "0.1.9.0")
        self.assertEqual(build_installer.to_pe_version("0.3.8"), "0.3.8.0")
        self.assertEqual(build_installer.to_pe_version("0.1.0-preview.5"), "0.1.0.5")
        self.assertEqual(build_installer.to_pe_version("1.2.3-rc"), "1.2.3.0")
        with self.assertRaises(ValueError):
            build_installer.to_pe_version("not-a-version")
        with self.assertRaises(ValueError):
            build_installer.to_pe_version("70000.0.0")

    def test_format_sha256_line(self) -> None:
        digest = "A" * 64
        self.assertEqual(
            build_installer.format_sha256_line(digest, "Setup.exe"),
            f"{'a' * 64}  Setup.exe\n",
        )
        with self.assertRaises(ValueError):
            build_installer.format_sha256_line("short", "Setup.exe")

    def test_build_iscc_command(self) -> None:
        cmd = build_installer.build_iscc_command(
            Path(r"C:\Inno\ISCC.exe"),
            Path(r"D:\repo\installer\avatar_workbench.iss"),
            {"TargetMode": "unified", "AppVersion": "2026.12.15"},
        )
        self.assertEqual(
            cmd,
            [
                r"C:\Inno\ISCC.exe",
                "/DTargetMode=unified",
                "/DAppVersion=2026.12.15",
                r"D:\repo\installer\avatar_workbench.iss",
            ],
        )

    def test_resolve_target_spec(self) -> None:
        versions = {"codex": "0.1.9", "dsh": "0.3.8", "antigravity": "0.1.0-preview.5"}
        unified = build_installer.resolve_target_spec("unified", "20261215", versions)
        self.assertEqual(unified[2], "2026.12.15.0")
        self.assertEqual(unified[3], "AvatarWorkbench_Setup_20261215_Win64")
        codex = build_installer.resolve_target_spec("codex", "20261215", versions)
        self.assertEqual(codex[2], "0.1.9.0")
        self.assertEqual(codex[3], "AvatarWorkbench_Codex_Setup_v0.1.9_Win64_20261215")
        ag = build_installer.resolve_target_spec("antigravity", "20261215", versions)
        self.assertEqual(ag[2], "0.1.0.5")
        self.assertEqual(ag[3], "AvatarWorkbench_Antigravity_Setup_v0.1.0-preview.5_Win64_20261215")

    def test_generate_unified_files_inc_deduplicates_by_sha256(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            staged: dict[str, Path] = {}
            for ed, unique_body in [("codex", b"codex"), ("dsh", b"dsh"), ("antigravity", b"ag")]:
                ed_dir = root / ed
                (ed_dir / "runtime").mkdir(parents=True)
                shared = ed_dir / "runtime" / "shared.bin"
                shared.write_bytes(b"IDENTICAL_RUNTIME")
                own = ed_dir / "own.txt"
                own.write_bytes(unique_body)
                manifest = {
                    "files": {
                        "runtime/shared.bin": build_installer.compute_file_sha256(shared),
                        "own.txt": build_installer.compute_file_sha256(own),
                    }
                }
                (ed_dir / "MANIFEST.json").write_text(json.dumps(manifest), encoding="utf-8")
                staged[ed] = ed_dir

            inc_path = root / "files_unified.iss"
            stats = build_installer.generate_unified_files_inc(staged, inc_path)
            self.assertEqual(stats, {"total_entries": 9, "unique_sources": 7, "deduplicated_entries": 2})
            raw = inc_path.read_bytes()
            self.assertTrue(raw.startswith(b"\xef\xbb\xbf"))
            text = raw.decode("utf-8-sig")
            canonical_shared = str(staged["codex"] / "runtime" / "shared.bin")
            self.assertEqual(text.count(f'Source: "{canonical_shared}"'), 3)
            self.assertNotIn(str(staged["dsh"] / "runtime" / "shared.bin"), text)
            self.assertNotIn(str(staged["antigravity"] / "runtime" / "shared.bin"), text)
            self.assertIn('DestDir: "{app}\\DSH\\runtime"', text)
            self.assertIn('Components: antigravity', text)

    def test_utf8_bom_on_chinese_installer_assets(self) -> None:
        for path in (ZH_ISL, LICENSE_TXT, PREINSTALL_TXT, ISS_FILE):
            raw = path.read_bytes()
            self.assertTrue(raw.startswith(b"\xef\xbb\xbf"), f"Missing UTF-8 BOM: {path}")
        license_text = LICENSE_TXT.read_text(encoding="utf-8-sig")
        self.assertIn("CC BY-NC 4.0", license_text)
        self.assertIn("MIT License", license_text)
        self.assertIn("UnityMCP-VRC", license_text)

    def test_brand_assets_and_qt_spec_exist(self) -> None:
        assets_dir = INSTALLER_DIR / "assets"
        for name in ("avatar_workbench.ico", "wizard_banner.bmp", "wizard_small.bmp"):
            p = assets_dir / name
            self.assertTrue(p.is_file(), f"Missing brand asset: {p}")
            self.assertGreater(p.stat().st_size, 1000)
        self.assertTrue((REPO_ROOT / "desktop" / "avatar_workbench.spec").is_file())
        license_text = LICENSE_TXT.read_text(encoding="utf-8-sig")
        self.assertIn("LGPL v3", license_text)
        self.assertIn("PySide6", license_text)
        if (REPO_ROOT / ".venv-desktop" / "Scripts" / "python.exe").is_file():
            self.assertTrue(build_installer.find_desktop_python(REPO_ROOT).is_file())

    def test_write_update_manifest_and_build_meta(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            out_dir = Path(tmp)
            meta_path = build_installer.write_build_meta_file(out_dir / "build_meta.json", "20261215")
            meta = json.loads(meta_path.read_text(encoding="utf-8"))
            self.assertEqual(meta["app_version"], "2026.12.15")
            self.assertEqual(meta["pe_version"], "2026.12.15.0")

            fake_rec = {
                "target": "unified",
                "file": "AvatarWorkbench_Setup_20261215_Win64.exe",
                "sha256": "a" * 64,
                "bytes": 123456,
                "app_version": "2026.12.15",
                "built_at": "2026-12-20T00:00:00+08:00",
            }
            mpath = build_installer.write_update_manifest(out_dir, fake_rec, "20261215")
            m = json.loads(mpath.read_text(encoding="utf-8"))
            self.assertEqual(m["format"], "avatar-workbench-update-manifest-v1")
            self.assertEqual(m["version"], "2026.12.15")
            self.assertEqual(m["installer"]["sha256"], "a" * 64)
            self.assertEqual(m["installer"]["bytes"], 123456)

    def test_isl_key_and_placeholder_parity_with_default_isl(self) -> None:
        try:
            iscc = build_installer.find_iscc()
        except FileNotFoundError:
            self.skipTest("Inno Setup 6 not installed")
        default_isl = iscc.parent / "Default.isl"
        self.assertTrue(default_isl.is_file())

        default_keys = parse_isl_keys(default_isl)
        zh_keys = parse_isl_keys(ZH_ISL)
        self.assertEqual(
            zh_keys["Messages"],
            default_keys["Messages"],
            f"Messages diff: missing={default_keys['Messages'] - zh_keys['Messages']}, "
            f"extra={zh_keys['Messages'] - default_keys['Messages']}",
        )
        self.assertEqual(
            zh_keys["CustomMessages"],
            default_keys["CustomMessages"],
            f"CustomMessages diff: missing={default_keys['CustomMessages'] - zh_keys['CustomMessages']}, "
            f"extra={zh_keys['CustomMessages'] - default_keys['CustomMessages']}",
        )

        default_vals = parse_isl_values(default_isl)
        zh_vals = parse_isl_values(ZH_ISL)
        self.assertEqual(zh_vals[("LangOptions", "LanguageID")], "$0804")
        self.assertEqual(zh_vals[("LangOptions", "LanguageCodePage")], "936")

        token_re = re.compile(r"(?:%[1-9]|\[name/ver\]|\[name\]|\[gb\]|\[mb\])")
        for key in sorted(default_keys["Messages"] | default_keys["CustomMessages"]):
            section = "Messages" if key in default_keys["Messages"] else "CustomMessages"
            d_tokens = sorted(token_re.findall(default_vals[(section, key)]))
            z_tokens = sorted(token_re.findall(zh_vals[(section, key)]))
            self.assertEqual(z_tokens, d_tokens, f"Placeholder mismatch in [{section}] {key}")


if __name__ == "__main__":
    unittest.main()
