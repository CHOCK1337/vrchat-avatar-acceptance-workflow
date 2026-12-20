"""Local VRChat asset catalog scanner and read-only inspector (.unitypackage/.prefab/image/mesh)."""
from __future__ import annotations

from datetime import datetime, timezone
import hashlib
import os
from pathlib import Path
import re
import struct
import tarfile
from urllib.parse import quote

from .paths import (
    ALLOWED_IMAGE_EXTS,
    MediaAllowlist,
    atomic_write_json,
    get_desktop_data_root,
    get_editor_dir,
    normalize_path_key,
    read_json_safe,
    utc_now_iso,
)

# Exact order matching WorkbenchCategories.cs
CATEGORY_ORDER = [
    "素体", "衣服", "头发", "配饰", "道具", "材质",
    "面捕", "插件", "动作", "音效", "字体", "其他", "未分类",
]
ALL_CATEGORIES = ["全部", *CATEGORY_ORDER]

SCAN_EXTS = {
    ".unitypackage": ("unitypackage", "unitypackage"),
    ".obj": ("mesh", "mesh"),
    ".fbx": ("mesh", "mesh"),
    ".prefab": ("prefab", "prefab"),
    ".mat": ("material", "info"),
    ".unity": ("other", "info"),
    **{ext: ("image", "image") for ext in ALLOWED_IMAGE_EXTS},
}

_CATEGORY_ALIASES = {
    "": "未分类", "未分类": "未分类", "unknown": "未分类",
    "avatar": "素体", "base": "素体", "avatar base": "素体", "3dキャラクター": "素体", "3d character": "素体", "素体": "素体",
    "clothes": "衣服", "clothing": "衣服", "outfit": "衣服", "衣装": "衣服", "服装": "衣服", "3d衣装": "衣服", "3d clothing": "衣服", "衣服": "衣服",
    "hair": "头发", "hair style": "头发", "发型": "头发", "髪型": "头发", "頭髪": "头发", "头发": "头发",
    "accessory": "配饰", "accessories": "配饰", "饰品": "配饰", "装饰": "配饰", "3d装飾品": "配饰", "3d accessory": "配饰", "配饰": "配饰",
    "prop": "道具", "props": "道具", "gimmick": "道具", "3d小道具": "道具", "3d prop": "道具", "道具": "道具",
    "material": "材质", "texture": "材质", "makeup": "材质", "skin": "材质", "妆容": "材质", "皮肤": "材质",
    "贴图": "材质", "纹理": "材质", "3dテクスチャ": "材质", "3d texture": "材质", "材质": "材质",
    "face tracking": "面捕", "facetracking": "面捕", "面捕": "面捕",
    "plugin": "插件", "tool": "插件", "tools": "插件", "工具": "插件", "插件": "插件",
    "animation": "动作", "pose": "动作", "姿势": "动作", "表情": "动作", "动作": "动作",
    "audio": "音效", "sound": "音效", "音声": "音效", "音效": "音效",
    "font": "字体", "字体": "字体",
    "other": "其他", "others": "其他", "その他": "其他", "其他": "其他",
}

_INFER_RULES = [
    ("面捕", re.compile(r"面捕|face[ _-]?tracking", re.I)),
    ("头发", re.compile(r"发型|髪型|ヘア|(?<![a-z])hair(?![a-z])", re.I)),
    ("衣服", re.compile(r"衣服|衣装|服装|ワンピース|(?<![a-z])(?:dress|outfit|clothing|skirt|coat|jacket|shirt|uniform)(?![a-z])", re.I)),
    ("材质", re.compile(r"妆容|贴图|纹理|メイク|(?<![a-z])(?:makeup|texture|matcap|shader)(?![a-z])", re.I)),
    ("配饰", re.compile(r"配饰|饰品|アクセサリー|(?<![a-z])(?:accessor(?:y|ies)|hat|glasses|ribbon|earring|choker)(?![a-z])", re.I)),
    ("道具", re.compile(r"道具|ギミック|(?<![a-z])(?:prop|gimmick)(?![a-z])", re.I)),
    ("插件", re.compile(r"插件|(?<![a-z])plugin(?![a-z])", re.I)),
    ("动作", re.compile(r"动作|姿势|(?<![a-z])(?:animation|pose|emote)(?![a-z])", re.I)),
    ("音效", re.compile(r"音效|効果音|(?<![a-z])sfx(?![a-z])", re.I)),
    ("素体", re.compile(r"素体|オリジナル\s*3dモデル|(?<![a-z])avatar[ _-]?base(?![a-z])", re.I)),
]

