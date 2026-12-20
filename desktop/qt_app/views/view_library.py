"""Native PySide6 View 2 (v2 Studio): 素材库与 3D 预览 (LibraryView)."""
from __future__ import annotations

from pathlib import Path

from PySide6.QtCore import QSize, Qt
from PySide6.QtGui import QFont, QFontMetrics, QPixmap
from PySide6.QtWidgets import (
    QFileDialog,
    QFrame,
    QGridLayout,
    QHBoxLayout,
    QHeaderView,
    QLabel,
    QLineEdit,
    QListWidget,
    QListWidgetItem,
    QPushButton,
    QScrollArea,
    QSplitter,
    QStackedWidget,
    QTableWidget,
    QTableWidgetItem,
    QVBoxLayout,
    QWidget,
)

from services import catalog_service, mesh_preview
from ..icons import get_emblem_pixmap, get_icon
from ..state import AppState
from ..theme import COLORS
from ..widgets.viewer3d import MeshViewer3DWidget
from ..workers import run_async

CAT_COLORS = {
    "全部": "#f6b08e", "素体": "#e6a8b8", "衣服": "#6ec7d6", "头发": "#f5c76b",
    "配饰": "#c9a4e6", "道具": "#79dda5", "材质": "#ec946f", "面捕": "#8fd3d6",
    "插件": "#9aa8ba", "动作": "#d8c882", "音效": "#98b6f0", "字体": "#b4b9c4",
    "其他": "#798599", "未分类": "#5b6577",
}


def _fmt_size(bytes_val: int | None) -> str:
    b = int(bytes_val or 0)
    if b <= 0:
        return "—"
    if b < 1024:
        return f"{b} B"
    if b < 1024 * 1024:
        return f"{b / 1024:.1f} KB"
    return f"{b / (1024 * 1024):.2f} MB"


def _clear_layout(lay) -> None:
    while lay.count():
        it = lay.takeAt(0)
        w = it.widget()
        if w is not None:
            w.deleteLater()


