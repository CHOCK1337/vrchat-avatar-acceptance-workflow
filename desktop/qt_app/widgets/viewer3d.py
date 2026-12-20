"""Studio-grade native 3D mesh viewer: QOpenGLWidget 3-point lighting + QPainter fallback."""
from __future__ import annotations

from array import array
import math

from PySide6.QtCore import QPointF, QRectF, Qt
from PySide6.QtGui import (
    QColor,
    QFont,
    QImage,
    QLinearGradient,
    QMatrix4x4,
    QMouseEvent,
    QPainter,
    QPen,
    QPolygonF,
    QRadialGradient,
    QSurfaceFormat,
    QVector3D,
    QWheelEvent,
)
from PySide6.QtOpenGL import (
    QOpenGLBuffer,
    QOpenGLShader,
    QOpenGLShaderProgram,
)
from PySide6.QtOpenGLWidgets import QOpenGLWidget
from PySide6.QtWidgets import QApplication, QStackedLayout, QWidget

_BG_VERT = """
attribute vec2 aXY;
varying vec2 vUV;
void main() {
    vUV = aXY * 0.5 + 0.5;
    gl_Position = vec4(aXY, 0.0, 1.0);
}
"""

_BG_FRAG = """
varying vec2 vUV;
void main() {
    vec2 d = (vUV - vec2(0.5, 0.44)) * vec2(1.18, 1.08);
    float r = clamp(length(d) * 1.18, 0.0, 1.0);
    vec3 center = vec3(0.114, 0.141, 0.192);
    vec3 edge = vec3(0.039, 0.047, 0.067);
    vec3 glow = vec3(0.14, 0.095, 0.075) * max(0.0, 1.0 - length((vUV - vec2(0.68, 0.72)) * 2.0)) * 0.25;
    vec3 cool = vec3(0.055, 0.125, 0.155) * max(0.0, 1.0 - length((vUV - vec2(0.24, 0.30)) * 2.1)) * 0.28;
    gl_FragColor = vec4(mix(center, edge, r * r) + glow + cool, 1.0);
}
"""

_VERT_SHADER = """
attribute vec3 aPos;
attribute vec3 aNorm;
uniform mat4 uMVP;
varying vec3 vNorm;
void main() {
    vNorm = aNorm;
    gl_Position = uMVP * vec4(aPos, 1.0);
}
"""

_FRAG_SHADER = """
varying vec3 vNorm;
uniform int uMode;
uniform vec3 uKeyDir;
uniform vec3 uFillDir;
uniform vec3 uRimDir;
uniform vec3 uEyeDir;
uniform vec3 uFlatColor;
void main() {
    if (uMode == 1) {
        gl_FragColor = vec4(uFlatColor, 1.0);
        return;
    }
    vec3 n = normalize(vNorm);
    vec3 eye = normalize(uEyeDir);
    if (dot(n, eye) < 0.0) {
        n = -n;
    }
    if (uMode == 2) {
        gl_FragColor = vec4(n * 0.5 + 0.5, 1.0);
        return;
    }
    // 3-point studio lighting: warm peach key + hemisphere fill + cool cyan back rim
    vec3 keyD = normalize(uKeyDir);
    vec3 fillD = normalize(uFillDir);
    vec3 rimD = normalize(uRimDir);

    float ndlKey = max(dot(n, keyD), 0.0);
    float ndlFill = max(dot(n, fillD), 0.0);
    float ndlRim = max(dot(n, rimD), 0.0);
    float hemi = n.y * 0.5 + 0.5;

    vec3 hKey = normalize(keyD + eye);
    float spec = pow(max(dot(n, hKey), 0.0), 34.0) * 0.28;
    float fresnel = pow(1.0 - max(dot(n, eye), 0.0), 2.7);

    vec3 base = vec3(0.76, 0.78, 0.83);
    vec3 ambient = mix(vec3(0.08, 0.09, 0.12), vec3(0.20, 0.22, 0.27), hemi);
    vec3 keyCol = vec3(1.00, 0.90, 0.81) * (ndlKey * 0.78);
    vec3 fillCol = vec3(0.32, 0.44, 0.58) * (ndlFill * 0.34);
    vec3 rimWarm = vec3(0.96, 0.69, 0.55) * (fresnel * max(0.0, n.y * 0.5 + 0.5) * 0.38);
    vec3 rimCool = vec3(0.43, 0.78, 0.84) * (fresnel * (0.32 + ndlRim * 0.55) * 0.62);

    vec3 col = base * (ambient + keyCol + fillCol) + rimWarm + rimCool + vec3(1.0, 0.93, 0.86) * spec;
    gl_FragColor = vec4(clamp(col, 0.0, 1.0), 1.0);
}
"""

_LINE_VERT = """
attribute vec3 aPos;
attribute vec4 aCol;
uniform mat4 uMVP;
varying vec4 vCol;
void main() {
    vCol = aCol;
    gl_Position = uMVP * vec4(aPos, 1.0);
}
"""

_LINE_FRAG = """
varying vec4 vCol;
void main() {
    gl_FragColor = vCol;
}
"""


