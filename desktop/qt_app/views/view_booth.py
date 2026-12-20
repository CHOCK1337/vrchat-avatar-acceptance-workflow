"""Native PySide6 View 3 (v2 Studio): Booth 搜衣 (BoothView with curated showcase)."""
from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtGui import QPixmap
from PySide6.QtWidgets import (
    QComboBox,
    QFrame,
    QGridLayout,
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QPlainTextEdit,
    QPushButton,
    QScrollArea,
    QSpinBox,
    QSplitter,
    QVBoxLayout,
    QWidget,
)
from shiboken6 import isValid

from services import booth_service
from ..icons import get_emblem_pixmap, get_icon
from ..state import AppState
from ..theme import COLORS
from ..workers import run_async

CATEGORIES = [
    ("", "全部分类 (VRChat)"),
    ("3D衣装", "3D衣装（衣服）"),
    ("3Dキャラクター", "3Dキャラクター（素体/角色）"),
    ("3D髪型", "3D髪型（头发）"),
    ("3D装飾品", "3D装飾品（配饰）"),
    ("3D小道具", "3D小道具（道具）"),
    ("3Dテクスチャ", "3Dテクスチャ（材质/贴图）"),
    ("3D靴", "3D靴（鞋靴）"),
    ("3Dモデル（その他）", "3Dモデル（其他）"),
    ("VRoid", "VRoid"),
    ("ソフトウェア", "ソフトウェア（插件/工具）"),
]

SORTS = [
    ("new", "最新发布"),
    ("popularity", "人气排序"),
    ("liked", "收藏最多"),
    ("price_asc", "价格从低到高"),
    ("price_desc", "价格从高到低"),
]

QUICK_BASES = ["Shinano", "Manuka", "Selestia", "Moe", "Chocolat", "Kipfel", "Milltina"]

SHOWCASE_PRESETS = [
    ("Shinano 3D衣装", "人气热榜 · 一键直搜对应服装", "Shinano", "3D衣装", "popularity", 0, "booth", COLORS["accent"]),
    ("Manuka 发型", "最新上架 · 短发 / 编发 / 双马尾", "Manuka", "3D髪型", "new", 0, "sparkles", COLORS["cool"]),
    ("免费 VRChat 配饰", "¥0 零元好物 · 眼镜 / 发饰 / 挂件", "VRChat", "3D装飾品", "liked", 0, "check", COLORS["ok"]),
    ("Selestia 制服/连衣裙", "热门穿搭 · 学院风与日常私服", "Selestia ワンピース", "3D衣装", "popularity", 0, "package", "#c9a4e6"),
    ("3D鞋靴 / 装饰品", "精细搭配 · 长靴 / 运动鞋 / 丝带", "靴", "3D靴", "liked", 0, "cube", COLORS["warn"]),
]


def _clear_layout(lay) -> None:
    while lay.count():
        it = lay.takeAt(0)
        w = it.widget()
        if w is not None:
            w.deleteLater()


