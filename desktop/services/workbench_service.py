"""Workbench state, lease management, screenshot drafts, feedback inbox & handoff."""
from __future__ import annotations

import base64
from contextlib import contextmanager
from datetime import datetime, timedelta, timezone
import errno
import hashlib
import json
import os
from pathlib import Path
import re
import time
from urllib.parse import quote
import uuid
import zipfile

from .paths import (
    ALLOWED_IMAGE_EXTS,
    MediaAllowlist,
    atomic_write_json,
    binding_namespace,
    read_json_safe,
    resolve_workbench_space, resolve_binding, get_storage_root,
    utc_now_iso,
)

OPERATION_WAIT_SECONDS = 2.0
LEGACY_LOCK_STALE_SECONDS = 30
MAX_IMAGE_BYTES = 12 * 1024 * 1024

FIT_MODES = [
    {"id": "from_request", "label": "按本次需求"},
    {"id": "skip", "label": "跳过"},
    {"id": "install_anyway", "label": "仍然安装"},
    {"id": "manual_fit", "label": "我来手动适配"},
]
FIT_MODE_IDS = {m["id"] for m in FIT_MODES}


def _media_url(path: Path) -> str:
    return "/api/media?path=" + quote(str(path), safe="")


def _lock_guard_byte(guard, acquire: bool) -> None:
    guard.seek(0)
    if os.name == "nt":
        import msvcrt
        msvcrt.locking(guard.fileno(), msvcrt.LK_NBLCK if acquire else msvcrt.LK_UNLCK, 1)
    else:
        import fcntl
        fcntl.lockf(guard, fcntl.LOCK_EX | fcntl.LOCK_NB if acquire else fcntl.LOCK_UN, 1)


@contextmanager
def operation_lock(space: Path):
    """Exact concurrency lock matching codex_feedback.py & WorkbenchData.cs."""
    space.mkdir(parents=True, exist_ok=True)
    with (space / ".workbench-operation.guard").open("a+b") as guard:
        deadline = time.monotonic() + OPERATION_WAIT_SECONDS
        while True:
            try:
                _lock_guard_byte(guard, True)
                break
            except OSError as exc:
                if exc.errno not in (errno.EACCES, errno.EAGAIN, errno.EDEADLK):
                    raise
                if time.monotonic() >= deadline:
                    raise ValueError("ANOTHER_OPERATION_ACTIVE: 当前有其他读写操作正在进行，请稍后重试") from exc
                time.sleep(0.05)
        try:
            marker = space / ".dsh-operation.lock"
            deadline = time.monotonic() + OPERATION_WAIT_SECONDS
            while True:
                try:
                    marker.mkdir(exist_ok=True)
                    break
                except FileExistsError as exc:
                    try:
                        info = marker.lstat()
                        import stat
                        if (
                            stat.S_ISREG(info.st_mode)
                            and info.st_size == 0
                            and time.time() - info.st_mtime >= LEGACY_LOCK_STALE_SECONDS
                        ):
                            marker.rename(marker.with_name(f"{marker.name}.recovered-{uuid.uuid4().hex}"))
                            continue
                    except FileNotFoundError:
                        continue
                    if time.monotonic() >= deadline:
                        raise ValueError("ANOTHER_OPERATION_ACTIVE: 检测到旧版锁标记，请等待或关闭旧版客户端") from exc
                    time.sleep(0.05)
            try:
                yield
            finally:
                try:
                    marker.rmdir()
                except OSError:
                    pass
        finally:
            _lock_guard_byte(guard, False)


def _parse_iso(value: str | None) -> datetime | None:
    if not value:
        return None
    try:
        dt = datetime.fromisoformat(str(value).replace("Z", "+00:00"))
        return dt if dt.tzinfo else dt.replace(tzinfo=timezone.utc)
    except ValueError:
        return None