def _compute_normals(positions: list[float], indices: list[int]) -> list[float]:
    n_verts = len(positions) // 3
    norms = [0.0] * (n_verts * 3)
    for t in range(0, len(indices) - 2, 3):
        i0, i1, i2 = indices[t], indices[t + 1], indices[t + 2]
        if i0 * 3 + 2 >= len(positions) or i1 * 3 + 2 >= len(positions) or i2 * 3 + 2 >= len(positions):
            continue
        x0, y0, z0 = positions[i0 * 3], positions[i0 * 3 + 1], positions[i0 * 3 + 2]
        x1, y1, z1 = positions[i1 * 3], positions[i1 * 3 + 1], positions[i1 * 3 + 2]
        x2, y2, z2 = positions[i2 * 3], positions[i2 * 3 + 1], positions[i2 * 3 + 2]
        ux, uy, uz = x1 - x0, y1 - y0, z1 - z0
        vx, vy, vz = x2 - x0, y2 - y0, z2 - z0
        nx = uy * vz - uz * vy
        ny = uz * vx - ux * vz
        nz = ux * vy - uy * vx
        for vi in (i0, i1, i2):
            b = vi * 3
            norms[b] += nx
            norms[b + 1] += ny
            norms[b + 2] += nz
    for i in range(n_verts):
        b = i * 3
        l = math.sqrt(norms[b] ** 2 + norms[b + 1] ** 2 + norms[b + 2] ** 2) or 1.0
        norms[b] /= l
        norms[b + 1] /= l
        norms[b + 2] /= l
    return norms


