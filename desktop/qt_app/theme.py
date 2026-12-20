"""Studio v2 dark-obsidian + warm-peach + cool-rim QSS theme (WorkbenchStyles.uss DNA)."""
from __future__ import annotations

import ctypes
import os
from pathlib import Path
import sys
import tempfile

from PySide6.QtCore import QPointF, Qt
from PySide6.QtGui import QColor, QImage, QPainter, QPen
from PySide6.QtWidgets import QWidget

COLORS: dict[str, str] = {
    "bg": "#121212",
    "panel": "#191919",
    "raised": "#202020",
    "elevated": "#282828",
    "edge": "#292929",
    "line": "#363636",
    "line_strong": "#4a4a4a",
    "control": "#202020",
    "control_line": "#383838",
    "text": "#f4f4f4",
    "muted": "#b6b6b6",
    "faint": "#969696",
    "accent": "#f6b08e",
    "fill": "#ec946f",
    "fill_deep": "#d97851",
    "on_fill": "#1f130c",
    "accent_bg": "#2e221d",
    "accent_bg_hover": "#3c2b24",
    "accent_line": "#7d5240",
    "accent_text": "#f9bfa2",
    "cool": "#c8c8c8",
    "cool_bg": "#272727",
    "cool_line": "#414141",
    "ok": "#99c7a9",
    "ok_bg": "#13261d",
    "ok_line": "#26543d",
    "warn": "#f5c76b",
    "warn_bg": "#292114",
    "warn_line": "#5c4924",
    "error": "#ed9898",
    "error_bg": "#2c171a",
    "error_line": "#692f37",
}


def _ensure_checkbox_check_icon() -> str | None:
    """Render a crisp 2x HiDPI dark checkmark PNG for QSS (zero QtSvg dependency)."""
    try:
        local = os.environ.get("AW_DESKTOP_DATA_ROOT", "").strip()
        base_dir = Path(local) / "cache" if local else Path(tempfile.gettempdir())
        base_dir.mkdir(parents=True, exist_ok=True)
        out_path = base_dir / "aw_qt_check_dark.png"
        if not out_path.is_file():
            img = QImage(30, 30, QImage.Format.Format_ARGB32_Premultiplied)
            img.fill(Qt.GlobalColor.transparent)
            p = QPainter(img)
            p.setRenderHint(QPainter.RenderHint.Antialiasing, True)
            pen = QPen(QColor("#18120e"), 4.2)
            pen.setCapStyle(Qt.PenCapStyle.RoundCap)
            pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
            p.setPen(pen)
            p.drawLine(QPointF(6.5, 15.5), QPointF(12.2, 21.2))
            p.drawLine(QPointF(12.2, 21.2), QPointF(23.5, 9.2))
            p.end()
            img.save(str(out_path), "PNG")
        return out_path.resolve().as_posix()
    except Exception:
        return None


