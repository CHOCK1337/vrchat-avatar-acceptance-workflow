#!/usr/bin/env python3
"""Build Windows x64 Inno Setup installers for Avatar Workbench editions."""
from __future__ import annotations

import argparse
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import zipfile

REPO_ROOT = Path(__file__).resolve().parents[1]
INSTALLER_DIR = Path(__file__).resolve().parent
ISS_PATH = INSTALLER_DIR / "avatar_workbench.iss"
DEFAULT_OUTPUT_DIR = REPO_ROOT / "dist" / "installer"
BUILD_INFO_NAME = "INSTALLER_BUILD_INFO.json"

APP_IDS: dict[str, str] = {
    "unified": "7E8B3D2A-4F61-4C92-9A1E-2B5F8D3C1A01",
    "codex": "7E8B3D2A-4F61-4C92-9A1E-2B5F8D3C1A11",
    "dsh": "7E8B3D2A-4F61-4C92-9A1E-2B5F8D3C1A12",
    "antigravity": "7E8B3D2A-4F61-4C92-9A1E-2B5F8D3C1A13",
}

EDITION_LABELS: dict[str, str] = {
    "codex": "Codex",
    "dsh": "DSH",
    "antigravity": "Antigravity",
}

EDITION_HAS_ROLLBACK: dict[str, bool] = {
    "codex": True,
    "dsh": False,
    "antigravity": True,
}


def extract_distribution_version(pack_py: Path) -> str:
    text = pack_py.read_text(encoding="utf-8")
    match = re.search(r"""['"]distribution_version['"]\s*:\s*['"]([^'"]+)['"]""", text)
    if not match:
        raise ValueError(f"Could not find distribution_version in {pack_py}")
    return match.group(1).strip()


def extract_antigravity_version(plugin_json: Path) -> str:
    data = json.loads(plugin_json.read_text(encoding="utf-8"))
    version = str(data.get("version", "")).strip()
    if not version:
        raise ValueError(f"Could not find version in {plugin_json}")
    return version


def resolve_release_date(repo_root: Path, explicit: str | None = None) -> str:
    if explicit is not None:
        if not re.fullmatch(r"\d{8}(?:\.[1-9]\d{0,4})?", explicit):
            raise ValueError(f"--release-date must be YYYYMMDD[.N], got {explicit!r}")
        to_pe_version(explicit)
        return explicit

    pub_files = [
        repo_root / "editions" / "codex" / "release" / "PUBLICATION.json",
        repo_root / "editions" / "dsh" / "release" / "PUBLICATION.json",
        repo_root / "editions" / "codex" / "release" / "antigravity" / "PUBLICATION.json",
    ]
    candidates: list[str] = []
    for pub_file in pub_files:
        if not pub_file.is_file():
            continue
        data = json.loads(pub_file.read_text(encoding="utf-8"))
        fresh_date = str((data.get("fresh_verification") or {}).get("date", "")).strip()
        if re.fullmatch(r"\d{4}-\d{2}-\d{2}", fresh_date):
            candidates.append(fresh_date.replace("-", ""))
            continue
        pkg_file = str((data.get("full_package") or {}).get("file", "")).strip()
        match = re.search(r"_(\d{8})\.zip$", pkg_file)
        if match:
            candidates.append(match.group(1))

    if candidates:
        return max(candidates)
    return datetime.now().strftime("%Y%m%d")


def format_dotted_date(release_date: str) -> str:
    if not re.fullmatch(r"\d{8}(?:\.[1-9]\d{0,4})?", release_date):
        raise ValueError(f"Invalid release date: {release_date!r}")
    return f"{release_date[:4]}.{release_date[4:6]}.{release_date[6:]}"