class LibraryView(QWidget):
    """Elevated gallery asset browser with 3-point studio 3D preview & package inspector."""

    def __init__(self, state: AppState, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.state = state
        self._data: dict = {}
        self._category = "全部"
        self._base = ""
        self._query = ""
        self._selected_item: dict | None = None
        self._inspect_data: dict | None = None
        self._pkg_preview_paths: list[str] = []
        self._pkg_preview_idx = 0
        self._img_zoom = 1.0
        self._current_img_path = ""
        self._load_seq = 0
        self._inspect_seq = 0

        root = QHBoxLayout(self)
        root.setContentsMargins(0, 0, 0, 0)
        self._splitter = QSplitter(Qt.Orientation.Horizontal)
        self._splitter.setChildrenCollapsible(False)
        root.addWidget(self._splitter, 1)

        self._splitter.addWidget(self._build_sidebar())
        self._splitter.addWidget(self._build_center_grid())
        self._splitter.addWidget(self._build_preview_panel())
        self._splitter.setStretchFactor(0, 0)
        self._splitter.setStretchFactor(1, 2)
        self._splitter.setStretchFactor(2, 2)
        self._splitter.setSizes([182, 500, 480])

        self.state.staging_changed.connect(lambda _r, _b: self._on_staging_changed())
        self.state.active_project_changed.connect(lambda _p: self.refresh())

    def _build_sidebar(self) -> QFrame:
        panel = QFrame()
        panel.setProperty("panel", "true")
        panel.setMinimumWidth(164)
        panel.setMaximumWidth(220)
        lay = QVBoxLayout(panel)
        lay.setContentsMargins(10, 10, 10, 10)
        lay.setSpacing(6)

        hdr = QHBoxLayout()
        lbl = QLabel("分类筛选")
        lbl.setStyleSheet(f"color: {COLORS['muted']}; font-weight: 700; font-size: 12px;")
        hdr.addWidget(lbl)
        hdr.addStretch(1)
        btn_reset = QPushButton("重置")
        btn_reset.setProperty("variant", "ghost")
        btn_reset.setProperty("compact", "true")
        btn_reset.setFixedHeight(23)
        btn_reset.clicked.connect(self._reset_filters)
        hdr.addWidget(btn_reset)
        lay.addLayout(hdr)

        cat_scroll = QScrollArea()
        cat_scroll.setWidgetResizable(True)
        cat_scroll.setFrameShape(QFrame.Shape.NoFrame)
        cat_scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        cat_host = QWidget()
        self._cat_lay = QVBoxLayout(cat_host)
        self._cat_lay.setContentsMargins(0, 0, 2, 0)
        self._cat_lay.setSpacing(2)
        cat_scroll.setWidget(cat_host)
        lay.addWidget(cat_scroll, 2)

        b_lbl = QLabel("适配素体")
        b_lbl.setStyleSheet(f"color: {COLORS['muted']}; font-weight: 700; font-size: 11px; padding-top: 6px;")
        lay.addWidget(b_lbl)
        self._base_scroll = QScrollArea()
        self._base_scroll.setWidgetResizable(True)
        self._base_scroll.setFrameShape(QFrame.Shape.NoFrame)
        self._base_scroll.setMaximumHeight(96)
        base_host = QWidget()
        self._base_lay = QGridLayout(base_host)
        self._base_lay.setContentsMargins(0, 0, 0, 0)
        self._base_lay.setSpacing(4)
        self._base_scroll.setWidget(base_host)
        lay.addWidget(self._base_scroll)

        d_lbl = QLabel("索引目录")
        d_lbl.setStyleSheet(f"color: {COLORS['muted']}; font-weight: 700; font-size: 11px; padding-top: 6px;")
        lay.addWidget(d_lbl)
        self._dir_scroll = QScrollArea()
        self._dir_scroll.setWidgetResizable(True)
        self._dir_scroll.setFrameShape(QFrame.Shape.NoFrame)
        self._dir_scroll.setMaximumHeight(110)
        dir_host = QWidget()
        self._dir_lay = QVBoxLayout(dir_host)
        self._dir_lay.setContentsMargins(0, 0, 0, 0)
        self._dir_lay.setSpacing(3)
        self._dir_scroll.setWidget(dir_host)
        lay.addWidget(self._dir_scroll)
        return panel

    def _build_center_grid(self) -> QFrame:
        panel = QFrame()
        panel.setProperty("panel", "true")
        lay = QVBoxLayout(panel)
        lay.setContentsMargins(12, 11, 12, 10)
        lay.setSpacing(9)

        hdr = QHBoxLayout()
        hdr.setSpacing(8)
        ic = QLabel()
        ic.setPixmap(get_icon("library", COLORS["accent"], 16).pixmap(16, 16))
        hdr.addWidget(ic)
        title = QLabel("素材库")
        title.setStyleSheet(f"font-size: 14px; font-weight: 700; color: {COLORS['text']};")
        hdr.addWidget(title, 0)
        self._total_pill = QLabel("0 项")
        self._total_pill.setProperty("pill", "accent")
        hdr.addWidget(self._total_pill, 0)
        hdr.addStretch(1)

        self._search_edit = QLineEdit()
        self._search_edit.setPlaceholderText("搜索名称 / 素体 / 格式…")
        self._search_edit.setMinimumWidth(120)
        self._search_edit.setMaximumWidth(210)
        self._search_edit.returnPressed.connect(self._apply_search)
        hdr.addWidget(self._search_edit, 1)

        btn_scan = QPushButton("扫描目录")
        btn_scan.setIcon(get_icon("folder", COLORS["on_fill"], 13))
        btn_scan.setProperty("variant", "primary")
        btn_scan.clicked.connect(self._scan_folder)
        hdr.addWidget(btn_scan, 0)
        lay.addLayout(hdr)

        self._grid_scroll = QScrollArea()
        self._grid_scroll.setWidgetResizable(True)
        self._grid_scroll.setFrameShape(QFrame.Shape.NoFrame)
        self._grid_scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        self._grid_host = QWidget()
        self._grid_lay = QGridLayout(self._grid_host)
        self._grid_lay.setContentsMargins(0, 2, 4, 2)
        self._grid_lay.setSpacing(10)
        self._grid_lay.setAlignment(Qt.AlignmentFlag.AlignTop | Qt.AlignmentFlag.AlignLeft)
        self._grid_scroll.setWidget(self._grid_host)
        lay.addWidget(self._grid_scroll, 1)
        return panel

    def _build_preview_panel(self) -> QFrame:
        panel = QFrame()
        panel.setProperty("panel", "true")
        panel.setMinimumWidth(340)
        lay = QVBoxLayout(panel)
        lay.setContentsMargins(12, 11, 12, 10)
        lay.setSpacing(8)

        hdr = QHBoxLayout()
        hdr.setSpacing(8)
        self._prev_icon = QLabel()
        self._prev_icon.setPixmap(get_icon("cube", COLORS["cool"], 15).pixmap(15, 15))
        hdr.addWidget(self._prev_icon)
        self._prev_title = QLabel("预览区")
        self._prev_title.setStyleSheet(f"font-size: 14px; font-weight: 700; color: {COLORS['text']};")
        hdr.addWidget(self._prev_title, 1)
        self._btn_stage = QPushButton("加入改模需求")
        self._btn_stage.setProperty("compact", "true")
        self._btn_stage.setEnabled(False)
        self._btn_stage.clicked.connect(self._toggle_selected_stage)
        hdr.addWidget(self._btn_stage, 0)
        lay.addLayout(hdr)

        self._stack = QStackedWidget()
        lay.addWidget(self._stack, 1)

        # Page 0: Illustrated Empty
        p_empty = QFrame()
        p_empty.setObjectName("PreviewEmpty")
        p_empty.setStyleSheet(
            f"QFrame#PreviewEmpty {{ background: #0d1015; border: 1px solid {COLORS['edge']}; border-radius: 10px; }}"
        )
        pe = QVBoxLayout(p_empty)
        pe.setAlignment(Qt.AlignmentFlag.AlignCenter)
        pe.setSpacing(8)
        em = QLabel()
        em.setPixmap(get_emblem_pixmap("empty_library", 76))
        em.setAlignment(Qt.AlignmentFlag.AlignCenter)
        pe.addWidget(em)
        pt = QLabel("选择左侧任意素材即可预览")
        pt.setStyleSheet(f"font-size: 14px; font-weight: 700; color: {COLORS['text']}; border: none; background: transparent;")
        pt.setAlignment(Qt.AlignmentFlag.AlignCenter)
        pd = QLabel("支持：OBJ·FBX 三点布光 3D 查看器 · .unitypackage 内置封面与资源树\n图片缩放标注 · .prefab 组件摘要")
        pd.setAlignment(Qt.AlignmentFlag.AlignCenter)
        pd.setWordWrap(True)
        pd.setStyleSheet(f"color: {COLORS['faint']}; font-size: 12px; border: none; background: transparent;")
        pe.addWidget(pt)
        pe.addWidget(pd)
        self._stack.addWidget(p_empty)

        # Page 1: Studio 3D Mesh Viewer
        p_mesh = QWidget()
        ml = QVBoxLayout(p_mesh)
        ml.setContentsMargins(0, 0, 0, 0)
        ml.setSpacing(7)
        ctrl = QHBoxLayout()
        ctrl.setSpacing(4)
        self._mode_btns: dict[str, QPushButton] = {}
        for mid, label in (("shaded", "着色"), ("wireframe", "线框"), ("normal", "法线")):
            b = QPushButton(label)
            b.setCheckable(True)
            b.setChecked(mid == "shaded")
            b.setFixedHeight(26)
            b.setProperty("compact", "true")
            b.clicked.connect(lambda _c, m=mid: self._set_mesh_mode(m))
            self._mode_btns[mid] = b
            ctrl.addWidget(b)
        ctrl.addStretch(1)
        for pid, label in (("front", "正面"), ("side", "侧面"), ("back", "背面"), ("reset", "重置")):
            b = QPushButton(label)
            b.setFixedHeight(26)
            b.setProperty("compact", "true")
            b.clicked.connect(lambda _c, p=pid: self.viewer3d.set_preset(p))
            ctrl.addWidget(b)
        ml.addLayout(ctrl)
        self.viewer3d = MeshViewer3DWidget()
        ml.addWidget(self.viewer3d, 1)
        self._mesh_extra = QLabel("三点布光工作室渲染 · 左键旋转 · 右键平移 · 滚轮缩放")
        self._mesh_extra.setWordWrap(True)
        self._mesh_extra.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px;")
        ml.addWidget(self._mesh_extra)
        self._stack.addWidget(p_mesh)

        # Page 2: Image Zoom Viewer
        p_img = QWidget()
        il = QVBoxLayout(p_img)
        il.setContentsMargins(0, 0, 0, 0)
        il.setSpacing(6)
        ictrl = QHBoxLayout()
        b_out = QPushButton("−")
        b_out.setProperty("compact", "true")
        b_out.setFixedHeight(26)
        b_out.clicked.connect(lambda: self._zoom_image(0.8))
        self._img_pct = QLabel("100%")
        self._img_pct.setStyleSheet(f"color: {COLORS['muted']}; font-family: Consolas;")
        b_in = QPushButton("+")
        b_in.setProperty("compact", "true")
        b_in.setFixedHeight(26)
        b_in.clicked.connect(lambda: self._zoom_image(1.25))
        b_fit = QPushButton("适配")
        b_fit.setProperty("compact", "true")
        b_fit.setFixedHeight(26)
        b_fit.clicked.connect(lambda: self._zoom_image(0.0))
        b_annot = QPushButton("送去圈选反馈")
        b_annot.setIcon(get_icon("rect", COLORS["on_fill"], 12))
        b_annot.setProperty("variant", "primary")
        b_annot.setProperty("compact", "true")
        b_annot.setFixedHeight(26)
        b_annot.clicked.connect(self._send_to_annotator)
        for w in (b_out, self._img_pct, b_in, b_fit):
            ictrl.addWidget(w)
        ictrl.addStretch(1)
        ictrl.addWidget(b_annot)
        il.addLayout(ictrl)
        img_scroll = QScrollArea()
        img_scroll.setWidgetResizable(True)
        img_scroll.setStyleSheet("background: #0d1015; border: 1px solid #2d3545; border-radius: 8px;")
        self._img_lbl = QLabel()
        self._img_lbl.setAlignment(Qt.AlignmentFlag.AlignCenter)
        img_scroll.setWidget(self._img_lbl)
        il.addWidget(img_scroll, 1)
        self._stack.addWidget(p_img)

        # Page 3: .unitypackage Inspector
        p_pkg = QWidget()
        pl = QVBoxLayout(p_pkg)
        pl.setContentsMargins(0, 0, 0, 0)
        pl.setSpacing(7)
        pkg_nav = QHBoxLayout()
        self._pkg_idx_lbl = QLabel("")
        self._pkg_idx_lbl.setStyleSheet(f"color: {COLORS['muted']}; font-size: 11px;")
        self._pkg_prev_btn = QPushButton("上一张")
        self._pkg_prev_btn.setProperty("compact", "true")
        self._pkg_prev_btn.setFixedHeight(24)
        self._pkg_prev_btn.clicked.connect(lambda: self._step_pkg_preview(-1))
        self._pkg_next_btn = QPushButton("下一张")
        self._pkg_next_btn.setProperty("compact", "true")
        self._pkg_next_btn.setFixedHeight(24)
        self._pkg_next_btn.clicked.connect(lambda: self._step_pkg_preview(1))
        pkg_nav.addWidget(self._pkg_idx_lbl)
        pkg_nav.addStretch(1)
        pkg_nav.addWidget(self._pkg_prev_btn)
        pkg_nav.addWidget(self._pkg_next_btn)
        pl.addLayout(pkg_nav)

        self._pkg_cover = QLabel("未包含 preview.png 封面")
        self._pkg_cover.setAlignment(Qt.AlignmentFlag.AlignCenter)
        self._pkg_cover.setMinimumHeight(196)
        self._pkg_cover.setStyleSheet(
            f"background: #0d1015; border: 1px solid {COLORS['line']}; border-radius: 9px; color: {COLORS['faint']};"
        )
        pl.addWidget(self._pkg_cover)

        self._pkg_chips_host = QWidget()
        self._pkg_chips_lay = QGridLayout(self._pkg_chips_host)
        self._pkg_chips_lay.setContentsMargins(0, 0, 0, 0)
        self._pkg_chips_lay.setSpacing(5)
        pl.addWidget(self._pkg_chips_host)

        self._pkg_tree = QListWidget()
        self._pkg_tree.setStyleSheet("font-family: Consolas, monospace; font-size: 11px;")
        pl.addWidget(self._pkg_tree, 1)
        self._stack.addWidget(p_pkg)

        # Page 4: .prefab Inspector
        p_pf = QWidget()
        pfl = QVBoxLayout(p_pf)
        pfl.setContentsMargins(0, 0, 0, 0)
        pfl.setSpacing(6)
        self._pf_summary = QLabel("")
        self._pf_summary.setWordWrap(True)
        self._pf_summary.setStyleSheet(f"color: {COLORS['text']}; font-weight: 700;")
        pfl.addWidget(self._pf_summary)
        self._pf_table = QTableWidget(0, 2)
        self._pf_table.setHorizontalHeaderLabels(["组件类型", "数量"])
        self._pf_table.horizontalHeader().setSectionResizeMode(0, QHeaderView.ResizeMode.Stretch)
        self._pf_table.horizontalHeader().setSectionResizeMode(1, QHeaderView.ResizeMode.ResizeToContents)
        self._pf_table.verticalHeader().setVisible(False)
        pfl.addWidget(self._pf_table, 1)
        self._pf_refs = QLabel("")
        self._pf_refs.setWordWrap(True)
        self._pf_refs.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px;")
        pfl.addWidget(self._pf_refs)
        self._stack.addWidget(p_pf)

        # Footer
        self._meta_lbl = QLabel("")
        self._meta_lbl.setWordWrap(True)
        self._meta_lbl.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px;")
        lay.addWidget(self._meta_lbl)
        foot = QHBoxLayout()
        self._btn_reveal = QPushButton("在资源管理器中显示")
        self._btn_reveal.setIcon(get_icon("external", COLORS["muted"], 12))
        self._btn_reveal.setProperty("compact", "true")
        self._btn_reveal.setEnabled(False)
        self._btn_reveal.clicked.connect(self._reveal_selected)
        foot.addWidget(self._btn_reveal)
        foot.addStretch(1)
        lay.addLayout(foot)
        return panel

    def _render_catalog(self, data: dict) -> None:
        self._data = data or {}
        cats = self._data.get("categories") or catalog_service.ALL_CATEGORIES
        counts = self._data.get("category_counts") or {}
        total = int(self._data.get("total") or 0)
        self._total_pill.setText(f"{total} 项")

        _clear_layout(self._cat_lay)
        for cat in cats:
            c = counts.get("全部", total) if cat == "全部" else counts.get(cat, 0)
            btn = QPushButton(f"  {cat}   ({c})")
            btn.setCheckable(True)
            btn.setChecked(cat == self._category)
            dot = CAT_COLORS.get(cat, "#798599")
            active_bg = COLORS["accent_bg"] if cat == self._category else "transparent"
            active_fg = COLORS["accent_text"] if cat == self._category else COLORS["text"]
            btn.setStyleSheet(
                f"QPushButton {{ text-align: left; background: {active_bg}; color: {active_fg}; "
                f"border: none; border-left: 3px solid {dot if cat == self._category else 'transparent'}; "
                f"border-radius: 5px; padding: 4px 8px; font-weight: {'700' if cat == self._category else '500'}; }}"
                f"QPushButton:hover {{ background: {COLORS['raised']}; }}"
            )
            btn.clicked.connect(lambda _c, ct=cat: self._select_category(ct))
            self._cat_lay.addWidget(btn)
        self._cat_lay.addStretch(1)

        _clear_layout(self._base_lay)
        bases = self._data.get("bases") or []
        if not bases:
            lbl = QLabel("暂无素体标签")
            lbl.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px;")
            self._base_lay.addWidget(lbl, 0, 0)
        else:
            for idx, b in enumerate(bases):
                cb = QPushButton(b)
                cb.setFixedHeight(23)
                cb.setProperty("compact", "true")
                cb.setCheckable(True)
                cb.setChecked(b == self._base)
                if b == self._base:
                    cb.setStyleSheet(f"background: {COLORS['accent_bg']}; border-color: {COLORS['fill']}; color: {COLORS['accent_text']};")
                cb.clicked.connect(lambda _c, bn=b: self._toggle_base(bn))
                self._base_lay.addWidget(cb, idx // 2, idx % 2)

        _clear_layout(self._dir_lay)
        dirs = self._data.get("directories") or []
        if not dirs:
            lbl = QLabel("未挂载目录")
            lbl.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px;")
            self._dir_lay.addWidget(lbl)
        else:
            for d in dirs:
                row = QWidget()
                rl = QHBoxLayout(row)
                rl.setContentsMargins(2, 1, 2, 1)
                rl.setSpacing(4)
                nm = QLabel(f"{d.get('name', '')} ({d.get('count', 0)})")
                nm.setToolTip(str(d.get("path") or ""))
                nm.setStyleSheet(f"color: {COLORS['muted']}; font-size: 11px;")
                rl.addWidget(nm, 1)
                if d.get("origin") != "sources_json":
                    rm = QPushButton("×")
                    rm.setFixedSize(18, 18)
                    rm.setStyleSheet("border: none; background: transparent; padding: 0; min-height: 0;")
                    rm.clicked.connect(lambda _c, did=str(d.get("id") or ""): self._remove_dir(did))
                    rl.addWidget(rm)
                self._dir_lay.addWidget(row)
        self._dir_lay.addStretch(1)

        items = self._data.get("items") or []
        self._rebuild_grid(items)

        if items and (
            self._selected_item is None
            or not any(i.get("path") == self._selected_item.get("path") for i in items)
        ):
            pref = next((i for i in items if i.get("preview_kind") == "mesh"), items[0])
            self._select_item(pref)

    def _rebuild_grid(self, items: list[dict]) -> None:
        _clear_layout(self._grid_lay)
        if not items:
            empty = QWidget()
            el = QVBoxLayout(empty)
            el.setAlignment(Qt.AlignmentFlag.AlignCenter)
            el.setSpacing(8)
            em = QLabel()
            em.setPixmap(get_emblem_pixmap("empty_library", 72))
            em.setAlignment(Qt.AlignmentFlag.AlignCenter)
            el.addWidget(em)
            txt = QLabel("暂无匹配的本地素材\n点击右上角「扫描目录」只读索引 .unitypackage / .obj / .fbx / .prefab 或图片素材")
            txt.setAlignment(Qt.AlignmentFlag.AlignCenter)
            txt.setWordWrap(True)
            txt.setStyleSheet(f"color: {COLORS['muted']}; padding: 12px;")
            el.addWidget(txt)
            self._grid_lay.addWidget(empty, 0, 0, 1, 2)
            return

        vp_w = self._grid_scroll.viewport().width()
        cols = 2 if vp_w < 580 else 3
        sel_path = self._selected_item.get("path") if self._selected_item else None
        for idx, item in enumerate(items):
            picked = self.state.is_resource_staged(str(item.get("id") or ""))
            selected = item.get("path") == sel_path
            card = QFrame()
            card.setObjectName("AssetTile")
            card.setMinimumWidth(164)
            border = COLORS["fill"] if picked else (COLORS["accent"] if selected else COLORS["line"])
            bg = COLORS["accent_bg"] if picked else COLORS["raised"]
            card.setStyleSheet(
                f"QFrame#AssetTile {{ background: {bg}; border: 1.5px solid {border}; border-radius: 10px; }}"
                f"QFrame#AssetTile:hover {{ border: 1.5px solid {COLORS['accent']}; background: {COLORS['elevated']}; }}"
            )
            card.setCursor(Qt.CursorShape.PointingHandCursor)

            cl = QVBoxLayout(card)
            cl.setContentsMargins(7, 7, 7, 8)
            cl.setSpacing(5)

            # Hero cover frame with floating frosted category badge
            cover_frame = QFrame()
            cover_frame.setObjectName("AssetCover")
            cover_frame.setFixedHeight(108)
            cover_frame.setStyleSheet(
                f"QFrame#AssetCover {{ background: #0d1015; border: 1px solid {COLORS['edge']}; border-radius: 7px; }}"
            )
            cf_lay = QVBoxLayout(cover_frame)
            cf_lay.setContentsMargins(4, 4, 4, 4)
            cf_lay.setSpacing(0)

            cover = QLabel()
            cover.setAlignment(Qt.AlignmentFlag.AlignCenter)
            cover.setStyleSheet("border: none; background: transparent;")
            tp = item.get("thumbnail_path")
            if tp and Path(str(tp)).is_file():
                pm = QPixmap(str(tp))
                if not pm.isNull():
                    cover.setPixmap(pm.scaled(168, 92, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation))
                else:
                    cover.setPixmap(get_icon("package", COLORS["muted"], 30).pixmap(30, 30))
            else:
                k = str(item.get("preview_kind") or "")
                ic_name = "cube" if k == "mesh" else ("package" if k == "unitypackage" else ("image" if k == "image" else "folder"))
                ic_col = COLORS["cool"] if k == "mesh" else (COLORS["accent"] if k == "unitypackage" else COLORS["muted"])
                cover.setPixmap(get_icon(ic_name, ic_col, 32).pixmap(32, 32))
            cf_lay.addWidget(cover, 1)

            badge_row = QHBoxLayout()
            badge_row.setContentsMargins(2, 0, 2, 0)
            ext_txt = str(item.get("ext") or item.get("kind") or "").upper().lstrip(".")
            fmt_pill = QLabel(ext_txt)
            fmt_pill.setStyleSheet(
                f"background: rgba(13,16,21,220); border: 1px solid {COLORS['line']}; border-radius: 4px; "
                f"color: {COLORS['muted']}; font-size: 9px; font-weight: 700; padding: 1px 5px;"
            )
            badge_row.addWidget(fmt_pill)
            badge_row.addStretch(1)
            cat_badge = QLabel(str(item.get("category") or "未分类"))
            cat_col = CAT_COLORS.get(str(item.get("category") or ""), "#798599")
            cat_badge.setStyleSheet(
                f"background: rgba(13,16,21,220); border: 1px solid {cat_col}; border-radius: 4px; "
                f"color: {cat_col}; font-size: 9px; font-weight: 700; padding: 1px 5px;"
            )
            badge_row.addWidget(cat_badge)
            cf_lay.addLayout(badge_row)
            cl.addWidget(cover_frame)

            raw_name = str(item.get("name") or "")
            name_lbl = QLabel()
            name_font = QFont("Microsoft YaHei UI")
            name_font.setPixelSize(12)
            name_font.setWeight(QFont.Weight.DemiBold)
            name_lbl.setFont(name_font)
            name_lbl.setToolTip(raw_name)
            name_lbl.setStyleSheet(f"border: none; background: transparent; color: {COLORS['text']};")
            name_lbl.setText(QFontMetrics(name_font).elidedText(raw_name, Qt.TextElideMode.ElideMiddle, 148))
            cl.addWidget(name_lbl)

            foot = QHBoxLayout()
            foot.setSpacing(4)
            sz_lbl = QLabel(_fmt_size(item.get("size_bytes")))
            sz_lbl.setStyleSheet(f"border: none; background: transparent; color: {COLORS['faint']}; font-size: 10px;")
            foot.addWidget(sz_lbl, 1)
            pick_btn = QPushButton("已加入" if picked else "+ 需求")
            pick_btn.setFixedHeight(24)
            pick_btn.setProperty("compact", "true")
            if picked:
                pick_btn.setProperty("variant", "primary")
            pick_btn.clicked.connect(lambda _c, it=item: self.state.toggle_staged_resource(it))
            foot.addWidget(pick_btn)
            cl.addLayout(foot)

            card.mousePressEvent = lambda _e, it=item: self._select_item(it)  # type: ignore[method-assign]
            self._grid_lay.addWidget(card, idx // cols, idx % cols)
        for c in range(cols):
            self._grid_lay.setColumnStretch(c, 1)

    def _select_item(self, item: dict) -> None:
        self._selected_item = item
        self._prev_title.setText(str(item.get("name") or "预览区"))
        self._btn_stage.setEnabled(True)
        self._btn_reveal.setEnabled(True)
        self._sync_stage_button()
        self._rebuild_grid(self._data.get("items") or [])

        self._inspect_seq += 1
        seq = self._inspect_seq
        path = str(item.get("path") or "")
        kind = str(item.get("preview_kind") or "")
        ic_name = "cube" if kind == "mesh" else ("package" if kind == "unitypackage" else ("image" if kind == "image" else "folder"))
        ic_col = COLORS["cool"] if kind == "mesh" else COLORS["accent"]
        self._prev_icon.setPixmap(get_icon(ic_name, ic_col, 15).pixmap(15, 15))
        self._meta_lbl.setText(f"{item.get('category', '未分类')} · {item.get('ext', '')} · {_fmt_size(item.get('size_bytes'))}\n{path}")

        if kind == "mesh":
            self._stack.setCurrentIndex(1)
            self.viewer3d.clear()
            self._mesh_extra.setText("正在解析 3D 网格几何…")
            run_async(
                mesh_preview.parse_mesh_file,
                Path(path),
                60000,
                on_success=lambda md: self._apply_mesh_data(seq, md),
                on_error=lambda e: self._mesh_extra.setText(f"3D 解析失败：{e}") if seq == self._inspect_seq else None,
                owner=self,
            )
            return

        run_async(
            catalog_service.inspect_asset,
            path,
            self.state.allowlist,
            on_success=lambda ins: self._apply_inspect_data(seq, item, ins),
            on_error=lambda e: self.state.notify(f"解析素材失败：{e}", "error") if seq == self._inspect_seq else None,
            owner=self,
        )

    def _apply_mesh_data(self, seq: int, md: dict) -> None:
        if seq != self._inspect_seq:
            return
        self.viewer3d.set_mesh(md)
        st = md.get("stats") or {}
        parts = []
        src = int(st.get("source_triangles") or 0)
        cur = int(st.get("triangles") or 0)
        if src > cur:
            parts.append(f"原始三角面 {src:,}，已降面预览 {cur:,}")
        mats = st.get("materials") or []
        if mats:
            parts.append("材质: " + ", ".join(str(m) for m in mats[:6]))
        parts.append("三点工作室布光")
        self._mesh_extra.setText(" · ".join(parts))

    def _apply_inspect_data(self, seq: int, item: dict, ins: dict) -> None:
        if seq != self._inspect_seq:
            return
        self._inspect_data = ins
        sha = str(ins.get("sha256") or "")
        self._meta_lbl.setText(
            f"{item.get('category', '未分类')} · {ins.get('ext', '')} · {_fmt_size(ins.get('size_bytes'))}"
            + (f" · SHA-256: {sha[:20]}…" if sha else "")
            + f"\n{ins.get('path', '')}"
        )

        pkind = ins.get("preview_kind")
        if pkind == "image" and isinstance(ins.get("image"), dict):
            img_info = ins["image"]
            img_path = str(img_info.get("path") or ins.get("path") or "")
            self._current_img_path = img_path
            self._img_zoom = 1.0
            self._render_zoom_image()
            self._stack.setCurrentIndex(2)
        elif pkind == "unitypackage" and isinstance(ins.get("unitypackage"), dict):
            up = ins["unitypackage"]
            self._pkg_preview_paths = [str(p) for p in (up.get("preview_paths") or []) if Path(str(p)).is_file()]
            self._pkg_preview_idx = 0
            self._render_pkg_preview()
            _clear_layout(self._pkg_chips_lay)
            bd = up.get("breakdown") or {}
            chips = [("共", f"{up.get('asset_count', up.get('entry_count', 0))} 项")]
            for k, v in bd.items():
                if v:
                    chips.append((k, str(v)))
            for idx, (k, v) in enumerate(chips):
                lbl = QLabel(f"{k}: {v}")
                lbl.setProperty("pill", "accent" if idx == 0 else "muted")
                self._pkg_chips_lay.addWidget(lbl, idx // 3, idx % 3)
            self._pkg_tree.clear()
            for sp in (up.get("sample_paths") or []):
                QListWidgetItem(str(sp), self._pkg_tree)
            self._stack.setCurrentIndex(3)
        elif pkind == "prefab" and isinstance(ins.get("prefab"), dict):
            pf = ins["prefab"]
            self._pf_summary.setText(f"{pf.get('name', '')}  ·  {pf.get('game_objects', 0)} 个 GameObject")
            comps = pf.get("components") or []
            self._pf_table.setRowCount(len(comps))
            for r, c in enumerate(comps):
                self._pf_table.setItem(r, 0, QTableWidgetItem(str(c.get("type", ""))))
                self._pf_table.setItem(r, 1, QTableWidgetItem(str(c.get("count", 0))))
            refs = []
            if pf.get("mesh_refs"):
                refs.append("网格引用: " + ", ".join(str(x) for x in pf["mesh_refs"][:6]))
            if pf.get("material_refs"):
                refs.append("材质引用: " + ", ".join(str(x) for x in pf["material_refs"][:6]))
            self._pf_refs.setText("\n".join(refs))
            self._stack.setCurrentIndex(4)
        else:
            self._stack.setCurrentIndex(0)

    def _render_pkg_preview(self) -> None:
        if not self._pkg_preview_paths:
            self._pkg_idx_lbl.setText("未包含内置 preview.png 封面")
            self._pkg_prev_btn.setEnabled(False)
            self._pkg_next_btn.setEnabled(False)
            self._pkg_cover.setPixmap(QPixmap())
            self._pkg_cover.setText("未包含 preview.png 封面")
            return
        idx = self._pkg_preview_idx % len(self._pkg_preview_paths)
        self._pkg_idx_lbl.setText(f"内置预览图 ({idx + 1}/{len(self._pkg_preview_paths)})")
        multi = len(self._pkg_preview_paths) > 1
        self._pkg_prev_btn.setEnabled(multi)
        self._pkg_next_btn.setEnabled(multi)
        pm = QPixmap(self._pkg_preview_paths[idx])
        if not pm.isNull():
            self._pkg_cover.setPixmap(pm.scaled(360, 210, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation))
            self._pkg_cover.setText("")
        else:
            self._pkg_cover.setText("预览图解码失败")

    def _step_pkg_preview(self, delta: int) -> None:
        if self._pkg_preview_paths:
            self._pkg_preview_idx = (self._pkg_preview_idx + delta) % len(self._pkg_preview_paths)
            self._render_pkg_preview()

    def _zoom_image(self, factor: float) -> None:
        self._img_zoom = 1.0 if factor == 0.0 else max(0.25, min(4.0, self._img_zoom * factor))
        self._render_zoom_image()

    def _render_zoom_image(self) -> None:
        self._img_pct.setText(f"{int(round(self._img_zoom * 100))}%")
        pm = QPixmap(self._current_img_path)
        if pm.isNull():
            self._img_lbl.setText("无法加载图片")
            return
        tw = max(40, int(round(pm.width() * self._img_zoom * 0.6))) if self._img_zoom != 1.0 else min(380, pm.width())
        th = max(40, int(round(pm.height() * self._img_zoom * 0.6))) if self._img_zoom != 1.0 else min(320, pm.height())
        self._img_lbl.setPixmap(pm.scaled(tw, th, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation))

    def _send_to_annotator(self) -> None:
        if self._current_img_path:
            self.state.annotate_image_requested.emit(self._current_img_path)
            self.state.navigate_requested.emit("workbench")

    def _set_mesh_mode(self, mode: str) -> None:
        self.viewer3d.set_render_mode(mode)
        for mid, btn in self._mode_btns.items():
            btn.setChecked(mid == mode)

    def _toggle_selected_stage(self) -> None:
        if self._selected_item:
            self.state.toggle_staged_resource(self._selected_item)

    def _sync_stage_button(self) -> None:
        if not self._selected_item:
            return
        picked = self.state.is_resource_staged(str(self._selected_item.get("id") or ""))
        self._btn_stage.setText("已加入需求" if picked else "加入改模需求")
        self._btn_stage.setProperty("variant", "primary" if picked else "")
        self._btn_stage.style().unpolish(self._btn_stage)
        self._btn_stage.style().polish(self._btn_stage)

    def _on_staging_changed(self) -> None:
        self._sync_stage_button()
        if self._data.get("items"):
            self._rebuild_grid(self._data["items"])

    def _reveal_selected(self) -> None:
        if self._selected_item and self._selected_item.get("path"):
            self.state.open_local_path(str(self._selected_item["path"]), reveal=True)

    def _select_category(self, cat: str) -> None:
        self._category = cat
        self.refresh()

    def _toggle_base(self, base: str) -> None:
        self._base = "" if self._base == base else base
        self.refresh()

    def _reset_filters(self) -> None:
        self._category = "全部"
        self._base = ""
        self._query = ""
        self._search_edit.clear()
        self.refresh()

    def _apply_search(self) -> None:
        self._query = self._search_edit.text().strip()
        self.refresh()

    def _scan_folder(self) -> None:
        folder = QFileDialog.getExistingDirectory(self, "选择本地素材目录（仅只读扫描，不修改文件）")
        if not folder:
            return
        run_async(
            catalog_service.scan_directory,
            folder,
            self.state.allowlist,
            recursive=True,
            on_success=lambda res: (
                self.state.notify(f"扫描完成：新增/更新 {res.get('added_items', 0)} 项", "ok"),
                self.refresh(),
            ),
            on_error=lambda e: self.state.notify(f"扫描失败：{e}", "error"),
            owner=self,
        )

    def _remove_dir(self, dir_id: str) -> None:
        run_async(
            catalog_service.remove_directory,
            dir_id,
            on_success=lambda _r: (self.state.notify("已移除目录索引记录（原文件未删除）", "ok"), self.refresh()),
            on_error=lambda e: self.state.notify(str(e), "error"),
            owner=self,
        )

    def on_activated(self) -> None:
        self.refresh()

    def refresh(self) -> None:
        self._load_seq += 1
        seq = self._load_seq
        run_async(
            catalog_service.query_catalog,
            self.state.active_project,
            self.state.allowlist,
            query=self._query,
            category="" if self._category == "全部" else self._category,
            base=self._base,
            offset=0,
            limit=60,
            on_success=lambda data: self._render_catalog(data) if seq == self._load_seq else None,
            on_error=lambda e: self.state.notify(f"加载素材库失败：{e}", "error"),
            owner=self,
        )
