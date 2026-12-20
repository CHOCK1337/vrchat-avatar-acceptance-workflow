"""Path resolution, edition discovery, atomic JSON IO, and security allowlists."""
from __future__ import annotations

from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import tempfile
import threading
from urllib.parse import urlsplit

ALLOWED_IMAGE_EXTS = {".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"}
ALLOWED_EDITION_IDS = ("codex", "dsh", "antigravity")
EDITION_LABELS = {
    "codex": "Codex",
    "dsh": "DSH",
    "antigravity": "Antigravity",
}


def utc_now_iso() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="seconds")


def get_storage_root() -> Path:
    env = os.environ.get("AW_STORAGE_ROOT", "").strip()
    if env:
        return Path(env)
    local = os.environ.get("LOCALAPPDATA") or str(Path.home() / ".local" / "share")
    return Path(local) / "AvatarWorkbench"


def get_desktop_data_root() -> Path:
    env = os.environ.get("AW_DESKTOP_DATA_ROOT", "").strip()
    if env:
        return Path(env)
    local = os.environ.get("LOCALAPPDATA") or str(Path.home() / ".local" / "share")
    return Path(local) / "AvatarWorkbenchDesktop"


def binding_namespace(path_str: str) -> str:
    """Match codex_feedback.py & Unity Path.GetFullPath SHA-256 namespace."""
    return hashlib.sha256(os.path.abspath(path_str).encode("utf-8")).hexdigest()[:20]


def normalize_path_key(path_str: str) -> str:
    return os.path.normcase(os.path.abspath(path_str))


def read_json_safe(path: Path, default=None, max_bytes: int = 8 * 1024 * 1024):
    try:
        if not path.is_file():
            return default
        if path.stat().st_size > max_bytes:
            return default
        return json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, ValueError):
        return default


def atomic_write_json(path: Path, value) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    temp_path: Path | None = None
    try:
        with tempfile.NamedTemporaryFile(
            "w", dir=path.parent, prefix=".aw-", suffix=".tmp", delete=False, encoding="utf-8"
        ) as fh:
            temp_path = Path(fh.name)
            json.dump(value, fh, ensure_ascii=False, indent=2, allow_nan=False)
            fh.write("\n")
            fh.flush()
            os.fsync(fh.fileno())
        os.replace(temp_path, path)
    finally:
        if temp_path is not None:
            temp_path.unlink(missing_ok=True)


def get_editor_dir(project_path: str) -> Path:
    return get_storage_root() / "editor" / binding_namespace(str(Path(project_path).resolve()))


def resolve_binding(project_path: str) -> Path:
    # Match WorkflowContext.window_binding. A project can contain several tasks.
    project = Path(project_path).resolve()
    editor = get_editor_dir(project_path)
    window = read_json_safe(editor / "window.json", {})
    task = window.get("task_path") if isinstance(window, dict) else None
    if task and not isinstance(task, str):
        raise ValueError("工作台的任务文件路径无效")
    path = Path(task) if task else editor / "selection.json"
    return Path(os.path.abspath(path if path.is_absolute() else project / path))


def resolve_workbench_space(project_path: str) -> Path:
    return get_storage_root() / binding_namespace(str(resolve_binding(project_path)))


def is_unity_project(path: Path) -> bool:
    return (path / "Assets").is_dir() and (path / "ProjectSettings" / "ProjectVersion.txt").is_file()


def read_unity_version(path: Path) -> str | None:
    ver_file = path / "ProjectSettings" / "ProjectVersion.txt"
    if not ver_file.is_file():
        return None
    try:
        for line in ver_file.read_text(encoding="utf-8-sig", errors="replace").splitlines():
            if line.startswith("m_EditorVersion:"):
                return line.split(":", 1)[1].strip() or None
    except OSError:
        return None
    return None


def is_unity_running(path: Path) -> bool:
    lock = path / "Temp" / "UnityLockfile"
    if not lock.exists():
        return False
    try:
        with lock.open("r+b"):
            return False
    except OSError:
        return True