def _normalize_mesh(raw: dict | None) -> dict | None:
    if not isinstance(raw, dict):
        return None
    pos = [float(x) for x in (raw.get("positions") or [])]
    idx = [int(x) for x in (raw.get("indices") or [])]
    if len(pos) < 9 or len(idx) < 3:
        return None
    norms = [float(x) for x in (raw.get("normals") or [])]
    if len(norms) != len(pos):
        norms = _compute_normals(pos, idx)

    xs, ys, zs = pos[0::3], pos[1::3], pos[2::3]
    bmin = (min(xs), min(ys), min(zs))
    bmax = (max(xs), max(ys), max(zs))
    center = ((bmin[0] + bmax[0]) * 0.5, (bmin[1] + bmax[1]) * 0.5, (bmin[2] + bmax[2]) * 0.5)
    dx, dy, dz = bmax[0] - bmin[0], bmax[1] - bmin[1], bmax[2] - bmin[2]
    radius = max(0.05, math.sqrt(dx * dx + dy * dy + dz * dz) * 0.5)

    stats = raw.get("stats") or {}
    return {
        "name": str(raw.get("name") or ""),
        "format": str(raw.get("format") or ""),
        "positions": pos,
        "normals": norms,
        "indices": idx,
        "bounds_min": bmin,
        "bounds_max": bmax,
        "center": center,
        "radius": radius,
        "stats": {
            "vertices": int(stats.get("vertices") or len(pos) // 3),
            "triangles": int(stats.get("triangles") or len(idx) // 3),
            "source_triangles": int(stats.get("source_triangles") or len(idx) // 3),
            "truncated": bool(stats.get("truncated", False)),
            "submeshes": int(stats.get("submeshes") or 1),
            "bones": int(stats.get("bones") or 0),
            "blendshapes": int(stats.get("blendshapes") or 0),
            "materials": list(stats.get("materials") or []),
        },
    }


def _build_grid_lines(mesh: dict) -> list[float]:
    """Return flat [x, y, z, r, g, b, a, ...] line vertices with distance fade."""
    r = max(0.65, mesh["radius"] * 1.55)
    y = mesh["bounds_min"][1]
    cx, _, cz = mesh["center"]
    steps = 10
    segs = 6
    out: list[float] = []

    def push_seg(x0: float, z0: float, x1: float, z1: float, rgb: tuple[float, float, float], base_a: float) -> None:
        for s in range(segs):
            t0 = s / segs
            t1 = (s + 1) / segs
            ax, az = x0 + (x1 - x0) * t0, z0 + (z1 - z0) * t0
            bx, bz = x0 + (x1 - x0) * t1, z0 + (z1 - z0) * t1
            da = math.sqrt((ax - cx) ** 2 + (az - cz) ** 2) / r
            db = math.sqrt((bx - cx) ** 2 + (bz - cz) ** 2) / r
            a0 = max(0.0, base_a * (1.0 - da * da * 0.88))
            a1 = max(0.0, base_a * (1.0 - db * db * 0.88))
            out.extend((ax, y, az, *rgb, a0, bx, y, bz, *rgb, a1))

    for i in range(-steps, steps + 1):
        t = (i / steps) * r
        is_major = i == 0
        rgb = (0.58, 0.42, 0.36) if is_major else (0.28, 0.33, 0.42)
        base_a = 0.65 if is_major else 0.36
        push_seg(cx - r, cz + t, cx + r, cz + t, rgb, base_a)
        push_seg(cx + t, cz - r, cx + t, cz + r, rgb, base_a)

    al = r * 0.28
    out.extend((cx, y + 0.003, cz, 0.96, 0.51, 0.51, 0.92, cx + al, y + 0.003, cz, 0.96, 0.51, 0.51, 0.18))
    out.extend((cx, y + 0.003, cz, 0.47, 0.87, 0.65, 0.92, cx, y + al, cz, 0.47, 0.87, 0.65, 0.18))
    out.extend((cx, y + 0.003, cz, 0.43, 0.78, 0.84, 0.92, cx, y + 0.003, cz + al, 0.43, 0.78, 0.84, 0.18))
    return out


class _MeshCameraState:
    def __init__(self) -> None:
        self.yaw: float = 0.48
        self.pitch: float = 0.20
        self.distance: float = 2.55
        self.target: list[float] = [0.0, 0.0, 0.0]
        self.mode: str = "shaded"  # shaded | wireframe | normal

    def apply_preset(self, preset: str, mesh: dict | None) -> None:
        if mesh:
            self.target = list(mesh["center"])
            self.distance = max(0.5, mesh["radius"] * 2.50)
        else:
            self.target = [0.0, 0.0, 0.0]
            self.distance = 2.55
        if preset == "front":
            self.yaw, self.pitch = 0.0, 0.08
        elif preset == "side":
            self.yaw, self.pitch = math.pi * 0.5, 0.08
        elif preset == "back":
            self.yaw, self.pitch = math.pi, 0.08
        else:
            self.yaw, self.pitch = 0.48, 0.20

    def eye(self) -> QVector3D:
        cp, sp = math.cos(self.pitch), math.sin(self.pitch)
        cy, sy = math.cos(self.yaw), math.sin(self.yaw)
        return QVector3D(
            self.target[0] + self.distance * cp * sy,
            self.target[1] + self.distance * sp,
            self.target[2] + self.distance * cp * cy,
        )

    def mvp(self, width: int, height: int, mesh: dict | None) -> tuple[QMatrix4x4, QVector3D]:
        radius = mesh["radius"] if mesh else 1.0
        proj = QMatrix4x4()
        proj.perspective(42.0, width / max(1.0, float(height)), max(0.005, radius * 0.02), max(50.0, radius * 60.0))
        eye = self.eye()
        tgt = QVector3D(*self.target)
        view = QMatrix4x4()
        view.lookAt(eye, tgt, QVector3D(0.0, 1.0, 0.0))
        return proj * view, (eye - tgt).normalized()


def _paint_studio_backdrop(painter: QPainter, width: int, height: int) -> None:
    grad = QRadialGradient(width * 0.50, height * 0.44, max(width, height) * 0.72)
    grad.setColorAt(0.0, QColor("#1d2431"))
    grad.setColorAt(0.55, QColor("#12161e"))
    grad.setColorAt(1.0, QColor("#0a0d12"))
    painter.fillRect(0, 0, width, height, grad)

    cool = QRadialGradient(width * 0.20, height * 0.26, max(width, height) * 0.45)
    cool.setColorAt(0.0, QColor(110, 199, 214, 24))
    cool.setColorAt(1.0, QColor(110, 199, 214, 0))
    painter.fillRect(0, 0, width, height, cool)

    warm = QRadialGradient(width * 0.74, height * 0.72, max(width, height) * 0.46)
    warm.setColorAt(0.0, QColor(236, 148, 111, 22))
    warm.setColorAt(1.0, QColor(236, 148, 111, 0))
    painter.fillRect(0, 0, width, height, warm)


def _draw_overlay(painter: QPainter, width: int, height: int, mesh: dict | None, backend_label: str) -> None:
    # Subtle outer frame rim
    painter.setPen(QPen(QColor("#2d3545"), 1.0))
    painter.setBrush(Qt.BrushStyle.NoBrush)
    painter.drawRoundedRect(QRectF(0.5, 0.5, width - 1.0, height - 1.0), 8.0, 8.0)

    # Top-right frosted renderer pill
    badge_font = QFont("Microsoft YaHei UI", 8)
    badge_font.setBold(True)
    painter.setFont(badge_font)
    fm = painter.fontMetrics()
    bw = fm.horizontalAdvance(backend_label) + 22
    bh = fm.height() + 8
    brect = QRectF(width - bw - 10, 10, bw, bh)
    painter.setPen(QPen(QColor(110, 199, 214, 105), 1.0))
    painter.setBrush(QColor(15, 19, 27, 212))
    painter.drawRoundedRect(brect, bh * 0.5, bh * 0.5)
    # Indicator dot
    painter.setPen(Qt.PenStyle.NoPen)
    painter.setBrush(QColor("#6ec7d6" if "OpenGL" in backend_label else "#f6b08e"))
    painter.drawEllipse(QPointF(brect.left() + 9, brect.center().y()), 3.0, 3.0)
    painter.setPen(QColor("#d9f2f7" if "OpenGL" in backend_label else "#f9bfa2"))
    painter.drawText(brect.adjusted(10, 0, -2, 0), Qt.AlignmentFlag.AlignCenter, backend_label)

    # Top-left frosted stats HUD
    if not mesh:
        return
    s = mesh["stats"]
    lines = [
        f"顶点 {s['vertices']:,}  ·  三角面 {s['triangles']:,}" + (f"  [{mesh['format'].upper()}]" if mesh["format"] else ""),
        f"子网格 {s['submeshes']}  ·  骨骼 {s['bones']}  ·  形态键 {s['blendshapes']}",
    ]
    if s["truncated"]:
        lines.append("已采样降面以保持交互流畅")
    hud_font = QFont("Consolas", 8)
    painter.setFont(hud_font)
    hfm = painter.fontMetrics()
    lw = max(hfm.horizontalAdvance(line) for line in lines) + 20
    lh = len(lines) * (hfm.height() + 3) + 12
    hrect = QRectF(10, 10, lw, lh)
    painter.setPen(QPen(QColor(62, 72, 93, 185), 1.0))
    painter.setBrush(QColor(15, 19, 27, 210))
    painter.drawRoundedRect(hrect, 7.0, 7.0)
    # Tiny warm-peach top accent strip inside HUD
    accent_grad = QLinearGradient(hrect.left() + 8, hrect.top(), hrect.right() - 8, hrect.top())
    accent_grad.setColorAt(0.0, QColor("#f6b08e"))
    accent_grad.setColorAt(1.0, QColor(110, 199, 214, 180))
    painter.setPen(QPen(accent_grad, 1.5))
    painter.drawLine(QPointF(hrect.left() + 8, hrect.top() + 0.8), QPointF(hrect.right() - 8, hrect.top() + 0.8))

    painter.setPen(QColor("#dbe2ed"))
    y = 16 + hfm.ascent()
    for idx, line in enumerate(lines):
        if idx == 1:
            painter.setPen(QColor("#99a7bd"))
        elif idx >= 2:
            painter.setPen(QColor("#f5c76b"))
        painter.drawText(20, y, line)
        y += hfm.height() + 3

    # Subtle bottom-right interaction hint pill
    hint = "左键旋转  ·  右键平移  ·  滚轮缩放"
    hint_font = QFont("Microsoft YaHei UI", 8)
    painter.setFont(hint_font)
    pfm = painter.fontMetrics()
    pw = pfm.horizontalAdvance(hint) + 16
    ph = pfm.height() + 6
    prect = QRectF(width - pw - 10, height - ph - 10, pw, ph)
    painter.setPen(QPen(QColor(45, 53, 69, 150), 1.0))
    painter.setBrush(QColor(15, 19, 27, 165))
    painter.drawRoundedRect(prect, ph * 0.5, ph * 0.5)
    painter.setPen(QColor("#8a97ab"))
    painter.drawText(prect, Qt.AlignmentFlag.AlignCenter, hint)


def _paint_mesh_software(
    painter: QPainter,
    width: int,
    height: int,
    mesh: dict | None,
    cam: _MeshCameraState,
    backend_label: str,
) -> None:
    """Studio-lit pure-QPainter 3D renderer for offscreen/non-GL environments."""
    painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
    _paint_studio_backdrop(painter, width, height)

    if not mesh:
        painter.setPen(QColor("#798599"))
        painter.setFont(QFont("Microsoft YaHei UI", 10))
        painter.drawText(QRectF(0, 0, width, height), Qt.AlignmentFlag.AlignCenter, "未载入 3D 模型")
        _draw_overlay(painter, width, height, None, backend_label)
        return

    mvp, eye_dir = cam.mvp(width, height, mesh)
    vals = mvp.data()

    def proj_pt(x: float, y: float, z: float) -> tuple[float, float, float] | None:
        cw = vals[3] * x + vals[7] * y + vals[11] * z + vals[15]
        if cw <= 0.001:
            return None
        nx = (vals[0] * x + vals[4] * y + vals[8] * z + vals[12]) / cw
        ny = (vals[1] * x + vals[5] * y + vals[9] * z + vals[13]) / cw
        return ((nx * 0.5 + 0.5) * width, (0.5 - ny * 0.5) * height, cw)

    # Distance-faded studio floor grid
    grid = _build_grid_lines(mesh)
    for i in range(0, len(grid), 14):
        p0 = proj_pt(grid[i], grid[i + 1], grid[i + 2])
        p1 = proj_pt(grid[i + 7], grid[i + 8], grid[i + 9])
        if p0 and p1:
            avg_a = max(0.0, min(1.0, (grid[i + 6] + grid[i + 13]) * 0.5))
            c = QColor.fromRgbF(grid[i + 3], grid[i + 4], grid[i + 5], avg_a)
            painter.setPen(QPen(c, 1.0))
            painter.drawLine(QPointF(p0[0], p0[1]), QPointF(p1[0], p1[1]))

    pos = mesh["positions"]
    norms = mesh["normals"]
    idx = mesh["indices"]
    tri_count = len(idx) // 3
    max_draw = 3800 if cam.mode != "wireframe" else 4800
    step = max(1, math.ceil(tri_count / max_draw))

    key_dir = QVector3D(0.58, 0.85, 0.62).normalized()
    fill_dir = QVector3D(-0.75, 0.25, -0.35).normalized()
    rim_dir = QVector3D(-0.35, 0.45, -0.88).normalized()

    faces: list[tuple[float, QPolygonF, QColor]] = []
    for t in range(0, tri_count, step):
        i0, i1, i2 = idx[t * 3], idx[t * 3 + 1], idx[t * 3 + 2]
        p0 = proj_pt(pos[i0 * 3], pos[i0 * 3 + 1], pos[i0 * 3 + 2])
        p1 = proj_pt(pos[i1 * 3], pos[i1 * 3 + 1], pos[i1 * 3 + 2])
        p2 = proj_pt(pos[i2 * 3], pos[i2 * 3 + 1], pos[i2 * 3 + 2])
        if not (p0 and p1 and p2):
            continue
        depth = (p0[2] + p1[2] + p2[2]) / 3.0
        poly = QPolygonF([QPointF(p0[0], p0[1]), QPointF(p1[0], p1[1]), QPointF(p2[0], p2[1])])
        if cam.mode == "wireframe":
            faces.append((depth, poly, QColor("#f6b08e")))
        else:
            nx = (norms[i0 * 3] + norms[i1 * 3] + norms[i2 * 3]) / 3.0
            ny = (norms[i0 * 3 + 1] + norms[i1 * 3 + 1] + norms[i2 * 3 + 1]) / 3.0
            nz = (norms[i0 * 3 + 2] + norms[i1 * 3 + 2] + norms[i2 * 3 + 2]) / 3.0
            n = QVector3D(nx, ny, nz).normalized()
            if QVector3D.dotProduct(n, eye_dir) < 0.0:
                n = -n
            if cam.mode == "normal":
                col = QColor.fromRgbF(
                    max(0.0, min(1.0, n.x() * 0.5 + 0.5)),
                    max(0.0, min(1.0, n.y() * 0.5 + 0.5)),
                    max(0.0, min(1.0, n.z() * 0.5 + 0.5)),
                )
            else:
                ndl_key = max(0.0, QVector3D.dotProduct(n, key_dir))
                ndl_fill = max(0.0, QVector3D.dotProduct(n, fill_dir))
                ndl_rim = max(0.0, QVector3D.dotProduct(n, rim_dir))
                hemi = n.y() * 0.5 + 0.5
                fresnel = max(0.0, 1.0 - max(0.0, QVector3D.dotProduct(n, eye_dir))) ** 2.7
                h_key = (key_dir + eye_dir).normalized()
                spec = max(0.0, QVector3D.dotProduct(n, h_key)) ** 34 * 0.28

                ar = 0.08 + 0.12 * hemi
                ag = 0.09 + 0.13 * hemi
                ab = 0.12 + 0.15 * hemi

                r = 0.76 * (ar + 1.00 * ndl_key * 0.78 + 0.32 * ndl_fill * 0.34) + 0.96 * fresnel * hemi * 0.38 + 0.43 * fresnel * (0.32 + ndl_rim * 0.55) * 0.62 + spec
                g = 0.78 * (ag + 0.90 * ndl_key * 0.78 + 0.44 * ndl_fill * 0.34) + 0.69 * fresnel * hemi * 0.38 + 0.78 * fresnel * (0.32 + ndl_rim * 0.55) * 0.62 + spec * 0.93
                b = 0.83 * (ab + 0.81 * ndl_key * 0.78 + 0.58 * ndl_fill * 0.34) + 0.55 * fresnel * hemi * 0.38 + 0.84 * fresnel * (0.32 + ndl_rim * 0.55) * 0.62 + spec * 0.86
                col = QColor.fromRgbF(max(0.0, min(1.0, r)), max(0.0, min(1.0, g)), max(0.0, min(1.0, b)))
            faces.append((depth, poly, col))

    faces.sort(key=lambda f: f[0], reverse=True)
    if cam.mode == "wireframe":
        painter.setBrush(Qt.BrushStyle.NoBrush)
        painter.setPen(QPen(QColor("#f6b08e"), 0.85))
        for _d, poly, _c in faces:
            painter.drawPolygon(poly)
    else:
        for _d, poly, col in faces:
            painter.setBrush(col)
            painter.setPen(QPen(col.darker(108), 0.35))
            painter.drawPolygon(poly)

    _draw_overlay(painter, width, height, mesh, backend_label)


class _PainterMeshCanvas(QWidget):
    def __init__(self, owner: MeshViewer3DWidget, cam: _MeshCameraState) -> None:
        super().__init__(owner)
        self._owner = owner
        self._cam = cam
        self._mesh: dict | None = None
        self.setCursor(Qt.CursorShape.OpenHandCursor)

    def set_mesh(self, mesh: dict | None) -> None:
        self._mesh = mesh
        self.update()

    def paintEvent(self, _event) -> None:  # noqa: N802
        p = QPainter(self)
        _paint_mesh_software(p, self.width(), self.height(), self._mesh, self._cam, "Studio QPainter")
        p.end()

    def mousePressEvent(self, e: QMouseEvent) -> None:  # noqa: N802
        self._owner._begin_drag(e)
        self.setCursor(Qt.CursorShape.ClosedHandCursor)

    def mouseMoveEvent(self, e: QMouseEvent) -> None:  # noqa: N802
        self._owner._move_drag(e)

    def mouseReleaseEvent(self, _e: QMouseEvent) -> None:  # noqa: N802
        self._owner._end_drag()
        self.setCursor(Qt.CursorShape.OpenHandCursor)

    def wheelEvent(self, e: QWheelEvent) -> None:  # noqa: N802
        self._owner._wheel(e)


class _GLMeshCanvas(QOpenGLWidget):
    """Hardware-accelerated OpenGL studio viewer with vignette backdrop & 3-point lighting."""

    def __init__(self, owner: MeshViewer3DWidget, cam: _MeshCameraState) -> None:
        super().__init__(owner)
        self._owner = owner
        self._cam = cam
        self._mesh: dict | None = None
        self._mesh_dirty: bool = False
        self._gl_ready: bool = False

        self._bg_prog: QOpenGLShaderProgram | None = None
        self._prog: QOpenGLShaderProgram | None = None
        self._line_prog: QOpenGLShaderProgram | None = None
        self._bg_vbo: QOpenGLBuffer | None = None
        self._tri_vbo: QOpenGLBuffer | None = None
        self._wire_vbo: QOpenGLBuffer | None = None
        self._grid_vbo: QOpenGLBuffer | None = None
        self._tri_verts: int = 0
        self._wire_verts: int = 0
        self._grid_verts: int = 0
        self.setCursor(Qt.CursorShape.OpenHandCursor)

    def set_mesh(self, mesh: dict | None) -> None:
        self._mesh = mesh
        self._mesh_dirty = True
        self.update()

    def _compile_prog(self, vs: str, fs: str) -> QOpenGLShaderProgram:
        p = QOpenGLShaderProgram(self)
        if not p.addShaderFromSourceCode(QOpenGLShader.ShaderTypeBit.Vertex, vs):
            raise RuntimeError(p.log())
        if not p.addShaderFromSourceCode(QOpenGLShader.ShaderTypeBit.Fragment, fs):
            raise RuntimeError(p.log())
        if not p.link():
            raise RuntimeError(p.log())
        return p

    def initializeGL(self) -> None:  # noqa: N802
        try:
            ctx = self.context()
            if ctx is None or not ctx.isValid():
                self._owner._activate_fallback()
                return
            ctx.functions().initializeOpenGLFunctions()
            self._bg_prog = self._compile_prog(_BG_VERT, _BG_FRAG)
            self._prog = self._compile_prog(_VERT_SHADER, _FRAG_SHADER)
            self._line_prog = self._compile_prog(_LINE_VERT, _LINE_FRAG)

            quad = array("f", [-1.0, -1.0, 1.0, -1.0, -1.0, 1.0, -1.0, 1.0, 1.0, -1.0, 1.0, 1.0])
            qb = quad.tobytes()
            bg_vbo = QOpenGLBuffer(QOpenGLBuffer.Type.VertexBuffer)
            bg_vbo.create()
            bg_vbo.bind()
            bg_vbo.allocate(qb, len(qb))
            bg_vbo.release()
            self._bg_vbo = bg_vbo

            self._gl_ready = True
            self._mesh_dirty = True
        except Exception:
            self._gl_ready = False
            self._owner._activate_fallback()

    def _upload_mesh(self) -> None:
        self._mesh_dirty = False
        for attr in ("_tri_vbo", "_wire_vbo", "_grid_vbo"):
            buf = getattr(self, attr)
            if buf is not None:
                buf.destroy()
                setattr(self, attr, None)
        self._tri_verts = self._wire_verts = self._grid_verts = 0

        if not self._mesh:
            return
        pos = self._mesh["positions"]
        norms = self._mesh["normals"]
        idx = self._mesh["indices"]
        tri_count = len(idx) // 3

        tri_data = array("f")
        for t in range(tri_count):
            for k in (0, 1, 2):
                vi = idx[t * 3 + k]
                b = vi * 3
                tri_data.extend((pos[b], pos[b + 1], pos[b + 2], norms[b], norms[b + 1], norms[b + 2]))
        tb_bytes = tri_data.tobytes()
        tb = QOpenGLBuffer(QOpenGLBuffer.Type.VertexBuffer)
        tb.create()
        tb.bind()
        tb.allocate(tb_bytes, len(tb_bytes))
        tb.release()
        self._tri_vbo = tb
        self._tri_verts = tri_count * 3

        step = max(1, math.ceil(tri_count / 30000))
        wire_data = array("f")
        for t in range(0, tri_count, step):
            a, b, c = idx[t * 3], idx[t * 3 + 1], idx[t * 3 + 2]
            for i0, i1 in ((a, b), (b, c), (c, a)):
                wire_data.extend((pos[i0 * 3], pos[i0 * 3 + 1], pos[i0 * 3 + 2], norms[i0 * 3], norms[i0 * 3 + 1], norms[i0 * 3 + 2]))
                wire_data.extend((pos[i1 * 3], pos[i1 * 3 + 1], pos[i1 * 3 + 2], norms[i1 * 3], norms[i1 * 3 + 1], norms[i1 * 3 + 2]))
        wb_bytes = wire_data.tobytes()
        wb = QOpenGLBuffer(QOpenGLBuffer.Type.VertexBuffer)
        wb.create()
        wb.bind()
        wb.allocate(wb_bytes, len(wb_bytes))
        wb.release()
        self._wire_vbo = wb
        self._wire_verts = len(wire_data) // 6

        grid_arr = array("f", _build_grid_lines(self._mesh))
        gb_bytes = grid_arr.tobytes()
        gb = QOpenGLBuffer(QOpenGLBuffer.Type.VertexBuffer)
        gb.create()
        gb.bind()
        gb.allocate(gb_bytes, len(gb_bytes))
        gb.release()
        self._grid_vbo = gb
        self._grid_verts = len(grid_arr) // 7

    def paintGL(self) -> None:  # noqa: N802
        if not self._gl_ready or not self._bg_prog or not self._prog or not self._line_prog:
            return
        ctx = self.context()
        if ctx is None:
            return
        gl = ctx.functions()

        painter = QPainter(self)
        painter.beginNativePainting()
        gl.glClearColor(0.039, 0.047, 0.067, 1.0)
        gl.glClear(0x00004000 | 0x00000100)

        # Radial studio vignette backdrop quad
        if self._bg_vbo is not None:
            gl.glDisable(0x0B71)  # GL_DEPTH_TEST
            gl.glDepthMask(False)
            self._bg_prog.bind()
            self._bg_vbo.bind()
            loc_bg = self._bg_prog.attributeLocation("aXY")
            self._bg_prog.enableAttributeArray(loc_bg)
            self._bg_prog.setAttributeBuffer(loc_bg, 0x1406, 0, 2, 8)
            gl.glDrawArrays(0x0004, 0, 6)
            self._bg_prog.disableAttributeArray(loc_bg)
            self._bg_vbo.release()
            self._bg_prog.release()
            gl.glDepthMask(True)

        gl.glEnable(0x0B71)  # GL_DEPTH_TEST
        gl.glEnable(0x0BE2)  # GL_BLEND
        gl.glBlendFunc(0x0302, 0x0303)  # GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA

        if self._mesh_dirty:
            self._upload_mesh()

        if self._mesh:
            mvp, eye_dir = self._cam.mvp(self.width(), self.height(), self._mesh)

            # Distance-faded studio floor grid
            if self._grid_vbo and self._grid_verts > 0:
                stride_g = 7 * 4
                self._line_prog.bind()
                self._line_prog.setUniformValue("uMVP", mvp)
                self._grid_vbo.bind()
                loc_p = self._line_prog.attributeLocation("aPos")
                loc_c = self._line_prog.attributeLocation("aCol")
                self._line_prog.enableAttributeArray(loc_p)
                self._line_prog.enableAttributeArray(loc_c)
                self._line_prog.setAttributeBuffer(loc_p, 0x1406, 0, 3, stride_g)
                self._line_prog.setAttributeBuffer(loc_c, 0x1406, 3 * 4, 4, stride_g)
                gl.glDrawArrays(0x0001, 0, self._grid_verts)
                self._line_prog.disableAttributeArray(loc_p)
                self._line_prog.disableAttributeArray(loc_c)
                self._grid_vbo.release()
                self._line_prog.release()

            # Mesh with 3-point lighting
            stride_m = 6 * 4
            mode_int = 1 if self._cam.mode == "wireframe" else (2 if self._cam.mode == "normal" else 0)
            vbo = self._wire_vbo if mode_int == 1 else self._tri_vbo
            vcount = self._wire_verts if mode_int == 1 else self._tri_verts
            if vbo and vcount > 0:
                self._prog.bind()
                self._prog.setUniformValue("uMVP", mvp)
                self._prog.setUniformValue("uMode", mode_int)
                self._prog.setUniformValue("uKeyDir", QVector3D(0.58, 0.85, 0.62))
                self._prog.setUniformValue("uFillDir", QVector3D(-0.75, 0.25, -0.35))
                self._prog.setUniformValue("uRimDir", QVector3D(-0.35, 0.45, -0.88))
                self._prog.setUniformValue("uEyeDir", eye_dir)
                self._prog.setUniformValue("uFlatColor", QVector3D(0.96, 0.69, 0.56))
                vbo.bind()
                loc_p = self._prog.attributeLocation("aPos")
                loc_n = self._prog.attributeLocation("aNorm")
                self._prog.enableAttributeArray(loc_p)
                self._prog.enableAttributeArray(loc_n)
                self._prog.setAttributeBuffer(loc_p, 0x1406, 0, 3, stride_m)
                self._prog.setAttributeBuffer(loc_n, 0x1406, 3 * 4, 3, stride_m)
                gl.glDrawArrays(0x0001 if mode_int == 1 else 0x0004, 0, vcount)
                self._prog.disableAttributeArray(loc_p)
                self._prog.disableAttributeArray(loc_n)
                vbo.release()
                self._prog.release()

        gl.glDisable(0x0B71)
        painter.endNativePainting()
        _draw_overlay(painter, self.width(), self.height(), self._mesh, "OpenGL 3D · 3-Point")
        painter.end()

    def mousePressEvent(self, e: QMouseEvent) -> None:  # noqa: N802
        self._owner._begin_drag(e)
        self.setCursor(Qt.CursorShape.ClosedHandCursor)

    def mouseMoveEvent(self, e: QMouseEvent) -> None:  # noqa: N802
        self._owner._move_drag(e)

    def mouseReleaseEvent(self, _e: QMouseEvent) -> None:  # noqa: N802
        self._owner._end_drag()
        self.setCursor(Qt.CursorShape.OpenHandCursor)

    def wheelEvent(self, e: QWheelEvent) -> None:  # noqa: N802
        self._owner._wheel(e)


class MeshViewer3DWidget(QWidget):
    """Unified studio 3D turntable widget with OpenGL 3-point lighting & QPainter fallback."""

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setMinimumSize(240, 220)
        self._cam = _MeshCameraState()
        self._mesh: dict | None = None
        self._dragging = False
        self._drag_pan = False
        self._last_pt = QPointF()

        self._stack = QStackedLayout(self)
        self._stack.setContentsMargins(0, 0, 0, 0)

        self._painter_canvas = _PainterMeshCanvas(self, self._cam)
        self._stack.addWidget(self._painter_canvas)

        plat = (QApplication.platformName() or "").lower()
        self._gl_canvas: _GLMeshCanvas | None = None
        if plat not in ("offscreen", "minimal", "minimalegl"):
            try:
                fmt = QSurfaceFormat()
                fmt.setDepthBufferSize(24)
                fmt.setSamples(4)
                QSurfaceFormat.setDefaultFormat(fmt)
                gl_w = _GLMeshCanvas(self, self._cam)
                self._gl_canvas = gl_w
                self._stack.addWidget(gl_w)
                self._stack.setCurrentWidget(gl_w)
            except Exception:
                self._gl_canvas = None
                self._stack.setCurrentWidget(self._painter_canvas)
        else:
            self._stack.setCurrentWidget(self._painter_canvas)

    def backend_name(self) -> str:
        return "opengl" if self._gl_canvas is not None and self._stack.currentWidget() is self._gl_canvas else "qpainter"

    def _activate_fallback(self) -> None:
        self._painter_canvas.set_mesh(self._mesh)
        self._stack.setCurrentWidget(self._painter_canvas)

    def set_mesh(self, mesh_data: dict | None) -> None:
        self._mesh = _normalize_mesh(mesh_data)
        self._cam.apply_preset("reset", self._mesh)
        self._painter_canvas.set_mesh(self._mesh)
        if self._gl_canvas is not None:
            self._gl_canvas.set_mesh(self._mesh)
        self._refresh()

    def clear(self) -> None:
        self.set_mesh(None)

    def set_preset(self, name: str) -> None:
        self._cam.apply_preset(name, self._mesh)
        self._refresh()

    def set_render_mode(self, mode: str) -> None:
        if mode in ("shaded", "wireframe", "normal"):
            self._cam.mode = mode
            self._refresh()

    def render_to_image(self, width: int = 640, height: int = 480) -> QImage:
        img = QImage(width, height, QImage.Format.Format_ARGB32)
        p = QPainter(img)
        _paint_mesh_software(p, width, height, self._mesh, self._cam, "Studio QPainter")
        p.end()
        return img

    def _refresh(self) -> None:
        cur = self._stack.currentWidget()
        if cur is not None:
            cur.update()

    def _begin_drag(self, event: QMouseEvent) -> None:
        self._dragging = True
        self._drag_pan = (
            event.button() in (Qt.MouseButton.RightButton, Qt.MouseButton.MiddleButton)
            or bool(event.modifiers() & Qt.KeyboardModifier.ShiftModifier)
        )
        self._last_pt = event.position()

    def _move_drag(self, event: QMouseEvent) -> None:
        if not self._dragging:
            return
        pos = event.position()
        dx = pos.x() - self._last_pt.x()
        dy = pos.y() - self._last_pt.y()
        self._last_pt = pos
        if self._drag_pan:
            scale = self._cam.distance * 0.0024
            cy, sy = math.cos(self._cam.yaw), math.sin(self._cam.yaw)
            self._cam.target[0] -= dx * cy * scale
            self._cam.target[2] += dx * sy * scale
            self._cam.target[1] += dy * scale
        else:
            self._cam.yaw -= dx * 0.01
            self._cam.pitch = max(-1.45, min(1.45, self._cam.pitch + dy * 0.008))
        self._refresh()

    def _end_drag(self) -> None:
        self._dragging = False

    def _wheel(self, event: QWheelEvent) -> None:
        delta = event.angleDelta().y()
        if delta == 0:
            return
        factor = 0.88 if delta > 0 else 1.13
        r = self._mesh["radius"] if self._mesh else 1.0
        self._cam.distance = max(r * 0.45, min(r * 12.0, self._cam.distance * factor))
        self._refresh()
        event.accept()