_KNOWN_BASE_HINTS = [
    "Manuka", "Shinano", "Lime", "Kikyo", "Selestia", "Rindo", "Karin",
    "Chiffon", "Mafuyu", "Moe", "Rurune", "Milltina", "Kipfel", "Chocolat", "Maya",
]

_COMPANION_COVER_NAMES = ("preview.png", "cover.png", "thumb.png", "thumbnail.png", "preview.jpg", "cover.jpg")
_SKIP_SCAN_DIRS = {".git", "Library", "Temp", "Obj", "Logs", "__pycache__", "node_modules"}


def normalize_category(raw: str | None) -> str:
    val = str(raw or "").strip()
    mapped = _CATEGORY_ALIASES.get(val.lower())
    if mapped:
        return mapped
    return val[:48] if val else "未分类"


def infer_category(name: str, kind: str, declared: str | None = None) -> str:
    if declared and str(declared).strip():
        return normalize_category(declared)
    if kind == "plugin":
        return "插件"
    for cat, regex in _INFER_RULES:
        if regex.search(name or ""):
            return cat
    return "未分类"


def infer_bases(text: str) -> list[str]:
    found: list[str] = []
    for base in _KNOWN_BASE_HINTS:
        if re.search(rf"(?<![a-z]){re.escape(base)}(?![a-z])", text, re.I):
            found.append(base)
    return found


def _media_url(path: Path) -> str:
    return "/api/media?path=" + quote(str(path), safe="")


def _library_path() -> Path:
    return get_desktop_data_root() / "library.json"


def _load_library() -> dict:
    doc = read_json_safe(_library_path(), None)
    if isinstance(doc, dict) and isinstance(doc.get("directories"), list) and isinstance(doc.get("items"), list):
        return doc
    return {"format": "avatar-workbench-desktop-library-v1", "directories": [], "items": []}


def _save_library(doc: dict) -> None:
    atomic_write_json(_library_path(), doc)


def _find_companion_thumbnail(asset_path: Path) -> Path | None:
    if asset_path.suffix.lower() in ALLOWED_IMAGE_EXTS:
        return asset_path
    parent = asset_path.parent
    stem_low = asset_path.stem.lower()
    for ext in (".png", ".jpg", ".jpeg", ".webp"):
        exact = parent / (asset_path.stem + ext)
        if exact.is_file():
            return exact
    for cname in _COMPANION_COVER_NAMES:
        cand = parent / cname
        if cand.is_file():
            return cand
    try:
        for sib in parent.iterdir():
            if sib.is_file() and sib.suffix.lower() in ALLOWED_IMAGE_EXTS and stem_low in sib.stem.lower():
                return sib
    except OSError:
        pass
    return None


def _item_id(path_str: str) -> str:
    return hashlib.sha256(normalize_path_key(path_str).encode("utf-8")).hexdigest()[:16]