def _lease_info(space: Path) -> dict:
    user_editing_path = space / "user-editing.json"
    user_editing = user_editing_path.is_file()
    consumer = read_json_safe(space / "consumer.json", {}) if space.is_dir() else {}
    if not isinstance(consumer, dict):
        consumer = {}
    expiry = _parse_iso(consumer.get("expires_at"))
    now = datetime.now(timezone.utc)
    consumer_active = bool(consumer.get("active")) and expiry is not None and expiry > now
    consumer_busy = bool(consumer.get("busy")) and consumer_active

    if user_editing:
        owner = "user"
    elif consumer_active:
        owner = "ai"
    else:
        owner = "none"

    return {
        "owner": owner,
        "user_editing": user_editing,
        "consumer_active": consumer_active,
        "consumer_busy": consumer_busy,
        "consumer_session": consumer.get("session") if consumer_active else None,
        "expires_at": consumer.get("expires_at"),
        "updated_at": consumer.get("updated_at"),
    }


def _normalize_rect(raw: object) -> dict | None:
    if not isinstance(raw, dict):
        return None
    try:
        x = float(raw["x"])
        y = float(raw["y"])
        w = float(raw["w"])
        h = float(raw["h"])
    except (KeyError, TypeError, ValueError):
        return None
    if w <= 0 or h <= 0:
        return None
    return {"x": round(x, 4), "y": round(y, 4), "w": round(w, 4), "h": round(h, 4)}


def _delivery_state_map(space: Path) -> dict[str, dict]:
    out: dict[str, dict] = {}
    d_dir = space / "delivery"
    if not d_dir.is_dir():
        return out
    for df in d_dir.glob("*.json"):
        doc = read_json_safe(df, None)
        if isinstance(doc, dict) and doc.get("feedback_id"):
            out[str(doc["feedback_id"])] = doc
    return out


def _image_path(image) -> str:
    # Read both legacy desktop strings and Unity's immutable image descriptor.
    return str((image.get("path") if isinstance(image, dict) else image) or "").strip()


def _normalize_feedback(entry: dict, allowlist: MediaAllowlist, delivery_map: dict[str, dict]) -> dict:
    fid = str(entry.get("id") or "")
    img_raw = _image_path(entry.get("image"))
    img_url = None
    if img_raw:
        img_path = Path(img_raw)
        if img_path.is_file():
            allowlist.add_root(img_path.parent)
            img_url = _media_url(img_path)

    route = entry.get("model_route") if isinstance(entry.get("model_route"), dict) else {}
    host = str(entry.get("host") or route.get("type") or route.get("name") or "codex").lower()
    delivery = delivery_map.get(fid)
    delivery_state = str(delivery.get("state")) if isinstance(delivery, dict) and delivery.get("state") else None

    return {
        "id": fid,
        "status": str(entry.get("status") or "unknown"),
        "category": str(entry.get("category") or "general"),
        "message": str(entry.get("message") or ""),
        "reply": str(entry.get("reply") or ""),
        "candidate": entry.get("candidate"),
        "target": entry.get("target"),
        "created_at": str(entry.get("created_at") or ""),
        "updated_at": str(entry.get("updated_at") or ""),
        "host": host,
        "fit_mode": str(entry.get("fit_mode") or "from_request"),
        "rect": _normalize_rect(entry.get("rect")),
        "pixel_rect": _normalize_rect(entry.get("pixel_rect")),
        "image": img_raw or None,
        "image_url": img_url,
        "selected_resources": list(entry.get("selected_resources") or []) if isinstance(entry.get("selected_resources"), list) else [],
        "selected_product_references": (
            list(entry.get("selected_product_references") or [])
            if isinstance(entry.get("selected_product_references"), list)
            else []
        ),
        "notice": entry.get("notice"),
        "execution_started": bool(entry.get("execution_started", False)),
        "stale_relative_to_current": bool(entry.get("stale_relative_to_current", False)),
        "delivery_state": delivery_state,
        "finish_check": entry.get("finish_check") if isinstance(entry.get("finish_check"), dict) else None,
    }


