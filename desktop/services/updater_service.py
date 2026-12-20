"""Fail-closed SHA-256 auto-update service (Python stdlib only, Inno Setup handover)."""
from __future__ import annotations

from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import threading
import time
from typing import Callable
from urllib.error import HTTPError, URLError
from urllib.parse import urljoin, urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener, url2pathname

from .paths import atomic_write_json, get_desktop_data_root, read_json_safe, utc_now_iso

DEFAULT_UPDATE_FEED_URL = (
    "https://api.github.com/repos/CHOCK1337/vrchat-avatar-acceptance-workflow/releases?per_page=60"
)
DEFAULT_APP_VERSION = "2026.12.20.1"
MANIFEST_FORMAT = "avatar-workbench-update-manifest-v1"

ALLOWED_PROD_HOSTS = {
    "objects.githubusercontent.com",
    "release-assets.githubusercontent.com",
    "github-releases.githubusercontent.com",
}
ALLOWED_REPO_PREFIX = "/repos/CHOCK1337/vrchat-avatar-acceptance-workflow"
ALLOWED_WEB_PREFIX = "/CHOCK1337/vrchat-avatar-acceptance-workflow"


class UpdateError(RuntimeError):
    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code


class UpdateVerificationError(UpdateError):
    """Raised when SHA-256 is missing or mismatches downloaded payload."""


class UpdateCancelledError(UpdateError):
    """Raised when user cancels an in-flight download."""


def _updater_settings_path() -> Path:
    return get_desktop_data_root() / "updater.json"


def _updates_dir() -> Path:
    path = get_desktop_data_root() / "updates"
    path.mkdir(parents=True, exist_ok=True)
    return path


def load_updater_settings() -> dict:
    defaults = {
        "auto_check_on_startup": True,
        "auto_download": False,
        "skipped_version": None,
        "last_checked_at": None,
        "channel": "stable",
    }
    raw = read_json_safe(_updater_settings_path(), None)
    if not isinstance(raw, dict):
        return defaults
    return {
        "auto_download": bool(raw.get("auto_download")),
        "auto_check_on_startup": bool(raw.get("auto_check_on_startup", True)),
        "skipped_version": str(raw["skipped_version"]).strip() if raw.get("skipped_version") else None,
        "last_checked_at": str(raw["last_checked_at"]).strip() if raw.get("last_checked_at") else None,
        "channel": str(raw.get("channel") or "stable"),
    }


def save_updater_settings(updates: dict) -> dict:
    current = load_updater_settings()
    for key in ("auto_check_on_startup", "auto_download", "skipped_version", "last_checked_at", "channel"):
        if key in updates:
            current[key] = updates[key]
    atomic_write_json(_updater_settings_path(), current)
    return current


def get_current_version(app_root: Path | None = None, cli_override: str | None = None) -> str:
    if cli_override and str(cli_override).strip():
        return str(cli_override).strip()
    env_ver = os.environ.get("AW_APP_VERSION", "").strip()
    if env_ver:
        return env_ver

    candidates: list[Path] = []
    meipass = getattr(sys, "_MEIPASS", None)
    if meipass:
        candidates.append(Path(meipass) / "build_meta.json")
    candidates.append(Path(__file__).resolve().parents[1] / "qt_app" / "build_meta.json")
    if app_root is not None:
        candidates.append(Path(app_root) / "app" / "_internal" / "build_meta.json")
        candidates.append(Path(app_root) / "build_meta.json")

    for cand in candidates:
        meta = read_json_safe(cand, None)
        if isinstance(meta, dict):
            ver = str(meta.get("app_version") or meta.get("version") or "").strip()
            if ver:
                return ver
    return DEFAULT_APP_VERSION


def parse_version_tuple(version_str: str) -> tuple[tuple[int, ...], int, int]:
    """Return (numeric_parts, is_release_flag, prerelease_num) for safe comparison.

    Supports: YYYY.MM.DD, YYYYMMDD, vX.Y.Z, X.Y.Z-preview.N (0.1.0 > 0.1.0-preview.5).
    """
    raw = str(version_str or "").strip()
    raw = raw.removeprefix("desktop-")
    if raw.lower().startswith("v") and len(raw) > 1 and raw[1].isdigit():
        raw = raw[1:]
    if re.fullmatch(r"\d{8}", raw):
        return (int(raw[:4]), int(raw[4:6]), int(raw[6:8]), 0), 1, 0
    match = re.fullmatch(r"(\d+(?:\.\d+){1,3})(?:-([A-Za-z0-9]+)(?:\.(\d+))?)?", raw)
    if not match:
        raise ValueError(f"无法解析版本号: {version_str!r}")
    nums = [int(p) for p in match.group(1).split(".")]
    while len(nums) < 4:
        nums.append(0)
    if match.group(2):
        pre_num = int(match.group(3)) if match.group(3) is not None else 0
        return tuple(nums[:4]), 0, pre_num
    return tuple(nums[:4]), 1, 0