def to_pe_version(version_str: str) -> str:
    raw = version_str.strip()
    if re.fullmatch(r"\d{8}(?:\.[1-9]\d{0,4})?", raw):
        parts = [int(p) for p in format_dotted_date(raw).split(".")]
        if len(parts) == 3:
            parts.append(0)
    else:
        match = re.fullmatch(r"(\d+)\.(\d+)\.(\d+)(?:-[A-Za-z0-9]+(?:\.(\d+))?)?", raw)
        if not match:
            raise ValueError(f"Cannot normalize version for PE VersionInfoVersion: {version_str!r}")
        parts = [
            int(match.group(1)),
            int(match.group(2)),
            int(match.group(3)),
            int(match.group(4)) if match.group(4) is not None else 0,
        ]

    for part in parts:
        if not (0 <= part <= 65535):
            raise ValueError(f"PE version component out of range (0..65535): {parts}")
    return ".".join(str(p) for p in parts)


def format_sha256_line(digest: str, filename: str) -> str:
    cleaned = digest.strip().lower()
    if not re.fullmatch(r"[0-9a-f]{64}", cleaned):
        raise ValueError(f"Invalid SHA-256 digest: {digest!r}")
    return f"{cleaned}  {filename}\n"


def compute_file_sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def find_iscc(explicit: str | None = None) -> Path:
    if explicit:
        p = Path(explicit)
        if not p.is_file():
            raise FileNotFoundError(f"Specified ISCC.exe not found: {p}")
        return p.resolve()

    candidates: list[Path] = []
    for name in ("ISCC.exe", "ISCC", "iscc"):
        found = shutil.which(name)
        if found:
            candidates.append(Path(found))
    local_app_data = os.environ.get("LOCALAPPDATA", "")
    if local_app_data:
        candidates.append(Path(local_app_data) / "Programs" / "Inno Setup 6" / "ISCC.exe")
    candidates.extend([
        Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Inno Setup 6" / "ISCC.exe",
        Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "Inno Setup 6" / "ISCC.exe",
    ])
    for candidate in candidates:
        if candidate.is_file():
            return candidate.resolve()
    raise FileNotFoundError(
        "Inno Setup 6 ISCC.exe not found. Install Inno Setup 6 or pass --iscc <path>."
    )


def build_iscc_command(iscc_path: Path, iss_path: Path, defines: dict[str, str]) -> list[str]:
    cmd = [str(iscc_path)]
    for key, value in defines.items():
        cmd.append(f"/D{key}={value}")
    cmd.append(str(iss_path))
    return cmd


def safe_extract_zip(zip_path: Path, dest_dir: Path) -> None:
    if not zip_path.is_file():
        raise FileNotFoundError(f"ZIP archive not found: {zip_path}")
    dest_dir.mkdir(parents=True, exist_ok=True)
    dest_resolved = dest_dir.resolve()
    with zipfile.ZipFile(zip_path) as zf:
        bad = zf.testzip()
        if bad is not None:
            raise ValueError(f"ZIP CRC check failed at entry: {bad}")
        for info in zf.infolist():
            member_path = Path(info.filename)
            if member_path.is_absolute() or ".." in member_path.parts:
                raise ValueError(f"Unsafe ZIP path: {info.filename}")
            target = (dest_resolved / member_path).resolve()
            if not target.is_relative_to(dest_resolved):
                raise ValueError(f"ZIP entry escapes destination: {info.filename}")
            if info.is_dir():
                target.mkdir(parents=True, exist_ok=True)
            else:
                target.parent.mkdir(parents=True, exist_ok=True)
                with zf.open(info, "r") as src, target.open("wb") as dst:
                    shutil.copyfileobj(src, dst)

    if not (dest_dir / "MANIFEST.json").is_file():
        children = list(dest_dir.iterdir())
        if len(children) == 1 and children[0].is_dir() and (children[0] / "MANIFEST.json").is_file():
            wrapper = children[0]
            for item in list(wrapper.iterdir()):
                shutil.move(str(item), str(dest_dir / item.name))
            wrapper.rmdir()