def discover_editions(app_root: Path) -> tuple[dict[str, dict], str]:
    """Return (edition_map, mode) supporting installed unified, per-edition, and dev layouts."""
    editions: dict[str, dict] = {}
    mode = "dev"

    # 1. Installed unified layout: {app}\Codex, {app}\DSH, {app}\Antigravity
    for eid, folder in (("codex", "Codex"), ("dsh", "DSH"), ("antigravity", "Antigravity")):
        cand = app_root / folder
        if (cand / "MANIFEST.json").is_file() and (cand / "tools" / "verify_package.py").is_file():
            manifest = read_json_safe(cand / "MANIFEST.json", {}) or {}
            editions[eid] = {
                "id": eid,
                "label": EDITION_LABELS[eid],
                "path": cand,
                "version": str(manifest.get("distribution_version") or "unknown"),
                "workbench_version": str(manifest.get("workbench") or ""),
                "has_rollback": (cand / "Rollback.cmd").is_file() or (cand / "tools" / "rollback.py").is_file(),
                "is_dev_antigravity": False,
            }
            mode = "installed"

    if editions:
        return editions, mode

    # 2. Installed per-edition layout: {app}\package
    pkg = app_root / "package"
    if (pkg / "MANIFEST.json").is_file():
        manifest = read_json_safe(pkg / "MANIFEST.json", {}) or {}
        fmt = str(manifest.get("format") or "")
        if "dsh" in fmt:
            eid = "dsh"
        elif "antigravity" in fmt:
            eid = "antigravity"
        else:
            eid = "codex"
        editions[eid] = {
            "id": eid,
            "label": EDITION_LABELS[eid],
            "path": pkg,
            "version": str(manifest.get("distribution_version") or "unknown"),
            "workbench_version": str(manifest.get("workbench") or ""),
            "has_rollback": (pkg / "Rollback.cmd").is_file(),
            "is_dev_antigravity": False,
        }
        return editions, "installed"

    # 3. Dev worktree layout: <repo>/editions/{codex,dsh}
    codex_dir = app_root / "editions" / "codex"
    if (codex_dir / "pack.py").is_file():
        pub = read_json_safe(codex_dir / "release" / "PUBLICATION.json", {}) or {}
        editions["codex"] = {
            "id": "codex",
            "label": "Codex",
            "path": codex_dir,
            "version": str(pub.get("tag") or "0.1.9").replace("codex-v", ""),
            "workbench_version": str(pub.get("workbench_version") or "0.2.19-codex"),
            "has_rollback": (codex_dir / "Rollback.cmd").is_file(),
            "is_dev_antigravity": False,
        }
        ag_plugin = read_json_safe(codex_dir / "antigravity" / "plugin.json", {}) or {}
        if ag_plugin:
            editions["antigravity"] = {
                "id": "antigravity",
                "label": "Antigravity",
                "path": codex_dir,
                "version": str(ag_plugin.get("version") or "0.1.0-preview.5"),
                "workbench_version": str(pub.get("workbench_version") or "0.2.19-codex"),
                "has_rollback": True,
                "is_dev_antigravity": True,
            }

    dsh_dir = app_root / "editions" / "dsh"
    if (dsh_dir / "pack.py").is_file():
        pub = read_json_safe(dsh_dir / "release" / "PUBLICATION.json", {}) or {}
        editions["dsh"] = {
            "id": "dsh",
            "label": "DSH",
            "path": dsh_dir,
            "version": str(pub.get("tag") or "0.3.8").replace("dsh-v", ""),
            "workbench_version": str(pub.get("workbench_version") or "0.2.18-dsh"),
            "has_rollback": False,
            "is_dev_antigravity": False,
        }

    return editions, "dev"


def find_booth_bridge(editions: dict[str, dict]) -> Path | None:
    for eid in ("codex", "antigravity", "dsh"):
        info = editions.get(eid)
        if not info:
            continue
        cand = Path(info["path"]) / "unity" / "AvatarWorkbench" / "Editor" / "BoothCli~" / "workbench_bridge.py"
        if cand.is_file():
            return cand
    return None


def resolve_app_root(explicit: str | None = None) -> Path:
    """Resolve app root for frozen ({app}\\app\\AvatarWorkbench.exe) or dev repo layout."""
    if explicit:
        return Path(explicit).resolve()
    import sys
    if getattr(sys, "frozen", False):
        exe_dir = Path(sys.executable).resolve().parent
        if exe_dir.name.lower() == "app":
            return exe_dir.parent
        for cand in (exe_dir, exe_dir.parent):
            if any((cand / d).is_dir() for d in ("Codex", "DSH", "Antigravity", "package")):
                return cand
        return exe_dir.parent
    return Path(__file__).resolve().parents[2]


def find_bundled_python(editions: dict[str, dict]) -> str:
    for eid in ("codex", "dsh", "antigravity"):
        info = editions.get(eid)
        if not info:
            continue
        cand = Path(info["path"]) / "runtime" / "python" / "python.exe"
        if cand.is_file():
            return str(cand)
    import sys
    if getattr(sys, "frozen", False):
        raise FileNotFoundError("未找到随包附带的便携 Python 3.13 运行时 (runtime\\python\\python.exe)")
    return sys.executable


def find_bundled_node(editions: dict[str, dict], preferred: str | None = None) -> str | None:
    order = [preferred] if preferred else []
    order.extend(["codex", "dsh", "antigravity"])
    for eid in order:
        if not eid:
            continue
        info = editions.get(eid)
        if not info:
            continue
        cand = Path(info["path"]) / "runtime" / "node" / "node.exe"
        if cand.is_file():
            return str(cand)
    return None


def is_allowed_external_url(url: str) -> bool:
    try:
        parsed = urlsplit(str(url).strip())
    except ValueError:
        return False
    if parsed.scheme != "https":
        return False
    host = (parsed.hostname or "").lower()
    if host == "booth.pm" or host.endswith(".booth.pm"):
        return True
    if host == "github.com" and (parsed.path.startswith("/CHOCK1337/") or
                                 parsed.path.rstrip("/") == "/Loliice/booth-daily"):
        return True
    return False


class MediaAllowlist:
    """Thread-safe directory allowlist preventing arbitrary disk reads via /api/media."""

    def __init__(self) -> None:
        self._lock = threading.Lock()
        self._roots: set[Path] = set()

    def add_root(self, path: Path | str | None) -> None:
        if not path:
            return
        try:
            resolved = Path(path).resolve()
        except OSError:
            return
        with self._lock:
            self._roots.add(resolved)

    def is_allowed(self, candidate_str: str) -> Path | None:
        if not candidate_str:
            return None
        try:
            candidate = Path(candidate_str).resolve()
        except OSError:
            return None
        if not candidate.is_file() or candidate.suffix.lower() not in ALLOWED_IMAGE_EXTS:
            return None
        with self._lock:
            roots = list(self._roots)
        for root in roots:
            try:
                if candidate.is_relative_to(root):
                    return candidate
            except ValueError:
                continue
        return None