def is_newer(remote: str, current: str) -> bool:
    return parse_version_tuple(remote) > parse_version_tuple(current)


def validate_update_url(url: str, *, allow_custom_feed: bool = False) -> str:
    cleaned = str(url or "").strip()
    if not cleaned:
        raise UpdateError("INVALID_URL", "更新地址为空")
    parsed = urlsplit(cleaned)
    scheme = parsed.scheme.lower()
    host = (parsed.hostname or "").lower()

    if allow_custom_feed:
        if scheme == "file":
            return cleaned
        if scheme == "http" and host in ("127.0.0.1", "localhost"):
            return cleaned
        if scheme == "https":
            return cleaned
        raise UpdateError("URL_FORBIDDEN", f"自定义更新源不支持协议: {scheme}")

    if scheme != "https":
        raise UpdateError("URL_FORBIDDEN", "生产更新源必须使用 HTTPS")
    if parsed.username or parsed.password or parsed.port not in (None, 443) or any(
            part in (".", "..") for part in parsed.path.split("/")) or "%" in parsed.path.lower().replace("%20", ""):
        raise UpdateError("URL_FORBIDDEN", "更新地址有误")
    if host == "api.github.com" and parsed.path.startswith(ALLOWED_REPO_PREFIX + "/releases"):
        return cleaned
    if host == "github.com" and (parsed.path.startswith(ALLOWED_WEB_PREFIX + "/releases/download/") or
                                  parsed.path == ALLOWED_WEB_PREFIX + "/releases.atom"):
        return cleaned
    if host in ALLOWED_PROD_HOSTS:
        return cleaned
    raise UpdateError("URL_FORBIDDEN", f"拒绝访问非白名单更新域名: {host}")