def stage_from_pack(repo_root: Path, edition: str, staging_root: Path) -> Path:
    if edition == "dsh":
        pack_py = repo_root / "editions" / "dsh" / "pack.py"
        extra_args: list[str] = ["--full"]
    elif edition == "codex":
        pack_py = repo_root / "editions" / "codex" / "pack.py"
        extra_args = ["--full"]
    elif edition == "antigravity":
        pack_py = repo_root / "editions" / "codex" / "pack.py"
        extra_args = ["--full", "--antigravity"]
    else:
        raise ValueError(f"Unknown edition: {edition}")

    deliverables_dir = repo_root / "editions" / "deliverables"
    deliverables_existed = deliverables_dir.exists()
    stage_name = f"_stage_{edition}_{os.getpid()}"
    staged_dest = staging_root / edition
    if staged_dest.exists():
        shutil.rmtree(staged_dest)

    env = dict(os.environ)
    env["PYTHONDONTWRITEBYTECODE"] = "1"
    env["PYTHONIOENCODING"] = "utf-8"
    cmd = [sys.executable, "-B", str(pack_py), *extra_args, "--version", stage_name]
    print(f"[stage] Running {' '.join(cmd)}", flush=True)

    try:
        proc = subprocess.run(cmd, cwd=str(pack_py.parent), env=env, capture_output=True, text=True, encoding="utf-8")
        if proc.returncode != 0:
            raise RuntimeError(
                f"pack.py failed for {edition} (exit {proc.returncode}):\n{proc.stdout}\n{proc.stderr}"
            )
        exported_dir = deliverables_dir / stage_name
        if not exported_dir.is_dir():
            raise FileNotFoundError(f"Expected pack output directory missing: {exported_dir}")
        staged_dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.move(str(exported_dir), str(staged_dest))
    finally:
        for leftover in (
            deliverables_dir / stage_name,
            deliverables_dir / f"{stage_name}.zip",
            deliverables_dir / f"{stage_name}.zip.sha256",
        ):
            if leftover.is_dir():
                shutil.rmtree(leftover, ignore_errors=True)
            elif leftover.is_file():
                leftover.unlink(missing_ok=True)
        if not deliverables_existed and deliverables_dir.is_dir():
            try:
                next(deliverables_dir.iterdir())
            except StopIteration:
                deliverables_dir.rmdir()

    return staged_dest


def verify_staged_package(stage_dir: Path) -> dict:
    python_exe = stage_dir / "runtime" / "python" / "python.exe"
    verify_py = stage_dir / "tools" / "verify_package.py"
    if not python_exe.is_file():
        raise FileNotFoundError(f"Bundled Python missing in staged package: {python_exe}")
    if not verify_py.is_file():
        raise FileNotFoundError(f"verify_package.py missing in staged package: {verify_py}")

    cmd = [str(python_exe), "-B", str(verify_py), "--root", str(stage_dir), "--strict"]
    proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8")
    if proc.returncode != 0:
        raise RuntimeError(
            f"Strict package verification failed for {stage_dir} (exit {proc.returncode}):\n{proc.stdout}\n{proc.stderr}"
        )
    report = json.loads(proc.stdout)
    if report.get("status") != "PASS" or report.get("failures"):
        raise RuntimeError(f"Strict package verification returned non-PASS: {report}")
    print(
        f"[verify] {stage_dir.name}: PASS ({report.get('files')} files, v{report.get('distribution_version')})",
        flush=True,
    )
    return report


def run_iscc(cmd: list[str]) -> tuple[str, list[str]]:
    print(f"[iscc] {' '.join(cmd)}", flush=True)
    proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    combined = f"{proc.stdout}\n{proc.stderr}"
    if proc.returncode != 0:
        raise RuntimeError(f"ISCC.exe failed (exit {proc.returncode}):\n{combined}")
    warnings = [
        line.strip()
        for line in combined.splitlines()
        if re.match(r"^(?:Warning|ISPP Warning)\b", line.strip(), re.IGNORECASE)
    ]
    return combined, warnings


