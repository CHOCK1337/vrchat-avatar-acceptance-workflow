# -*- mode: python ; coding: utf-8 -*-
"""Lean PyInstaller --onedir spec for pure native PySide6-Essentials Avatar Workbench."""
import os
import sys
from pathlib import Path
from PyInstaller.utils.hooks import collect_data_files

block_cipher = None
SPEC_DIR = Path(SPECPATH).resolve()
REPO_ROOT = SPEC_DIR.parent
ICON_PATH = REPO_ROOT / "installer" / "assets" / "avatar_workbench.ico"
VERSION_FILE = Path(os.environ["AW_VERSION_FILE"]) if os.environ.get("AW_VERSION_FILE") else None
BUILD_META_FILE = Path(os.environ["AW_BUILD_META_FILE"]) if os.environ.get("AW_BUILD_META_FILE") else None

datas = [
    (str(ICON_PATH), "."),
    (str(SPEC_DIR / "assets" / "studio-avatar.png"), "assets"),
    (str(Path(sys.base_prefix) / "LICENSE.txt"), "licenses/CPython"),
    (str(REPO_ROOT / "installer" / "licenses" / "*.txt"), "licenses/Qt"),
]
if BUILD_META_FILE and BUILD_META_FILE.is_file():
    datas.append((str(BUILD_META_FILE), "."))

# Keep only Simplified Chinese Qt base translations if present
try:
    for src, dst in collect_data_files("PySide6", subdir="translations"):
        if Path(src).name.lower().startswith("qtbase_zh_cn"):
            datas.append((src, dst))
except Exception:
    pass

excludes = [
    "PySide6.QtWebEngine",
    "PySide6.QtWebEngineCore",
    "PySide6.QtWebEngineWidgets",
    "PySide6.QtWebChannel",
    "PySide6.QtQml",
    "PySide6.QtQuick",
    "PySide6.QtQuickWidgets",
    "PySide6.QtQuickControls2",
    "PySide6.QtMultimedia",
    "PySide6.QtMultimediaWidgets",
    "PySide6.QtPdf",
    "PySide6.QtPdfWidgets",
    "PySide6.Qt3DCore",
    "PySide6.Qt3DRender",
    "PySide6.Qt3DInput",
    "PySide6.Qt3DLogic",
    "PySide6.Qt3DExtras",
    "PySide6.QtCharts",
    "PySide6.QtGraphs",
    "PySide6.QtDesigner",
    "PySide6.QtHelp",
    "PySide6.QtSql",
    "PySide6.QtNetwork",
    "PySide6.QtPrintSupport",
    "PySide6.QtTest",
    "PySide6.QtSvg",
    "PySide6.QtSvgWidgets",
    "PySide6.QtDBus",
    "PySide6.QtSensors",
    "PySide6.QtSerialPort",
    "PySide6.QtPositioning",
    "PySide6.QtBluetooth",
    "tkinter",
    "PIL",
    "numpy",
    "scipy",
    "matplotlib",
    "aiohttp",
    "fastapi",
    "flask",
    "uvicorn",
    "starlette",
    "requests",
    "pytest",
]

a = Analysis(
    [str(SPEC_DIR / "qt_app" / "main.py")],
    pathex=[str(SPEC_DIR)],
    binaries=[],
    datas=datas,
    hiddenimports=[
        "PySide6.QtCore",
        "PySide6.QtGui",
        "PySide6.QtWidgets",
        "PySide6.QtOpenGL",
        "PySide6.QtOpenGLWidgets",
        "shiboken6",
    ],
    hookspath=[],
    hooksconfig={},
    runtime_hooks=[],
    excludes=excludes,
    noarchive=False,
    optimize=1,
)

# Filter out bulky software OpenGL (~20 MB; MeshViewer3DWidget has a native QPainter 3D fallback),
# unused imageformats, unused Qt translations, and unused DLLs.
KEEP_IMAGE_FORMATS = {"qpng.dll", "qjpeg.dll", "qwebp.dll", "qgif.dll", "qico.dll"}
DROP_BINARY_NAMES = {"opengl32sw.dll", "qt6pdf.dll", "qt6quick.dll", "qt6qml.dll", "qt6network.dll", "qt6svg.dll"}
DROP_BINARY_SUBSTR = ("qt6qml", "qt6quick", "qt6pdf", "qt6multimedia", "qt6webengine", "qt6designer", "qt6virtualkeyboard", "d3dcompiler_47")

def _keep_entry(entry) -> bool:
    name = entry[0].replace("\\", "/").lower()
    leaf = name.rsplit("/", 1)[-1]
    if leaf in DROP_BINARY_NAMES:
        return False
    if any(sub in leaf for sub in DROP_BINARY_SUBSTR):
        return False
    if "/imageformats/" in name and leaf.endswith(".dll") and leaf not in KEEP_IMAGE_FORMATS:
        return False
    if "/translations/" in name and leaf.endswith(".qm") and not leaf.startswith("qtbase_zh_cn"):
        return False
    return True

a.binaries = [b for b in a.binaries if _keep_entry(b)]
a.datas = [d for d in a.datas if _keep_entry(d)]

pyz = PYZ(a.pure, a.zipped_data, cipher=block_cipher)

exe = EXE(
    pyz,
    a.scripts,
    [],
    exclude_binaries=True,
    name="AvatarWorkbench",
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=False,
    console=False,
    icon=str(ICON_PATH),
    version=str(VERSION_FILE) if VERSION_FILE and VERSION_FILE.is_file() else None,
)

coll = COLLECT(
    exe,
    a.binaries,
    a.zipfiles,
    a.datas,
    strip=False,
    upx=False,
    upx_exclude=[],
    name="AvatarWorkbench",
)