def _collect_screenshots(space: Path, allowlist: MediaAllowlist, feedback_entries: list[dict]) -> list[dict]:
    items: list[dict] = []
    seen: set[str] = set()

    def add_image(img_path: Path, kind: str, meta: dict | None = None) -> None:
        if not img_path.is_file() or img_path.suffix.lower() not in ALLOWED_IMAGE_EXTS:
            return
        resolved_key = str(img_path.resolve()).lower()
        if resolved_key in seen:
            return
        seen.add(resolved_key)
        allowlist.add_root(img_path.parent)
        try:
            st = img_path.stat()
            created = datetime.fromtimestamp(st.st_mtime, tz=timezone.utc).isoformat(timespec="seconds")
            size = st.st_size
        except OSError:
            created, size = "", 0
        row = {
            "id": hashlib.sha256(resolved_key.encode("utf-8")).hexdigest()[:12],
            "name": img_path.name,
            "path": str(img_path),
            "kind": kind,
            "url": _media_url(img_path),
            "created_at": created,
            "size_bytes": size,
        }
        if meta:
            if isinstance(meta.get("view"), dict):
                row["view"] = meta["view"]
            if isinstance(meta.get("controls"), dict):
                row["controls"] = meta["controls"]
        items.append(row)

    ev_dir = space / "preview-evidence"
    if ev_dir.is_dir():
        allowlist.add_root(ev_dir)
        for p in sorted(ev_dir.iterdir(), key=lambda x: x.stat().st_mtime if x.is_file() else 0, reverse=True):
            if p.is_file() and p.suffix.lower() in ALLOWED_IMAGE_EXTS:
                meta = read_json_safe(p.with_suffix(".json"), None)
                add_image(p, "preview", meta if isinstance(meta, dict) else None)

    drafts_dir = space / "drafts"
    if drafts_dir.is_dir():
        allowlist.add_root(drafts_dir)
        for p in sorted(drafts_dir.iterdir(), key=lambda x: x.stat().st_mtime if x.is_file() else 0, reverse=True):
            if p.is_file() and p.suffix.lower() in ALLOWED_IMAGE_EXTS:
                add_image(p, "draft")

    for fb in feedback_entries:
        if fb.get("image"):
            add_image(Path(fb["image"]), "feedback")

    items.sort(key=lambda x: x.get("created_at") or "", reverse=True)
    return items[:120]


def get_workbench_state(project_path: str | None, allowlist: MediaAllowlist) -> dict:
    if not project_path:
        return {
            "project_path": None,
            "binding_hash": None,
            "space_exists": False,
            "lease": {
                "owner": "none",
                "user_editing": False,
                "consumer_active": False,
                "consumer_busy": False,
                "consumer_session": None,
                "expires_at": None,
                "updated_at": None,
            },
            "finish_check": None,
            "screenshots": [],
            "feedback": [],
            "fit_modes": FIT_MODES,
        }

    space = resolve_workbench_space(project_path)
    delivery_map = _delivery_state_map(space) if space.is_dir() else {}
    feedback_list: list[dict] = []
    fb_dir = space / "feedback"
    if fb_dir.is_dir():
        for fp in sorted(fb_dir.glob("*.json"), key=lambda x: x.stat().st_mtime, reverse=True):
            doc = read_json_safe(fp, None)
            if isinstance(doc, dict):
                feedback_list.append(_normalize_feedback(doc, allowlist, delivery_map))
    feedback_list.sort(key=lambda x: x.get("created_at") or "", reverse=True)

    finish_check = read_json_safe(space / "finish-check.json", None) if space.is_dir() else None
    if not isinstance(finish_check, dict):
        finish_check = None

    screenshots = _collect_screenshots(space, allowlist, feedback_list) if space.is_dir() else []

    return {
        "project_path": str(Path(project_path)),
        "binding_hash": space.name,
        "space_exists": space.is_dir(),
        "lease": _lease_info(space),
        "finish_check": finish_check,
        "screenshots": screenshots,
        "feedback": feedback_list,
        "fit_modes": FIT_MODES,
    }


