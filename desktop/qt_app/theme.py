"""Light atelier palette shared by all native desktop views."""
from __future__ import annotations

import ctypes
import os
from pathlib import Path
import sys
import tempfile

from PySide6.QtCore import QPointF, Qt
from PySide6.QtGui import QColor, QImage, QPainter, QPen
from PySide6.QtWidgets import QWidget

COLORS = {
    "bg":"#f8f7f5", "panel":"#ffffff", "raised":"#f8f8f9", "elevated":"#eeeef1",
    "edge":"#ededee", "line":"#e4e4e7", "line_strong":"#c8c8ce", "control":"#f3f3f5",
    "control_line":"#dedee3", "text":"#202029", "muted":"#585965", "faint":"#777782",
    "accent":"#6454d5", "fill":"#6352ce", "fill_deep":"#5144ae", "on_fill":"#ffffff",
    "accent_bg":"#eeebfc", "accent_bg_hover":"#e6e2fa", "accent_line":"#cdc6f4", "accent_text":"#5646ba",
    "cool":"#545365", "cool_bg":"#efeff2", "cool_line":"#e1e0e6",
    "ok":"#317155", "ok_bg":"#e7f3ec", "ok_line":"#cce3d5",
    "warn":"#946027", "warn_bg":"#fbf2df", "warn_line":"#f0dfbe",
    "error":"#a83e4e", "error_bg":"#faeaea", "error_line":"#f0d1d1",
}

