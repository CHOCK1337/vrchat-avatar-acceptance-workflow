"""Studio-grade fail-closed Auto-Update modal dialog (pure native PySide6)."""
from __future__ import annotations

from pathlib import Path
import threading

from PySide6.QtCore import Qt, Signal
from PySide6.QtWidgets import (
    QCheckBox,
    QDialog,
    QFrame,
    QHBoxLayout,
    QLabel,
    QProgressBar,
    QPushButton,
    QTextEdit,
    QVBoxLayout,
    QWidget,
)

from services import updater_service
from ..icons import get_emblem_pixmap, get_icon
from ..state import AppState
from ..theme import COLORS, apply_dark_titlebar
from ..workers import run_async


def _fmt_mb(num_bytes: int) -> str:
    return f"{num_bytes / (1024.0 * 1024.0):.2f} MB"


def _repolish(widget: QWidget) -> None:
    st = widget.style()
    st.unpolish(widget)
    st.polish(widget)


class UpdateDialog(QDialog):
    """Fail-closed update dialog: check -> streaming download + SHA-256 -> Inno handover."""

    _progress_signal = Signal(object, object, object)  # downloaded, total, speed_bps

    def __init__(
        self,
        state: AppState,
        parent: QWidget | None = None,
        *,
        auto_check: bool = True,
    ) -> None:
        super().__init__(parent)
        self.state = state
        self.setWindowTitle("软件更新 — Avatar Workbench")
        self.setModal(True)
        self.resize(560, 480)
        self.setMinimumSize(500, 420)
        apply_dark_titlebar(self)

        self._info: dict | None = state.latest_update_info
        self._downloaded_path: str = ""
        self._downloaded_sha256: str = ""
        self._cancel_event: threading.Event | None = None
        self._phase: str = "idle"  # idle | checking | available | up_to_date | downloading | ready | error

        self._progress_signal.connect(self._on_progress)

        root = QVBoxLayout(self)
        root.setContentsMargins(18, 16, 18, 16)
        root.setSpacing(12)

        # Hero header card
        hero = QFrame()
        hero.setObjectName("UpdateHero")
        hero.setStyleSheet(
            f"QFrame#UpdateHero {{ background: {COLORS['panel']}; border: 1px solid {COLORS['line']}; "
            f"border-top: 2px solid {COLORS['fill']}; border-radius: 11px; }}"
        )
        hl = QHBoxLayout(hero)
        hl.setContentsMargins(14, 12, 14, 12)
        hl.setSpacing(12)

        emblem = QLabel()
        emblem.setPixmap(get_emblem_pixmap("update_sparkle", 64))
        emblem.setFixedSize(64, 64)
        emblem.setStyleSheet("border: none; background: transparent;")
        hl.addWidget(emblem)

        info_col = QVBoxLayout()
        info_col.setSpacing(5)
        self._headline = QLabel("正在准备检查更新…")
        self._headline.setStyleSheet(f"font-size: 17px; font-weight: 700; color: {COLORS['text']}; border: none; background: transparent;")
        info_col.addWidget(self._headline)

        vrow = QHBoxLayout()
        vrow.setSpacing(6)
        self._cur_pill = QLabel(f"当前 v{self.state.app_version}")
        self._cur_pill.setProperty("pill", "muted")
        vrow.addWidget(self._cur_pill)
        self._arrow_lbl = QLabel("→")
        self._arrow_lbl.setStyleSheet(f"color: {COLORS['faint']}; border: none; background: transparent;")
        self._arrow_lbl.hide()
        vrow.addWidget(self._arrow_lbl)
        self._latest_pill = QLabel("")
        self._latest_pill.setProperty("pill", "accent")
        self._latest_pill.hide()
        vrow.addWidget(self._latest_pill)
        vrow.addStretch(1)
        info_col.addLayout(vrow)

        self._sub_status = QLabel("通过官方 Release 清单与强制 SHA-256 校验保障更新安全。")
        self._sub_status.setWordWrap(True)
        self._sub_status.setStyleSheet(f"color: {COLORS['muted']}; font-size: 12px; border: none; background: transparent;")
        info_col.addWidget(self._sub_status)
        hl.addLayout(info_col, 1)
        root.addWidget(hero)

        # SHA-256 integrity strip
        sec_row = QHBoxLayout()
        sec_row.setSpacing(8)
        sh_ic = QLabel()
        sh_ic.setPixmap(get_icon("shield", COLORS["cool"], 15).pixmap(15, 15))
        sec_row.addWidget(sh_ic)
        self._sha_pill = QLabel("SHA-256 强制校验：等待检测")
        self._sha_pill.setProperty("pill", "muted")
        sec_row.addWidget(self._sha_pill)
        self._size_lbl = QLabel("")
        self._size_lbl.setStyleSheet(f"color: {COLORS['faint']}; font-size: 11px;")
        sec_row.addWidget(self._size_lbl)
        sec_row.addStretch(1)
        root.addLayout(sec_row)

        # Release notes card
        notes_frame = QFrame()
        notes_frame.setObjectName("UpdateNotesCard")
        notes_frame.setStyleSheet(
            f"QFrame#UpdateNotesCard {{ background: {COLORS['panel']}; border: 1px solid {COLORS['edge']}; border-radius: 9px; }}"
        )
        nl = QVBoxLayout(notes_frame)
        nl.setContentsMargins(10, 8, 10, 10)
        nl.setSpacing(5)
        nt = QLabel("版本更新说明")
        nt.setStyleSheet(f"color: {COLORS['muted']}; font-size: 11px; font-weight: 700; border: none; background: transparent;")
        nl.addWidget(nt)
        self._notes_edit = QTextEdit()
        self._notes_edit.setReadOnly(True)
        self._notes_edit.setStyleSheet(
            f"QTextEdit {{ background: {COLORS['control']}; color: {COLORS['text']}; border: 1px solid {COLORS['edge']}; "
            f"border-radius: 6px; padding: 6px 8px; font-size: 12px; }}"
        )
        self._notes_edit.setMarkdown("暂无更新说明。")
        nl.addWidget(self._notes_edit, 1)
        root.addWidget(notes_frame, 1)

        # Download progress bar
        self._prog_wrap = QWidget()
        pl = QVBoxLayout(self._prog_wrap)
        pl.setContentsMargins(0, 0, 0, 0)
        pl.setSpacing(4)
        self._prog_bar = QProgressBar()
        self._prog_bar.setRange(0, 100)
        self._prog_bar.setValue(0)
        self._prog_bar.setTextVisible(False)
        self._prog_bar.setFixedHeight(8)
        pl.addWidget(self._prog_bar)
        pr = QHBoxLayout()
        self._prog_lbl = QLabel("准备下载…")
        self._prog_lbl.setStyleSheet(f"color: {COLORS['muted']}; font-size: 11px;")
        self._speed_lbl = QLabel("")
        self._speed_lbl.setStyleSheet(f"color: {COLORS['cool']}; font-size: 11px; font-family: Consolas;")
        pr.addWidget(self._prog_lbl)
        pr.addStretch(1)
        pr.addWidget(self._speed_lbl)
        pl.addLayout(pr)
        self._prog_wrap.hide()
        root.addWidget(self._prog_wrap)

        # Footer controls
        settings = updater_service.load_updater_settings()
        self._chk_auto = QCheckBox("启动时自动检查更新")
        self._chk_auto.setChecked(bool(settings.get("auto_check_on_startup", True)))
        self._chk_auto.toggled.connect(self._on_auto_toggle)
        root.addWidget(self._chk_auto)
        self._prefetch = QCheckBox("发现新版时自动下载并校验，安装前提醒我")
        self._prefetch.setChecked(bool(settings.get("auto_download")))
        self._prefetch.setEnabled(self._chk_auto.isChecked())
        self._chk_auto.toggled.connect(self._prefetch.setEnabled)
        self._prefetch.toggled.connect(lambda on: updater_service.save_updater_settings({"auto_download": on}))
        root.addWidget(self._prefetch)

        btn_row = QHBoxLayout()
        btn_row.setSpacing(7)
        self._btn_skip = QPushButton("跳过此版本")
        self._btn_skip.setProperty("variant", "ghost")
        self._btn_skip.clicked.connect(self._skip_version)
        self._btn_skip.hide()
        btn_row.addWidget(self._btn_skip)

        self._btn_recheck = QPushButton("重新检查")
        self._btn_recheck.setIcon(get_icon("refresh", COLORS["muted"], 12))
        self._btn_recheck.clicked.connect(self.start_check)
        btn_row.addWidget(self._btn_recheck)

        btn_row.addStretch(1)

        self._btn_cancel = QPushButton("关闭")
        self._btn_cancel.clicked.connect(self._on_cancel_or_close)
        btn_row.addWidget(self._btn_cancel)

        self._btn_primary = QPushButton("检查更新")
        self._btn_primary.setProperty("variant", "primary")
        self._btn_primary.setMinimumWidth(138)
        self._btn_primary.setMinimumHeight(34)
        self._btn_primary.clicked.connect(self._on_primary_clicked)
        btn_row.addWidget(self._btn_primary)
        root.addLayout(btn_row)

        if isinstance(self._info, dict):
            self.apply_check_result(self._info)
        if auto_check:
            self.start_check()

    def _on_auto_toggle(self, checked: bool) -> None:
        settings = updater_service.load_updater_settings()
        settings["auto_check_on_startup"] = bool(checked)
        updater_service.save_updater_settings(settings)

    def _skip_version(self) -> None:
        ver = str((self._info or {}).get("latest_version") or "")
        if not ver:
            return
        settings = updater_service.load_updater_settings()
        settings["skipped_version"] = ver
        updater_service.save_updater_settings(settings)
        self.state.set_update_status("idle", self._info)
        self.state.notify(f"已跳过版本 v{ver}", "info")
        self.accept()

    def _set_sha_pill(self, text: str, kind: str) -> None:
        self._sha_pill.setText(text)
        self._sha_pill.setProperty("pill", kind)
        _repolish(self._sha_pill)

    def _on_primary_clicked(self) -> None:
        if self._phase == "available":
            self.start_download()
        elif self._phase == "ready":
            self.install_and_restart()
        else:
            self.start_check()

    def _on_cancel_or_close(self) -> None:
        if self._phase == "downloading" and self._cancel_event is not None:
            self._cancel_event.set()
            self._prog_lbl.setText("正在取消下载…")
            return
        self.reject()

    def start_check(self) -> None:
        if self._phase in ("checking", "downloading"):
            return
        self._phase = "checking"
        self._headline.setText("正在检查最新版本…")
        self._sub_status.setText("正在从 GitHub 读取桌面版更新清单…")
        self._set_sha_pill("SHA-256 校验：检测中", "muted")
        self._btn_primary.setEnabled(False)
        self._btn_recheck.setEnabled(False)
        self._btn_skip.hide()
        self.state.set_update_status("checking")

        def _err(exc: Exception) -> None:
            self._phase = "error"
            self._headline.setText("检查更新失败")
            self._sub_status.setText(str(exc))
            self._set_sha_pill("未能完成校验（已 fail-closed 拦截）", "error")
            self._btn_primary.setText("重试检查")
            self._btn_primary.setIcon(get_icon("refresh", COLORS["on_fill"], 13))
            self._btn_primary.setEnabled(True)
            self._btn_recheck.setEnabled(True)
            self.state.set_update_status("error", {"error": str(exc)})

        run_async(
            updater_service.check_for_updates,
            self.state.app_version,
            feed_url=self.state.update_feed_url,
            allow_custom_feed=self.state.allow_custom_feed,
            on_success=self.apply_check_result,
            on_error=_err,
            owner=self,
        )

    def apply_check_result(self, result: dict) -> None:
        self._info = dict(result or {})
        self._btn_recheck.setEnabled(True)
        self._btn_primary.setEnabled(True)

        has_upd = bool(self._info.get("has_update"))
        cur = str(self._info.get("current_version") or self.state.app_version)
        latest = str(self._info.get("latest_version") or cur)
        inst = self._info.get("installer") or {}
        sha = str(inst.get("sha256") or "")
        total_bytes = int(inst.get("bytes") or 0)
        notes = str(self._info.get("notes_md") or "").strip()

        self._cur_pill.setText(f"当前 v{cur}")
        self._notes_edit.setMarkdown(notes or "暂无版本更新说明。")
        self._size_lbl.setText(_fmt_mb(total_bytes) if total_bytes > 0 else "")

        if has_upd:
            self._phase = "available"
            self._headline.setText(f"发现新版本 v{latest}")
            self._arrow_lbl.show()
            self._latest_pill.setText(f"最新 v{latest}")
            self._latest_pill.show()
            self._sub_status.setText("下载完成后将核对 SHA-256。确认安装后，工作台会自动升级并重启。")
            if len(sha) == 64:
                self._set_sha_pill(f"预期 SHA-256: {sha[:12]}…{sha[-6:]}", "ok")
            else:
                self._set_sha_pill("缺少 SHA-256（禁止安装）", "error")
                self._btn_primary.setEnabled(False)
            self._btn_primary.setText("下载并校验更新")
            self._btn_primary.setIcon(get_icon("download", COLORS["on_fill"], 14))
            self._btn_skip.show()
            self.state.set_update_status("update_available", self._info)
        else:
            self._phase = "up_to_date"
            self._headline.setText("暂无桌面版发布" if result.get("channel_empty") else "当前已是最新版本")
            self._arrow_lbl.hide()
            self._latest_pill.hide()
            self._sub_status.setText("未找到正式版安装包" if result.get("channel_empty") else f"已安装 v{cur}，暂无更新。")
            self._set_sha_pill("状态：无需更新", "ok")
            self._btn_primary.setText("再次检查")
            self._btn_primary.setIcon(get_icon("refresh", COLORS["on_fill"], 13))
            self._btn_skip.hide()
            self.state.set_update_status("up_to_date", self._info)

    def start_download(self) -> None:
        if not self._info or self._phase == "downloading":
            return
        self._phase = "downloading"
        self._cancel_event = threading.Event()
        self._prog_wrap.show()
        self._prog_bar.setValue(0)
        self._prog_lbl.setText("正在下载安装包…")
        self._speed_lbl.setText("")
        self._btn_primary.setEnabled(False)
        self._btn_recheck.setEnabled(False)
        self._btn_skip.hide()
        self._btn_cancel.setText("取消下载")

        def _prog(dl: int, total: int, speed: float) -> None:
            self._progress_signal.emit(int(dl), int(total), float(speed))

        def _ok(res: dict) -> None:
            self._downloaded_path = str(res.get("path") or "")
            self._downloaded_sha256 = str(res.get("sha256") or "")
            self._phase = "ready"
            self._prog_bar.setValue(100)
            cached = "（命中本地缓存）" if res.get("cached") else ""
            self._prog_lbl.setText(f"下载完成并已通过 SHA-256 校验 {cached}")
            self._speed_lbl.setText(_fmt_mb(int(res.get("bytes") or 0)))
            self._headline.setText("更新包校验通过，已就绪")
            self._sub_status.setText("请先保存并关闭 Unity 工程和对应客户端。更新会保留本地接入配置。")
            self._set_sha_pill(f"已校验: {self._downloaded_sha256[:12]}…", "ok")
            self._btn_cancel.setText("稍后安装")
            self._btn_primary.setText("立即安装并重启")
            self._btn_primary.setIcon(get_icon("sparkles", COLORS["on_fill"], 14))
            self._btn_primary.setEnabled(True)
            self._btn_recheck.setEnabled(True)

        def _err(exc: Exception) -> None:
            self._btn_cancel.setText("关闭")
            self._btn_recheck.setEnabled(True)
            code = getattr(exc, "code", "")
            if isinstance(exc, updater_service.UpdateCancelledError) or code == "CANCELLED":
                self._phase = "available"
                self._prog_lbl.setText("下载已取消")
                self._btn_primary.setText("下载并校验更新")
                self._btn_primary.setEnabled(True)
                return
            self._phase = "error"
            self._headline.setText("下载或校验失败")
            self._sub_status.setText(str(exc))
            self._set_sha_pill(f"已拦截: {code or 'UPDATE_ERROR'}", "error")
            self._prog_lbl.setText("临时文件已清理，未启动任何安装包。")
            self._btn_primary.setText("重试下载")
            self._btn_primary.setEnabled(True)

        run_async(
            updater_service.download_update,
            self._info,
            allow_custom_feed=self.state.allow_custom_feed,
            progress_cb=_prog,
            cancel_event=self._cancel_event,
            on_success=_ok,
            on_error=_err,
            owner=self,
        )

    def _on_progress(self, dl: int, total: int, speed: float) -> None:
        if total > 0:
            pct = max(0, min(100, int(round(dl * 100.0 / total))))
            self._prog_bar.setValue(pct)
            self._prog_lbl.setText(f"已下载 {_fmt_mb(dl)} / {_fmt_mb(total)} ({pct}%)")
        else:
            self._prog_lbl.setText(f"已下载 {_fmt_mb(dl)}")
        if speed > 0:
            self._speed_lbl.setText(f"{speed / (1024.0 * 1024.0):.2f} MB/s")

    def install_and_restart(self) -> None:
        if not self._downloaded_path or not Path(self._downloaded_path).is_file():
            self._set_sha_pill("安装包缺失，请重新下载", "error")
            return
        try:
            updater_service.launch_installer_handover(
                self._downloaded_path,
                self._downloaded_sha256,
                self.state.app_root,
                release_mutex_fn=self.state.release_single_instance_mutex,
                relaunch=True,
                silent_mode="silent",
            )
            self.state.request_app_quit.emit()
            self.accept()
        except Exception as exc:
            self._phase = "error"
            self._headline.setText("无法启动安装器")
            self._sub_status.setText(str(exc))
            self._set_sha_pill("已停止安装", "error")

    def closeEvent(self, event) -> None:  # noqa: N802
        if self._cancel_event is not None:
            self._cancel_event.set()
        super().closeEvent(event)
