"""Wrapper around untouched BoothCli~/workbench_bridge.py (zero network outside bridge)."""
from __future__ import annotations

import json
import os
from pathlib import Path
import subprocess
from urllib.parse import quote

from .paths import MediaAllowlist, find_booth_bridge, find_bundled_python, get_desktop_data_root, is_unity_project

# Exact lists mirroring BoothCli~/booth.py
BOOTH_CATEGORIES = [
    "", "3Dキャラクター", "3D衣装", "3D小道具", "3D装飾品", "3Dテクスチャ",
    "3D髪型", "3D靴", "3Dモデル（その他）", "VRoid", "ソフトウェア",
]
BOOTH_SORTS = ["new", "popularity", "liked", "price_asc", "price_desc"]


def _cache_root(project_path: str | None) -> Path:
    """Satisfy workbench_bridge.py's exact ('library','avatarworkbench','booth') tail check."""
    if project_path:
        proj = Path(project_path)
        if is_unity_project(proj):
            return proj.resolve() / "Library" / "AvatarWorkbench" / "Booth"
    return get_desktop_data_root().resolve() / "Library" / "AvatarWorkbench" / "Booth"


def _invoke_bridge(editions: dict[str, dict], payload: dict, timeout: int = 70) -> dict:
    bridge = find_booth_bridge(editions)
    if bridge is None:
        raise FileNotFoundError("未找到随包附带的 BoothCli~/workbench_bridge.py")
    python_exe = find_bundled_python(editions)
    env = dict(os.environ)
    env["PYTHONIOENCODING"] = "utf-8"
    env["PYTHONDONTWRITEBYTECODE"] = "1"
    creationflags = getattr(subprocess, "CREATE_NO_WINDOW", 0)
    raw_in = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    proc = subprocess.run(
        [python_exe, "-I", str(bridge)],
        input=raw_in,
        capture_output=True,
        env=env,
        timeout=timeout,
        creationflags=creationflags,
    )
    out = proc.stdout.decode("utf-8", errors="replace").strip()
    if not out:
        err = proc.stderr.decode("utf-8", errors="replace").strip()
        raise RuntimeError(err or f"BOOTH 查询进程无输出 (exit {proc.returncode})")
    resp = json.loads(out)
    if not resp.get("ok"):
        raise RuntimeError(str(resp.get("error") or "BOOTH 查询失败"))
    return resp.get("data") or {}


def _proxy_image_url(project_path: str | None, item_id: str, thumb_url: str | None) -> str | None:
    if not item_id or not thumb_url:
        return None
    qs = f"item_id={quote(str(item_id), safe='')}&thumbnail_url={quote(str(thumb_url), safe='')}"
    if project_path:
        qs = f"project={quote(project_path, safe='')}&" + qs
    return "/api/booth/image?" + qs


def search_booth(
    editions: dict[str, dict],
    *,
    project_path: str | None = None,
    query: str,
    category: str = "",
    sort: str = "new",
    page: int = 1,
    max_price: int = 0,
) -> dict:
    q = str(query or "").strip()
    if not q:
        raise ValueError("请输入 1–200 字的搜索关键词")
    data = _invoke_bridge(editions, {
        "action": "search",
        "cache_root": str(_cache_root(project_path)),
        "query": q,
        "category": category or "",
        "sort": sort or "new",
        "page": max(1, int(page or 1)),
        "max_price": max(0, int(max_price or 0)),
    })
    items_out: list[dict] = []
    for item in (data.get("items") or []):
        iid = str(item.get("id") or "")
        thumb = item.get("image") or item.get("thumbnail")
        price = item.get("price")
        price_text = f"¥{price:,}" if isinstance(price, (int, float)) else str(price or "价格见商品页")
        items_out.append({
            "id": iid,
            "name": str(item.get("name") or item.get("title") or ""),
            "price": price,
            "price_text": price_text,
            "shop": str(item.get("shop") or item.get("shop_name") or ""),
            "shop_url": str(item.get("shop_url") or ""),
            "url": str(item.get("url") or (f"https://booth.pm/ja/items/{iid}" if iid else "")),
            "category": str(item.get("category") or ""),
            "image": thumb,
            "image_proxy_url": _proxy_image_url(project_path, iid, thumb),
            "reference_only": True,
            "compatibility_status": "unverified",
        })
    return {
        "query": q,
        "page": int(data.get("page") or page or 1),
        "pages_fetched": int(data.get("pages_fetched") or 1),
        "total": data.get("total"),
        "has_next": bool(data.get("has_next", False)),
        "count": len(items_out),
        "currency": "JPY",
        "sort_note": data.get("sort_note"),
        "source_url": data.get("source_url"),
        "source_urls": list(data.get("source_urls") or []),
        "categories": BOOTH_CATEGORIES,
        "sorts": BOOTH_SORTS,
        "items": items_out,
    }


def fetch_booth_detail(
    editions: dict[str, dict],
    *,
    project_path: str | None = None,
    item_id: str,
) -> dict:
    iid = str(item_id or "").strip()
    data = _invoke_bridge(editions, {
        "action": "detail",
        "cache_root": str(_cache_root(project_path)),
        "item_id": iid,
    })
    thumb = data.get("thumbnail")
    return {
        "id": str(data.get("id") or iid),
        "name": str(data.get("name") or ""),
        "price": data.get("price"),
        "shop": str(data.get("shop") or data.get("shop_name") or ""),
        "url": str(data.get("url") or f"https://booth.pm/ja/items/{iid}"),
        "description": str(data.get("description") or ""),
        "description_truncated": bool(data.get("description_truncated", False)),
        "category": str(data.get("category") or ""),
        "tags": list(data.get("tags") or []) if isinstance(data.get("tags"), list) else [],
        "thumbnail": thumb,
        "image_proxy_url": _proxy_image_url(project_path, iid, thumb),
        "currency": "JPY",
        "reference_only": True,
        "compatibility_status": "unverified",
        "variations": list(data.get("variations") or []) if isinstance(data.get("variations"), list) else [],
    }


def fetch_booth_image(
    editions: dict[str, dict],
    allowlist: MediaAllowlist,
    *,
    project_path: str | None = None,
    item_id: str,
    thumbnail_url: str | None = None,
) -> tuple[bytes, str]:
    croot = _cache_root(project_path)
    data = _invoke_bridge(editions, {
        "action": "image",
        "cache_root": str(croot),
        "item_id": str(item_id or "").strip(),
        "thumbnail_url": thumbnail_url,
    }, timeout=30)
    img_path = Path(str(data.get("path") or ""))
    if not img_path.is_file():
        raise FileNotFoundError("缓存的商品图片不存在")
    allowlist.add_root(img_path.parent)
    ctype = str(data.get("content_type") or "image/jpeg")
    if ctype not in ("image/png", "image/jpeg"):
        ctype = "image/png" if img_path.read_bytes()[:8].startswith(b"\x89PNG") else "image/jpeg"
    return img_path.read_bytes(), ctype
