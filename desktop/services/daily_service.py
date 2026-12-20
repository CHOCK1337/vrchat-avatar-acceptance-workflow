"""Read BOOTH Daily's public HTML as data. Never execute remote scripts or ship their pages."""
from __future__ import annotations

from datetime import date
from html.parser import HTMLParser
import re
import time
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener
from .paths import atomic_write_json, get_desktop_data_root, read_json_safe

SOURCE = "https://github.com/Loliice/booth-daily"
BASE = "https://raw.githubusercontent.com/Loliice/booth-daily/main/"
GROUPS = {"free": "免费", "hot": "热门", "partial": "部分免费"}
DATE = r"20\d{2}-\d\d-\d\d"


class _Direct(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def fetch(url: str, cap=5_000_000) -> bytes:
    if not (url.startswith(BASE) or url.startswith("https://booth.pximg.net/")):
        raise ValueError("不受支持的日报来源")
    with build_opener(_Direct).open(Request(url, headers={
            "User-Agent": "AvatarWorkbench/1.0 (BOOTH Daily reader)"}), timeout=12) as stream:
        data = stream.read(cap + 1)
    if len(data) > cap:
        raise ValueError("日报文件超出大小限制")
    return data


class Reader(HTMLParser):
    def __init__(self):
        super().__init__()
        self.group = self.field = self.day = ""
        self.row = None
        self.items = []

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        classes = (a.get("class") or "").split()
        if tag == "title":
            self.field = "day"
        if tag == "section":
            self.group = a.get("id", "")
        if tag == "a" and "card" in classes and self.group in GROUPS:
            url = a.get("href") or ""
            match = re.fullmatch(r"https://(?:[\w-]+\.)?booth\.pm/(?:[a-z]{2}/)?items/(\d+)/?", url)
            if match:
                shop = urlsplit(a.get("data-shop") or url).hostname or ""
                self.row = dict(id=match[1], name="", zh="", price="", category="", image="",
                                shop=shop.removesuffix(".booth.pm"), url=url, group=self.group)
        if self.row is None:
            return
        if "hero-img" in classes:
            for key in ("data-fb", "data-src", "src"):
                image = a.get(key) or ""
                if image.startswith("https://booth.pximg.net/"):
                    self.row["image"] = image
                    break
        if "name" in classes:
            self.row.update(name=a.get("title") or "", zh=a.get("data-zh") or "")
            if not self.row["name"]:
                self.field = "name"
        elif "tag" in classes:
            self.field = "category"
        elif "jpy" in classes:
            self.field = "price"

    def handle_data(self, data):
        if self.field == "day":
            m = re.search(DATE, data)
            if m:
                self.day = m[0]
        elif self.field and self.row is not None:
            self.row[self.field] += data.strip()

    def handle_endtag(self, tag):
        if tag == "a" and self.row is not None:
            if self.row["name"]:
                self.items.append(self.row)
            self.row = None
        if tag == "section":
            self.group = ""
        if tag in ("title", "a", "span", "div"):
            self.field = ""


def parse_daily(data: bytes) -> dict:
    reader = Reader()
    reader.feed(data.decode("utf-8-sig"))
    reader.close()
    if not reader.items or not reader.day:
        raise ValueError("无法识别日报内容，请查看来源页面")
    return dict(day=reader.day, items=reader.items)


def load_daily(day="", refresh=False):
    if day and date.fromisoformat(day).isoformat() != day:
        raise ValueError("日期格式错误")
    root = get_desktop_data_root() / "booth-daily"
    path = root / ((day or "latest") + ".json")
    old = read_json_safe(path, {})
    now = time.time()
    if not refresh and old and (day or now - old["fetched"] < 1200):
        return dict(old, cached=True)
    try:
        report = parse_daily(fetch(BASE + (day or "index") + ".html"))
        if day and report["day"] != day:
            raise ValueError("日报日期与选择不符")
    except (OSError, ValueError) as e:
        if old:
            return dict(old, cached=True, offline=str(e))
        raise
    report.update(fetched=now)
    atomic_write_json(path, report)
    for stale in sorted(root.glob("20??-??-??.json"), key=lambda x: x.stat().st_mtime, reverse=True)[5:]:
        stale.unlink(missing_ok=True)
    return report


def load_archive():
    root = get_desktop_data_root() / "booth-daily"
    path = root / "dates.json"
    try:
        data = fetch(BASE + "archive.html").decode("utf-8-sig")
        days = sorted(set(re.findall(r'href="(' + DATE + r')\.html"', data)), reverse=True)
        if days:
            atomic_write_json(path, days)
            return days
    except (OSError, ValueError):
        pass
    return read_json_safe(path, [])


def thumbnail(url: str) -> bytes:
    if not url.startswith("https://booth.pximg.net/"):
        raise ValueError("无可用的 BOOTH 缩略图")
    return fetch(url, 2_000_000)
