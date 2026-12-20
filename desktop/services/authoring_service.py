"""Read-only inspector for Assets/AvatarWorkbenchAuthor/ manifests, FitReports, and snapshots."""
from __future__ import annotations

from datetime import datetime, timezone
import hashlib
from pathlib import Path
from urllib.parse import quote

from .paths import (
    ALLOWED_IMAGE_EXTS,
    MediaAllowlist,
    is_unity_running,
    read_json_safe,
    resolve_workbench_space,
)


def _media_url(path: Path) -> str:
    return "/api/media?path=" + quote(str(path), safe="")


def _iso_mtime(path: Path) -> str:
    try:
        return datetime.fromtimestamp(path.stat().st_mtime, tz=timezone.utc).isoformat(timespec="seconds")
    except OSError:
        return ""


def _snapshot_kind(name: str) -> str:
    low = name.lower()
    if any(k in low for k in ("before", "source", "orig", "src", "旧", "前")):
        return "before"
    if any(k in low for k in ("after", "candidate", "built", "result", "new", "新", "后")):
        return "after"
    return "evidence"


def _normalize_part(part: dict) -> dict:
    return {
        "path": str(part.get("path") or ""),
        "source_mesh": str(part.get("sourceMesh") or part.get("source_mesh") or ""),
        "summary": str(part.get("summary") or ""),
        "before": int(part.get("before", -1)) if part.get("before") is not None else -1,
        "after": int(part.get("after", -1)) if part.get("after") is not None else -1,
        "built_before": list(part["builtBefore"]) if isinstance(part.get("builtBefore"), list) else None,
        "built_after": list(part["builtAfter"]) if isinstance(part.get("builtAfter"), list) else None,
        "built_correction": bool(part.get("builtCorrection", False)),
        "turned": int(part.get("turned") or 0),
        "collapsed": int(part.get("collapsed") or 0),
        "shape_count": int(part.get("shapeCount") or 0),
        "target_bone_slots": int(part.get("targetBoneSlots") or 0),
        "garment_bone_slots": int(part.get("garmentBoneSlots") or 0),
        "hand_restored_vertices": int(part.get("handRestoredVertices") or 0),
        "needs_review": bool(part.get("needsReview", False)),
        "recheck_pose": bool(part.get("recheckPose", False)),
        "hand_checks": list(part.get("handChecks") or []) if isinstance(part.get("handChecks"), list) else [],
        "original_layer_contacts": (
            list(part.get("originalLayerContacts") or [])
            if isinstance(part.get("originalLayerContacts"), list)
            else []
        ),
    }