def set_lease(project_path: str, action: str) -> dict:
    if not project_path:
        raise ValueError("请先选择或注册一个 Unity 工程")
    if action not in ("takeover", "return_ai", "force_release"):
        raise ValueError(f"不支持的接管操作: {action}")
    space = resolve_workbench_space(project_path)
    with operation_lock(space):
        editing_file = space / "user-editing.json"
        consumer_file = space / "consumer.json"
        now = utc_now_iso()
        if action == "takeover":
            atomic_write_json(editing_file, {
                "owner": "user",
                "source": "desktop_app",
                "updated_at": now,
                "project_path": str(Path(project_path)),
            })
            if consumer_file.is_file():
                cur = read_json_safe(consumer_file, {}) or {}
                if isinstance(cur, dict):
                    if _lease_info(space)["consumer_busy"]:
                        limit = datetime.now(timezone.utc) + timedelta(seconds=60)
                        cur["expires_at"] = min(_parse_iso(cur["expires_at"]), limit).isoformat()
                    else:
                        cur.update(active=False, busy=False, updated_at=now, expires_at=now)
                    atomic_write_json(consumer_file, cur)
        elif action == "return_ai":
            editing_file.unlink(missing_ok=True)
        elif action == "force_release":
            atomic_write_json(editing_file, {"owner": "user", "updated_at": now,
                                            "source": "desktop_app", "project_path": project_path})
            cur = read_json_safe(consumer_file, {}) or {}
            if not isinstance(cur, dict):
                cur = {}
            cur.update(active=False, busy=False, updated_at=now, expires_at=now)
            atomic_write_json(consumer_file, cur)
    return {"lease": _lease_info(space)}


def _sniff_image_ext(data: bytes) -> str:
    if data.startswith(b"\x89PNG\r\n\x1a\n"):
        return ".png"
    if data.startswith(b"\xff\xd8\xff"):
        return ".jpg"
    if data.startswith(b"RIFF") and data[8:12] == b"WEBP":
        return ".webp"
    if data.startswith((b"GIF87a", b"GIF89a")):
        return ".gif"
    if data.startswith(b"BM"):
        return ".bmp"
    raise ValueError("不支持的图片格式（仅支持 PNG / JPEG / WebP / GIF / BMP）")


def import_screenshot(
    project_path: str,
    allowlist: MediaAllowlist,
    *,
    source_path: str | None = None,
    data_url: str | None = None,
    image_bytes: bytes | None = None,
    title: str | None = None,
) -> dict:
    if not project_path:
        raise ValueError("请先选择或注册一个 Unity 工程")
    space = resolve_workbench_space(project_path)
    drafts_dir = space / "drafts"
    drafts_dir.mkdir(parents=True, exist_ok=True)

    if image_bytes is not None:
        raw = bytes(image_bytes)
    elif data_url:
        match = re.match(r"^data:image/[a-zA-Z0-9.+-]+;base64,(.+)$", data_url.strip(), re.S)
        if not match:
            raise ValueError("无效的图片 data URL")
        raw = base64.b64decode(match.group(1), validate=True)
    elif source_path:
        src = Path(source_path)
        if not src.is_file():
            raise FileNotFoundError(f"图片文件不存在: {src}")
        if src.stat().st_size > MAX_IMAGE_BYTES:
            raise ValueError("图片超过 12 MiB 限制")
        raw = src.read_bytes()
    else:
        raise ValueError("必须提供 image_bytes、source_path 或 data_url")

    if len(raw) > MAX_IMAGE_BYTES:
        raise ValueError("图片超过 12 MiB 限制")
    ext = _sniff_image_ext(raw)
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S")
    safe_title = re.sub(r"[^A-Za-z0-9_\u4e00-\u9fff-]+", "_", (title or "shot").strip())[:24].strip("_") or "shot"
    dest = drafts_dir / f"{stamp}-{safe_title}-{uuid.uuid4().hex[:8]}{ext}"
    dest.write_bytes(raw)
    allowlist.add_root(drafts_dir)

    return {
        "screenshot": {
            "id": hashlib.sha256(str(dest.resolve()).lower().encode("utf-8")).hexdigest()[:12],
            "name": dest.name,
            "path": str(dest),
            "kind": "draft",
            "url": _media_url(dest),
            "created_at": utc_now_iso(),
            "size_bytes": len(raw),
        }
    }