def scan_directory(directory_path: str, allowlist: MediaAllowlist, *, recursive: bool = True, max_items: int = 2000) -> dict:
    root = Path(directory_path)
    if not root.is_dir():
        raise FileNotFoundError(f"目录不存在: {root}")
    root_resolved = root.resolve()
    allowlist.add_root(root_resolved)
    dir_id = _item_id(str(root_resolved))
    scanned_items: list[dict] = []

    walker = os.walk(root_resolved) if recursive else [(str(root_resolved), [], [e.name for e in root_resolved.iterdir() if e.is_file()])]
    for folder, dirs, files in walker:
        dirs[:] = [d for d in sorted(dirs) if d not in _SKIP_SCAN_DIRS]
        for fname in sorted(files):
            if len(scanned_items) >= max_items:
                break
            fp = Path(folder) / fname
            ext = fp.suffix.lower()
            spec = SCAN_EXTS.get(ext)
            if not spec:
                continue
            kind, preview_kind = spec
            try:
                st = fp.stat()
                size_bytes = st.st_size
                mtime = datetime.fromtimestamp(st.st_mtime, tz=timezone.utc).isoformat(timespec="seconds")
            except OSError:
                continue
            thumb = _find_companion_thumbnail(fp)
            if thumb is None and ext == ".unitypackage" and size_bytes <= 256 * 1024 * 1024:
                thumb = _extract_first_unitypackage_preview(fp, size_bytes, st.st_mtime, allowlist)
            if thumb:
                allowlist.add_root(thumb.parent)
            rel_hint = str(fp.relative_to(root_resolved))
            scanned_items.append({
                "id": _item_id(str(fp)),
                "name": fp.name,
                "path": str(fp),
                "kind": kind,
                "ext": ext,
                "category": infer_category(rel_hint, kind),
                "bases": infer_bases(rel_hint),
                "size_bytes": size_bytes,
                "mtime": mtime,
                "thumbnail_path": str(thumb) if thumb else None,
                "preview_kind": preview_kind,
                "source_id": dir_id,
                "source_name": root_resolved.name or str(root_resolved),
                "origin_source": "desktop_scan",
                "note": rel_hint if rel_hint != fp.name else "",
            })

    now = utc_now_iso()
    lib = _load_library()
    dir_rec = {
        "id": dir_id,
        "path": str(root_resolved),
        "name": root_resolved.name or str(root_resolved),
        "count": len(scanned_items),
        "origin": "desktop",
        "scanned_at": now,
    }
    lib["directories"] = [d for d in lib["directories"] if d.get("id") != dir_id]
    lib["directories"].append(dir_rec)
    lib["items"] = [it for it in lib["items"] if it.get("source_id") != dir_id]
    lib["items"].extend(scanned_items)
    _save_library(lib)

    return {
        "directory": dir_rec,
        "added_items": len(scanned_items),
        "total_items": len(lib["items"]),
    }


def remove_directory(directory_id: str) -> dict:
    lib = _load_library()
    before = len(lib["directories"])
    lib["directories"] = [d for d in lib["directories"] if d.get("id") != directory_id]
    if len(lib["directories"]) == before:
        raise FileNotFoundError(f"未找到目录 ID: {directory_id}")
    lib["items"] = [it for it in lib["items"] if it.get("source_id") != directory_id]
    _save_library(lib)
    return {"removed": True, "directory_id": directory_id, "total_items": len(lib["items"])}


def _load_sources_json_items(project_path: str | None, allowlist: MediaAllowlist) -> tuple[list[dict], list[dict]]:
    if not project_path:
        return [], []
    ed_dir = get_editor_dir(project_path)
    src_doc = read_json_safe(ed_dir / "sources.json", None)
    if not isinstance(src_doc, dict):
        return [], []

    dirs_out: list[dict] = []
    items_out: list[dict] = []
    for entry in (src_doc.get("directories") or []):
        if not isinstance(entry, dict):
            continue
        dpath = str(entry.get("path") or "").strip()
        if not dpath:
            continue
        did = str(entry.get("id") or _item_id(dpath))
        dname = str(entry.get("name") or Path(dpath).name or dpath)
        dirs_out.append({
            "id": did,
            "path": dpath,
            "name": dname,
            "count": 0,
            "origin": "sources_json",
        })
        if Path(dpath).is_dir():
            allowlist.add_root(dpath)

    for ref in (src_doc.get("references") or []):
        if not isinstance(ref, dict):
            continue
        rpath = str(ref.get("path") or "").strip()
        rname = str(ref.get("name") or (Path(rpath).name if rpath else "引用素材"))
        ext = Path(rpath).suffix.lower() if rpath else ""
        spec = SCAN_EXTS.get(ext, ("other", "info"))
        kind, preview_kind = str(ref.get("kind") or spec[0]), spec[1]
        thumb = str(ref.get("thumbnail") or "").strip() or None
        if thumb and Path(thumb).is_file():
            allowlist.add_root(Path(thumb).parent)
        else:
            thumb = None
        if rpath and Path(rpath).is_file():
            allowlist.add_root(Path(rpath).parent)
        items_out.append({
            "id": str(ref.get("id") or _item_id(rpath or rname)),
            "name": rname,
            "path": rpath,
            "kind": kind,
            "ext": ext,
            "category": infer_category(rname, kind, ref.get("category")),
            "bases": list(ref.get("bases") or []) if isinstance(ref.get("bases"), list) else infer_bases(rname),
            "size_bytes": Path(rpath).stat().st_size if rpath and Path(rpath).is_file() else 0,
            "mtime": "",
            "thumbnail_path": thumb,
            "preview_kind": preview_kind,
            "source_id": str(ref.get("source_id") or "sources_json"),
            "source_name": "工程引用 (sources.json)",
            "origin_source": str(ref.get("origin_source") or "sources_json"),
            "note": str(ref.get("note") or ""),
        })
    return dirs_out, items_out


