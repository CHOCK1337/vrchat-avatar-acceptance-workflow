"""Native PySide6 View 4 (v2 Studio): 作者工具复核 (AuthoringView)."""
from __future__ import annotations

from pathlib import Path

from PySide6.QtCore import Qt
from PySide6.QtGui import QColor
from PySide6.QtWidgets import (
    QComboBox,
    QFrame,
    QHBoxLayout,
    QHeaderView,
    QLabel,
    QPushButton,
    QScrollArea,
    QTableWidget,
    QTableWidgetItem,
    QVBoxLayout,
    QWidget,
)

from services import authoring_service
from ..icons import get_icon
from ..state import AppState
from ..theme import COLORS
from ..widgets.compare_slider import ImageCompareWidget
from ..workers import run_async


def _fmt_metric(v) -> str:
    if v is None:
        return "—"
    if isinstance(v, list):
        return " / ".join(str(x) for x in v)
    return str(v)


def _clear_layout(lay) -> None:
    while lay.count():
        it = lay.takeAt(0)
        w = it.widget()
        if w is not None:
            w.deleteLater()


class AuthoringView(QWidget):
    """Read-only FitReport inspector with hero KPIs, glowing slider & crossing delta cells."""

    def __init__(self, state: AppState, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.state = state
        self._data: dict = {}
        self._selected_report_id: str = ""
        self._snapshots: list[dict] = []

        outer = QVBoxLayout(self)
        outer.setContentsMargins(0, 0, 0, 0)

        scroll = QScrollArea()
        scroll.setWidgetResizable(True)
        scroll.setFrameShape(QFrame.Shape.NoFrame)
        scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        content = QWidget()
        self._lay = QVBoxLayout(content)
        self._lay.setContentsMargins(0, 0, 4, 0)
        self._lay.setSpacing(10)
        scroll.setWidget(content)
        outer.addWidget(scroll, 1)

        # Honest capability banner
        banner = QFrame()
        banner.setProperty("banner", "warn")
        bl = QHBoxLayout(banner)
        bl.setContentsMargins(12, 9, 12, 9)
        bl.setSpacing(10)
        wic = QLabel()
        wic.setPixmap(get_icon("warn", COLORS["warn"], 18).pixmap(18, 18))
        bl.addWidget(wic)
        btext = QVBoxLayout()
        bt = QLabel("能力边界说明：离线只读复核视图")
        bt.setStyleSheet(f"font-weight: 700; color: {COLORS['warn']}; font-size: 12px;")
        self._cap_lbl = QLabel(
            "跨本体网格拟合、MochiFitter 转换、NDMF/VRChat SDK 构建及实时渲染运行在 Unity 2022.3 + VRChat SDK 内；本桌面端仅提供只读报告核查与前后证据对比。"
        )
        self._cap_lbl.setWordWrap(True)
        self._cap_lbl.setStyleSheet(f"color: {COLORS['text']}; font-size: 12px;")
        btext.addWidget(bt)
        btext.addWidget(self._cap_lbl)
        bl.addLayout(btext, 1)

        self._unity_pill = QLabel("Unity 未运行")
        self._unity_pill.setProperty("pill", "muted")
        bl.addWidget(self._unity_pill)
        btn_open_dir = QPushButton("作者目录")
        btn_open_dir.setIcon(get_icon("folder", COLORS["muted"], 13))
        btn_open_dir.clicked.connect(self._open_author_dir)
        bl.addWidget(btn_open_dir)
        self._lay.addWidget(banner)

        # Top-accented KPI hero panel
        kpi_panel = QFrame()
        kpi_panel.setProperty("panel", "true")
        kpl = QVBoxLayout(kpi_panel)
        kpl.setContentsMargins(12, 11, 12, 12)
        kpl.setSpacing(9)

        kh = QHBoxLayout()
        kic = QLabel()
        kic.setPixmap(get_icon("authoring", COLORS["accent"], 16).pixmap(16, 16))
        kh.addWidget(kic)
        kt = QLabel("FitReport 与构建清单")
        kt.setStyleSheet(f"font-size: 14px; font-weight: 700; color: {COLORS['text']};")
        kh.addWidget(kt)
        kh.addStretch(1)
        kh.addWidget(QLabel("FitReport:"))
        self._report_combo = QComboBox()
        self._report_combo.setMinimumWidth(380)
        self._report_combo.setMaximumWidth(480)
        self._report_combo.setSizeAdjustPolicy(QComboBox.SizeAdjustPolicy.AdjustToMinimumContentsLengthWithIcon)
        self._report_combo.currentIndexChanged.connect(self._on_report_changed)
        kh.addWidget(self._report_combo)
        kpl.addLayout(kh)

        krow = QHBoxLayout()
        krow.setSpacing(9)
        self._kpi_vals: dict[str, QLabel] = {}
        kpi_specs = [
            ("counts", "拟合报告 / 清单", COLORS["accent"]),
            ("review", "待人工复核部件", COLORS["warn"]),
            ("physics", "物理已重绑 / 引用", COLORS["cool"]),
            ("menu", "菜单校验", COLORS["ok"]),
            ("fc", "Finish Check", COLORS["ok"]),
        ]
        for idx, (key, label, accent_c) in enumerate(kpi_specs):
            c = QFrame()
            c.setObjectName(f"KpiCard{idx}")
            c.setStyleSheet(
                f"QFrame#KpiCard{idx} {{ background: {COLORS['raised']}; border: 1px solid {COLORS['line']}; "
                f"border-top: 2px solid {accent_c}; border-radius: 9px; }}"
            )
            cl = QVBoxLayout(c)
            cl.setContentsMargins(12, 10, 12, 10)
            cl.setSpacing(3)
            l1 = QLabel(label)
            l1.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px; border: none; background: transparent;")
            l2 = QLabel("—")
            l2.setStyleSheet(f"font-size: 20px; font-weight: 700; color: {COLORS['text']}; border: none; background: transparent;")
            cl.addWidget(l1)
            cl.addWidget(l2)
            self._kpi_vals[key] = l2
            krow.addWidget(c, 1)
        kpl.addLayout(krow)
        self._lay.addWidget(kpi_panel)

        # Before/After Comparison Slider Panel
        cmp_panel = QFrame()
        cmp_panel.setProperty("panel", "true")
        cpl = QVBoxLayout(cmp_panel)
        cpl.setContentsMargins(12, 11, 12, 12)
        cpl.setSpacing(8)
        ch = QHBoxLayout()
        ch.setSpacing(7)
        sic = QLabel()
        sic.setPixmap(get_icon("sliders", COLORS["cool"], 15).pixmap(15, 15))
        ch.addWidget(sic)
        ct = QLabel("前后效果对比（Before / After）")
        ct.setStyleSheet(f"font-size: 14px; font-weight: 700; color: {COLORS['text']};")
        ch.addWidget(ct)
        ch.addStretch(1)

        ch.addWidget(QLabel("前:"))
        self._before_combo = QComboBox()
        self._before_combo.setMinimumWidth(195)
        self._before_combo.setMaximumWidth(280)
        self._before_combo.currentIndexChanged.connect(self._update_compare_images)
        ch.addWidget(self._before_combo)

        ch.addWidget(QLabel("后:"))
        self._after_combo = QComboBox()
        self._after_combo.setMinimumWidth(195)
        self._after_combo.setMaximumWidth(280)
        self._after_combo.currentIndexChanged.connect(self._update_compare_images)
        ch.addWidget(self._after_combo)

        self._btn_curtain = QPushButton("卷帘滑动")
        self._btn_curtain.setCheckable(True)
        self._btn_curtain.setChecked(True)
        self._btn_curtain.setProperty("compact", "true")
        self._btn_curtain.clicked.connect(lambda: self._set_cmp_mode("curtain"))
        self._btn_sbs = QPushButton("并排对比")
        self._btn_sbs.setCheckable(True)
        self._btn_sbs.setProperty("compact", "true")
        self._btn_sbs.clicked.connect(lambda: self._set_cmp_mode("side_by_side"))
        ch.addWidget(self._btn_curtain)
        ch.addWidget(self._btn_sbs)
        cpl.addLayout(ch)

        self.compare_widget = ImageCompareWidget()
        self.compare_widget.setMinimumHeight(290)
        cpl.addWidget(self.compare_widget)
        self._lay.addWidget(cmp_panel)

        # Pose crossing metrics table w/ Delta column
        tbl_panel = QFrame()
        tbl_panel.setProperty("panel", "true")
        tl = QVBoxLayout(tbl_panel)
        tl.setContentsMargins(12, 11, 12, 12)
        tl.setSpacing(7)
        th = QHBoxLayout()
        tt = QLabel("分部位姿态穿模指标")
        tt.setStyleSheet(f"font-size: 14px; font-weight: 700; color: {COLORS['text']};")
        th.addWidget(tt)
        self._body_pill = QLabel("")
        self._body_pill.setProperty("pill", "accent")
        self._body_pill.hide()
        th.addWidget(self._body_pill)
        th.addStretch(1)
        self._garment_lbl = QLabel("")
        self._garment_lbl.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px;")
        th.addWidget(self._garment_lbl)
        tl.addLayout(th)

        self._parts_table = QTableWidget(0, 9)
        self._parts_table.setHorizontalHeaderLabels(
            ["部件路径", "源网格", "Before", "After", "穿模变化", "BuiltBefore", "BuiltAfter", "形态键", "复核状态"]
        )
        hdr = self._parts_table.horizontalHeader()
        hdr.setSectionResizeMode(0, QHeaderView.ResizeMode.Stretch)
        for col in range(1, 9):
            hdr.setSectionResizeMode(col, QHeaderView.ResizeMode.ResizeToContents)
        self._parts_table.verticalHeader().setVisible(False)
        self._parts_table.setSortingEnabled(True)
        self._parts_table.setMinimumHeight(188)
        self._parts_table.setEditTriggers(QTableWidget.EditTrigger.NoEditTriggers)
        self._parts_table.setSelectionBehavior(QTableWidget.SelectionBehavior.SelectRows)
        tl.addWidget(self._parts_table)
        self._lay.addWidget(tbl_panel)

        # Bottom notes & manifests
        bot = QHBoxLayout()
        bot.setSpacing(10)
        notes_panel = QFrame()
        notes_panel.setProperty("panel", "true")
        nl = QVBoxLayout(notes_panel)
        nl.setContentsMargins(12, 10, 12, 10)
        nt = QLabel("手动检查与穿搭规则")
        nt.setStyleSheet(f"font-size: 13px; font-weight: 700; color: {COLORS['text']};")
        nl.addWidget(nt)
        self._notes_lbl = QLabel("无额外备注")
        self._notes_lbl.setWordWrap(True)
        self._notes_lbl.setStyleSheet(f"color: {COLORS['muted']}; font-size: 12px;")
        nl.addWidget(self._notes_lbl)
        nl.addStretch(1)

        mf_panel = QFrame()
        mf_panel.setProperty("panel", "true")
        ml = QVBoxLayout(mf_panel)
        ml.setContentsMargins(12, 10, 12, 10)
        mt = QLabel("AuthorBuildManifest 清单")
        mt.setStyleSheet(f"font-size: 13px; font-weight: 700; color: {COLORS['text']};")
        ml.addWidget(mt)
        self._mf_lay = QVBoxLayout()
        self._mf_lay.setSpacing(6)
        ml.addLayout(self._mf_lay)
        ml.addStretch(1)

        bot.addWidget(notes_panel, 1)
        bot.addWidget(mf_panel, 1)
        self._lay.addLayout(bot)

        self.state.active_project_changed.connect(lambda _p: self.refresh())

    def _set_cmp_mode(self, mode: str) -> None:
        self.compare_widget.set_mode(mode)
        self._btn_curtain.setChecked(mode == "curtain")
        self._btn_sbs.setChecked(mode == "side_by_side")

    def _open_author_dir(self) -> None:
        proj = self.state.active_project
        if not proj:
            return
        author = Path(proj) / "Assets" / "AvatarWorkbenchAuthor"
        self.state.open_local_path(str(author if author.is_dir() else proj))

    def _render_overview(self, data: dict) -> None:
        self._data = data or {}
        if self._data.get("capability_note"):
            self._cap_lbl.setText(str(self._data["capability_note"]))
        running = bool(self._data.get("unity_running"))
        self._unity_pill.setText("Unity 运行中" if running else "Unity 未运行")
        self._unity_pill.setProperty("pill", "ok" if running else "muted")
        self._unity_pill.style().unpolish(self._unity_pill)
        self._unity_pill.style().polish(self._unity_pill)

        reports = self._data.get("fit_reports") or []
        manifests = self._data.get("manifests") or []
        self._report_combo.blockSignals(True)
        self._report_combo.clear()
        if not reports:
            self._report_combo.addItem("未找到 FitReport.json", "")
        else:
            for r in reports:
                self._report_combo.addItem(f"{r.get('name', '')} ({r.get('status', '—')})", r.get("id", ""))
        self._report_combo.blockSignals(False)

        self._kpi_vals["counts"].setText(f"{len(reports)} / {len(manifests)}")
        fc = self._data.get("finish_check")
        if isinstance(fc, dict):
            ok = bool(fc.get("passed"))
            self._kpi_vals["fc"].setText("通过" if ok else "存在问题")
            self._kpi_vals["fc"].setStyleSheet(
                f"font-size: 16px; font-weight: 700; color: {COLORS['ok'] if ok else COLORS['error']}; border: none; background: transparent;"
            )
        else:
            self._kpi_vals["fc"].setText("无记录")
            self._kpi_vals["fc"].setStyleSheet(
                f"font-size: 16px; font-weight: 700; color: {COLORS['muted']}; border: none; background: transparent;"
            )

        self._snapshots = self._data.get("snapshots") or []
        self._before_combo.blockSignals(True)
        self._after_combo.blockSignals(True)
        self._before_combo.clear()
        self._after_combo.clear()
        for s in self._snapshots:
            lbl = str(s.get("label") or s.get("name") or "")
            self._before_combo.addItem(lbl, s.get("path", ""))
            self._after_combo.addItem(lbl, s.get("path", ""))
        if self._snapshots:
            b_idx = next((i for i, s in enumerate(self._snapshots) if s.get("kind") == "before"), 0)
            a_idx = next((i for i, s in enumerate(self._snapshots) if s.get("kind") == "after"), min(1, len(self._snapshots) - 1))
            self._before_combo.setCurrentIndex(b_idx)
            self._after_combo.setCurrentIndex(a_idx)
        self._before_combo.blockSignals(False)
        self._after_combo.blockSignals(False)
        self._update_compare_images()

        _clear_layout(self._mf_lay)
        if not manifests:
            lbl = QLabel("未找到 Projects/*/*.json")
            lbl.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px;")
            self._mf_lay.addWidget(lbl)
        else:
            for m in manifests:
                card = QFrame()
                card.setObjectName("ManifestCard")
                card.setStyleSheet(
                    f"QFrame#ManifestCard {{ background: {COLORS['raised']}; border: 1px solid {COLORS['line']}; border-radius: 7px; }}"
                )
                cl = QVBoxLayout(card)
                cl.setContentsMargins(10, 7, 10, 7)
                cl.setSpacing(2)
                ml1 = QLabel(str(m.get("name") or ""))
                ml1.setStyleSheet(f"font-weight: 600; color: {COLORS['text']}; border: none; background: transparent;")
                cl.addWidget(ml1)
                sub = QLabel(f"{m.get('source_avatar') or '—'} → {m.get('target_avatar') or '—'}")
                sub.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px; border: none; background: transparent;")
                cl.addWidget(sub)
                self._mf_lay.addWidget(card)

        self._render_selected_report()

    def _on_report_changed(self) -> None:
        self._selected_report_id = str(self._report_combo.currentData() or "")
        self._render_selected_report()

    def _render_selected_report(self) -> None:
        reports = self._data.get("fit_reports") or []
        report = next((r for r in reports if r.get("id") == self._selected_report_id), reports[0] if reports else None)

        if not report:
            self._kpi_vals["review"].setText("0")
            self._kpi_vals["physics"].setText("0 / 0")
            self._kpi_vals["menu"].setText("—")
            self._body_pill.hide()
            self._garment_lbl.setText("")
            self._parts_table.setRowCount(0)
            self._notes_lbl.setText("无额外备注")
            return

        need_cnt = int(report.get("needs_review_count") or 0)
        self._kpi_vals["review"].setText(str(need_cnt))
        self._kpi_vals["review"].setStyleSheet(
            f"font-size: 20px; font-weight: 700; color: {COLORS['warn'] if need_cnt > 0 else COLORS['ok']}; border: none; background: transparent;"
        )
        self._kpi_vals["physics"].setText(
            f"{report.get('rebound_physics_references', 0)} / {report.get('physics_references', 0)}"
        )
        verified = bool(report.get("built_menu_verified"))
        self._kpi_vals["menu"].setText("已通过" if verified else "未确认")
        self._kpi_vals["menu"].setStyleSheet(
            f"font-size: 16px; font-weight: 700; color: {COLORS['ok'] if verified else COLORS['muted']}; border: none; background: transparent;"
        )

        self._body_pill.setText(f"{report.get('source_body') or '源素体'} → {report.get('target_body') or '目标素体'}")
        self._body_pill.show()
        self._garment_lbl.setText(f"衣物: {report.get('garment', '')}" if report.get("garment") else "")

        parts = report.get("parts") or []
        self._parts_table.setSortingEnabled(False)
        self._parts_table.setRowCount(len(parts))
        for r, p in enumerate(parts):
            bv = p.get("before", -1)
            av = p.get("after", -1)
            self._parts_table.setItem(r, 0, QTableWidgetItem(str(p.get("path") or "—")))
            self._parts_table.setItem(r, 1, QTableWidgetItem(str(p.get("source_mesh") or "—")))
            self._parts_table.setItem(r, 2, QTableWidgetItem(_fmt_metric(bv)))
            self._parts_table.setItem(r, 3, QTableWidgetItem(_fmt_metric(av)))

            # Delta highlight column
            if isinstance(bv, int) and isinstance(av, int) and bv >= 0 and av >= 0:
                delta_item = QTableWidgetItem(f"{bv} → {av}")
                delta_item.setForeground(
                    QColor(COLORS["ok"] if av < bv else (COLORS["error"] if av > bv else COLORS["muted"]))
                )
            else:
                delta_item = QTableWidgetItem("—")
            self._parts_table.setItem(r, 4, delta_item)

            self._parts_table.setItem(r, 5, QTableWidgetItem(_fmt_metric(p.get("built_before"))))
            self._parts_table.setItem(r, 6, QTableWidgetItem(_fmt_metric(p.get("built_after"))))
            self._parts_table.setItem(r, 7, QTableWidgetItem(str(p.get("shape_count", "—"))))
            need = bool(p.get("needs_review") or p.get("recheck_pose"))
            st_item = QTableWidgetItem("需重查姿态" if p.get("recheck_pose") else ("待人工复核" if need else "正常"))
            st_item.setForeground(QColor(COLORS["warn"] if need else COLORS["ok"]))
            self._parts_table.setItem(r, 8, st_item)
        self._parts_table.setSortingEnabled(True)

        notes_lines = [str(n) for n in (report.get("notes") or [])]
        notes_lines.append(f"源穿搭规则 (source_wear_rules): {len(report.get('source_wear_rules') or [])} 条")
        notes_lines.append(f"源素体权重 (source_body_weights): {len(report.get('source_body_weights') or [])} 条")
        self._notes_lbl.setText("\n".join(notes_lines))

    def _update_compare_images(self) -> None:
        bp = str(self._before_combo.currentData() or "")
        ap = str(self._after_combo.currentData() or "")
        bl = self._before_combo.currentText() or "前图"
        al = self._after_combo.currentText() or "后图"
        self.compare_widget.set_images(bp or None, ap or None, bl, al)

    def on_activated(self) -> None:
        self.refresh()

    def refresh(self) -> None:
        run_async(
            authoring_service.get_authoring_overview,
            self.state.active_project,
            self.state.allowlist,
            on_success=self._render_overview,
            on_error=lambda e: self.state.notify(f"加载作者工具报告失败：{e}", "error"),
            owner=self,
        )