def build_handoff_text(entry: dict, host: str) -> str:
    host_key = (host or "codex").lower()
    host_label = {"codex": "Codex", "dsh": "DSH", "antigravity": "Antigravity"}.get(host_key, host_key)
    fit_label = next((m["label"] for m in FIT_MODES if m["id"] == entry.get("fit_mode")), "按本次需求")
    lines = [
        f"请处理以下 Avatar Workbench 改模需求（宿主：{host_label}）：",
        f"- 工程路径：{entry.get('project_path') or ''}",
        f"- 任务文件：{entry.get('task_path') or '使用 Unity 当前任务'}",
        "请先用 context_select 确认工程和任务，再用 feedback_read 读取以下反馈。手动接管期间暂停写入。",
        f"- 反馈 ID：{entry.get('id') or ''}",
        f"- 拟合模式：{fit_label} ({entry.get('fit_mode') or 'from_request'})",
    ]
    if entry.get("image"):
        lines.append(f"- 参考截图：{_image_path(entry['image'])}")
    if entry.get("rect"):
        r = entry["rect"]
        lines.append(f"- 圈选区域（归一化）：x={r['x']}, y={r['y']}, w={r['w']}, h={r['h']}")
    if entry.get("pixel_rect"):
        pr = entry["pixel_rect"]
        lines.append(f"- 圈选区域（像素）：x={pr['x']}, y={pr['y']}, w={pr['w']}, h={pr['h']}")
    resources = entry.get("selected_resources") or []
    if resources:
        names = [str(r.get("name") or r.get("path") or r.get("id")) for r in resources[:12]]
        lines.append("- 已选素材：" + "、".join(names))
    refs = entry.get("selected_product_references") or []
    if refs:
        pnames = [str(r.get("name") or r.get("id") or r.get("url")) for r in refs[:12]]
        lines.append("- Booth 参考：" + "、".join(pnames))
    lines.extend(["", "具体需求：", str(entry.get("message") or "").strip()])
    return "\n".join(lines)


def create_feedback(
    project_path: str,
    allowlist: MediaAllowlist,
    *,
    message: str,
    host: str = "codex",
    fit_mode: str = "from_request",
    screenshot: str | None = None,
    rect: dict | None = None,
    pixel_rect: dict | None = None,
    selected_resources: list | None = None,
    selected_product_references: list | None = None,
) -> dict:
    if not project_path:
        raise ValueError("请先选择或注册一个 Unity 工程")
    msg = str(message or "").strip()
    if not msg:
        raise ValueError("请填写改模需求内容")
    if len(msg) > 8000:
        raise ValueError("需求文字请控制在 8000 字以内")
    host_key = str(host or "codex").lower()
    if host_key not in ("codex", "dsh", "antigravity"):
        host_key = "codex"
    if fit_mode not in FIT_MODE_IDS:
        fit_mode = "from_request"

    binding = resolve_binding(project_path)
    space = get_storage_root() / binding_namespace(str(binding))
    task = read_json_safe(binding, {})
    if not isinstance(task, dict):
        raise ValueError("当前任务文件无效，请在 Unity 中重新选择任务")
    if task.get("project") and (binding.parent / task["project"]).resolve() != Path(project_path).resolve():
        raise ValueError("当前任务属于其他 Unity 工程，请重新选择任务")
    fid = uuid.uuid4().hex
    now = utc_now_iso()
    norm_rect = _normalize_rect(rect)
    norm_pixel_rect = _normalize_rect(pixel_rect)
    res_list = list(selected_resources) if isinstance(selected_resources, list) else []
    prod_list = list(selected_product_references) if isinstance(selected_product_references, list) else []
    image = None
    if screenshot:
        path = Path(screenshot).resolve()
        if path.stat().st_size > 8 * 1024 * 1024:
            raise ValueError("反馈截图需小于 8 MiB，请先裁剪或压缩")
        pixels = path.read_bytes()
        ext = _sniff_image_ext(pixels)
        if ext not in (".jpg", ".jpeg", ".png"):
            raise ValueError("请将截图保存为 PNG 或 JPEG，再发送给客户端")
        if path.parent != (space / "drafts").resolve():
            path = Path(import_screenshot(project_path, allowlist, image_bytes=pixels)["screenshot"]["path"])
        image = {"path": str(path), "sha256": hashlib.sha256(pixels).hexdigest(), "bytes": len(pixels)}
    initial_status = {"dsh": "waiting_dsh", "antigravity": "waiting_antigravity"}.get(host_key, "received")

    entry = {
        "format": "avatar-ui-feedback-v1",
        "id": fid,
        "request_id": fid,
        "project_path": str(Path(project_path)),
        "task_id": task.get("task_id") or task.get("id"),
        "task_path": str(binding),
        "task_revision": task.get("revision"),
        "candidate": task.get("candidate"),
        "target": None,
        "snapshot_id": None,
        "resource_id": None,
        "category": "desktop_feedback",
        "message": msg,
        "reply": "",
        "status": initial_status,
        "host": host_key,
        "fit_mode": fit_mode,
        "model_route": {"name": host_key, "type": host_key, "workflow": "avatar-workbench-desktop"},
        "known_controls": {"status": "desktop_offline", "note": "从桌面工作台创建，待 Unity/宿主消费", "preview_output": None},
        "image": image,
        "rect": norm_rect,
        "pixel_rect": norm_pixel_rect,
        "selected_resources": res_list,
        "selected_product_references": prod_list,
        "selected_source_references": [],
        "notice": None,
        "consumer_session": None,
        "execution_started": False,
        "stale_relative_to_current": False,
        "created_at": now,
        "updated_at": now,
    }
    delivery = {
        "format": "avatar-ui-delivery-v1",
        "feedback_id": fid,
        "route": host_key,
        "state": initial_status,
        "pushed": False,
        "automatic_wakeup": False,
        "note": "已写入工作台收件箱，请复制交接指令发送给对应客户端。",
        "created_at": now,
    }

    with operation_lock(space):
        atomic_write_json(space / "feedback" / f"{fid}.json", entry)
        atomic_write_json(space / "delivery" / f"{fid}.json", delivery)

    normalized = _normalize_feedback(entry, allowlist, {fid: delivery})
    return {
        "entry": normalized,
        "handoff_text": build_handoff_text(entry, host_key),
        "delivery": delivery,
    }