def _ensure_checkbox_check_icon() -> str | None:
    """Render a crisp 2x HiDPI dark checkmark PNG for QSS (zero QtSvg dependency)."""
    try:
        local = os.environ.get("AW_DESKTOP_DATA_ROOT", "").strip()
        base_dir = Path(local) / "cache" if local else Path(tempfile.gettempdir())
        base_dir.mkdir(parents=True, exist_ok=True)
        out_path = base_dir / "aw_qt_check_light.png"
        if not out_path.is_file():
            img = QImage(30, 30, QImage.Format.Format_ARGB32_Premultiplied)
            img.fill(Qt.GlobalColor.transparent)
            p = QPainter(img)
            p.setRenderHint(QPainter.RenderHint.Antialiasing, True)
            pen = QPen(QColor("#ffffff"), 4.2)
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
    tag_styles = ""
    for name,key in [("muted","cool"), ("cool","cool"), ("ok","ok"), ("warn","warn"), ("error","error"), ("accent","accent")]:
        tag_styles += f'QLabel[pill="{name}"] {{ background: {c[key+"_bg"]}; color: {c[key]}; border: none; padding: 3px 8px; border-radius: 6px; font-size: 12px; font-weight: 500; }}'
    arrow_path = ""
    if check_url:
        arrow = Path(check_url).with_name("aw_down_chevron.png")
        if not arrow.is_file():
            icon = QImage(24, 24, QImage.Format_ARGB32_Premultiplied)
            icon.fill(Qt.transparent)
            painter = QPainter(icon)
            painter.setRenderHint(QPainter.Antialiasing)
            painter.setPen(QPen(QColor(c["muted"]), 2.6, Qt.SolidLine, Qt.RoundCap))
            painter.drawLine(4, 9, 12, 16)
            painter.drawLine(12, 16, 20, 9)
            painter.end()
            icon.save(str(arrow), "PNG")
        arrow_path = f'image: url("{arrow.as_posix()}");'
    return f"""
QWidget {{ background: transparent; color: {c["text"]}; font-family: "Microsoft YaHei UI", "Segoe UI", sans-serif; font-size: 14px; }}
QMainWindow,QDialog,QWidget#CentralRoot,QMessageBox {{ background:{c["bg"]}; }}
QFrame#TopBar,QFrame#StatusBarFrame {{ background:transparent; border:0; }}
QFrame#NavRail {{ background:white; border:0; border-right:1px solid #eeeeef; }}
QFrame[panel="true"] {{ background:white; border:none; border-radius:16px; }}
QFrame[card="true"], QFrame#EditionSummaryCard {{ background:{c["raised"]}; border:0; border-radius:12px; }}
QFrame[banner="info"] {{ background:{c["cool_bg"]}; border-radius:12px; }}
QFrame[banner="warn"] {{ background:{c["warn_bg"]}; border-radius:12px; }}
QFrame[banner="accent"] {{ background:{c["accent_bg"]}; border-radius:12px; }}
QLabel {{ background:transparent; border:0; }}
QLabel[role="display"] {{ font-size:27px; font-weight:600; }}
QLabel[role="kpi"] {{ font-family:"Segoe UI"; font-size:23px; font-weight:600; }}
QLabel[role="title"] {{ font-size:21px; font-weight:600; }}
QLabel[role="heading"] {{ font-size:16px; font-weight:600; }}
QLabel[role="section"] {{ color:{c["faint"]}; font-size:12px; font-weight:500; }}
QLabel[role="muted"] {{ color:{c["muted"]}; font-size:13px; }}
QLabel[role="faint"] {{ color:{c["faint"]}; font-size:12px; }}
{tag_styles}
QPushButton, QToolButton {{
    background:{c["control"]}; border:none; border-radius:9px; padding:7px 12px;
    color:{c["text"]}; font-size:13px; font-weight:500;
}}
QPushButton:hover,QToolButton:hover {{ background:#e9e9ef; }}
QPushButton:pressed {{ background:#dedee5; }}
QPushButton:disabled {{ color:#a4a4ac; background:#f5f5f6; }}
QPushButton:focus {{ outline:0; }}
QPushButton[compact="true"] {{ font-size:12px; padding:4px 8px; border-radius:7px; }}
QFrame#AnnotToolbar QPushButton:checked {{background:#e2defa; color:#5144ae;}}
QPushButton[variant="primary"], QPushButton#UpdateBadgeBtn[update_state="update_available"] {{
    background:{c["fill"]}; color:white; font-weight:600;
}}
QPushButton[variant="primary"]:hover,QPushButton#UpdateBadgeBtn[update_state="update_available"]:hover {{ background:#5948c0; }}
QPushButton[variant="primary"]:pressed {{background:#49399f;}}
QPushButton[variant="primary"]:disabled {{background:#eeedf3; color:#9895a6;}}
QPushButton[variant="danger"] {{color:{c["error"]};background:{c["error_bg"]};}}
QPushButton[variant="danger"]:hover {{background:{c["error_line"]};}}
QPushButton[variant="ghost"] {{background:transparent; color:{c["muted"]};}}
QPushButton[variant="ghost"]:hover {{background:#eeedf2; color:{c["text"]};}}
QPushButton[nav="true"] {{
    text-align:left; background:transparent; color:#565561; font-size:15px;
    border:0; border-radius:10px; padding:0 14px;
}}
QPushButton[nav="true"]:hover {{background:#f5f5f7;}}
QPushButton[nav="true"]:checked {{background:#efecfc; color:#5846be; font-weight:600;}}
QPushButton[chip="true"] {{background:#ededf0; color:{c["muted"]}; border:0; border-radius:8px; padding:6px 12px;}}
QPushButton[chip="true"]:hover {{background:#e6e5ee;}}
QPushButton[chip="true"]:checked {{background:{c["accent_bg"]};color:{c["accent_text"]};font-weight:600;}}
QPushButton#UpdateBadgeBtn {{background:#ffffff; border:0; color:{c["muted"]}; }}
QPushButton#UpdateBadgeBtn:hover {{background:#f2f1fa;}}
QLineEdit,QTextEdit,QPlainTextEdit,QSpinBox,QComboBox {{
    background:#ffffff; border:1px solid {c["control_line"]}; border-radius:9px; padding:7px 10px;
    selection-background-color:{c["accent_bg_hover"]}; selection-color:{c["text"]};
}}
QLineEdit:focus,QTextEdit:focus,QPlainTextEdit:focus,QComboBox:focus {{border-color:#8c7ede;}}
QLineEdit:disabled,QComboBox:disabled {{color:{c["faint"]};background:{c["control"]};}}
QComboBox {{padding-right:26px;}}
QComboBox::drop-down {{border:0;width:28px;}}
QComboBox::down-arrow {{{arrow_path}width:12px;height:12px;}}
QComboBox QAbstractItemView, QMenu {{background:white; border:1px solid {c["line"]}; color:{c["text"]};
    padding:6px;outline:0; selection-background-color:{c["accent_bg"]};selection-color:{c["text"]};}}
QMenu::item {{padding:8px 16px;}}
QMenu::item:selected {{background:{c["accent_bg"]};}}
QProgressBar {{background:{c["line"]};border:none;border-radius:4px;}}
QProgressBar::chunk {{background:{c["fill"]};border-radius:4px;}}
QScrollArea, QScrollArea > QWidget > QWidget {{background:transparent;border:none;}}
QScrollBar:vertical {{background:transparent;width:9px;}}
QScrollBar:horizontal {{background:transparent;height:9px;}}
QScrollBar::handle {{background:#d9d9df;border-radius:4px; min-width:24px;min-height:24px;}}
QScrollBar::handle:hover {{background:#babac2;}}
QScrollBar::add-line, QScrollBar::sub-line {{width:0;height:0;}}
QTableWidget,QTreeWidget,QListWidget {{
    background:white; alternate-background-color:#fafafa;gridline-color:{c["edge"]};border:0;
    selection-background-color:{c["accent_bg"]};selection-color:{c["accent_text"]};outline:none;
}}
QHeaderView::section {{background:{c["raised"]};color:{c["muted"]};padding:7px 8px;border:0;font-size:12px;}}
QSplitter::handle {{background:transparent;}}
QSplitter::handle:horizontal {{width:12px;}}
QSplitter::handle:vertical {{height:12px;}}
QSplitter::handle:hover {{background:{c["line"]}; border-radius:6px;}}
QTabWidget::pane {{border:none;background:white;}}
QTabBar::tab {{padding:9px 14px; color:{c["muted"]};border:none;}}
QTabBar::tab:selected {{border-bottom:2px solid {c["fill"]};color:{c["accent_text"]};}}
QSlider::groove:horizontal {{height:4px;background:{c["line"]};border-radius:2px;}}
QSlider::sub-page:horizontal {{background:{c["fill"]};border-radius:2px;}}
QSlider::handle:horizontal {{background:{c["accent"]};width:14px;height:14px;margin:-5px 0;border-radius:7px;}}
QCheckBox {{spacing:8px;color:{c["muted"]};font-size:13px;}}
QCheckBox::indicator {{width:15px;height:15px;border-radius:5px;background:white;border:1px solid #c8c8ce;}}
QCheckBox::indicator:checked {{background:{c["fill"]};border-color:{c["accent"]};{check_image_rule}}}
QToolTip {{background:#292833;color:#ffffff;border:0;padding:6px 10px;}}
"""

def apply_dark_titlebar(widget: QWidget) -> None:
    """Match the light Windows titlebar via DwmSetWindowAttribute."""
    if sys.platform != "win32":
        return
    try:
        hwnd = int(widget.winId())
        value = ctypes.c_int(0)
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
