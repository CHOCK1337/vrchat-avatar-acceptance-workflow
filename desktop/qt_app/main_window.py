"""Main native Qt6 Studio v2 window for Avatar Workbench."""
from __future__ import annotations

from pathlib import Path

from PySide6.QtCore import QSize, Qt, QTimer
from PySide6.QtGui import QIcon, QPixmap
from PySide6.QtWidgets import (
    QApplication,
    QButtonGroup,
    QComboBox,
    QFileDialog,
    QFrame,
    QHBoxLayout,
    QLabel,
    QMainWindow,
    QPushButton,
    QStackedWidget,
    QVBoxLayout,
    QWidget,
)

from qt_app.icons import get_icon
from qt_app.views.view_daily import DailyView
from qt_app.studio import motion, transition, Pattern, welcome
from PySide6.QtCore import QSettings
from PySide6.QtWidgets import QCheckBox
from qt_app.state import AppState
from qt_app.theme import COLORS, apply_dark_titlebar
from qt_app.views.view_authoring import AuthoringView
from qt_app.views.view_booth import BoothView
from qt_app.views.view_library import LibraryView
from qt_app.views.view_projects import ProjectsView
from qt_app.views.view_workbench import WorkbenchView
from qt_app.workers import run_async
from services import updater_service

NAV_ITEMS = [
    ("home","首页","home"),
    ("workbench","改模工作台","workbench"),
    ("projects","工程管理","folder"),
    ("authoring","作者复核","sliders"),
    ("library","素材库","cube"),
    ("daily","BOOTH 日报","daily"),
    ("booth","BOOTH 搜衣","search"),
]


