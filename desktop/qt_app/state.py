"""Shared Qt application state wrapping desktop/services/ in-process."""
from __future__ import annotations

import os
from pathlib import Path
import subprocess
from typing import Callable

from PySide6.QtCore import QObject, QUrl, Signal
from PySide6.QtGui import QDesktopServices

from services import ops_service, updater_service
from services.paths import (
    MediaAllowlist,
    discover_editions,
    get_desktop_data_root,
    get_storage_root,
    is_allowed_external_url,
    normalize_path_key,
)


class AppState(QObject):
    projects_changed = Signal(list, object)
    active_project_changed = Signal(object)
    staging_changed = Signal(list, list)
    toast_requested = Signal(str, str)
    navigate_requested = Signal(str)
    annotate_image_requested = Signal(str)
    update_status_changed = Signal(str, object)
    request_app_quit = Signal()

    def __init__(
        self,
        app_root: Path,
        *,
        default_project: str | None = None,
        app_version: str | None = None,
        update_feed_url: str | None = None,
        release_mutex_fn: Callable[[], None] | None = None,
        parent: QObject | None = None,
    ) -> None:
        super().__init__(parent)
        self.app_root = app_root.resolve()
        self.editions, self.mode = discover_editions(self.app_root)
        self.allowlist = MediaAllowlist()
        self.allowlist.add_root(get_storage_root())
        self.allowlist.add_root(get_desktop_data_root())
        self.projects: list[dict] = []
        self.active_project: str | None = None
        self.staged_resources: list[dict] = []
        self.staged_booth_refs: list[dict] = []

        self.app_version = updater_service.get_current_version(self.app_root, cli_override=app_version)
        env_feed = os.environ.get("AW_UPDATE_FEED_URL", "").strip()
        resolved_feed = (update_feed_url or env_feed or "").strip()
        self.update_feed_url: str | None = resolved_feed or None
        self.allow_custom_feed: bool = bool(self.update_feed_url)
        self.latest_update_info: dict | None = None
        self._update_status = "idle"
        self._release_mutex_fn = release_mutex_fn

        self.refresh_projects(default_project=default_project)

    def refresh_projects(self, *, default_project: str | None = None) -> list[dict]:
        listing = ops_service.list_projects(self.editions, default_project=default_project)
        prev_active = self.active_project
        self.projects = list(listing.get("projects") or [])
        self.active_project = listing.get("active_project")
        self.projects_changed.emit(self.projects, self.active_project)
        if prev_active != self.active_project:
            self.active_project_changed.emit(self.active_project)
        return self.projects

    def active_project_dict(self) -> dict | None:
        if not self.active_project:
            return None
        target = normalize_path_key(self.active_project)
        for p in self.projects:
            if p.get("project_path") and normalize_path_key(p["project_path"]) == target:
                return p
        return None

    def active_host(self) -> str:
        proj = self.active_project_dict()
        if proj and proj.get("active_host"):
            return str(proj["active_host"]).lower()
        return next(iter(self.editions.keys()), "codex")

    def register_project(self, path: str) -> dict:
        res = ops_service.register_project(self.editions, path)
        self.refresh_projects()
        return res

    def remove_project(self, path: str) -> dict:
        res = ops_service.remove_project(self.editions, path)
        self.refresh_projects()
        return res

    def set_active_project(self, path: str) -> dict:
        res = ops_service.set_active_project(self.editions, path)
        self.refresh_projects()
        return res

    def set_project_host(self, path: str, host: str) -> dict:
        res = ops_service.set_project_host(path, host)
        self.refresh_projects()
        return res

    def is_resource_staged(self, item_id: str) -> bool:
        return any(str(r.get("id")) == str(item_id) for r in self.staged_resources)

    def toggle_staged_resource(self, item: dict) -> bool:
        iid = str(item.get("id") or "")
        if self.is_resource_staged(iid):
            self.staged_resources = [r for r in self.staged_resources if str(r.get("id")) != iid]
            self.staging_changed.emit(list(self.staged_resources), list(self.staged_booth_refs))
            return False
        self.staged_resources.append({
            "id": iid,
            "name": str(item.get("name") or ""),
            "kind": str(item.get("kind") or "other"),
            "path": str(item.get("path") or ""),
            "source_type": str(item.get("origin_source") or "local"),
            "state": "staged",
            "thumbnail": item.get("thumbnail_path"),
            "note": str(item.get("note") or ""),
            "product_reference": None,
        })
        self.staging_changed.emit(list(self.staged_resources), list(self.staged_booth_refs))
        return True

    def is_booth_ref_staged(self, item_id: str) -> bool:
        return any(str(r.get("id")) == str(item_id) for r in self.staged_booth_refs)

    def toggle_staged_booth_ref(self, item: dict) -> bool:
        iid = str(item.get("id") or "")
        if self.is_booth_ref_staged(iid):
            self.staged_booth_refs = [r for r in self.staged_booth_refs if str(r.get("id")) != iid]
            self.staging_changed.emit(list(self.staged_resources), list(self.staged_booth_refs))
            return False
        self.staged_booth_refs.append({
            "id": iid,
            "name": str(item.get("name") or ""),
            "url": str(item.get("url") or ""),
            "shop": str(item.get("shop") or ""),
            "price": item.get("price"),
            "category": str(item.get("category") or ""),
            "thumbnail": item.get("image") or item.get("thumbnail"),
            "reference_only": True,
        })
        self.staging_changed.emit(list(self.staged_resources), list(self.staged_booth_refs))
        return True

    def clear_staging(self) -> None:
        self.staged_resources = []
        self.staged_booth_refs = []
        self.staging_changed.emit([], [])

    def set_update_status(self, status: str, payload: object = None) -> None:
        self._update_status = str(status or "idle")
        if isinstance(payload, dict) and "latest_version" in payload:
            self.latest_update_info = payload
        self.update_status_changed.emit(self._update_status, payload)

    def release_single_instance_mutex(self) -> None:
        fn = self._release_mutex_fn
        self._release_mutex_fn = None
        if fn is not None:
            fn()

    def notify(self, msg: str, level: str = "info") -> None:
        self.toast_requested.emit(str(msg), level)

    def open_external_url(self, url: str) -> bool:
        cleaned = str(url or "").strip()
        if not is_allowed_external_url(cleaned):
            self.notify("仅允许打开官方 Booth 或本项目 GitHub 链接", "warn")
            return False
        return bool(QDesktopServices.openUrl(QUrl(cleaned)))

    def open_local_path(self, path: str, reveal: bool = False) -> bool:
        p = Path(str(path or "").strip())
        if not p.exists():
            self.notify(f"路径不存在：{p}", "error")
            return False
        if os.name == "nt":
            if reveal and p.is_file():
                subprocess.Popen(["explorer.exe", "/select," + str(p.resolve())])
                return True
            os.startfile(str(p.resolve()))
            return True
        return bool(QDesktopServices.openUrl(QUrl.fromLocalFile(str(p.resolve()))))
