"""Native PySide6 View 5 (v2 Studio): 工程与诊断 (ProjectsView)."""
from __future__ import annotations

from datetime import datetime
from pathlib import Path

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (
    QComboBox,
    QFileDialog,
    QFrame,
    QGridLayout,
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QMessageBox,
    QPlainTextEdit,
    QPushButton,
    QScrollArea,
    QSplitter,
    QSizePolicy,
    QVBoxLayout,
    QWidget,
)

from services import ops_service
from ..icons import get_icon
from ..state import AppState
from ..theme import COLORS
from ..workers import run_async


def _clear_layout(lay) -> None:
    while lay.count():
        it = lay.takeAt(0)
        w = it.widget()
        if w is not None:
            w.deleteLater()


def _pill_kind(status: str) -> str:
    s = str(status or "").upper()
    if s in ("PASS", "APPLIED", "RESTORED", "OK", "READY", "AVAILABLE"):
        return "ok"
    if s in ("PREVIEW", "ROLLBACK_PREVIEW", "NEEDS_ATTENTION", "WARN", "SKIPPED"):
        return "warn"
    return "error"


class ProjectsView(QWidget):
    """Multi-project hero manager & iconed Verify / Setup / Doctor / Rollback runner."""

    def __init__(self, state: AppState, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.state = state
        self._running_op = ""
        self._results: list[dict] = []

        root = QHBoxLayout(self)
        root.setContentsMargins(0, 0, 0, 0)
        splitter = QSplitter(Qt.Orientation.Horizontal)
        splitter.setChildrenCollapsible(False)
        root.addWidget(splitter, 1)

        splitter.addWidget(self._build_projects_pane())
        splitter.addWidget(self._build_ops_pane())
        splitter.setStretchFactor(0, 1)
        splitter.setStretchFactor(1, 1)
        splitter.setSizes([560, 620])

        self.state.projects_changed.connect(lambda _p, _a: self._render_projects())
        self.state.active_project_changed.connect(lambda _a: self._sync_op_buttons())

    def _build_projects_pane(self) -> QFrame:
        panel = QFrame()
        panel.setProperty("panel", "true")
        lay = QVBoxLayout(panel)
        lay.setContentsMargins(18, 18, 18, 16)
        lay.setSpacing(16)

        hdr = QHBoxLayout()
        ic = QLabel()
        ic.setPixmap(get_icon("folder", COLORS["accent"], 16).pixmap(16, 16))
        hdr.addWidget(ic)
        t = QLabel("本地工程")
        t.setStyleSheet(f"font-size: 16px; font-weight: 600; color: {COLORS['text']};")
        hdr.addWidget(t)
        self._proj_count = QLabel("0")
        self._proj_count.setProperty("pill", "accent")
        hdr.addWidget(self._proj_count)
        hdr.addStretch(1)
        btn_add = QPushButton("添加 Unity 工程")
        btn_add.setIcon(get_icon("folder", COLORS["on_fill"], 13))
        btn_add.setProperty("variant", "primary")
        btn_add.clicked.connect(self._add_project)
        hdr.addWidget(btn_add)
        lay.addLayout(hdr)

        scroll = QScrollArea()
        scroll.setWidgetResizable(True)
        scroll.setFrameShape(QFrame.Shape.NoFrame)
        scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        host = QWidget()
        self._proj_lay = QVBoxLayout(host)
        self._proj_lay.setContentsMargins(0, 0, 4, 0)
        self._proj_lay.setSpacing(16)
        self._proj_lay.addStretch(1)
        scroll.setWidget(host)
        lay.addWidget(scroll, 1)
        return panel

    def _build_ops_pane(self) -> QFrame:
        panel = QFrame()
        panel.setProperty("panel", "true")
        lay = QVBoxLayout(panel)
        lay.setContentsMargins(18, 18, 18, 16)
        lay.setSpacing(16)

        hdr = QHBoxLayout()
        ic = QLabel()
        ic.setPixmap(get_icon("shield", COLORS["cool"], 16).pixmap(16, 16))
        hdr.addWidget(ic)
        t = QLabel("连接客户端")
        t.setStyleSheet(f"font-size: 16px; font-weight: 600; color: {COLORS['text']};")
        hdr.addWidget(t)
        hdr.addStretch(1)
        self._running_pill = QLabel("")
        self._running_pill.setProperty("pill", "accent")
        self._running_pill.hide()
        hdr.addWidget(self._running_pill)
        lay.addLayout(hdr)

        cfg = QFrame()
        cl = QVBoxLayout(cfg)
        cl.setContentsMargins(0, 0, 0, 0)
        cl.setSpacing(14)

        r1 = QHBoxLayout()
        lbl_ed = QLabel("客户端")
        lbl_ed.setStyleSheet("border: none; background: transparent;")
        r1.addWidget(lbl_ed)
        self._ed_combo = QComboBox()
        editions = ops_service.available_editions_list(self.state.editions)
        if editions:
            for e in editions:
                self._ed_combo.addItem(f"{e.get('label', e['id'])} ({e.get('version', '')})", e["id"])
        else:
            for eid, lbl in (("codex", "Codex 版"), ("dsh", "DSH 版"), ("antigravity", "Antigravity 版")):
                self._ed_combo.addItem(lbl, eid)
        self._ed_combo.currentIndexChanged.connect(self._sync_edition_opts)
        r1.addWidget(self._ed_combo)
        self._active_proj_lbl = QLabel("")
        self._active_proj_lbl.setSizePolicy(QSizePolicy.Ignored, QSizePolicy.Preferred)
        self._active_proj_lbl.setStyleSheet(f"color: {COLORS['faint']}; font-size: 12px; border: none; background: transparent;")
        r1.addWidget(self._active_proj_lbl, 1)
        cl.addLayout(r1)

        self._codex_row = QWidget()
        crl = QHBoxLayout(self._codex_row)
        crl.setContentsMargins(0, 0, 0, 0)
        crl.addWidget(QLabel("技能文件"))
        self._skill_edit = QLineEdit()
        self._skill_edit.setPlaceholderText("可选，默认使用配套技能")
        crl.addWidget(self._skill_edit, 1)

        self._dsh_row = QWidget()
        drl = QHBoxLayout(self._dsh_row)
        drl.setContentsMargins(0, 0, 0, 0)
        drl.addWidget(QLabel("DSH 目录"))
        self._dsh_home_edit = QLineEdit()
        self._dsh_home_edit.setPlaceholderText("留空使用默认 DSH Home")
        drl.addWidget(self._dsh_home_edit, 1)
        drl.addWidget(QLabel("配置"))
        self._dsh_profile_edit = QLineEdit()
        self._dsh_profile_edit.setPlaceholderText("默认")
        self._dsh_profile_edit.setMaximumWidth(100)
        drl.addWidget(self._dsh_profile_edit)

        setup = QHBoxLayout()
        checks = QHBoxLayout()
        self.more_options = QPushButton("更多设置  ▾")
        self.more_options.setCheckable(True)
        self.more_options.setProperty("variant", "ghost")
        self.advanced = QFrame()
        self.advanced.setProperty("card", "true")
        extras = QVBoxLayout(self.advanced)
        extras.addWidget(self._codex_row)
        extras.addWidget(self._dsh_row)
        maintenance = QHBoxLayout()
        extras.addLayout(maintenance)
        self.advanced.hide()
        self.more_options.toggled.connect(self.advanced.setVisible)
        self.more_options.toggled.connect(lambda opened: self.more_options.setText("收起设置  ▴" if opened else "更多设置  ▾"))
        self._op_buttons: dict[str, QPushButton] = {}
        specs = [
            ("verify", "校验安装包", "", False, "shield", COLORS["cool"], self._do_verify),
            ("setup_prev", "预览接入", "", True, "search", COLORS["text"], lambda: self._do_setup(False)),
            ("setup_apply", "安装或升级", "primary", True, "play", COLORS["on_fill"], self._confirm_setup_apply),
            ("doc_fast", "快速检查", "", False, "check", COLORS["ok"], lambda: self._do_doctor(True)),
            ("doc_full", "连接诊断", "", False, "sparkles", COLORS["text"], lambda: self._do_doctor(False)),
            ("rb_prev", "预览回滚", "", True, "undo", COLORS["warn"], lambda: self._do_rollback(False)),
            ("rb_apply", "执行回滚", "danger", True, "undo", COLORS["error"], self._confirm_rollback_apply),
        ]
        for key, text, variant, _need_proj, iname, icol, fn in specs:
            b = QPushButton(text)
            b.setIcon(get_icon(iname, icol, 13))
            b.setMinimumHeight(38)
            if variant:
                b.setProperty("variant", variant)
            b.clicked.connect(fn)
            self._op_buttons[key] = b
            group = setup if key.startswith("setup") else checks if key.startswith("doc") else maintenance
            group.addWidget(b)
        cl.addLayout(setup)
        checks.addWidget(self.more_options)
        cl.addLayout(checks)
        cl.addWidget(self.advanced)
        lay.addWidget(cfg)
        result_title = QLabel("操作记录")
        result_title.setProperty("role", "heading")
        lay.addSpacing(8)
        lay.addWidget(result_title)

        scroll = QScrollArea()
        scroll.setWidgetResizable(True)
        scroll.setFrameShape(QFrame.Shape.NoFrame)
        scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        res_host = QWidget()
        self._res_lay = QVBoxLayout(res_host)
        self._res_lay.setContentsMargins(0, 0, 4, 0)
        self._res_lay.setSpacing(16)
        self._res_lay.addStretch(1)
        scroll.setWidget(res_host)
        lay.addWidget(scroll, 1)

        self._sync_edition_opts()
        self._render_results()
        return panel

    def _sync_edition_opts(self) -> None:
        ed = str(self._ed_combo.currentData() or "codex")
        self._codex_row.setVisible(ed == "codex")
        self._dsh_row.setVisible(ed == "dsh")
        for key in ("rb_prev", "rb_apply"):
            if key in getattr(self, "_op_buttons", {}):
                self._op_buttons[key].setVisible(ed != "dsh")

    def _sync_op_buttons(self) -> None:
        proj = self.state.active_project
        self._active_proj_lbl.setText(Path(proj).name[:22] if proj else "请先添加工程")
        self._active_proj_lbl.setToolTip(proj or "")
        if getattr(self, "_selection", None) != (proj, self.state.active_host()):
            self._selection = (proj, self.state.active_host())
            self._ed_combo.setCurrentIndex(max(0, self._ed_combo.findData(self.state.active_host())))
        busy = bool(self._running_op)
        self._running_pill.setText(f"执行中: {self._running_op}")
        self._running_pill.setVisible(busy)
        need_proj = {"setup_prev", "setup_apply", "rb_prev", "rb_apply"}
        for key, btn in self._op_buttons.items():
            btn.setEnabled(not busy and (bool(proj) or key not in need_proj))

    def _render_projects(self) -> None:
        _clear_layout(self._proj_lay)
        projs = self.state.projects
        active = self.state.active_project
        self._proj_count.setText(str(len(projs)))

        if not projs:
            lbl = QLabel("选择包含 Assets 和 ProjectSettings 的 Unity 工程目录。")
            lbl.setAlignment(Qt.AlignmentFlag.AlignCenter)
            lbl.setWordWrap(True)
            lbl.setStyleSheet(f"color: {COLORS['muted']}; padding: 36px 12px;")
            self._proj_lay.addWidget(lbl)
            self._proj_lay.addStretch(1)
            self._sync_op_buttons()
            return

        for p in projs:
            pp = str(p.get("project_path") or "")
            is_act = pp == active
            card = QFrame()
            card.setObjectName("ProjectCard")
            card.setProperty("card", "true")
            bg = COLORS["accent_bg"] if is_act else COLORS["raised"]
            hover = COLORS["accent_bg_hover"] if is_act else COLORS["elevated"]
            card.setStyleSheet(f"QFrame#ProjectCard {{ background:{bg}; border-radius:12px; }}"
                               f"QFrame#ProjectCard:hover {{ background:{hover}; }}")
            card.setCursor(Qt.CursorShape.PointingHandCursor)

            cl = QVBoxLayout(card)
            cl.setContentsMargins(16, 15, 16, 15)
            cl.setSpacing(10)

            top = QHBoxLayout()
            pic = QLabel()
            pic.setPixmap(get_icon("folder", COLORS["accent"] if is_act else COLORS["muted"], 16).pixmap(16, 16))
            pic.setStyleSheet("border: none; background: transparent;")
            top.addWidget(pic)
            nm = QLabel(str(p.get("name") or pp))
            nm.setStyleSheet(f"border: none; background: transparent; font-size: 16px; font-weight: 600; color: {COLORS['text']};")
            nm.setToolTip(pp)
            nm.setSizePolicy(QSizePolicy.Preferred, QSizePolicy.Preferred)
            nm.setMinimumWidth(30)
            top.addWidget(nm)
            if is_act:
                cp = QLabel("当前")
                cp.setProperty("pill", "accent")
                top.addWidget(cp)
            top.addStretch(1)
            running = bool(p.get("unity_running"))
            st_lbl = QLabel("Unity 锁定中" if running else ("未运行" if p.get("exists") else "目录不存在"))
            st_lbl.setProperty("pill", "ok" if running else "muted")
            top.addWidget(st_lbl)
            cl.addLayout(top)

            path_lbl = QLabel(pp)
            path_lbl.setToolTip(pp)
            path_lbl.setSizePolicy(QSizePolicy.Ignored, QSizePolicy.Preferred)
            path_lbl.setText(path_lbl.fontMetrics().elidedText(pp, Qt.ElideMiddle, 330))
            path_lbl.setStyleSheet(f"border: none; background: transparent; color: {COLORS['faint']}; font-size: 12px;")
            cl.addWidget(path_lbl)

            installed = " / ".join({"codex": "Codex", "dsh": "DSH", "antigravity": "Antigravity"}.get(h, h)
                                   for h in p.get("installed_hosts") or [])
            version = p.get("workbench_version")
            details = f"Unity {p.get('unity_version') or '未知'}    ·    {installed or '适配器'} {version or '未安装'}"
            info = QLabel(details)
            info.setToolTip(details)
            info.setProperty("role", "muted")
            info.setWordWrap(True)
            cl.addWidget(info)

            foot = QHBoxLayout()
            foot.setSpacing(5)
            hl = QLabel("使用")
            hl.setStyleSheet(f"border: none; background: transparent; color: {COLORS['faint']}; font-size: 12px;")
            foot.addWidget(hl)
            cur_host = p.get("active_host")
            for h in self.state.editions or ("codex", "dsh", "antigravity"):
                hb = QPushButton({"codex": "Codex", "dsh": "DSH", "antigravity": "Antigravity"}[h])
                hb.setFixedHeight(30)
                hb.setProperty("compact", "true")
                if cur_host == h:
                    hb.setProperty("variant", "primary")
                hb.clicked.connect(lambda _c, path=pp, host=h: self._set_host(path, host))
                foot.addWidget(hb)
            foot.addStretch(1)
            b_open = QPushButton()
            b_open.setToolTip("打开目录")
            b_open.setAccessibleName("打开目录")
            b_open.setIcon(get_icon("external", COLORS["muted"], 11))
            b_open.setFixedHeight(30)
            b_open.setProperty("compact", "true")
            b_open.clicked.connect(lambda _c, path=pp: self.state.open_local_path(path))
            b_rm = QPushButton("移除")
            b_rm.setProperty("variant", "ghost")
            b_rm.setFixedHeight(30)
            b_rm.setProperty("compact", "true")
            b_rm.clicked.connect(lambda _c, path=pp: self._confirm_remove(path))
            foot.addWidget(b_open)
            foot.addWidget(b_rm)
            cl.addLayout(foot)

            card.mousePressEvent = lambda _e, path=pp: self.state.set_active_project(path) if path != self.state.active_project else None  # type: ignore[method-assign]
            self._proj_lay.addWidget(card)
        self._proj_lay.addStretch(1)
        self._sync_op_buttons()

    def _render_results(self) -> None:
        _clear_layout(self._res_lay)
        if not self._results:
            lbl = QLabel("预览接入后，这里会列出工程中将要修改的文件。")
            lbl.setAlignment(Qt.AlignmentFlag.AlignCenter)
            lbl.setWordWrap(True)
            lbl.setStyleSheet(f"color: {COLORS['faint']}; padding: 32px;")
            self._res_lay.addWidget(lbl)
            self._res_lay.addStretch(1)
            return

        for rec in self._results:
            status = str(rec.get("status") or "FAIL")
            kind = _pill_kind(status)
            accent_col = COLORS["ok"] if kind == "ok" else (COLORS["warn"] if kind == "warn" else COLORS["error"])
            card = QFrame()
            card.setObjectName("OpResultCard")
            card.setStyleSheet(
                f"QFrame#OpResultCard {{ background: {COLORS['control']}; border: 1px solid {COLORS['line']}; "
                f"border-left: 3px solid {accent_col}; border-radius: 9px; }}"
            )
            cl = QVBoxLayout(card)
            cl.setContentsMargins(12, 9, 12, 9)
            cl.setSpacing(6)

            top = QHBoxLayout()
            sic = QLabel()
            sic.setPixmap(get_icon("check" if kind == "ok" else ("warn" if kind == "warn" else "error"), accent_col, 15).pixmap(15, 15))
            sic.setStyleSheet("border: none; background: transparent;")
            top.addWidget(sic)
            t = QLabel(str(rec.get("title") or ""))
            t.setStyleSheet(f"border: none; background: transparent; font-weight: 700; font-size: 13px; color: {COLORS['text']};")
            top.addWidget(t)
            pill = QLabel(status)
            pill.setProperty("pill", kind)
            top.addWidget(pill)
            top.addStretch(1)
            ts = QLabel(str(rec.get("time") or ""))
            ts.setStyleSheet(f"border: none; background: transparent; color: {COLORS['faint']}; font-size: 12px;")
            top.addWidget(ts)
            cl.addLayout(top)

            data = rec.get("data") or {}
            summary_bits = []
            if data.get("distribution_version"):
                summary_bits.append(f"包版本: {data['distribution_version']}")
            if data.get("files") is not None:
                summary_bits.append(f"文件数: {data['files']}")
            if data.get("exit_code") is not None:
                summary_bits.append(f"退出码: {data['exit_code']}")
            if data.get("note"):
                summary_bits.append(str(data["note"]))
            if summary_bits:
                sl = QLabel(" · ".join(summary_bits))
                sl.setWordWrap(True)
                sl.setStyleSheet(f"border: none; background: transparent; color: {COLORS['muted']}; font-size: 12px;")
                cl.addWidget(sl)

            for fl in (data.get("failures") or [])[:8]:
                fl_lbl = QLabel(f"• {fl}")
                fl_lbl.setWordWrap(True)
                fl_lbl.setStyleSheet(f"border: none; background: transparent; color: {COLORS['error']}; font-size: 12px;")
                cl.addWidget(fl_lbl)

            stages = data.get("stages")
            if isinstance(stages, dict) and stages:
                sg = QGridLayout()
                sg.setSpacing(5)
                for idx, (sk, sv) in enumerate(stages.items()):
                    sst = str((sv or {}).get("status") or "—").upper()
                    sc = QLabel(f"{sk}: {sst}")
                    sc.setProperty("pill", _pill_kind(sst))
                    sg.addWidget(sc, idx // 3, idx % 3)
                cl.addLayout(sg)

            raw = str(rec.get("raw") or "")
            if raw:
                log_box = QPlainTextEdit(raw)
                log_box.setReadOnly(True)
                log_box.setFixedHeight(112)
                log_box.setStyleSheet("font-family: Consolas, monospace; font-size: 12px;")
                log_box.setVisible(bool(rec.get("expanded")))
                btn_log = QPushButton("收起原始日志" if rec.get("expanded") else "展开原始日志")
                btn_log.setProperty("variant", "ghost")
                btn_log.setProperty("compact", "true")
                btn_log.setMinimumHeight(26)

                def _toggle_log(_c=False, r=rec, b=btn_log, box=log_box):
                    r["expanded"] = not r.get("expanded")
                    box.setVisible(r["expanded"])
                    b.setText("收起原始日志" if r["expanded"] else "展开原始日志")

                btn_log.clicked.connect(_toggle_log)
                cl.addWidget(btn_log, 0, Qt.AlignmentFlag.AlignLeft)
                cl.addWidget(log_box)
            self._res_lay.addWidget(card)
        self._res_lay.addStretch(1)

    def _run_op(self, label: str, fn, *args, **kwargs) -> None:
        if self._running_op:
            return
        self._running_op = label
        self._sync_op_buttons()

        def _ok(data: dict) -> None:
            st = str(data.get("status") or ("PASS" if data.get("exit_code") == 0 else "FAIL"))
            self._results.insert(0, {
                "title": label,
                "status": st,
                "data": data,
                "raw": str(data.get("raw_output") or ""),
                "time": datetime.now().strftime("%H:%M:%S"),
                "expanded": False,
            })
            self._results = self._results[:20]
            self._render_results()
            self.state.notify(f"{label}: {st}", "ok" if _pill_kind(st) == "ok" else "warn")
            if st == "APPLIED" and data.get("project_path") and data.get("edition"):
                self.state.set_project_host(data["project_path"], data["edition"])
            else:
                self.state.refresh_projects()

        def _err(exc: Exception) -> None:
            self._results.insert(0, {
                "title": label,
                "status": "FAIL",
                "data": {"failures": [str(exc)]},
                "raw": str(exc),
                "time": datetime.now().strftime("%H:%M:%S"),
                "expanded": True,
            })
            self._render_results()
            self.state.notify(f"{label} 失败：{exc}", "error")

        def _done() -> None:
            self._running_op = ""
            self._sync_op_buttons()

        run_async(fn, *args, on_success=_ok, on_error=_err, on_finally=_done, owner=self, **kwargs)

    def _edition(self) -> str:
        return str(self._ed_combo.currentData() or "codex")

    def _do_verify(self) -> None:
        ed = self._edition()
        self._run_op(f"Verify-Package ({ed})", ops_service.run_verify_package, self.state.editions, ed, strict=True)

    def _do_setup(self, apply: bool) -> None:
        ed = self._edition()
        proj = self.state.active_project
        if not proj:
            return
        self._run_op(
            f"Setup {'安装/升级' if apply else '预览'} ({ed})",
            ops_service.run_setup,
            self.state.editions,
            ed,
            proj,
            apply=apply,
            skill_path=(self._skill_edit.text().strip() or None) if ed == "codex" else None,
            dsh_home=(self._dsh_home_edit.text().strip() or None) if ed == "dsh" else None,
            dsh_profile=(self._dsh_profile_edit.text().strip() or None) if ed == "dsh" else None,
        )

    def _confirm_setup_apply(self) -> None:
        ed = self._edition()
        from services.paths import is_unity_running
        if self.state.active_project and is_unity_running(Path(self.state.active_project)):
            self.state.notify("请保存并关闭当前 Unity 工程，再执行安装或升级。", "warn")
            return
        if QMessageBox.question(
            self,
            "安装或升级",
            f"将向 {Path(self.state.active_project).name} 写入 {ed} 版工作台和连接配置。确定继续吗？",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
        ) == QMessageBox.StandardButton.Yes:
            self._do_setup(True)

    def _do_doctor(self, no_unity: bool) -> None:
        ed = self._edition()
        self._run_op(
            f"Doctor {'快速' if no_unity else '完整'}诊断 ({ed})",
            ops_service.run_doctor,
            self.state.editions,
            ed,
            project_path=self.state.active_project,
            no_unity=no_unity,
        )

    def _do_rollback(self, apply: bool) -> None:
        ed = self._edition()
        proj = self.state.active_project
        if not proj:
            return
        self._run_op(
            f"Rollback {'回滚' if apply else '预览'} ({ed})",
            ops_service.run_rollback,
            self.state.editions,
            ed,
            proj,
            apply=apply,
        )

    def _confirm_rollback_apply(self) -> None:
        ed = self._edition()
        if QMessageBox.question(
            self,
            "执行 执行回滚",
            f"将按回滚凭据还原 {ed} 版对当前工程的修改。确定继续吗？",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
        ) == QMessageBox.StandardButton.Yes:
            self._do_rollback(True)

    def _add_project(self) -> None:
        folder = QFileDialog.getExistingDirectory(self, "选择 Unity 工程根目录（包含 Assets/ 与 ProjectSettings/）")
        if not folder:
            return
        try:
            self.state.register_project(folder)
            self.state.set_active_project(folder)
            self.state.notify("本地工程", "ok")
        except Exception as exc:
            self.state.notify(str(exc), "error")

    def _set_host(self, path: str, host: str) -> None:
        try:
            if path != self.state.active_project:
                self.state.set_active_project(path)
            self.state.set_project_host(path, host)
            self.state.notify(f"已切换活跃宿主为 {host}", "ok")
        except Exception as exc:
            self.state.notify(str(exc), "error")

    def _confirm_remove(self, path: str) -> None:
        if QMessageBox.question(
            self,
            "移除工程记录",
            "仅从桌面工作台列表中移除，不会删除磁盘上的任何 Unity 工程文件。",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
        ) == QMessageBox.StandardButton.Yes:
            self.state.remove_project(path)
            self.state.notify("已移除工程记录", "ok")

    def on_activated(self) -> None:
        self.refresh()

    def refresh(self) -> None:
        self.state.refresh_projects()
        self._render_projects()