class MainWindow(QMainWindow):
    def __init__(
        self,
        state: AppState,
        *,
        icon_path: Path | None = None,
        initial_tab: str = "home",
        auto_check_updates: bool = True,
        open_update_dialog_on_show: bool = False,
    ) -> None:
        super().__init__()
        self.state = state
        self._views: dict[str, QWidget] = {}
        self._nav_buttons: dict[str, QPushButton] = {}
        self._nav_icon_names: dict[str, str] = {}
        self._updating_combo = False
        self._startup_check_done = False
        self._auto_check_updates = auto_check_updates
        self._open_update_dialog_on_show = open_update_dialog_on_show
        self._update_dialog = None

        self.setWindowTitle("Avatar Workbench — VRChat 改模工作台")
        screen = self.screen().availableGeometry()
        self.resize(min(1360, screen.width()-48), min(856, screen.height()-48))
        self.setMinimumSize(980, 620)
        if icon_path and icon_path.is_file():
            self.setWindowIcon(QIcon(str(icon_path)))

        central = QWidget(self)
        central.setObjectName("CentralRoot")
        self.setCentralWidget(central)
        root_layout = QHBoxLayout(central)
        root_layout.setContentsMargins(0, 0, 0, 0)
        root_layout.setSpacing(0)

        root_layout.addWidget(self._build_nav_rail())
        body = QVBoxLayout()
        body.setContentsMargins(24,0,24,24)
        body.setSpacing(0)
        body.addWidget(self._build_topbar(icon_path))

        self.stack = QStackedWidget(central)
        self._views["home"] = welcome(state,self._on_browse_project)
        self._views["workbench"] = WorkbenchView(state, self.stack)
        self._views["library"] = LibraryView(state, self.stack)
        self._views["daily"] = DailyView(state, self.stack)
        self._views["booth"] = BoothView(state, self.stack)
        self._views["authoring"] = AuthoringView(state, self.stack)
        self._views["projects"] = ProjectsView(state, self.stack)
        for key, _, _ in NAV_ITEMS:
            self.stack.addWidget(self._views[key])
        body.addWidget(self.stack, 1)
        root_layout.addLayout(body, 1)

        self._build_status_bar()

        self._toast_timer = QTimer(self)
        self._toast_timer.setSingleShot(True)
        self._toast_timer.timeout.connect(self._reset_status_bar)

        state.projects_changed.connect(self._sync_project_selector)
        state.active_project_changed.connect(lambda _p: self._update_project_pills())
        state.staging_changed.connect(self._update_staging_badge)
        state.toast_requested.connect(self._show_toast)
        state.navigate_requested.connect(self.switch_tab)
        state.annotate_image_requested.connect(self._handle_annotate_request)
        state.update_status_changed.connect(self._on_update_status_changed)
        state.request_app_quit.connect(self._handle_quit_request)

        self._sync_project_selector(state.projects, state.active_project)
        self._update_staging_badge(state.staged_resources, state.staged_booth_refs)
        self.switch_tab(initial_tab if initial_tab in self._views else "workbench")

    def showEvent(self, event) -> None:
        super().showEvent(event)
        apply_dark_titlebar(self)
        if not self._startup_check_done:
            self._startup_check_done = True
            if self._open_update_dialog_on_show:
                QTimer.singleShot(250, lambda: self.open_update_dialog(auto_check=self._auto_check_updates))
            elif self._auto_check_updates:
                settings = updater_service.load_updater_settings()
                if settings.get("auto_check_on_startup", True):
                    QTimer.singleShot(1500, self._run_background_update_check)

    def _build_topbar(self,icon_path):
        bar = QFrame()
        bar.setObjectName("TopBar")
        bar.setFixedHeight(80)
        row = QHBoxLayout(bar)
        row.setContentsMargins(0,0,0,0)
        row.setSpacing(12)
        self.heading=QLabel()
        self.heading.setProperty("role","display")
        row.addWidget(self.heading)
        row.addStretch()
        self.project_combo=QComboBox()
        self.project_combo.setMinimumWidth(130)
        self.project_combo.setMaximumWidth(220)
        self.project_combo.setSizeAdjustPolicy(QComboBox.AdjustToMinimumContentsLengthWithIcon)
        self.project_combo.setMinimumContentsLength(13)
        self.project_combo.currentIndexChanged.connect(self._on_project_combo_changed)
        row.addWidget(self.project_combo)
        self.unity_pill = QLabel()
        self.host_pill = QLabel()
        self.host_pill.setProperty("pill", "cool")
        row.addWidget(self.unity_pill, 0, Qt.AlignVCenter)
        row.addWidget(self.host_pill, 0, Qt.AlignVCenter)
        self.staging_btn=QPushButton()
        self.staging_btn.setIcon(get_icon("package",COLORS["muted"],18))
        self.staging_btn.setIconSize(QSize(18,18))
        self.staging_btn.setCursor(Qt.PointingHandCursor)
        self.staging_btn.setProperty("variant","ghost")
        self.staging_btn.clicked.connect(lambda:self.switch_tab("workbench"))
        row.addWidget(self.staging_btn)
        self.update_btn=QPushButton("  检查更新")
        self.update_btn.setObjectName("UpdateBadgeBtn")
        self.update_btn.setProperty("update_state","idle")
        self.update_btn.setIcon(get_icon("update",COLORS["muted"],16))
        self.update_btn.setIconSize(QSize(16,16))
        self.update_btn.setMinimumHeight(36)
        self.update_btn.setCursor(Qt.PointingHandCursor)
        self.update_btn.clicked.connect(lambda:self.open_update_dialog(auto_check=True))
        row.addWidget(self.update_btn)
        return bar

    def _build_nav_rail(self):
        rail=QFrame()
        self._rail = rail
        rail.setObjectName("NavRail")
        rail.setFixedWidth(204)
        col=QVBoxLayout(rail)
        col.setContentsMargins(16,24,16,24)
        col.setSpacing(6)
        brand=QHBoxLayout()
        brand.setContentsMargins(6,0,0,0)
        brand.setSpacing(10)
        mark=QLabel()
        mark.setPixmap(get_icon("mark",COLORS["fill"],40).pixmap(40,40))
        name=QLabel("Avatar\nWorkbench")
        name.setStyleSheet("font-family:'Segoe UI';font-size:17px;font-weight:700;")
        brand.addWidget(mark)
        self._wide_only = [name]
        brand.addWidget(name)
        brand.addStretch()
        col.addLayout(brand)
        self._nav_group=QButtonGroup(self)
        self._nav_group.setExclusive(True)
        for key,name,icon in NAV_ITEMS:
            if key in ("home","library"):
                col.addSpacing(20)
                group=QLabel("工作区" if key=="home" else "素材与发现")
                group.setContentsMargins(14,0,0,6)
                group.setProperty("role","section")
                self._wide_only.append(group)
                col.addWidget(group)
            btn=QPushButton("   "+name)
            btn.setToolTip(name)
            btn.setAccessibleName(name)
            btn.setCheckable(True)
            btn.setFixedHeight(44)
            btn.setProperty("nav","true")
            btn.setCursor(Qt.PointingHandCursor)
            btn.setIconSize(QSize(20,20))
            btn.clicked.connect(lambda _checked=False,k=key:self.switch_tab(k))
            self._nav_group.addButton(btn)
            self._nav_buttons[key]=btn
            self._nav_icon_names[key]=icon
            col.addWidget(btn)
        col.addStretch()
        movement=QCheckBox("界面动效")
        movement.setStyleSheet("padding-left:14px;")
        movement.setChecked(motion())
        def toggle(enabled):
            QSettings("AvatarWorkbench","Studio").setValue("motion",enabled)
            for illustration in self.findChildren(Pattern):
                if enabled and illustration.isVisible():
                    illustration.anim.start()
                else:
                    illustration.anim.stop()
        movement.toggled.connect(toggle)
        self._motion_toggle = movement
        movement.setToolTip("界面动效")
        movement.setAccessibleName("界面动效")
        col.addWidget(movement)
        col.addSpacing(12)
        label=QLabel(f"Desktop   {self.state.app_version}")
        label.setContentsMargins(14,0,0,0)
        label.setStyleSheet("font: 12px 'Segoe UI'; color:#82828e;")
        self._wide_only.append(label)
        col.addWidget(label)
        return rail

    def resizeEvent(self, event):
        super().resizeEvent(event)
        compact = event.size().width() < 1180
        if getattr(self, "_compact", None) == compact:
            return
        self._compact = compact
        self._rail.setFixedWidth(84 if compact else 204)
        for item in self._wide_only:
            item.setVisible(not compact)
        for button in self._nav_buttons.values():
            button.setText("" if compact else "   " + button.accessibleName())
        self._motion_toggle.setText("" if compact else "界面动效")

    def _build_status_bar(self):
        self.status_label = QLabel(self)
        self.status_label.setTextFormat(Qt.PlainText)
        self.status_label.setWordWrap(True)
        self.status_label.setAlignment(Qt.AlignCenter)
        self.status_label.setMaximumWidth(660)
        self.status_label.setAttribute(Qt.WA_TransparentForMouseEvents)
        self.status_label.hide()

    def switch_tab(self, tab_key: str) -> None:
        if tab_key not in self._views:
            return
        for key, btn in self._nav_buttons.items():
            active = key == tab_key
            btn.setChecked(active)
            color = COLORS["accent"] if active else COLORS["muted"]
            btn.setIcon(get_icon(self._nav_icon_names[key], color, 20))
            if active:
                self.heading.setText(btn.accessibleName())
        widget = self._views[tab_key]
        transition(self.stack, widget)
        if hasattr(widget, "on_activated"):
            widget.on_activated()

    def _run_background_update_check(self) -> None:
        self.state.set_update_status("checking", None)

        def _check():
            return updater_service.check_for_updates(
                self.state.app_version,
                feed_url=self.state.update_feed_url,
                allow_custom_feed=self.state.allow_custom_feed,
            )

        def _ok(result: dict) -> None:
            if result.get("has_update") and not result.get("skipped"):
                self.state.set_update_status("update_available", result)
                if updater_service.load_updater_settings()["auto_download"]:
                    self.open_update_dialog(auto_check=False)
                    dialog = self._update_dialog
                    if dialog._phase == "available":
                        dialog.start_download()
                else:
                    self.state.notify(f"发现新版本 v{result['latest_version']}，点击右上角更新按钮查看。", "info")
            else:
                self.state.set_update_status("up_to_date", result)

        def _err(_exc: Exception) -> None:
            # Non-intrusive: never show modal error popups on silent startup check.
            self.state.set_update_status("idle", None)

        run_async(_check, on_success=_ok, on_error=_err, owner=self)

    def open_update_dialog(self, *, auto_check: bool = True) -> None:
        from qt_app.widgets.update_dialog import UpdateDialog

        if self._update_dialog is None:
            self._update_dialog = UpdateDialog(self.state, self, auto_check=False)
            self._update_dialog.finished.connect(lambda _r: setattr(self, "_update_dialog", None))
        dlg = self._update_dialog
        if dlg._phase in ("downloading", "ready", "checking"):
            pass
        elif self.state.latest_update_info is not None and self.state.latest_update_info.get("has_update"):
            dlg.apply_check_result(self.state.latest_update_info)
        elif auto_check:
            dlg.start_check()
        dlg.show()
        dlg.raise_()
        dlg.activateWindow()

    def _on_update_status_changed(self, status: str, payload: object) -> None:
        btn = self.update_btn
        btn.setProperty("update_state", status)
        if status == "checking":
            btn.setText("检查中…")
            btn.setIcon(get_icon("refresh", COLORS["cool"], 14))
        elif status == "update_available" and isinstance(payload, dict):
            btn.setText(f"发现新版本 v{payload.get('latest_version', '')}")
            btn.setIcon(get_icon("sparkles", COLORS["on_fill"], 14))
        elif status == "up_to_date":
            btn.setText("检查更新" if isinstance(payload, dict) and payload.get("channel_empty") else "已是最新")
            btn.setIcon(get_icon("check", COLORS["ok"], 14))
        elif status == "error":
            btn.setText("检查失败")
            btn.setIcon(get_icon("warn", COLORS["error"], 14))
        else:
            btn.setText("检查更新")
            btn.setIcon(get_icon("update", COLORS["muted"], 14))
        btn.style().unpolish(btn)
        btn.style().polish(btn)

    def _handle_quit_request(self) -> None:
        self.state.release_single_instance_mutex()
        QApplication.quit()

    def _handle_annotate_request(self, image_path: str) -> None:
        self.switch_tab("workbench")
        wb = self._views.get("workbench")
        if wb is not None and hasattr(wb, "load_image_for_annotation"):
            wb.load_image_for_annotation(image_path)

    def _sync_project_selector(self, projects: list[dict], active_project: str | None) -> None:
        self._updating_combo = True
        try:
            self.project_combo.clear()
            if not projects:
                self.project_combo.addItem("未添加工程", "")
            else:
                active_idx = 0
                for idx, proj in enumerate(projects):
                    p_path = str(proj.get("project_path") or "")
                    label = str(proj.get("name") or p_path)
                    self.project_combo.addItem(label, p_path)
                    self.project_combo.setItemData(idx, p_path, Qt.ToolTipRole)
                    if active_project and p_path.lower() == str(active_project).lower():
                        active_idx = idx
                self.project_combo.setCurrentIndex(active_idx)
        finally:
            self._updating_combo = False
        self._update_project_pills()

    def _on_project_combo_changed(self, index: int) -> None:
        if self._updating_combo or index < 0:
            return
        path = str(self.project_combo.itemData(index) or "").strip()
        if path and path != (self.state.active_project or ""):
            try:
                self.state.set_active_project(path)
            except Exception as exc:
                self.state.notify(str(exc), "error")

    def _on_browse_project(self) -> None:
        chosen = QFileDialog.getExistingDirectory(self, "选择 Unity 工程目录（含 Assets 与 ProjectSettings）")
        if not chosen:
            return
        try:
            self.state.register_project(chosen)
            self.switch_tab("projects")
            self.state.notify(f"已添加工程：{Path(chosen).name}", "ok")
        except Exception as exc:
            self.state.notify(str(exc), "error")

    def _update_project_pills(self) -> None:
        proj = self.state.active_project_dict()
        self.project_combo.setVisible(bool(proj))
        self.unity_pill.setVisible(bool(proj))
        self.host_pill.setVisible(bool(proj))
        if not proj:
            self.unity_pill.setText("未选择工程")
            self.unity_pill.setProperty("pill", "muted")
            self.host_pill.setText("宿主：-")
        else:
            if proj.get("unity_running"):
                self.unity_pill.setText("Unity 运行中")
                self.unity_pill.setProperty("pill", "warn")
            elif proj.get("is_unity_project"):
                self.unity_pill.setText(f"Unity {proj.get('unity_version') or '已就绪'}")
                self.unity_pill.setProperty("pill", "ok")
            else:
                self.unity_pill.setText("非 Unity 目录")
                self.unity_pill.setProperty("pill", "error")
            host_label = {"codex": "Codex", "dsh": "DSH", "antigravity": "Antigravity"}.get(
                self.state.active_host(), self.state.active_host()
            )
            self.host_pill.setText(f"{host_label}")
        self.unity_pill.style().unpolish(self.unity_pill)
        self.unity_pill.style().polish(self.unity_pill)

    def _update_staging_badge(self, resources: list, booth_refs: list) -> None:
        total = len(resources) + len(booth_refs)
        self.staging_btn.setText(f"  已选素材  {total}")

    def _show_toast(self, msg: str, level: str) -> None:
        color_map = {
            "ok": COLORS["ok"],
            "warn": COLORS["warn"],
            "error": COLORS["error"],
            "info": COLORS["accent_text"],
        }
        col = color_map.get(level, COLORS["text"])
        self.status_label.setStyleSheet("background:#282634;color:#ffffff;padding:12px 20px;border-radius:10px;font-size:14px;")
        self.status_label.setText(msg)
        self.status_label.adjustSize()
        self.status_label.move((self.width()-self.status_label.width())//2,
                               self.height()-self.status_label.height()-24)
        self.status_label.show()
        self.status_label.raise_()
        self._toast_timer.start(4500)

    def _reset_status_bar(self) -> None:
        self.status_label.hide()