def query_catalog(
    project_path: str | None,
    allowlist: MediaAllowlist,
    *,
    query: str = "",
    category: str = "",
    base: str = "",
    source_id: str = "",
    offset: int = 0,
    limit: int = 60,
) -> dict:
    lib = _load_library()
    directories: list[dict] = []
    for d in lib["directories"]:
        if d.get("path") and Path(d["path"]).is_dir():
            allowlist.add_root(d["path"])
        directories.append(dict(d))

    all_items: list[dict] = []
    seen_ids: set[str] = set()
    for it in lib["items"]:
        iid = str(it.get("id") or "")
        if iid in seen_ids:
            continue
        seen_ids.add(iid)
        thumb = it.get("thumbnail_path")
        row = dict(it)
        if thumb and Path(thumb).is_file():
            allowlist.add_root(Path(thumb).parent)
            row["thumbnail_url"] = _media_url(Path(thumb))
        else:
            row["thumbnail_url"] = None
        all_items.append(row)

    src_dirs, src_items = _load_sources_json_items(project_path, allowlist)
    existing_dir_ids = {d.get("id") for d in directories}
    for sd in src_dirs:
        if sd["id"] not in existing_dir_ids:
            directories.append(sd)
    for si in src_items:
        if si["id"] in seen_ids:
            continue
        seen_ids.add(si["id"])
        si["thumbnail_url"] = _media_url(Path(si["thumbnail_path"])) if si.get("thumbnail_path") else None
        all_items.append(si)

    # Aggregate counts & bases across all items before filtering
    category_counts: dict[str, int] = {cat: 0 for cat in ALL_CATEGORIES}
    category_counts["全部"] = len(all_items)
    base_set: set[str] = set()
    for it in all_items:
        cat = str(it.get("category") or "未分类")
        category_counts[cat] = category_counts.get(cat, 0) + 1
        for b in (it.get("bases") or []):
            if str(b).strip():
                base_set.add(str(b).strip())

    q = query.strip().lower()
    cat_filter = category.strip()
    if cat_filter == "全部":
        cat_filter = ""
    base_filter = base.strip().lower()
    src_filter = source_id.strip()

    filtered: list[dict] = []
    for it in all_items:
        if cat_filter and str(it.get("category") or "未分类") != cat_filter:
            continue
        if src_filter and str(it.get("source_id") or "") != src_filter:
            continue
        if base_filter:
            item_bases = [str(b).lower() for b in (it.get("bases") or [])]
            if base_filter not in item_bases and base_filter not in str(it.get("name") or "").lower():
                continue
        if q:
            hay = " ".join([
                str(it.get("name") or ""),
                str(it.get("path") or ""),
                str(it.get("category") or ""),
                str(it.get("note") or ""),
                " ".join(str(b) for b in (it.get("bases") or [])),
            ]).lower()
            if q not in hay:
                continue
        filtered.append(it)

    offset = max(0, int(offset))
    limit = max(1, min(200, int(limit)))
    return {
        "total": len(filtered),
        "offset": offset,
        "limit": limit,
        "categories": ALL_CATEGORIES,
        "category_counts": category_counts,
        "bases": sorted(base_set),
        "directories": directories,
        "items": filtered[offset:offset + limit],
    }