class _NoRedirectHandler(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def _open_url_checked(url: str, *, allow_custom_feed: bool, timeout: int = 20, max_redirects: int = 5):
    current = validate_update_url(url, allow_custom_feed=allow_custom_feed)
    if current.lower().startswith("file:"):
        local_path = Path(url2pathname(urlsplit(current).path))
        if not local_path.is_file():
            raise UpdateError("FILE_NOT_FOUND", f"本地更新文件不存在: {local_path}")
        return local_path.open("rb"), local_path.stat().st_size, local_path

    opener = build_opener(_NoRedirectHandler)
    for _ in range(max_redirects + 1):
        req = Request(
            current,
            headers={
                "User-Agent": "AvatarWorkbench-Updater/2026.12.20.1",
                "Accept": "application/vnd.github+json, application/json, application/octet-stream",
            },
        )
        try:
            resp = opener.open(req, timeout=timeout)
            cl = resp.headers.get("Content-Length")
            total = int(cl) if cl and cl.isdigit() else 0
            return resp, total, None
        except HTTPError as exc:
            if exc.code in (301, 302, 303, 307, 308):
                loc = exc.headers.get("Location")
                if not loc:
                    raise UpdateError("REDIRECT_ERROR", "更新服务器重定向缺少 Location") from exc
                current = validate_update_url(urljoin(current, loc), allow_custom_feed=allow_custom_feed)
                continue
            raise UpdateError("HTTP_ERROR", f"更新请求失败 (HTTP {exc.code})") from exc
        except URLError as exc:
            raise UpdateError("NETWORK_ERROR", f"无法连接更新服务: {exc.reason}") from exc
    raise UpdateError("REDIRECT_LIMIT", "更新请求重定向次数过多")


def _read_bytes_checked(url: str, *, allow_custom_feed: bool, max_bytes: int = 2 * 1024 * 1024, timeout: int = 15) -> bytes:
    stream, _, _ = _open_url_checked(url, allow_custom_feed=allow_custom_feed, timeout=timeout)
    try:
        data = stream.read(max_bytes + 1)
        if len(data) > max_bytes:
            raise UpdateError("MANIFEST_TOO_LARGE", "更新清单文件过大")
        return data
    finally:
        stream.close()


def _parse_sha256_text(text: str) -> str:
    match = re.search(r"\b([0-9a-fA-F]{64})\b", text or "")
    if not match:
        raise UpdateVerificationError("MISSING_SHA256", "更新清单或校验文件缺少有效的 64 位 SHA-256")
    return match.group(1).lower()


def _safe_installer_filename(name: str) -> str:
    leaf = Path(str(name or "").strip()).name
    if not leaf or not leaf.lower().endswith(".exe") or leaf != str(name).strip():
        raise UpdateError("INVALID_FILENAME", f"非法的更新安装包文件名: {name!r}")
    if any(ch in leaf for ch in ('/', '\\', ':', '*', '?', '"', '<', '>', '|')):
        raise UpdateError("INVALID_FILENAME", f"更新安装包文件名包含非法字符: {name!r}")
    return leaf


def _parse_manifest_payload(doc: dict, current_version: str, *, base_url: str, allow_custom_feed: bool) -> dict:
    if doc.get("format") != MANIFEST_FORMAT:
        raise UpdateError("INVALID_MANIFEST", f"不支持的更新清单格式: {doc.get('format')!r}")
    remote_ver = str(doc.get("version") or "").strip()
    if not remote_ver:
        raise UpdateError("INVALID_MANIFEST", "更新清单缺少 version")
    installer = doc.get("installer")
    if not isinstance(installer, dict):
        raise UpdateError("INVALID_MANIFEST", "更新清单缺少 installer 对象")

    sha256 = _parse_sha256_text(str(installer.get("sha256") or ""))
    filename = _safe_installer_filename(str(installer.get("file") or ""))
    raw_url = str(installer.get("url") or "").strip()
    resolved_url = urljoin(base_url, raw_url) if raw_url else ""
    if not resolved_url:
        raise UpdateError("INVALID_MANIFEST", "更新清单缺少 installer.url")
    resolved_url = validate_update_url(resolved_url, allow_custom_feed=allow_custom_feed)
    size_bytes = int(installer.get("bytes") or 0)
    newer = is_newer(remote_ver, current_version)
    return {
        "has_update": newer,
        "current_version": current_version,
        "latest_version": remote_ver,
        "release_date": str(doc.get("release_date") or ""),
        "channel": str(doc.get("channel") or "stable"),
        "published_at": str(doc.get("published_at") or ""),
        "notes_md": str(doc.get("notes_md") or "").strip(),
        "installer": {
            "file": filename,
            "url": resolved_url,
            "sha256": sha256,
            "bytes": size_bytes,
            "target": str(installer.get("target") or "unified"),
        },
        "source_format": MANIFEST_FORMAT,
    }


def _parse_github_release(doc: dict, current_version: str, *, allow_custom_feed: bool) -> dict:
    assets = doc.get("assets") if isinstance(doc.get("assets"), list) else []
    manifest_asset = next((a for a in assets if str(a.get("name") or "") == "update-manifest.json"), None)
    if manifest_asset and manifest_asset.get("browser_download_url"):
        m_url = str(manifest_asset["browser_download_url"])
        m_raw = json.loads(_read_bytes_checked(m_url, allow_custom_feed=allow_custom_feed).decode("utf-8-sig"))
        result = _parse_manifest_payload(m_raw, current_version, base_url=m_url, allow_custom_feed=allow_custom_feed)
        tag = str(doc.get("tag_name") or "")
        if tag.startswith("desktop-v") and (result.get("channel") != "stable" or parse_version_tuple(tag) != parse_version_tuple(result["latest_version"])
                or result["installer"]["target"] != "unified"):
            raise UpdateVerificationError("INVALID_MANIFEST", "桌面版标签与更新清单不一致")
        return result

    exe_asset = next(
        (
            a for a in assets
            if re.fullmatch(r"AvatarWorkbench_Setup_.*_Win64\.exe", str(a.get("name") or ""), re.I)
        ),
        None,
    )
    if not exe_asset:
        raise UpdateError("NO_INSTALLER_ASSET", "最新 Release 未包含 Windows 安装包 (.exe)")
    exe_name = _safe_installer_filename(str(exe_asset["name"]))
    sha_asset = next(
        (a for a in assets if str(a.get("name") or "").lower() == (exe_name + ".sha256").lower()),
        None,
    )
    if not sha_asset or not sha_asset.get("browser_download_url"):
        raise UpdateVerificationError("MISSING_SHA256", f"Release 缺少对应的校验文件 {exe_name}.sha256")
    sha_text = _read_bytes_checked(str(sha_asset["browser_download_url"]), allow_custom_feed=allow_custom_feed).decode("utf-8", errors="replace")
    sha256 = _parse_sha256_text(sha_text)

    tag = str(doc.get("tag_name") or doc.get("name") or "").strip()
    date_match = re.search(r"(\d{8})", exe_name)
    remote_ver = tag.removeprefix("desktop-v") if tag else (
        f"{date_match.group(1)[:4]}.{date_match.group(1)[4:6]}.{date_match.group(1)[6:8]}" if date_match else ""
    )
    if not remote_ver:
        raise UpdateError("INVALID_MANIFEST", "无法从 Release 识别版本号")

    dl_url = validate_update_url(str(exe_asset["browser_download_url"]), allow_custom_feed=allow_custom_feed)
    return {
        "has_update": is_newer(remote_ver, current_version),
        "current_version": current_version,
        "latest_version": remote_ver,
        "release_date": date_match.group(1) if date_match else "",
        "channel": "prerelease" if doc.get("prerelease") else "stable",
        "published_at": str(doc.get("published_at") or ""),
        "notes_md": str(doc.get("body") or "").strip(),
        "installer": {
            "file": exe_name,
            "url": dl_url,
            "sha256": sha256,
            "bytes": int(exe_asset.get("size") or 0),
            "target": "unified",
        },
        "source_format": "github-release-api",
    }


def check_for_updates(
    current_version: str,
    *,
    feed_url: str | None = None,
    allow_custom_feed: bool = False,
    timeout: int = 15,
) -> dict:
    url = str(feed_url or DEFAULT_UPDATE_FEED_URL).strip()
    try:
        raw_bytes = _read_bytes_checked(url, allow_custom_feed=allow_custom_feed, timeout=timeout)
    except UpdateError as exc:
        if url != DEFAULT_UPDATE_FEED_URL or exc.code not in ("HTTP_ERROR", "NETWORK_ERROR"):
            raise
        # A shared network can exhaust the public GitHub API quota. Atom is independent.
        base = "https://github.com" + ALLOWED_WEB_PREFIX + "/releases"
        atom = _read_bytes_checked(base + ".atom", allow_custom_feed=False, timeout=timeout)
        if b"<feed " not in atom or b"</feed>" not in atom:
            raise UpdateError("INVALID_MANIFEST", "发布订阅内容无效")
        tags = re.findall(re.escape(base) + r'/tag/(desktop-v[.0-9]+)"', atom.decode("utf8"))
        raw_bytes = json.dumps([{"tag_name": tag, "assets": [{
            "name": "update-manifest.json", "browser_download_url": base + "/download/" + tag + "/update-manifest.json"
        }]} for tag in tags]).encode()
    try:
        doc = json.loads(raw_bytes.decode("utf-8-sig"))
    except ValueError as exc:
        raise UpdateError("INVALID_JSON", f"更新源返回的 JSON 无效: {exc}") from exc
    if isinstance(doc, list):
        # The three plugin ZIPs and desktop installer share one release repository.
        stable = [r for r in doc if isinstance(r, dict) and not r.get("draft")
                  and not r.get("prerelease") and re.fullmatch(
                      r"desktop-v(?:\d{8}|\d{4}\.\d{1,2}\.\d{1,2}(?:\.\d+)?)", str(r.get("tag_name")))]
        if not stable:
            checked = save_updater_settings({"last_checked_at": utc_now_iso()})
            return dict(has_update=False, current_version=current_version, latest_version="",
                        checked_at=checked["last_checked_at"], skipped=False, channel_empty=True,
                        notes_md="暂未发布 Windows 桌面版，插件 ZIP 独立更新。")
        doc = max(stable, key=lambda r: parse_version_tuple(r["tag_name"]))
    if not isinstance(doc, dict):
        raise UpdateError("INVALID_MANIFEST", "更新清单根节点必须是 JSON 对象")

    if doc.get("format") == MANIFEST_FORMAT:
        result = _parse_manifest_payload(doc, current_version, base_url=url, allow_custom_feed=allow_custom_feed)
    elif "assets" in doc or "tag_name" in doc:
        result = _parse_github_release(doc, current_version, allow_custom_feed=allow_custom_feed)
    else:
        raise UpdateError("INVALID_MANIFEST", "无法识别更新源格式（需要 update-manifest.json 或 GitHub Releases API）")

    settings = save_updater_settings({"last_checked_at": utc_now_iso()})
    result["skipped"] = bool(
        settings.get("skipped_version") and settings["skipped_version"] == result["latest_version"]
    )
    result["checked_at"] = settings["last_checked_at"]
    return result


def compute_sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def download_update(
    update_info: dict,
    *,
    allow_custom_feed: bool = False,
    progress_cb: Callable[[int, int, float], None] | None = None,
    cancel_event: threading.Event | None = None,
    dest_dir: Path | None = None,
) -> dict:
    installer = update_info.get("installer") or {}
    filename = _safe_installer_filename(str(installer.get("file") or ""))
    expected_sha = _parse_sha256_text(str(installer.get("sha256") or ""))
    url = validate_update_url(str(installer.get("url") or ""), allow_custom_feed=allow_custom_feed)
    declared_bytes = int(installer.get("bytes") or 0)

    target_dir = Path(dest_dir) if dest_dir is not None else _updates_dir()
    target_dir.mkdir(parents=True, exist_ok=True)
    part_path = target_dir / (filename + ".part")
    final_path = target_dir / filename

    # Reuse already downloaded & SHA-256 verified file cleanly
    if final_path.is_file() and compute_sha256(final_path) == expected_sha:
        size = final_path.stat().st_size
        if progress_cb:
            progress_cb(size, size, 0.0)
        return {"path": str(final_path), "sha256": expected_sha, "bytes": size, "cached": True}

    part_path.unlink(missing_ok=True)
    stream, header_total, _ = _open_url_checked(url, allow_custom_feed=allow_custom_feed, timeout=30)
    total = header_total or declared_bytes
    downloaded = 0
    started = time.monotonic()
    h = hashlib.sha256()

    try:
        with part_path.open("wb") as out_fh:
            while True:
                if cancel_event is not None and cancel_event.is_set():
                    raise UpdateCancelledError("CANCELLED", "已取消下载更新")
                chunk = stream.read(65536)
                if not chunk:
                    break
                out_fh.write(chunk)
                h.update(chunk)
                downloaded += len(chunk)
                if downloaded > (declared_bytes or 512 * 1024 * 1024):
                    raise UpdateVerificationError("SIZE_MISMATCH", "安装包超出清单声明的大小")
                if progress_cb:
                    elapsed = max(time.monotonic() - started, 0.001)
                    progress_cb(downloaded, total, downloaded / elapsed)
        actual_sha = h.hexdigest().lower()
        if actual_sha != expected_sha:
            part_path.unlink(missing_ok=True)
            raise UpdateVerificationError(
                "SHA256_MISMATCH",
                f"安装包校验失败（SHA-256 不匹配）：预期 {expected_sha[:12]}…，实际 {actual_sha[:12]}…；已自动删除损坏文件。",
            )
        if declared_bytes and downloaded != declared_bytes:
            raise UpdateVerificationError("SIZE_MISMATCH", "安装包长度与清单不符")
        os.replace(part_path, final_path)
        return {"path": str(final_path), "sha256": actual_sha, "bytes": downloaded, "cached": False}
    except Exception:
        part_path.unlink(missing_ok=True)
        raise
    finally:
        stream.close()


def launch_installer_handover(
    installer_path: Path | str,
    expected_sha256: str,
    app_root: Path | str,
    *,
    release_mutex_fn: Callable[[], None] | None = None,
    relaunch: bool = True,
    silent_mode: str = "silent",
    dry_run: bool = False,
) -> dict:
    """Re-verify SHA-256 (TOCTOU guard), release mutex, and launch detached Inno Setup."""
    exe = Path(installer_path).resolve()
    if not exe.is_file():
        raise UpdateError("FILE_NOT_FOUND", f"安装包不存在: {exe}")
    expected = _parse_sha256_text(expected_sha256)
    actual = compute_sha256(exe)
    if actual != expected:
        raise UpdateVerificationError(
            "SHA256_MISMATCH",
            f"启动前复检 SHA-256 失败：预期 {expected[:12]}…，实际 {actual[:12]}…",
        )

    flag = "/VERYSILENT" if str(silent_mode).lower() == "verysilent" else "/SILENT"
    log_path = _updates_dir() / f"update-{datetime.now(timezone.utc):%Y%m%dT%H%M%S}.log"
    args = [
        str(exe),
        flag,
        "/SP-",
        "/SUPPRESSMSGBOXES",
        "/NORESTART",
        "/CLOSEAPPLICATIONS",
        f"/DIR={Path(app_root).resolve()}",
        f"/LOG={log_path}",
    ]
    if relaunch:
        args.append("/LAUNCHAFTERUPDATE=1")

    if dry_run:
        return {"launched": False, "args": args, "sha256": actual, "log_path": str(log_path)}

    if release_mutex_fn is not None:
        release_mutex_fn()

    flags = 0
    if os.name == "nt":
        flags = getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0) | getattr(subprocess, "DETACHED_PROCESS", 0)
    subprocess.Popen(args, creationflags=flags, close_fds=True)
    return {"launched": True, "args": args, "sha256": actual, "log_path": str(log_path)}