def build_stylesheet() -> str:
    c = COLORS
    check_url = _ensure_checkbox_check_icon()
    check_image_rule = f'image: url("{check_url}");' if check_url else ""
    return f"""
QMainWindow, QDialog {{
    background-color: {c['bg']};
    color: {c['text']};
    font-family: "Microsoft YaHei UI", "Segoe UI", sans-serif;
    font-size: 12px;
}}

QWidget {{
    color: {c['text']};
    font-family: "Microsoft YaHei UI", "Segoe UI", sans-serif;
    font-size: 12px;
}}

QWidget#CentralRoot {{
    background-color: {c['bg']};
}}

QFrame#TopBar {{
    background: qlineargradient(x1:0, y1:0, x2:0, y2:1, stop:0 #171c26, stop:1 {c['panel']});
    border-bottom: 1px solid {c['edge']};
}}

QFrame#NavRail {{
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 #13171f, stop:1 {c['panel']});
    border-right: 1px solid {c['edge']};
}}

QFrame#StatusBarFrame {{
    background-color: {c['panel']};
    border-top: 1px solid {c['edge']};
}}

QFrame[panel="true"] {{
    background-color: {c['panel']};
    border: 1px solid {c['edge']};
    border-radius: 14px;
}}

QFrame[card="true"] {{
    background-color: {c['raised']};
    border: 1px solid {c['line']};
    border-radius: 14px;
}}

QFrame[banner="info"] {{
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 {c['cool_bg']}, stop:1 #16202a);
    border: 1px solid {c['cool_line']};
    border-left: 3px solid {c['cool']};
    border-radius: 8px;
}}

QFrame[banner="warn"] {{
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 {c['warn_bg']}, stop:1 #1e1c17);
    border: 1px solid {c['warn_line']};
    border-left: 3px solid {c['warn']};
    border-radius: 8px;
}}

QFrame[banner="accent"] {{
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 {c['accent_bg']}, stop:1 #1e1a1f);
    border: 1px solid {c['accent_line']};
    border-left: 3px solid {c['fill']};
    border-radius: 8px;
}}

QFrame#EditionSummaryCard {{
    background-color: {c['raised']};
    border: 1px solid {c['line']};
    border-top: 2px solid {c['accent_line']};
    border-radius: 14px;
}}

QLabel {{
    background: transparent;
    border: none;
    color: {c['text']};
}}

QLabel[role="display"] {{
    font-size: 20px;
    font-weight: 700;
    color: {c['text']};
}}

QLabel[role="kpi"] {{
    font-size: 20px;
    font-weight: 700;
    color: {c['text']};
}}

QLabel[role="title"] {{
    font-size: 16px;
    font-weight: 700;
    color: {c['text']};
}}

QLabel[role="heading"] {{
    font-size: 13px;
    font-weight: 600;
    color: {c['text']};
}}

QLabel[role="section"] {{
    font-size: 10px;
    font-weight: 700;
    color: {c['faint']};
    letter-spacing: 1px;
}}

QLabel[role="muted"] {{
    color: {c['muted']};
    font-size: 11px;
}}

QLabel[role="faint"] {{
    color: {c['faint']};
    font-size: 11px;
}}

QLabel[pill="ok"] {{
    background-color: {c['ok_bg']};
    color: {c['ok']};
    border: 1px solid {c['ok_line']};
    border-radius: 14px;
    padding: 2px 9px;
    font-size: 11px;
    font-weight: 600;
}}

QLabel[pill="warn"] {{
    background-color: {c['warn_bg']};
    color: {c['warn']};
    border: 1px solid {c['warn_line']};
    border-radius: 14px;
    padding: 2px 9px;
    font-size: 11px;
    font-weight: 600;
}}

QLabel[pill="error"] {{
    background-color: {c['error_bg']};
    color: {c['error']};
    border: 1px solid {c['error_line']};
    border-radius: 14px;
    padding: 2px 9px;
    font-size: 11px;
    font-weight: 600;
}}

QLabel[pill="accent"] {{
    background-color: {c['accent_bg']};
    color: {c['accent_text']};
    border: 1px solid {c['accent_line']};
    border-radius: 14px;
    padding: 2px 9px;
    font-size: 11px;
    font-weight: 600;
}}

QLabel[pill="cool"] {{
    background-color: {c['cool_bg']};
    color: {c['cool']};
    border: 1px solid {c['cool_line']};
    border-radius: 14px;
    padding: 2px 9px;
    font-size: 11px;
    font-weight: 600;
}}

QLabel[pill="muted"] {{
    background-color: {c['control']};
    color: {c['muted']};
    border: 1px solid {c['control_line']};
    border-radius: 14px;
    padding: 2px 9px;
    font-size: 11px;
}}

QPushButton {{
    background-color: {c['control']};
    color: {c['text']};
    border: 1px solid {c['control_line']};
    border-radius: 7px;
    padding: 3px 11px;
    font-size: 12px;
}}

QPushButton:hover {{
    background-color: {c['elevated']};
    border-color: {c['line_strong']};
}}

QPushButton:pressed {{
    background-color: {c['accent_bg']};
    border-color: {c['accent_line']};
}}

QPushButton:disabled {{
    color: {c['faint']};
    background-color: {c['panel']};
    border-color: {c['edge']};
}}

QPushButton[compact="true"] {{
    padding: 1px 8px;
    font-size: 11px;
    border-radius: 6px;
}}

QPushButton[variant="primary"] {{
    background: qlineargradient(x1:0, y1:0, x2:0, y2:1, stop:0 #f5ad8a, stop:1 #e18059);
    color: {c['on_fill']};
    border: 1px solid #f9be9f;
    font-weight: 700;
}}

QPushButton[variant="primary"]:hover {{
    background: qlineargradient(x1:0, y1:0, x2:0, y2:1, stop:0 #f9bc9e, stop:1 #eb8c65);
    border-color: #ffd0b8;
}}

QPushButton[variant="primary"]:pressed {{
    background: qlineargradient(x1:0, y1:0, x2:0, y2:1, stop:0 #de7f58, stop:1 #cc6c46);
}}

QPushButton[variant="primary"]:disabled {{
    background: {c['control']};
    color: {c['faint']};
    border-color: {c['edge']};
}}

QPushButton[variant="danger"] {{
    background-color: {c['error_bg']};
    color: {c['error']};
    border: 1px solid {c['error_line']};
}}

QPushButton[variant="danger"]:hover {{
    background-color: {c['error_line']};
    color: {c['text']};
}}

QPushButton[variant="ghost"] {{
    background: transparent;
    border: 1px solid transparent;
    color: {c['muted']};
}}

QPushButton[variant="ghost"]:hover {{
    background-color: {c['raised']};
    border-color: {c['line']};
    color: {c['text']};
}}

QPushButton[nav="true"] {{
    background: transparent;
    border: 1px solid transparent;
    border-left: 3px solid transparent;
    border-radius: 8px;
    padding: 9px 12px 9px 10px;
    text-align: left;
    color: {c['muted']};
    font-size: 12px;
    font-weight: 500;
}}

QPushButton[nav="true"]:hover {{
    background-color: {c['raised']};
    color: {c['text']};
}}

QPushButton[nav="true"]:checked {{
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 #352620, stop:1 #1e1c22);
    border: 1px solid {c['accent_line']};
    border-left: 3px solid #f3a481;
    color: {c['accent_text']};
    font-weight: 600;
}}

QPushButton[chip="true"] {{
    border-radius: 12px;
    padding: 2px 11px;
    font-size: 11px;
    background-color: {c['control']};
    border: 1px solid {c['control_line']};
    color: {c['muted']};
}}

QPushButton[chip="true"]:hover {{
    border-color: {c['line_strong']};
    color: {c['text']};
}}

QPushButton[chip="true"]:checked {{
    background-color: {c['accent_bg']};
    border-color: {c['fill']};
    color: {c['accent_text']};
    font-weight: 600;
}}

QPushButton#UpdateBadgeBtn {{
    border-radius: 12px;
    padding: 3px 11px;
    font-size: 11px;
    font-weight: 600;
    background-color: {c['control']};
    border: 1px solid {c['control_line']};
    color: {c['muted']};
}}

QPushButton#UpdateBadgeBtn:hover {{
    background-color: {c['elevated']};
    border-color: {c['line_strong']};
    color: {c['text']};
}}

QPushButton#UpdateBadgeBtn[update_state="checking"] {{
    background-color: {c['cool_bg']};
    border-color: {c['cool_line']};
    color: {c['cool']};
}}

QPushButton#UpdateBadgeBtn[update_state="update_available"] {{
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 #f5ad8a, stop:1 #e5845d);
    border: 1px solid #ffd2bc;
    color: {c['on_fill']};
    font-weight: 700;
}}

QPushButton#UpdateBadgeBtn[update_state="update_available"]:hover {{
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 #f9c0a3, stop:1 #ed936e);
}}

QPushButton#UpdateBadgeBtn[update_state="up_to_date"] {{
    background-color: {c['ok_bg']};
    border-color: {c['ok_line']};
    color: {c['ok']};
}}

QPushButton#UpdateBadgeBtn[update_state="error"] {{
    background-color: {c['error_bg']};
    border-color: {c['error_line']};
    color: {c['error']};
}}

QLineEdit, QTextEdit, QPlainTextEdit, QSpinBox, QComboBox {{
    background-color: {c['control']};
    color: {c['text']};
    border: 1px solid {c['control_line']};
    border-radius: 7px;
    padding: 5px 9px;
    selection-background-color: {c['fill']};
    selection-color: {c['on_fill']};
}}

QLineEdit:hover, QTextEdit:hover, QPlainTextEdit:hover, QSpinBox:hover, QComboBox:hover {{
    border-color: {c['line_strong']};
}}

QLineEdit:focus, QTextEdit:focus, QPlainTextEdit:focus, QSpinBox:focus, QComboBox:focus {{
    border-color: {c['accent']};
    background-color: #161b24;
}}

QSpinBox {{
    padding-right: 20px;
}}

QSpinBox::up-button, QSpinBox::down-button {{
    subcontrol-origin: border;
    width: 18px;
    background-color: {c['raised']};
    border-left: 1px solid {c['control_line']};
}}

QSpinBox::up-button {{
    subcontrol-position: top right;
    border-top-right-radius: 6px;
    border-bottom: 1px solid {c['edge']};
}}

QSpinBox::down-button {{
    subcontrol-position: bottom right;
    border-bottom-right-radius: 6px;
}}

QSpinBox::up-button:hover, QSpinBox::down-button:hover {{
    background-color: {c['accent_bg']};
}}

QSpinBox::up-arrow {{
    width: 0px;
    height: 0px;
    border-left: 4px solid transparent;
    border-right: 4px solid transparent;
    border-bottom: 4px solid {c['muted']};
}}

QSpinBox::down-arrow {{
    width: 0px;
    height: 0px;
    border-left: 4px solid transparent;
    border-right: 4px solid transparent;
    border-top: 4px solid {c['muted']};
}}

QComboBox::drop-down {{
    border: none;
    width: 22px;
}}

QComboBox::down-arrow {{
    width: 0px;
    height: 0px;
    border-left: 4px solid transparent;
    border-right: 4px solid transparent;
    border-top: 5px solid {c['muted']};
    margin-right: 6px;
}}

QComboBox QAbstractItemView {{
    background-color: {c['elevated']};
    color: {c['text']};
    border: 1px solid {c['line_strong']};
    border-radius: 6px;
    padding: 3px;
    selection-background-color: {c['accent_bg']};
    selection-color: {c['accent_text']};
    outline: none;
}}

QProgressBar {{
    background-color: {c['control']};
    border: 1px solid {c['control_line']};
    border-radius: 5px;
    height: 10px;
    text-align: center;
    color: {c['text']};
    font-size: 10px;
}}

QProgressBar::chunk {{
    border-radius: 4px;
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 {c['fill_deep']}, stop:0.6 {c['fill']}, stop:1 {c['accent']});
}}

QScrollArea {{
    background: transparent;
    border: none;
}}

QScrollArea > QWidget > QWidget {{
    background: transparent;
}}

QScrollBar:vertical {{
    background: transparent;
    width: 6px;
    margin: 2px 0px;
}}

QScrollBar::handle:vertical {{
    background: {c['line']};
    min-height: 28px;
    border-radius: 3px;
}}

QScrollBar::handle:vertical:hover {{
    background: {c['line_strong']};
}}

QScrollBar::add-line:vertical, QScrollBar::sub-line:vertical {{
    height: 0px;
}}

QScrollBar:horizontal {{
    background: transparent;
    height: 6px;
    margin: 0px 2px;
}}

QScrollBar::handle:horizontal {{
    background: {c['line']};
    min-width: 28px;
    border-radius: 3px;
}}

QScrollBar::handle:horizontal:hover {{
    background: {c['line_strong']};
}}

QScrollBar::add-line:horizontal, QScrollBar::sub-line:horizontal {{
    width: 0px;
}}

QTableWidget, QTreeWidget, QListWidget {{
    background-color: {c['panel']};
    alternate-background-color: #11151c;
    border: 1px solid {c['edge']};
    border-radius: 8px;
    gridline-color: {c['edge']};
    color: {c['text']};
    outline: none;
}}

QTableWidget::item, QTreeWidget::item, QListWidget::item {{
    padding: 4px 6px;
}}

QTableWidget::item:selected, QTreeWidget::item:selected, QListWidget::item:selected {{
    background-color: {c['accent_bg']};
    color: {c['accent_text']};
}}

QHeaderView::section {{
    background-color: {c['raised']};
    color: {c['muted']};
    border: none;
    border-bottom: 1px solid {c['line']};
    border-right: 1px solid {c['edge']};
    padding: 6px 8px;
    font-size: 11px;
    font-weight: 600;
}}

QSplitter::handle {{
    background-color: transparent;
}}

QSplitter::handle:horizontal {{
    width: 4px;
}}

QSplitter::handle:vertical {{
    height: 4px;
}}

QSplitter::handle:hover {{
    background-color: {c['accent_line']};
}}

QTabWidget::pane {{
    border: 1px solid {c['edge']};
    background-color: {c['panel']};
    border-radius: 8px;
}}

QTabBar::tab {{
    background-color: {c['control']};
    color: {c['muted']};
    border: 1px solid {c['edge']};
    padding: 6px 14px;
    margin-right: 3px;
    border-top-left-radius: 7px;
    border-top-right-radius: 7px;
}}

QTabBar::tab:selected {{
    background-color: {c['accent_bg']};
    color: {c['accent_text']};
    border-color: {c['accent_line']};
    font-weight: 600;
}}

QSlider::groove:horizontal {{
    height: 4px;
    background: {c['line']};
    border-radius: 2px;
}}

QSlider::sub-page:horizontal {{
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 {c['fill_deep']}, stop:1 {c['accent']});
    border-radius: 2px;
}}

QSlider::handle:horizontal {{
    background: {c['accent']};
    width: 14px;
    height: 14px;
    margin: -5px 0;
    border-radius: 7px;
    border: 2px solid {c['on_fill']};
}}

QCheckBox {{
    spacing: 7px;
    color: {c['text']};
}}

QCheckBox::indicator {{
    width: 15px;
    height: 15px;
    border-radius: 4px;
    background-color: {c['control']};
    border: 1px solid {c['control_line']};
}}

QCheckBox::indicator:checked {{
    background-color: {c['fill']};
    border-color: {c['accent']};
    {check_image_rule}
}}

QToolTip {{
    background-color: {c['elevated']};
    color: {c['text']};
    border: 1px solid {c['line_strong']};
    border-radius: 6px;
    padding: 5px 8px;
}}
"""


def apply_dark_titlebar(widget: QWidget) -> None:
    """Enable Windows 10/11 native dark titlebar via DwmSetWindowAttribute."""
    if sys.platform != "win32":
        return
    try:
        hwnd = int(widget.winId())
        value = ctypes.c_int(1)
        dwmapi = ctypes.windll.dwmapi
        for attr in (20, 19):
            res = dwmapi.DwmSetWindowAttribute(
                ctypes.c_void_p(hwnd),
                ctypes.c_uint(attr),
                ctypes.byref(value),
                ctypes.sizeof(value),
            )
            if res == 0:
                break
    except Exception:
        pass