def _sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def _read_image_dims(data: bytes) -> tuple[int, int]:
    if data.startswith(b"\x89PNG\r\n\x1a\n") and len(data) >= 24 and data[12:16] == b"IHDR":
        return struct.unpack(">II", data[16:24])
    if data.startswith(b"\xff\xd8"):
        pos = 2
        while pos + 4 <= len(data):
            if data[pos] != 0xFF:
                break
            while pos < len(data) and data[pos] == 0xFF:
                pos += 1
            if pos >= len(data):
                break
            marker = data[pos]
            pos += 1
            if marker in (0xD8, 0xD9, 0x01) or 0xD0 <= marker <= 0xD7:
                continue
            if pos + 2 > len(data):
                break
            size = struct.unpack(">H", data[pos:pos + 2])[0]
            if marker in (0xC0, 0xC1, 0xC2, 0xC3) and size >= 8:
                h, w = struct.unpack(">HH", data[pos + 3:pos + 7])
                return w, h
            if marker == 0xDA:
                break
            pos += size
    if data.startswith((b"GIF87a", b"GIF89a")) and len(data) >= 10:
        return struct.unpack("<HH", data[6:10])
    if data.startswith(b"BM") and len(data) >= 26:
        w, h = struct.unpack("<ii", data[18:26])
        return abs(w), abs(h)
    return 0, 0


def _classify_asset_ext(rel_path: str) -> str:
    ext = Path(rel_path).suffix.lower()
    if ext == ".prefab":
        return "Prefabs"
    if ext in (".fbx", ".obj", ".mesh", ".asset"):
        return "Meshes" if ext in (".fbx", ".obj", ".mesh") else "Other"
    if ext == ".mat":
        return "Materials"
    if ext in (".png", ".jpg", ".jpeg", ".tga", ".psd", ".tif", ".tiff", ".webp", ".exr"):
        return "Textures"
    if ext in (".anim", ".controller", ".overridecontroller"):
        return "Animations"
    if ext in (".cs", ".dll", ".asmdef"):
        return "Scripts"
    if ext in (".shader", ".hlsl", ".cginc", ".shadergraph"):
        return "Shaders"
    return "Other"


def _extract_first_unitypackage_preview(path: Path, size_bytes: int, mtime: float, allowlist: MediaAllowlist) -> Path | None:
    """Eagerly extract the first valid PNG preview inside a .unitypackage for library cards."""
    try:
        key = _sha256_file(path)[:16] if size_bytes <= 64 * 1024 * 1024 else hashlib.sha256(
            f"{path}|{size_bytes}|{int(mtime)}".encode("utf-8")
        ).hexdigest()[:16]
        cache_dir = get_desktop_data_root() / "cache" / "unitypackage_previews" / key
        if cache_dir.is_dir():
            existing = next(iter(sorted(cache_dir.glob("*.png"))), None)
            if existing is not None and existing.is_file():
                allowlist.add_root(cache_dir)
                return existing
        with tarfile.open(path, "r:*") as tf:
            for member in tf.getmembers():
                if not member.isfile() or member.size <= 0 or member.size > 4 * 1024 * 1024:
                    continue
                parts = member.name.strip("./").split("/")
                if len(parts) < 2 or parts[-1] != "preview.png":
                    continue
                fobj = tf.extractfile(member)
                if not fobj:
                    continue
                data = fobj.read()
                if not data.startswith(b"\x89PNG\r\n\x1a\n"):
                    continue
                cache_dir.mkdir(parents=True, exist_ok=True)
                guid = re.sub(r"[^A-Za-z0-9_-]", "", parts[0])[:24] or "preview"
                out_file = cache_dir / f"{guid}.png"
                out_file.write_bytes(data)
                allowlist.add_root(cache_dir)
                return out_file
    except (tarfile.TarError, OSError, EOFError, ValueError):
        return None
    return None