def get_handoff(project_path: str, feedback_id: str, host: str | None = None) -> dict:
    if not project_path or not feedback_id:
        raise ValueError("缺少 project 或 feedback_id 参数")
    if not re.fullmatch(r"[A-Za-z0-9_-]{1,80}", feedback_id):
        raise ValueError("无效的 feedback_id")
    space = resolve_workbench_space(project_path)
    fp = space / "feedback" / f"{feedback_id}.json"
    entry = read_json_safe(fp, None)
    if not isinstance(entry, dict):
        raise FileNotFoundError(f"未找到反馈记录: {feedback_id}")
    chosen_host = (host or str(entry.get("host") or "codex")).lower()
    return {
        "feedback_id": feedback_id,
        "host": chosen_host,
        "handoff_text": build_handoff_text(entry, chosen_host),
    }


def export_feedback_zip(project_path: str, output_path: str) -> dict:
    if not project_path or not output_path:
        raise ValueError("必须提供 project_path 和 output_path")
    space = resolve_workbench_space(project_path)
    fb_dir = space / "feedback"
    out = Path(output_path)
    if out.suffix.lower() != ".zip":
        out = out.with_suffix(".zip")
    out.parent.mkdir(parents=True, exist_ok=True)
    count = 0
    seen_arc: set[str] = set()
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as zf:
        if fb_dir.is_dir():
            for fp in sorted(fb_dir.glob("*.json")):
                arc = f"feedback/{fp.name}"
                zf.write(fp, arc)
                seen_arc.add(arc)
                count += 1
                doc = read_json_safe(fp, {})
                if isinstance(doc, dict) and doc.get("image"):
                    ip = Path(_image_path(doc["image"]))
                    if ip.is_file():
                        try:
                            if ip.resolve().is_relative_to(space.resolve()):
                                iarc = f"images/{ip.name}"
                                if iarc not in seen_arc:
                                    zf.write(ip, iarc)
                                    seen_arc.add(iarc)
                        except OSError:
                            pass
    return {"output_path": str(out), "count": count, "bytes": out.stat().st_size}
