#!/usr/bin/env python3
"""Entry point for pure native Avatar Workbench Desktop (PySide6 / Qt 6)."""
from __future__ import annotations

import argparse
import ctypes
import hashlib
import os
from pathlib import Path
import sys

DESKTOP_DIR = Path(__file__).resolve().parents[1]
if str(DESKTOP_DIR) not in sys.path:
    sys.path.insert(0, str(DESKTOP_DIR))

from PySide6.QtCore import QLibraryInfo, Qt, QTimer, QTranslator
from PySide6.QtGui import QFont, QIcon
from PySide6.QtWidgets import QApplication

from qt_app.main_window import MainWindow
from qt_app.state import AppState
from qt_app.theme import build_stylesheet
from services.paths import get_desktop_data_root, resolve_app_root


def _locate_icon(app_root: Path) -> Path | None:
    candidates: list[Path] = []
    meipass = getattr(sys, "_MEIPASS", None)
    if meipass:
        candidates.append(Path(meipass) / "avatar_workbench.ico")
    candidates.extend([
        Path(__file__).resolve().parent / "avatar_workbench.ico",
        app_root / "installer" / "assets" / "avatar_workbench.ico",
        app_root / "desktop" / "favicon.ico",
    ])
    for cand in candidates:
        if cand.is_file():
            return cand
    return None


def _acquire_single_instance_mutex(data_root: Path) -> tuple[object | None, bool]:
    """Return (handle, already_running). Uses Win32 named mutex keyed by data_root."""
    if sys.platform != "win32":
        return None, False
    digest = hashlib.sha256(str(data_root.resolve()).lower().encode("utf-8")).hexdigest()[:12]
    name = f"Local\\AvatarWorkbenchQt_{digest}"
    kernel32 = ctypes.windll.kernel32
    kernel32.CreateMutexW.restype = ctypes.c_void_p
    kernel32.CreateMutexW.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_wchar_p]
    kernel32.CloseHandle.argtypes = [ctypes.c_void_p]
    handle = kernel32.CreateMutexW(None, False, name)
    if not handle:
        return None, False
    already = kernel32.GetLastError() == 183  # ERROR_ALREADY_EXISTS
    return handle, already


def _focus_existing_window(title_substr: str = "Avatar Workbench") -> None:
    if sys.platform != "win32":
        return
    try:
        user32 = ctypes.windll.user32
        WNDENUMPROC = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)

        def callback(hwnd, _lparam):
            if not user32.IsWindowVisible(hwnd):
                return True
            buf = ctypes.create_unicode_buffer(256)
            user32.GetWindowTextW(hwnd, buf, 256)
            if title_substr.lower() in buf.value.lower():
                user32.ShowWindow(hwnd, 9)  # SW_RESTORE
                user32.SetForegroundWindow(hwnd)
                return False
            return True

        user32.EnumWindows(WNDENUMPROC(callback), 0)
    except Exception:
        pass


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Avatar Workbench Native Qt6 Desktop App")
    parser.add_argument("--storage-root", default=None, help="Override storage root (%%LOCALAPPDATA%%\\AvatarWorkbench)")
    parser.add_argument("--desktop-data-root", default=None, help="Override desktop data root")
    parser.add_argument("--project", default=None, help="Initial Unity project path")
    parser.add_argument(
        "--tab",
        choices=("home", "workbench", "library", "daily", "booth", "authoring", "projects"),
        default="home",
        help="Initial view tab",
    )
    parser.add_argument("--app-root", default=None, help="Override application root directory")
    parser.add_argument("--update-feed-url", default=None, help="Custom update manifest or GitHub Releases API URL")
    parser.add_argument("--app-version", default=None, help="Override current app version for update checks")
    parser.add_argument("--no-auto-update-check", action="store_true", help="Disable delayed startup update check")
    parser.add_argument("--open-update-dialog", action="store_true", help="Open UpdateDialog automatically after startup")
    parser.add_argument("--smoke-exit-ms", type=int, default=0, help="Exit automatically after N ms (smoke tests)")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    if args.storage_root:
        os.environ["AW_STORAGE_ROOT"] = str(Path(args.storage_root).resolve())
    if args.desktop_data_root:
        os.environ["AW_DESKTOP_DATA_ROOT"] = str(Path(args.desktop_data_root).resolve())

    if sys.platform == "win32":
        try:
            ctypes.windll.shell32.SetCurrentProcessExplicitAppUserModelID("AvatarWorkbench.Desktop.Qt6")
        except Exception:
            pass

    data_root = get_desktop_data_root()
    mutex_handle, already_running = _acquire_single_instance_mutex(data_root)
    if already_running and args.smoke_exit_ms <= 0:
        _focus_existing_window("Avatar Workbench")
        return 0

    QApplication.setHighDpiScaleFactorRoundingPolicy(Qt.HighDpiScaleFactorRoundingPolicy.PassThrough)
    app = QApplication(sys.argv[:1])
    app.setApplicationName("Avatar Workbench")
    app.setFont(QFont("Microsoft YaHei UI", 9))

    # Load Qt Simplified Chinese translations if bundled
    translator = QTranslator(app)
    tr_dir = QLibraryInfo.path(QLibraryInfo.LibraryPath.TranslationsPath)
    if translator.load("qtbase_zh_CN", tr_dir):
        app.installTranslator(translator)

    app_root = resolve_app_root(args.app_root)
    icon_path = _locate_icon(app_root)
    if icon_path and icon_path.is_file():
        app.setWindowIcon(QIcon(str(icon_path)))

    app.setStyleSheet(build_stylesheet())

    mutex_holder = {"handle": mutex_handle}

    def _release_mutex() -> None:
        handle = mutex_holder.get("handle")
        mutex_holder["handle"] = None
        if handle and sys.platform == "win32":
            try:
                ctypes.windll.kernel32.CloseHandle(handle)
            except Exception:
                pass

    state = AppState(
        app_root,
        default_project=args.project,
        app_version=args.app_version,
        update_feed_url=args.update_feed_url,
        release_mutex_fn=_release_mutex,
    )
    app.setApplicationVersion(state.app_version)
    window = MainWindow(
        state,
        icon_path=icon_path,
        initial_tab=args.tab,
        auto_check_updates=not args.no_auto_update_check,
        open_update_dialog_on_show=args.open_update_dialog,
    )
    window.show()

    if args.smoke_exit_ms > 0:
        QTimer.singleShot(args.smoke_exit_ms, app.quit)

    try:
        return int(app.exec())
    finally:
        _release_mutex()


if __name__ == "__main__":
    raise SystemExit(main())