class BoothView(QWidget):
    """Elevated Booth VRChat explorer with illustrated quick-start presets."""

    def __init__(self, state: AppState, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.state = state
        self._page = 1
        self._result: dict | None = None
        self._selected: dict | None = None
        self._detail: dict | None = None
        self._thumb_cache: dict[str, QPixmap] = {}
        self._thumb_labels: dict[str, QLabel] = {}
        self._busy = False

        outer = QVBoxLayout(self)
        outer.setContentsMargins(0, 0, 0, 0)
        outer.setSpacing(10)

        # Elevated Search Hero Bar
        hero = QFrame()
        hero.setObjectName("BoothHero")
        hero.setStyleSheet(
            f"QFrame#BoothHero {{ background: {COLORS['panel']}; border: 1px solid {COLORS['edge']}; "
            f"border-top: 2px solid {COLORS['fill']}; border-radius: 10px; }}"
        )
        hl = QVBoxLayout(hero)
        hl.setContentsMargins(14, 12, 14, 11)
        hl.setSpacing(8)

        r1 = QHBoxLayout()
        r1.setSpacing(8)
        self._query_edit = QLineEdit()
        self._query_edit.setPlaceholderText("搜索 Booth 公开 VRChat 商品（日语效果最佳，如 ワンピース / シャツ / 髪型）…")
        self._query_edit.setMinimumHeight(34)
        self._query_edit.returnPressed.connect(lambda: self._search(1))
        r1.addWidget(self._query_edit, 1)

        self._cat_combo = QComboBox()
        self._cat_combo.setMinimumHeight(34)
        for cid, label in CATEGORIES:
            self._cat_combo.addItem(label, cid)
        self._cat_combo.setCurrentIndex(1)
        r1.addWidget(self._cat_combo)

        self._sort_combo = QComboBox()
        self._sort_combo.setMinimumHeight(34)
        for sid, label in SORTS:
            self._sort_combo.addItem(label, sid)
        r1.addWidget(self._sort_combo)

        self._max_price = QSpinBox()
        self._max_price.setRange(0, 10000000)
        self._max_price.setSingleStep(500)
        self._max_price.setSpecialValueText("价格不限")
        self._max_price.setPrefix("≤ ¥")
        self._max_price.setButtonSymbols(QSpinBox.ButtonSymbols.NoButtons)
        self._max_price.setFixedHeight(34)
        self._max_price.setMinimumWidth(104)
        r1.addWidget(self._max_price)

        self._btn_search = QPushButton("搜索 Booth")
        self._btn_search.setIcon(get_icon("search", COLORS["on_fill"], 14))
        self._btn_search.setProperty("variant", "primary")
        self._btn_search.setMinimumHeight(34)
        self._btn_search.setMinimumWidth(116)
        self._btn_search.clicked.connect(lambda: self._search(1))
        r1.addWidget(self._btn_search)
        hl.addLayout(r1)

        r2 = QHBoxLayout()
        r2.setSpacing(5)
        hint = QLabel("素体快筛:")
        hint.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px; border: none; background: transparent;")
        r2.addWidget(hint)
        for b in QUICK_BASES:
            cb = QPushButton(b)
            cb.setFixedHeight(24)
            cb.setProperty("compact", "true")
            cb.clicked.connect(lambda _c, bn=b: self._append_base(bn))
            r2.addWidget(cb)
        r2.addStretch(1)
        self._page_lbl = QLabel("")
        self._page_lbl.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px; border: none; background: transparent;")
        r2.addWidget(self._page_lbl)
        self._btn_prev = QPushButton("上一页")
        self._btn_prev.setProperty("compact", "true")
        self._btn_prev.setFixedHeight(24)
        self._btn_prev.setEnabled(False)
        self._btn_prev.clicked.connect(lambda: self._search(max(1, self._page - 1)))
        self._btn_next = QPushButton("下一页")
        self._btn_next.setProperty("compact", "true")
        self._btn_next.setFixedHeight(24)
        self._btn_next.setEnabled(False)
        self._btn_next.clicked.connect(lambda: self._search(self._page + 1))
        r2.addWidget(self._btn_prev)
        r2.addWidget(self._btn_next)
        hl.addLayout(r2)
        outer.addWidget(hero)

        # Error banner
        self._err_banner = QFrame()
        self._err_banner.setProperty("banner", "warn")
        eb = QHBoxLayout(self._err_banner)
        eb.setContentsMargins(12, 8, 12, 8)
        self._err_lbl = QLabel("")
        self._err_lbl.setWordWrap(True)
        eb.addWidget(self._err_lbl, 1)
        btn_home = QPushButton("在浏览器打开 Booth.pm")
        btn_home.setIcon(get_icon("external", COLORS["text"], 12))
        btn_home.clicked.connect(lambda: self.state.open_external_url("https://booth.pm/ja/items"))
        eb.addWidget(btn_home)
        self._err_banner.hide()
        outer.addWidget(self._err_banner)

        # Main Results Panel
        body_panel = QFrame()
        body_panel.setProperty("panel", "true")
        bp_lay = QVBoxLayout(body_panel)
        bp_lay.setContentsMargins(12, 12, 12, 12)
        self._splitter = QSplitter(Qt.Orientation.Horizontal)
        self._splitter.setChildrenCollapsible(False)
        bp_lay.addWidget(self._splitter, 1)
        outer.addWidget(body_panel, 1)

        scroll = QScrollArea()
        scroll.setWidgetResizable(True)
        scroll.setFrameShape(QFrame.Shape.NoFrame)
        scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        self._grid_host = QWidget()
        self._grid_lay = QGridLayout(self._grid_host)
        self._grid_lay.setContentsMargins(0, 0, 4, 0)
        self._grid_lay.setSpacing(12)
        self._grid_lay.setAlignment(Qt.AlignmentFlag.AlignTop | Qt.AlignmentFlag.AlignHCenter)
        scroll.setWidget(self._grid_host)
        self._splitter.addWidget(scroll)

        self._drawer = self._build_drawer()
        self._drawer.hide()
        self._splitter.addWidget(self._drawer)
        self._splitter.setStretchFactor(0, 3)
        self._splitter.setStretchFactor(1, 1)

        self._render_showcase()
        self.state.staging_changed.connect(lambda _r, _b: self._rerender_results())

    def _build_drawer(self) -> QFrame:
        f = QFrame()
        f.setObjectName("BoothDrawer")
        f.setStyleSheet(
            f"QFrame#BoothDrawer {{ background: {COLORS['raised']}; border: 1px solid {COLORS['line']}; border-radius: 10px; }}"
        )
        f.setMinimumWidth(290)
        f.setMaximumWidth(360)
        lay = QVBoxLayout(f)
        lay.setContentsMargins(12, 12, 12, 12)
        lay.setSpacing(8)

        top = QHBoxLayout()
        badge = QLabel("参考资料 · 兼容性未验证")
        badge.setProperty("pill", "warn")
        top.addWidget(badge)
        top.addStretch(1)
        b_close = QPushButton("关闭")
        b_close.setProperty("variant", "ghost")
        b_close.setProperty("compact", "true")
        b_close.setFixedHeight(24)
        b_close.clicked.connect(self._close_drawer)
        top.addWidget(b_close)
        lay.addLayout(top)

        self._d_cover = QLabel("无封面预览")
        self._d_cover.setAlignment(Qt.AlignmentFlag.AlignCenter)
        self._d_cover.setFixedHeight(192)
        self._d_cover.setStyleSheet(f"background: #0d1015; border: 1px solid {COLORS['edge']}; border-radius: 8px; color: {COLORS['faint']};")
        lay.addWidget(self._d_cover)

        self._d_title = QLabel("")
        self._d_title.setWordWrap(True)
        self._d_title.setStyleSheet(f"font-size: 14px; font-weight: 700; color: {COLORS['text']}; border: none; background: transparent;")
        lay.addWidget(self._d_title)

        self._d_price = QLabel("")
        self._d_price.setStyleSheet(f"font-size: 15px; font-weight: 700; color: {COLORS['accent_text']}; border: none; background: transparent;")
        lay.addWidget(self._d_price)

        self._d_meta = QLabel("")
        self._d_meta.setWordWrap(True)
        self._d_meta.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px; border: none; background: transparent;")
        lay.addWidget(self._d_meta)

        btns = QHBoxLayout()
        self._d_btn_stage = QPushButton("加入改模需求引用")
        self._d_btn_stage.setProperty("variant", "primary")
        self._d_btn_stage.clicked.connect(self._toggle_drawer_stage)
        btn_open = QPushButton("网页打开")
        btn_open.setIcon(get_icon("external", COLORS["text"], 12))
        btn_open.clicked.connect(self._open_drawer_url)
        btns.addWidget(self._d_btn_stage, 1)
        btns.addWidget(btn_open)
        lay.addLayout(btns)

        self._d_desc = QPlainTextEdit()
        self._d_desc.setReadOnly(True)
        lay.addWidget(self._d_desc, 1)
        return f

    def _render_showcase(self) -> None:
        _clear_layout(self._grid_lay)
        wrap = QWidget()
        wl = QVBoxLayout(wrap)
        wl.setContentsMargins(24, 24, 24, 18)
        wl.setSpacing(14)
        wl.setAlignment(Qt.AlignmentFlag.AlignTop | Qt.AlignmentFlag.AlignHCenter)

        # Illustrated hero intro
        em = QLabel()
        em.setPixmap(get_emblem_pixmap("booth_hero", 88))
        em.setAlignment(Qt.AlignmentFlag.AlignCenter)
        wl.addWidget(em)

        t = QLabel("发现 VRChat 素体适配好物")
        t.setStyleSheet(f"font-size: 20px; font-weight: 700; color: {COLORS['text']};")
        t.setAlignment(Qt.AlignmentFlag.AlignCenter)
        wl.addWidget(t)

        sub = QLabel(
            "直接调用原版 BoothCli / workbench_bridge.py 获取公开全年龄商品与本地缓存封面。\n"
            "点击下方任意精选主题即可一键填入筛选并开始搜索。"
        )
        sub.setWordWrap(True)
        sub.setAlignment(Qt.AlignmentFlag.AlignCenter)
        sub.setStyleSheet(f"color: {COLORS['muted']}; font-size: 13px; max-width: 580px;")
        wl.addWidget(sub)

        # Preset showcase grid
        pgrid = QGridLayout()
        pgrid.setSpacing(12)
        for idx, (title, desc, q, cat, sort_id, max_p, ic_name, accent) in enumerate(SHOWCASE_PRESETS):
            card = QFrame()
            card.setObjectName("PresetCard")
            card.setMinimumWidth(220)
            card.setMinimumHeight(92)
            card.setCursor(Qt.CursorShape.PointingHandCursor)
            card.setStyleSheet(
                f"QFrame#PresetCard {{ background: {COLORS['raised']}; border: 1px solid {COLORS['line']}; "
                f"border-top: 2px solid {accent}; border-radius: 10px; }}"
                f"QFrame#PresetCard:hover {{ background: {COLORS['elevated']}; border: 1px solid {accent}; }}"
            )
            cl = QVBoxLayout(card)
            cl.setContentsMargins(14, 12, 14, 12)
            cl.setSpacing(5)
            top = QHBoxLayout()
            ic = QLabel()
            ic.setPixmap(get_icon(ic_name, accent, 18).pixmap(18, 18))
            ic.setStyleSheet("border: none; background: transparent;")
            top.addWidget(ic)
            tl = QLabel(title)
            tl.setStyleSheet(f"font-size: 13px; font-weight: 700; color: {COLORS['text']}; border: none; background: transparent;")
            top.addWidget(tl, 1)
            cl.addLayout(top)
            dl = QLabel(desc)
            dl.setWordWrap(True)
            dl.setStyleSheet(f"font-size: 11px; color: {COLORS['muted']}; border: none; background: transparent;")
            cl.addWidget(dl)
            card.mousePressEvent = (  # type: ignore[method-assign]
                lambda _e, qq=q, cc=cat, ss=sort_id, mp=max_p: self._apply_preset_and_search(qq, cc, ss, mp)
            )
            pgrid.addWidget(card, idx // 3, idx % 3)
        wl.addLayout(pgrid)

        # Honest readonly notice pill
        note = QLabel("安全说明：仅做公开参考资料检索，不执行登录、购买或文件下载；跨素体兼容性需人工核实。")
        note.setProperty("pill", "muted")
        note.setAlignment(Qt.AlignmentFlag.AlignCenter)
        wl.addWidget(note, 0, Qt.AlignmentFlag.AlignHCenter)

        self._grid_lay.addWidget(wrap, 0, 0, 1, 4)

    def _apply_preset_and_search(self, query: str, category: str, sort_id: str, max_price: int) -> None:
        self._query_edit.setText(query)
        ci = self._cat_combo.findData(category)
        if ci >= 0:
            self._cat_combo.setCurrentIndex(ci)
        si = self._sort_combo.findData(sort_id)
        if si >= 0:
            self._sort_combo.setCurrentIndex(si)
        self._max_price.setValue(max_price)
        self._search(1)

    def _append_base(self, base: str) -> None:
        cur = self._query_edit.text().strip()
        if base not in cur:
            self._query_edit.setText(f"{cur} {base}".strip() if cur else base)

    def _search(self, page: int) -> None:
        q = self._query_edit.text().strip()
        if not q:
            self.state.notify("请输入要搜索的 Booth 关键词", "warn")
            return
        if self._busy:
            return
        self._busy = True
        self._page = page
        self._btn_search.setEnabled(False)
        self._err_banner.hide()
        _clear_layout(self._grid_lay)
        loading = QLabel("正在通过 BoothCli 检索公开商品（受限速保护，约 1–5 秒）…")
        loading.setAlignment(Qt.AlignmentFlag.AlignCenter)
        loading.setStyleSheet(f"color: {COLORS['muted']}; padding: 48px;")
        self._grid_lay.addWidget(loading, 0, 0, 1, 4)

        run_async(
            booth_service.search_booth,
            self.state.editions,
            project_path=self.state.active_project,
            query=q,
            category=str(self._cat_combo.currentData() or ""),
            sort=str(self._sort_combo.currentData() or "new"),
            page=page,
            max_price=int(self._max_price.value()),
            on_success=self._on_search_ok,
            on_error=self._on_search_err,
            on_finally=self._on_search_done,
            owner=self,
        )

    def _on_search_ok(self, data: dict) -> None:
        self._result = data
        self._err_banner.hide()
        total = data.get("total")
        cnt = data.get("count", len(data.get("items") or []))
        pg = data.get("page", self._page)
        self._page_lbl.setText(f"本页 {cnt} 项" + (f" / 共 {total} 项" if total is not None else "") + f" · 第 {pg} 页")
        self._btn_prev.setEnabled(pg > 1)
        self._btn_next.setEnabled(bool(data.get("has_next")))
        self._rerender_results()

    def _on_search_err(self, exc: Exception) -> None:
        self._err_lbl.setText(f"Booth 请求未能完成（未伪造离线结果）：{exc}")
        self._err_banner.show()
        self._result = None
        _clear_layout(self._grid_lay)
        lbl = QLabel("当前处于离线状态、Booth 触发限流或需要人机验证，可稍后重试或直接在浏览器打开 Booth.pm。")
        lbl.setWordWrap(True)
        lbl.setAlignment(Qt.AlignmentFlag.AlignCenter)
        lbl.setStyleSheet(f"color: {COLORS['muted']}; padding: 40px;")
        self._grid_lay.addWidget(lbl, 0, 0, 1, 4)

    def _on_search_done(self) -> None:
        self._busy = False
        self._btn_search.setEnabled(True)

    def _rerender_results(self) -> None:
        if self._result is None:
            return
        items = self._result.get("items") or []
        self._thumb_labels.clear()
        _clear_layout(self._grid_lay)
        if not items:
            lbl = QLabel("没有找到符合条件的公开商品")
            lbl.setAlignment(Qt.AlignmentFlag.AlignCenter)
            lbl.setStyleSheet(f"color: {COLORS['muted']}; padding: 40px;")
            self._grid_lay.addWidget(lbl, 0, 0, 1, 4)
            return

        sel_id = str((self._selected or {}).get("id") or "")
        cols = 4
        for idx, item in enumerate(items):
            iid = str(item.get("id") or "")
            staged = self.state.is_booth_ref_staged(iid)
            card = QFrame()
            card.setObjectName("BoothCard")
            card.setFixedWidth(204)
            border = COLORS["accent"] if iid == sel_id else COLORS["line"]
            bg = COLORS["accent_bg"] if iid == sel_id else COLORS["raised"]
            card.setStyleSheet(
                f"QFrame#BoothCard {{ background: {bg}; border: 1.5px solid {border}; border-radius: 10px; }}"
                f"QFrame#BoothCard:hover {{ border: 1.5px solid {COLORS['accent']}; background: {COLORS['elevated']}; }}"
            )
            card.setCursor(Qt.CursorShape.PointingHandCursor)

            cl = QVBoxLayout(card)
            cl.setContentsMargins(7, 7, 7, 9)
            cl.setSpacing(5)

            thumb = QLabel("封面加载中…")
            thumb.setFixedSize(188, 142)
            thumb.setAlignment(Qt.AlignmentFlag.AlignCenter)
            thumb.setStyleSheet(f"background: #0d1015; border-radius: 6px; border: none; color: {COLORS['faint']}; font-size: 11px;")
            if iid in self._thumb_cache:
                thumb.setPixmap(self._thumb_cache[iid].scaled(184, 138, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation))
                thumb.setText("")
            elif item.get("image"):
                self._thumb_labels[iid] = thumb
                self._fetch_thumb(iid, str(item["image"]))
            else:
                thumb.setText("无封面预览")
            cl.addWidget(thumb)

            nm = QLabel(str(item.get("name") or ""))
            nm.setWordWrap(True)
            nm.setMaximumHeight(36)
            nm.setStyleSheet(f"border: none; background: transparent; color: {COLORS['text']}; font-weight: 600; font-size: 12px;")
            cl.addWidget(nm)

            prow = QHBoxLayout()
            price = QLabel(str(item.get("price_text") or "价格见商品页"))
            price.setProperty("pill", "accent")
            prow.addWidget(price)
            prow.addStretch(1)
            unv = QLabel("未验证")
            unv.setProperty("pill", "muted")
            prow.addWidget(unv)
            cl.addLayout(prow)

            shop = QLabel(f"{item.get('shop', 'Booth')} · #{iid}")
            shop.setStyleSheet(f"border: none; background: transparent; color: {COLORS['faint']}; font-size: 11px;")
            cl.addWidget(shop)

            act = QHBoxLayout()
            act.setSpacing(5)
            b_st = QPushButton("已引用" if staged else "加入引用")
            b_st.setFixedHeight(25)
            b_st.setProperty("compact", "true")
            if staged:
                b_st.setProperty("variant", "primary")
            b_st.clicked.connect(lambda _c, it=item: self.state.toggle_staged_booth_ref(it))
            b_web = QPushButton("网页")
            b_web.setIcon(get_icon("external", COLORS["muted"], 11))
            b_web.setFixedHeight(25)
            b_web.setProperty("compact", "true")
            b_web.clicked.connect(lambda _c, u=str(item.get("url") or ""): self.state.open_external_url(u))
            act.addWidget(b_st, 1)
            act.addWidget(b_web)
            cl.addLayout(act)

            card.mousePressEvent = lambda _e, it=item: self._open_detail(it)  # type: ignore[method-assign]
            self._grid_lay.addWidget(card, idx // cols, idx % cols)

    def _fetch_thumb(self, item_id: str, thumb_url: str) -> None:
        def _apply(res: tuple[bytes, str]) -> None:
            raw, _ctype = res
            pm = QPixmap()
            if pm.loadFromData(raw):
                self._thumb_cache[item_id] = pm
                lbl = self._thumb_labels.get(item_id)
                if lbl is not None and isValid(lbl):
                    lbl.setPixmap(pm.scaled(184, 138, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation))
                    lbl.setText("")
                if self._selected and str(self._selected.get("id") or "") == item_id and isValid(self._d_cover):
                    self._d_cover.setPixmap(pm.scaled(300, 184, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation))
                    self._d_cover.setText("")

        def _fail(_e: Exception) -> None:
            lbl = self._thumb_labels.get(item_id)
            if lbl is not None and isValid(lbl):
                lbl.setText("封面暂不可用")

        run_async(
            booth_service.fetch_booth_image,
            self.state.editions,
            self.state.allowlist,
            project_path=self.state.active_project,
            item_id=item_id,
            thumbnail_url=thumb_url,
            on_success=_apply,
            on_error=_fail,
            owner=self,
        )

    def _open_detail(self, item: dict) -> None:
        self._selected = item
        self._detail = None
        iid = str(item.get("id") or "")
        self._drawer.show()
        self._d_title.setText(str(item.get("name") or ""))
        self._d_price.setText(str(item.get("price_text") or ""))
        self._d_meta.setText(f"店铺: {item.get('shop', '—')} · 分类: {item.get('category', '—')} · #{iid}")
        self._d_desc.setPlainText("正在获取商品详情…")
        if iid in self._thumb_cache:
            self._d_cover.setPixmap(self._thumb_cache[iid].scaled(300, 184, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation))
            self._d_cover.setText("")
        else:
            self._d_cover.setPixmap(QPixmap())
            self._d_cover.setText("封面加载中…")
        self._sync_drawer_btn()
        self._rerender_results()

        run_async(
            booth_service.fetch_booth_detail,
            self.state.editions,
            project_path=self.state.active_project,
            item_id=iid,
            on_success=lambda dt: self._apply_detail(iid, dt),
            on_error=lambda e: self._d_desc.setPlainText(f"详情获取失败：{e}"),
            owner=self,
        )

    def _apply_detail(self, iid: str, dt: dict) -> None:
        if not self._selected or str(self._selected.get("id") or "") != iid:
            return
        self._detail = dt
        self._d_title.setText(str(dt.get("name") or self._selected.get("name") or ""))
        self._d_meta.setText(
            f"店铺: {dt.get('shop', '—')} · 分类: {dt.get('category', '—')} · #{iid}"
            + (f"\n标签: {', '.join(str(t) for t in (dt.get('tags') or [])[:12])}" if dt.get("tags") else "")
        )
        self._d_desc.setPlainText(str(dt.get("description") or "(无文字描述)"))

    def _close_drawer(self) -> None:
        self._selected = None
        self._detail = None
        self._drawer.hide()
        self._rerender_results()

    def _toggle_drawer_stage(self) -> None:
        item = self._detail or self._selected
        if item:
            self.state.toggle_staged_booth_ref(item)
            self._sync_drawer_btn()

    def _sync_drawer_btn(self) -> None:
        if not self._selected:
            return
        staged = self.state.is_booth_ref_staged(str(self._selected.get("id") or ""))
        self._d_btn_stage.setText("已加入改模引用" if staged else "加入改模需求引用")

    def _open_drawer_url(self) -> None:
        url = str((self._detail or self._selected or {}).get("url") or "")
        if url:
            self.state.open_external_url(url)

    def on_activated(self) -> None:
        pass

    def refresh(self) -> None:
        if self._query_edit.text().strip():
            self._search(self._page)