def run_sign_command(sign_cmd_template: str, exe_path: Path) -> None:
    if "{exe}" in sign_cmd_template:
        rendered = sign_cmd_template.format(exe=f'"{exe_path}"')
        args = shlex.split(rendered, posix=False)
    else:
        args = [*shlex.split(sign_cmd_template, posix=False), str(exe_path)]
    args = [a[1:-1] if len(a) >= 2 and a[0] == '"' and a[-1] == '"' else a for a in args]
    print(f"[sign] {' '.join(args)}", flush=True)
    proc = subprocess.run(args, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if proc.returncode != 0:
        raise RuntimeError(f"Signing command failed (exit {proc.returncode}):\n{proc.stdout}\n{proc.stderr}")


def detect_git_commit(repo_root: Path) -> str | None:
    proc = subprocess.run(
        ["git", "-C", str(repo_root), "rev-parse", "--short", "HEAD"],
        capture_output=True,
        text=True,
        encoding="utf-8",
    )
    return proc.stdout.strip() if proc.returncode == 0 else None


def escape_iss_dest_constant(text: str) -> str:
    return text.replace("{", "{{")


def generate_unified_files_inc(
    staged_dirs: dict[str, Path],
    out_path: Path,
) -> dict[str, int]:
    """Emit Inno Setup [Files] entries deduplicating identical files by SHA-256.

    Inno Setup's MergeDuplicateFiles=yes matches entries referencing the same Source
    path rather than different paths with identical bytes; mapping identical hashes
    to one canonical staged source lets all three editions share one compressed copy.
    """
    seen_by_sha256: dict[str, Path] = {}
    lines: list[str] = ["; Auto-generated deduplicated [Files] entries for unified installer"]
    total_entries = 0
    unique_sources = 0

    for edition in ("codex", "dsh", "antigravity"):
        label = EDITION_LABELS[edition]
        root = staged_dirs[edition]
        manifest_hashes: dict[str, str] = {}
        manifest_path = root / "MANIFEST.json"
        if manifest_path.is_file():
            manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
            files_map = manifest.get("files")
            if isinstance(files_map, dict):
                manifest_hashes = {str(k): str(v).lower() for k, v in files_map.items()}

        files = sorted(
            (p for p in root.rglob("*") if p.is_file()),
            key=lambda p: p.relative_to(root).as_posix(),
        )
        for file_path in files:
            rel_posix = file_path.relative_to(root).as_posix()
            digest = manifest_hashes.get(rel_posix)
            if not digest:
                digest = compute_file_sha256(file_path)
            canonical = seen_by_sha256.get(digest)
            if canonical is None:
                canonical = file_path
                seen_by_sha256[digest] = canonical
                unique_sources += 1

            rel_parts = file_path.relative_to(root).parts
            if len(rel_parts) > 1:
                subdir = "\\".join(rel_parts[:-1])
                dest_dir = f"{{app}}\\{label}\\{escape_iss_dest_constant(subdir)}"
            else:
                dest_dir = f"{{app}}\\{label}"
            dest_name = escape_iss_dest_constant(rel_parts[-1])
            lines.append(
                f'Source: "{canonical}"; DestDir: "{dest_dir}"; '
                f'DestName: "{dest_name}"; Components: {edition}; Flags: ignoreversion'
            )
            total_entries += 1

    out_path.write_text("\n".join(lines) + "\n", encoding="utf-8-sig", newline="\r\n")
    return {
        "total_entries": total_entries,
        "unique_sources": unique_sources,
        "deduplicated_entries": total_entries - unique_sources,
    }


def resolve_target_spec(
    target: str,
    release_date: str,
    versions: dict[str, str],
) -> tuple[str, str, str, str, str, str]:
    """Return (app_name, app_version, pe_version, output_base, dir_suffix, group_name)."""
    if target == "unified":
        return (
            "Avatar Workbench",
            format_dotted_date(release_date),
            to_pe_version(release_date),
            f"AvatarWorkbench_Setup_{release_date}_Win64",
            "AvatarWorkbench",
            "Avatar Workbench",
        )
    label = EDITION_LABELS[target]
    ver = versions[target]
    return (
        f"Avatar Workbench - {label}",
        ver,
        to_pe_version(ver),
        f"AvatarWorkbench_{label}_Setup_v{ver}_Win64_{release_date}",
        f"AvatarWorkbench-{label}",
        f"Avatar Workbench ({label})",
    )


def find_desktop_python(repo_root: Path) -> Path:
    venv_py = repo_root / ".venv-desktop" / "Scripts" / "python.exe"
    if venv_py.is_file():
        return venv_py.resolve()
    raise FileNotFoundError(
        f"PySide6 build venv not found: {venv_py}. Create it with:\n"
        "  py -3 -m venv .venv-desktop\n"
        "  .venv-desktop\\Scripts\\python.exe -m pip install PySide6-Essentials==6.12.1 PyInstaller"
    )


def ensure_brand_assets(repo_root: Path) -> None:
    assets_dir = repo_root / "installer" / "assets"
    required = [
        assets_dir / "avatar_workbench.ico",
        assets_dir / "wizard_banner.bmp",
        assets_dir / "wizard_small.bmp",
    ]
    if all(p.is_file() for p in required):
        return
    gen_script = repo_root / "installer" / "generate_brand_assets.py"
    print(f"[brand] Generating brand assets via {gen_script}", flush=True)
    proc = subprocess.run([sys.executable, "-B", str(gen_script)], capture_output=True, text=True, encoding="utf-8")
    if proc.returncode != 0:
        raise RuntimeError(f"generate_brand_assets.py failed:\n{proc.stdout}\n{proc.stderr}")


def write_pyinstaller_version_file(out_path: Path, release_date: str) -> Path:
    pe_ver = to_pe_version(release_date)
    dotted = format_dotted_date(release_date)
    major, minor, patch, build = [int(x) for x in pe_ver.split(".")]
    content = f"""# UTF-8
VSVersionInfo(
  ffi=FixedFileInfo(
    filevers=({major}, {minor}, {patch}, {build}),
    prodvers=({major}, {minor}, {patch}, {build}),
    mask=0x3f,
    flags=0x0,
    OS=0x40004,
    fileType=0x1,
    subtype=0x0,
    date=(0, 0)
  ),
  kids=[
    StringFileInfo([
      StringTable(
        '080404B0',
        [
          StringStruct('CompanyName', 'CHOCK1337 / assemble-vrchat-avatar contributors'),
          StringStruct('FileDescription', 'Avatar Workbench Native Qt6 Desktop App'),
          StringStruct('FileVersion', '{pe_ver}'),
          StringStruct('InternalName', 'AvatarWorkbench'),
          StringStruct('LegalCopyright', 'MIT (own code); Qt 6 / PySide6 LGPL v3; UnityMCP-VRC CC BY-NC 4.0'),
          StringStruct('OriginalFilename', 'AvatarWorkbench.exe'),
          StringStruct('ProductName', 'Avatar Workbench'),
          StringStruct('ProductVersion', '{dotted}')
        ]
      )
    ]),
    VarFileInfo([VarStruct('Translation', [2052, 1200])])
  ]
)
"""
    out_path.write_text(content, encoding="utf-8")
    return out_path


def write_build_meta_file(out_path: Path, release_date: str) -> Path:
    meta = {
        "format": "avatar-workbench-build-meta-v1",
        "app_version": format_dotted_date(release_date),
        "pe_version": to_pe_version(release_date),
        "release_date": release_date,
        "git_commit": detect_git_commit(REPO_ROOT),
        "channel": "stable",
        "built_at": datetime.now().astimezone().isoformat(timespec="seconds"),
    }
    out_path.write_text(json.dumps(meta, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return out_path


def write_update_manifest(output_dir: Path, record: dict, release_date: str) -> Path:
    manifest_path = output_dir / "update-manifest.json"
    ver = record["app_version"]
    exe_name = record["file"]
    notes = (
        f"## Avatar Workbench v{ver}\n\n"
        "- 浅色首页可继续上次改模，窄窗口自动收起导航文字，左下角可关闭动效。\n"
        "- 工程管理集中展示预览、安装和诊断。维护与回滚移至更多设置。\n"
        "- 优化 BOOTH 日报的商品大图和长标题，保留 Codex、DSH 和 Antigravity 的接入方式。\n"
        "- 日报来源与开源项目致谢 [Loliice / booth-daily](https://github.com/Loliice/booth-daily)。"
    )
    payload = {
        "format": "avatar-workbench-update-manifest-v1",
        "version": ver,
        "release_date": release_date,
        "channel": "stable",
        "published_at": record["built_at"],
        "notes_md": notes,
        "installer": {
            "file": exe_name,
            "url": (
                f"https://github.com/CHOCK1337/vrchat-avatar-acceptance-workflow/"
                f"releases/download/desktop-v{ver}/{exe_name}"
            ),
            "sha256": record["sha256"],
            "bytes": record["bytes"],
            "target": record["target"],
        },
    }
    manifest_path.write_text(json.dumps(payload, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return manifest_path


def build_desktop_qt_app(repo_root: Path, staging_root: Path, release_date: str) -> Path:
    """Build pure native PySide6-Essentials AvatarWorkbench.exe (--onedir) via PyInstaller."""
    ensure_brand_assets(repo_root)
    desktop_py = find_desktop_python(repo_root)
    spec_path = repo_root / "desktop" / "avatar_workbench.spec"
    if not spec_path.is_file():
        raise FileNotFoundError(f"PyInstaller spec missing: {spec_path}")

    work_dir = staging_root / "pyinstaller_work"
    dist_dir = staging_root / "pyinstaller_dist"
    version_file = write_pyinstaller_version_file(staging_root / "version_info.txt", release_date)
    build_meta_file = write_build_meta_file(staging_root / "build_meta.json", release_date)

    env = dict(os.environ)
    env["AW_VERSION_FILE"] = str(version_file)
    env["AW_BUILD_META_FILE"] = str(build_meta_file)
    env["PYTHONDONTWRITEBYTECODE"] = "1"
    env["PYTHONIOENCODING"] = "utf-8"

    cmd = [
        str(desktop_py),
        "-m",
        "PyInstaller",
        "--noconfirm",
        "--clean",
        "--workpath",
        str(work_dir),
        "--distpath",
        str(dist_dir),
        str(spec_path),
    ]
    print(f"[pyinstaller] {' '.join(cmd)}", flush=True)
    proc = subprocess.run(cmd, cwd=str(repo_root), env=env, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if proc.returncode != 0:
        raise RuntimeError(f"PyInstaller failed (exit {proc.returncode}):\n{proc.stdout}\n{proc.stderr}")

    app_dir = dist_dir / "AvatarWorkbench"
    exe_path = app_dir / "AvatarWorkbench.exe"
    if not exe_path.is_file():
        raise FileNotFoundError(f"Expected PyInstaller output missing: {exe_path}")
    total_bytes = sum(p.stat().st_size for p in app_dir.rglob("*") if p.is_file())
    print(f"[pyinstaller] Built {app_dir} ({total_bytes / (1024 * 1024):.2f} MB unpacked)", flush=True)
    return app_dir


def build_installer_target(
    target: str,
    *,
    iscc_path: Path,
    output_dir: Path,
    compression: str,
    release_date: str,
    versions: dict[str, str],
    staged_dirs: dict[str, Path],
    verified_reports: dict[str, dict],
    desktop_app_dir: Path,
    sign_cmd: str | None,
) -> dict:
    app_name, app_version, pe_version, output_base, dir_suffix, group_name = resolve_target_spec(
        target, release_date, versions
    )
    defines: dict[str, str] = {
        "TargetMode": target,
        "AppIdGuid": APP_IDS[target],
        "AppName": app_name,
        "AppVersion": app_version,
        "VersionInfoVersion": pe_version,
        "OutputBaseFilename": output_base,
        "OutputDir": str(output_dir),
        "Compression": compression,
        "RepoRoot": str(REPO_ROOT),
        "DefaultDirSuffix": dir_suffix,
        "DefaultGroupName": group_name,
        "DesktopAppDir": str(desktop_app_dir),
    }
    included_editions = ["codex", "dsh", "antigravity"] if target == "unified" else [target]
    dedup_stats: dict[str, int] | None = None
    if target == "unified":
        files_inc_path = staged_dirs["codex"].parent / "files_unified.iss"
        dedup_stats = generate_unified_files_inc(staged_dirs, files_inc_path)
        print(
            f"[dedup] {dedup_stats['total_entries']} entries -> "
            f"{dedup_stats['unique_sources']} unique sources "
            f"({dedup_stats['deduplicated_entries']} deduplicated)",
            flush=True,
        )
        defines.update({
            "UnifiedFilesInc": str(files_inc_path),
            "CodexVersion": versions["codex"],
            "DshVersion": versions["dsh"],
            "AntigravityVersion": versions["antigravity"],
        })
    else:
        defines.update({
            "SingleStageDir": str(staged_dirs[target]),
            "SingleEditionSubdir": "package",
            "SingleEditionLabel": EDITION_LABELS[target],
            "SingleEditionHasRollback": "1" if EDITION_HAS_ROLLBACK[target] else "0",
        })

    output_dir.mkdir(parents=True, exist_ok=True)
    cmd = build_iscc_command(iscc_path, ISS_PATH, defines)
    _, warnings = run_iscc(cmd)
    if warnings:
        raise RuntimeError(f"ISCC.exe emitted warnings for {target}:\n" + "\n".join(warnings))

    exe_path = output_dir / f"{output_base}.exe"
    if not exe_path.is_file():
        raise FileNotFoundError(f"Expected installer executable missing: {exe_path}")

    signed = False
    if sign_cmd:
        run_sign_command(sign_cmd, exe_path)
        signed = True

    sha256 = compute_file_sha256(exe_path)
    sha_path = exe_path.with_name(exe_path.name + ".sha256")
    sha_path.write_text(format_sha256_line(sha256, exe_path.name), encoding="utf-8")

    return {
        "target": target,
        "file": exe_path.name,
        "path": str(exe_path),
        "sha256_file": sha_path.name,
        "sha256": sha256,
        "bytes": exe_path.stat().st_size,
        "app_id": "{" + APP_IDS[target] + "}",
        "app_version": app_version,
        "pe_version": pe_version,
        "compression": compression,
        "release_date": release_date,
        "signed": signed,
        "warnings": warnings,
        "deduplication": dedup_stats,
        "built_at": datetime.now().astimezone().isoformat(timespec="seconds"),
        "editions": {
            ed: {
                "version": versions[ed],
                "manifest_files": verified_reports[ed].get("files"),
                "format": verified_reports[ed].get("format"),
                "verify_status": verified_reports[ed].get("status"),
            }
            for ed in included_editions
        },
    }


def write_build_info(output_dir: Path, records: list[dict], *, release_date: str, iscc_path: Path) -> Path:
    info_path = output_dir / BUILD_INFO_NAME
    existing_artifacts: dict[str, dict] = {}
    if info_path.is_file():
        try:
            loaded = json.loads(info_path.read_text(encoding="utf-8"))
            if isinstance(loaded.get("artifacts"), dict):
                existing_artifacts = loaded["artifacts"]
        except (ValueError, OSError):
            existing_artifacts = {}

    for rec in records:
        existing_artifacts[rec["target"]] = rec

    payload = {
        "format": "avatar-workbench-installer-build-info-v1",
        "release_date": release_date,
        "git_commit": detect_git_commit(REPO_ROOT),
        "iscc_path": str(iscc_path),
        "signed": all(bool(r.get("signed")) for r in existing_artifacts.values()),
        "updated_at": datetime.now().astimezone().isoformat(timespec="seconds"),
        "artifacts": existing_artifacts,
    }
    info_path.write_text(json.dumps(payload, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return info_path


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--target",
        choices=("unified", "codex", "dsh", "antigravity", "all"),
        default="unified",
        help="Installer target to build (default: unified)",
    )
    parser.add_argument(
        "--output-dir",
        type=Path,
        default=DEFAULT_OUTPUT_DIR,
        help="Output directory for .exe, .sha256, and INSTALLER_BUILD_INFO.json",
    )
    parser.add_argument("--iscc", help="Path to Inno Setup 6 ISCC.exe")
    parser.add_argument("--compression", default="lzma2/max", help="Inno Setup Compression directive")
    parser.add_argument("--release-date", help="Release date YYYYMMDD[.N] (defaults to repo PUBLICATION.json)")
    parser.add_argument("--from-codex-zip", type=Path, help="Stage Codex from a verified Full ZIP")
    parser.add_argument("--from-dsh-zip", type=Path, help="Stage DSH from a verified Full ZIP")
    parser.add_argument("--from-antigravity-zip", type=Path, help="Stage Antigravity from a verified Full ZIP")
    parser.add_argument("--keep-staging", action="store_true", help="Keep temporary staging directory")
    parser.add_argument("--sign-cmd", help="Optional post-build Authenticode signing command ({exe} placeholder)")
    parser.add_argument("--build-desktop-only", action="store_true", help="Only build PySide6 AvatarWorkbench.exe (--onedir) into --output-dir/app")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    output_dir = args.output_dir.resolve()
    release_date = resolve_release_date(REPO_ROOT, args.release_date)
    if args.build_desktop_only:
        staging_root = Path(tempfile.mkdtemp(prefix="aw_qt_stage_"))
        try:
            app_dir = build_desktop_qt_app(REPO_ROOT, staging_root, release_date)
            dest = output_dir / "app"
            if dest.exists():
                shutil.rmtree(dest)
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.move(str(app_dir), str(dest))
            exe = dest / "AvatarWorkbench.exe"
            print(json.dumps({"desktop_dir": str(dest), "desktop_exe": str(exe), "bytes": exe.stat().st_size, "sha256": compute_file_sha256(exe)}, indent=2))
            return 0
        finally:
            if not args.keep_staging and staging_root.exists():
                shutil.rmtree(staging_root, ignore_errors=True)

    iscc_path = find_iscc(args.iscc)

    versions = {
        "codex": extract_distribution_version(REPO_ROOT / "editions" / "codex" / "pack.py"),
        "dsh": extract_distribution_version(REPO_ROOT / "editions" / "dsh" / "pack.py"),
        "antigravity": extract_antigravity_version(REPO_ROOT / "editions" / "codex" / "antigravity" / "plugin.json"),
    }

    targets = ["unified", "codex", "dsh", "antigravity"] if args.target == "all" else [args.target]
    needed_editions: list[str] = []
    for t in targets:
        eds = ["codex", "dsh", "antigravity"] if t == "unified" else [t]
        for ed in eds:
            if ed not in needed_editions:
                needed_editions.append(ed)

    zip_overrides: dict[str, Path | None] = {
        "codex": args.from_codex_zip,
        "dsh": args.from_dsh_zip,
        "antigravity": args.from_antigravity_zip,
    }

    staging_root = Path(tempfile.mkdtemp(prefix="aw_installer_stage_"))
    print(f"[build] Staging root: {staging_root}", flush=True)
    staged_dirs: dict[str, Path] = {}
    verified_reports: dict[str, dict] = {}
    records: list[dict] = []

    try:
        for ed in needed_editions:
            zip_src = zip_overrides[ed]
            if zip_src is not None:
                dest = staging_root / ed
                print(f"[stage] Extracting {ed} from {zip_src}", flush=True)
                safe_extract_zip(zip_src, dest)
                staged_dirs[ed] = dest
            else:
                staged_dirs[ed] = stage_from_pack(REPO_ROOT, ed, staging_root)
            verified_reports[ed] = verify_staged_package(staged_dirs[ed])

        desktop_app_dir = build_desktop_qt_app(REPO_ROOT, staging_root, release_date)

        for t in targets:
            rec = build_installer_target(
                t,
                iscc_path=iscc_path,
                output_dir=output_dir,
                compression=args.compression,
                release_date=release_date,
                versions=versions,
                staged_dirs=staged_dirs,
                verified_reports=verified_reports,
                desktop_app_dir=desktop_app_dir,
                sign_cmd=args.sign_cmd,
            )
            records.append(rec)

        info_path = write_build_info(output_dir, records, release_date=release_date, iscc_path=iscc_path)
        unified_rec = next((r for r in records if r["target"] == "unified"), None)
        update_manifest_path = None
        if unified_rec is not None:
            update_manifest_path = str(write_update_manifest(output_dir, unified_rec, release_date))
        print(json.dumps({
            "build_info": str(info_path),
            "update_manifest": update_manifest_path,
            "artifacts": records,
        }, ensure_ascii=False, indent=2))
        return 0
    finally:
        if not args.keep_staging and staging_root.exists():
            shutil.rmtree(staging_root, ignore_errors=True)


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
    raise SystemExit(main())