def _inspect_unitypackage(path: Path, sha256: str, allowlist: MediaAllowlist) -> dict:
    breakdown = {k: 0 for k in ("Prefabs", "Meshes", "Materials", "Textures", "Animations", "Scripts", "Shaders", "Other")}
    asset_paths: list[str] = []
    preview_paths: list[str] = []
    entry_count = 0

    cache_dir = get_desktop_data_root() / "cache" / "unitypackage_previews" / sha256[:16]
    cache_dir.mkdir(parents=True, exist_ok=True)
    allowlist.add_root(cache_dir)

    with tarfile.open(path, "r:*") as tf:
        for member in tf.getmembers():
            entry_count += 1
            parts = member.name.strip("./").split("/")
            if len(parts) < 2 or not member.isfile():
                continue
            guid, leaf = parts[0], parts[-1]
            if leaf == "pathname":
                fobj = tf.extractfile(member)
                if fobj:
                    raw_line = fobj.read(4096).decode("utf-8", errors="replace").splitlines()
                    if raw_line:
                        ap = raw_line[0].strip()
                        asset_paths.append(ap)
                        bucket = _classify_asset_ext(ap)
                        breakdown[bucket] += 1
            elif leaf == "preview.png" and len(preview_paths) < 4 and member.size <= 4 * 1024 * 1024:
                fobj = tf.extractfile(member)
                if fobj:
                    out_file = cache_dir / f"{re.sub(r'[^A-Za-z0-9_-]', '', guid)[:24] or len(preview_paths)}.png"
                    if not out_file.is_file():
                        data = fobj.read()
                        if data.startswith(b"\x89PNG\r\n\x1a\n"):
                            out_file.write_bytes(data)
                    if out_file.is_file():
                        preview_paths.append(str(out_file))

    return {
        "entry_count": entry_count,
        "asset_count": len(asset_paths),
        "preview_paths": preview_paths,
        "preview_urls": [_media_url(Path(p)) for p in preview_paths],
        "breakdown": breakdown,
        "sample_paths": sorted(asset_paths)[:60],
    }


def _inspect_prefab(path: Path) -> dict:
    max_read = 2 * 1024 * 1024
    size = path.stat().st_size
    with path.open("r", encoding="utf-8", errors="replace") as fh:
        text = fh.read(max_read)
    comp_counts: dict[str, int] = {}
    mesh_refs: list[str] = []
    mat_refs: list[str] = []
    game_objects = 0
    for line in text.splitlines():
        s = line.strip()
        if s.endswith(":") and not s.startswith("-") and s[:-1].isidentifier():
            tag = s[:-1]
            if tag == "GameObject":
                game_objects += 1
            elif tag not in ("PrefabInstance", "Transform", "RectTransform", "OcclusionCullingSettings"):
                if tag.endswith(("Renderer", "Collider", "Constraint", "Behaviour", "Animator", "Source", "Component")):
                    comp_counts[tag] = comp_counts.get(tag, 0) + 1
        elif s.startswith("m_Mesh:"):
            if s not in mesh_refs and len(mesh_refs) < 20:
                mesh_refs.append(s[:120])
        elif s.startswith("m_Materials:"):
            if s not in mat_refs and len(mat_refs) < 20:
                mat_refs.append(s[:120])
        elif s.startswith("m_Script:"):
            if "MonoBehaviour" in text:
                comp_counts["MonoBehaviour"] = comp_counts.get("MonoBehaviour", 0) + 1
    components = [{"type": k, "count": v} for k, v in sorted(comp_counts.items(), key=lambda kv: -kv[1])][:20]
    return {
        "name": path.stem,
        "game_objects": game_objects,
        "components": components,
        "mesh_refs": mesh_refs,
        "material_refs": mat_refs,
        "truncated": size > max_read,
    }


def inspect_asset(path_str: str, allowlist: MediaAllowlist) -> dict:
    p = Path(path_str)
    if not p.is_file():
        raise FileNotFoundError(f"素材文件不存在: {p}")
    ext = p.suffix.lower()
    st = p.stat()
    sha = _sha256_file(p) if st.st_size <= 64 * 1024 * 1024 else ""
    spec = SCAN_EXTS.get(ext, ("other", "info"))
    _, preview_kind = spec
    result: dict = {
        "path": str(p),
        "name": p.name,
        "ext": ext,
        "size_bytes": st.st_size,
        "sha256": sha,
        "preview_kind": preview_kind,
    }
    if preview_kind == "image":
        allowlist.add_root(p.parent)
        w, h = _read_image_dims(p.read_bytes()) if st.st_size <= 24 * 1024 * 1024 else (0, 0)
        result["image"] = {"width": w, "height": h, "url": _media_url(p), "path": str(p)}
    elif ext == ".unitypackage":
        result["unitypackage"] = _inspect_unitypackage(p, sha or hashlib.sha256(str(p).encode()).hexdigest(), allowlist)
    elif ext == ".prefab":
        result["prefab"] = _inspect_prefab(p)
    elif ext in (".obj", ".fbx"):
        result["mesh"] = {"format": ext.lstrip("."), "truncated": st.st_size > 20 * 1024 * 1024}
    return result