def get_authoring_overview(project_path: str | None, allowlist: MediaAllowlist) -> dict:
    if not project_path:
        return {
            "project_path": None,
            "author_root_exists": False,
            "unity_running": False,
            "capability_note": (
                "离线复核模式：此处仅只读展示作者工程清单、FitReport 穿插指标与前后对比截图。"
                "跨本体网格适配、MochiFitter 官方转换、NDMF / VRChat SDK 构建及实时渲染必须在 Unity 2022.3 + VRChat SDK 中执行。"
            ),
            "manifests": [],
            "fit_reports": [],
            "snapshots": [],
            "finish_check": None,
        }

    proj = Path(project_path)
    unity_running = is_unity_running(proj)
    author_root = proj / "Assets" / "AvatarWorkbenchAuthor"
    manifests: list[dict] = []
    fit_reports: list[dict] = []
    snapshots: list[dict] = []
    seen_snaps: set[str] = set()

    if author_root.is_dir():
        allowlist.add_root(author_root)
        # Manifests under Projects/*/*.json
        projects_dir = author_root / "Projects"
        if projects_dir.is_dir():
            for mf in sorted(projects_dir.rglob("*.json")):
                doc = read_json_safe(mf, None)
                if not isinstance(doc, dict):
                    continue
                if mf.name.lower() == "fitreport.json":
                    continue
                manifests.append({
                    "path": str(mf),
                    "name": str(doc.get("name") or doc.get("displayName") or mf.stem),
                    "source_avatar": str(doc.get("sourceAvatar") or doc.get("source_avatar") or ""),
                    "target_avatar": str(doc.get("targetAvatar") or doc.get("target_avatar") or ""),
                    "created_at": str(doc.get("createdAt") or doc.get("created_at") or _iso_mtime(mf)),
                    "summary": str(doc.get("summary") or doc.get("note") or ""),
                    "raw_keys": sorted(doc.keys()),
                })

        # FitReports under GarmentFits/ (or anywhere inside author_root)
        for rf in sorted(author_root.rglob("*.json")):
            if rf.name.lower() != "fitreport.json" and "fitreport" not in rf.name.lower():
                continue
            doc = read_json_safe(rf, None)
            if not isinstance(doc, dict):
                continue
            parts_raw = doc.get("parts") if isinstance(doc.get("parts"), list) else []
            parts = [_normalize_part(p) for p in parts_raw if isinstance(p, dict)]
            rid = hashlib.sha256(str(rf).encode("utf-8")).hexdigest()[:12]
            fit_reports.append({
                "id": rid,
                "path": str(rf),
                "name": f"{doc.get('garment') or rf.parent.name}",
                "status": str(doc.get("status") or "unknown"),
                "version": int(doc.get("version") or 0),
                "source_avatar": str(doc.get("sourceAvatar") or ""),
                "target_avatar": str(doc.get("targetAvatar") or ""),
                "garment": str(doc.get("garment") or rf.parent.name),
                "source_body": str(doc.get("sourceBody") or ""),
                "target_body": str(doc.get("targetBody") or ""),
                "preview": str(doc.get("preview") or ""),
                "menu_mode": str(doc.get("menuMode") or ""),
                "menu_label": str(doc.get("menuLabel") or ""),
                "built_menu_verified": bool(doc.get("builtMenuVerified", False)),
                "physics_references": int(doc.get("physicsReferences") or 0),
                "rebound_physics_references": int(doc.get("reboundPhysicsReferences") or 0),
                "physics_menu_managed": int(doc.get("physicsMenuManaged") or 0),
                "physics_menu_review": int(doc.get("physicsMenuReview") or 0),
                "needs_review_count": sum(1 for p in parts if p["needs_review"]),
                "notes": [str(x) for x in (doc.get("notes") or [])] if isinstance(doc.get("notes"), list) else [],
                "parts": parts,
                "source_wear_rules": list(doc.get("sourceWearRules") or []) if isinstance(doc.get("sourceWearRules"), list) else [],
                "source_body_weights": list(doc.get("sourceBodyWeights") or []) if isinstance(doc.get("sourceBodyWeights"), list) else [],
            })

        for img in sorted(author_root.rglob("*"), key=lambda p: p.stat().st_mtime if p.is_file() else 0, reverse=True):
            if not img.is_file() or img.suffix.lower() not in ALLOWED_IMAGE_EXTS:
                continue
            key = str(img.resolve()).lower()
            if key in seen_snaps:
                continue
            seen_snaps.add(key)
            snapshots.append({
                "id": hashlib.sha256(key.encode("utf-8")).hexdigest()[:12],
                "name": img.name,
                "label": img.stem,
                "path": str(img),
                "url": _media_url(img),
                "kind": _snapshot_kind(img.name),
                "created_at": _iso_mtime(img),
            })

    # Include preview-evidence & finish-check from Workbench storage space
    space = resolve_workbench_space(project_path)
    finish_check = None
    if space.is_dir():
        fc_doc = read_json_safe(space / "finish-check.json", None)
        if isinstance(fc_doc, dict):
            finish_check = fc_doc
        ev_dir = space / "preview-evidence"
        if ev_dir.is_dir():
            allowlist.add_root(ev_dir)
            ev_imgs = sorted(
                (p for p in ev_dir.iterdir() if p.is_file() and p.suffix.lower() in ALLOWED_IMAGE_EXTS),
                key=lambda p: p.stat().st_mtime,
                reverse=True,
            )[:40]
            for img in ev_imgs:
                key = str(img.resolve()).lower()
                if key in seen_snaps:
                    continue
                seen_snaps.add(key)
                snapshots.append({
                    "id": hashlib.sha256(key.encode("utf-8")).hexdigest()[:12],
                    "name": img.name,
                    "label": f"预览证据 · {img.stem}",
                    "path": str(img),
                    "url": _media_url(img),
                    "kind": _snapshot_kind(img.name),
                    "created_at": _iso_mtime(img),
                })

    return {
        "project_path": str(proj),
        "author_root_exists": author_root.is_dir(),
        "unity_running": unity_running,
        "capability_note": (
            "离线复核模式：此处只读展示作者工程清单、FitReport 穿插指标与前后对比截图。"
            "跨本体网格适配、MochiFitter 官方转换、NDMF / VRChat SDK 构建及实时渲染均须在 Unity 2022.3 + VRChat SDK 中执行。"
        ),
        "manifests": manifests,
        "fit_reports": fit_reports,
        "snapshots": snapshots[:80],
        "finish_check": finish_check,
    }
