"""Crisp 2x HiDPI pure-QPainterPath vector icon & illustrated studio emblem system."""
from __future__ import annotations

from PySide6.QtCore import QPointF, QRectF, Qt
from PySide6.QtGui import (
    QColor,
    QIcon,
    QLinearGradient,
    QPainter,
    QPainterPath,
    QPen,
    QPixmap,
    QRadialGradient,
)

from qt_app.theme import COLORS

_PIXMAP_CACHE: dict[tuple[str, str, int], QPixmap] = {}
_EMBLEM_CACHE: dict[tuple[str, int], QPixmap] = {}


def _pen(color: QColor, width: float = 1.65) -> QPen:
    pen = QPen(color, width)
    pen.setCapStyle(Qt.PenCapStyle.RoundCap)
    pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
    return pen


def _draw_icon(p: QPainter, name: str, color: QColor) -> None:
    """Draw normalized icon geometry inside a 24x24 coordinate space."""
    p.setPen(_pen(color, 1.55))
    p.setBrush(Qt.BrushStyle.NoBrush)

    if name == "mark":
        p.setPen(Qt.NoPen)
        p.setBrush(color)
        p.drawRoundedRect(QRectF(.5,.5,23,23),6.4,6.4)
        path=QPainterPath(QPointF(4,16.7))
        for x,y in [(10.2,5.7),(13.5,5.7),(20.1,16.7),(16.4,16.7),(11.9,9.1),(7.5,16.7)]:
            path.lineTo(x,y)
        path.closeSubpath()
        p.fillPath(path,QColor("#ffffff"))
        p.setBrush(QColor("#d5cfff"))
        p.drawEllipse(QPointF(12,15.4),1.8,1.8)
    elif name == "home":
        path=QPainterPath(QPointF(3,10))
        for x,y in [(12,3),(21,10),(21,20),(15,20),(15,14),(9,14),(9,20),(3,20)]:
            path.lineTo(x,y)
        path.closeSubpath()
        p.drawPath(path)
    elif name == "daily":
        p.drawRoundedRect(QRectF(3,5,18,16),2.6,2.6)
        p.drawLine(3,10,21,10)
        for x in [8,16]:
            p.drawLine(x,3,x,7)
        for x in [8,12,16]:
            p.drawPoint(x,14)
            p.drawPoint(x,17)
    elif name=="arrow":
        p.drawLine(5,19,19,5)
        p.drawLine(6,5,19,5)
        p.drawLine(19,5,19,18)
    elif name=="codex":
        p.drawRoundedRect(QRectF(2,3,20,18),5,5)
        p.drawLine(7,9,10,12)
        p.drawLine(7,15,10,12)
        p.drawLine(12,15,16,15)
    elif name=="antigravity":
        path=QPainterPath(QPointF(2,18))
        path.cubicTo(10,18,7,5,12,5)
        path.cubicTo(17,5,14,18,22,18)
        p.setPen(_pen(color,3.4))
        p.drawPath(path)
    elif name=="dsh":
        p.drawLine(7,6,2,12)
        p.drawLine(2,12,7,18)
        p.drawLine(17,6,22,12)
        p.drawLine(22,12,17,18)
        p.drawLine(14,4,10,20)
    elif name == "workbench":
        p.drawRoundedRect(QRectF(3, 4, 18, 13), 2.5, 2.5)
        p.drawLine(QPointF(8, 20), QPointF(16, 20))
        p.drawLine(QPointF(12, 17), QPointF(12, 20))
        p.drawEllipse(QPointF(12, 10.5), 3.0, 3.0)
    elif name == "library":
        p.drawRoundedRect(QRectF(3.5, 3.5, 7, 7), 1.8, 1.8)
        p.drawRoundedRect(QRectF(13.5, 3.5, 7, 7), 1.8, 1.8)
        p.drawRoundedRect(QRectF(3.5, 13.5, 7, 7), 1.8, 1.8)
        p.drawRoundedRect(QRectF(13.5, 13.5, 7, 7), 1.8, 1.8)
    elif name == "booth":
        path = QPainterPath()
        path.moveTo(4.5, 9)
        path.lineTo(6.5, 4)
        path.lineTo(17.5, 4)
        path.lineTo(19.5, 9)
        path.closeSubpath()
        p.drawPath(path)
        p.drawRoundedRect(QRectF(5.5, 9, 13, 11), 2, 2)
        p.drawLine(QPointF(9.5, 13), QPointF(14.5, 13))
    elif name == "authoring":
        p.drawLine(QPointF(4, 19), QPointF(20, 19))
        p.drawRoundedRect(QRectF(5.5, 11, 3.5, 8), 1, 1)
        p.drawRoundedRect(QRectF(10.5, 6, 3.5, 13), 1, 1)
        p.drawRoundedRect(QRectF(15.5, 13, 3.5, 6), 1, 1)
    elif name == "projects":
        path = QPainterPath()
        path.moveTo(3, 7)
        path.lineTo(9.5, 7)
        path.lineTo(11.5, 9)
        path.lineTo(21, 9)
        path.lineTo(21, 19)
        path.lineTo(3, 19)
        path.closeSubpath()
        p.drawPath(path)
        p.drawLine(QPointF(7, 14), QPointF(17, 14))
    elif name == "update":
        p.drawArc(QRectF(4, 4, 16, 16), 35 * 16, 290 * 16)
        path = QPainterPath()
        path.moveTo(15.5, 5)
        path.lineTo(19.5, 6)
        path.lineTo(18.5, 10)
        p.drawPath(path)
        p.drawLine(QPointF(12, 8), QPointF(12, 13))
        p.drawLine(QPointF(9.5, 11), QPointF(12, 13.5))
        p.drawLine(QPointF(14.5, 11), QPointF(12, 13.5))
    elif name == "folder":
        path = QPainterPath()
        path.moveTo(3, 7)
        path.lineTo(9, 7)
        path.lineTo(11, 9)
        path.lineTo(21, 9)
        path.lineTo(21, 19)
        path.lineTo(3, 19)
        path.closeSubpath()
        p.drawPath(path)
    elif name == "upload":
        p.drawLine(QPointF(12, 15.5), QPointF(12, 5))
        path = QPainterPath()
        path.moveTo(7.5, 9.5)
        path.lineTo(12, 5)
        path.lineTo(16.5, 9.5)
        p.drawPath(path)
        p.drawLine(QPointF(4.5, 19), QPointF(19.5, 19))
        p.drawLine(QPointF(4.5, 15.5), QPointF(4.5, 19))
        p.drawLine(QPointF(19.5, 15.5), QPointF(19.5, 19))
    elif name == "search":
        p.drawEllipse(QPointF(10.5, 10.5), 6.0, 6.0)
        p.drawLine(QPointF(15, 15), QPointF(20, 20))
    elif name == "cube":
        path = QPainterPath()
        path.moveTo(12, 3)
        path.lineTo(20, 7.5)
        path.lineTo(20, 16.5)
        path.lineTo(12, 21)
        path.lineTo(4, 16.5)
        path.lineTo(4, 7.5)
        path.closeSubpath()
        p.drawPath(path)
        p.drawLine(QPointF(12, 12), QPointF(12, 21))
        p.drawLine(QPointF(12, 12), QPointF(4, 7.5))
        p.drawLine(QPointF(12, 12), QPointF(20, 7.5))
    elif name == "image":
        p.drawRoundedRect(QRectF(3.5, 4.5, 17, 15), 2.2, 2.2)
        p.drawEllipse(QPointF(8.5, 9.2), 1.6, 1.6)
        path = QPainterPath()
        path.moveTo(4, 17)
        path.lineTo(9.5, 12.2)
        path.lineTo(13, 15.2)
        path.lineTo(16.2, 11.8)
        path.lineTo(20, 16.2)
        p.drawPath(path)
    elif name == "package":
        path = QPainterPath()
        path.moveTo(12, 3)
        path.lineTo(20, 7.5)
        path.lineTo(20, 16.5)
        path.lineTo(12, 21)
        path.lineTo(4, 16.5)
        path.lineTo(4, 7.5)
        path.closeSubpath()
        p.drawPath(path)
        p.drawLine(QPointF(8, 5.2), QPointF(16, 9.8))
        p.drawLine(QPointF(12, 12), QPointF(20, 7.5))
        p.drawLine(QPointF(12, 12), QPointF(4, 7.5))
        p.drawLine(QPointF(12, 12), QPointF(12, 21))
    elif name == "check":
        path = QPainterPath()
        path.moveTo(4.5, 12.5)
        path.lineTo(9.8, 17.5)
        path.lineTo(19.5, 6.5)
        p.drawPath(path)
    elif name == "warn":
        path = QPainterPath()
        path.moveTo(12, 3.8)
        path.lineTo(21, 19.5)
        path.lineTo(3, 19.5)
        path.closeSubpath()
        p.drawPath(path)
        p.drawLine(QPointF(12, 9.5), QPointF(12, 14.2))
        p.drawPoint(QPointF(12, 16.9))
    elif name == "error":
        p.drawEllipse(QPointF(12, 12), 8.5, 8.5)
        p.drawLine(QPointF(8.8, 8.8), QPointF(15.2, 15.2))
        p.drawLine(QPointF(15.2, 8.8), QPointF(8.8, 15.2))
    elif name == "refresh":
        p.drawArc(QRectF(4.2, 4.2, 15.6, 15.6), 45 * 16, 285 * 16)
        path = QPainterPath()
        path.moveTo(15.5, 4.2)
        path.lineTo(19.8, 5.2)
        path.lineTo(18.6, 9.4)
        p.drawPath(path)
    elif name == "copy":
        p.drawRoundedRect(QRectF(8.5, 8.5, 11, 12), 2, 2)
        path = QPainterPath()
        path.moveTo(15.5, 8.5)
        path.lineTo(15.5, 5.5)
        path.lineTo(4.5, 5.5)
        path.lineTo(4.5, 17.5)
        path.lineTo(8.5, 17.5)
        p.drawPath(path)
    elif name == "external":
        p.drawRoundedRect(QRectF(4, 7, 13, 13), 2, 2)
        p.drawLine(QPointF(11.5, 12.5), QPointF(20, 4))
        path = QPainterPath()
        path.moveTo(14.5, 4)
        path.lineTo(20, 4)
        path.lineTo(20, 9.5)
        p.drawPath(path)
    elif name == "download":
        p.drawLine(QPointF(12, 4.5), QPointF(12, 15))
        path = QPainterPath()
        path.moveTo(7.5, 10.8)
        path.lineTo(12, 15.2)
        path.lineTo(16.5, 10.8)
        p.drawPath(path)
        p.drawLine(QPointF(4.5, 19), QPointF(19.5, 19))
    elif name == "shield":
        path = QPainterPath()
        path.moveTo(12, 3.2)
        path.lineTo(19.5, 6.2)
        path.lineTo(19.5, 12)
        path.quadTo(19.5, 17.8, 12, 21)
        path.quadTo(4.5, 17.8, 4.5, 12)
        path.lineTo(4.5, 6.2)
        path.closeSubpath()
        p.drawPath(path)
        path2 = QPainterPath()
        path2.moveTo(8.8, 12.2)
        path2.lineTo(11.2, 14.5)
        path2.lineTo(15.5, 9.5)
        p.drawPath(path2)
    elif name == "undo":
        path = QPainterPath()
        path.moveTo(8.5, 5.5)
        path.lineTo(4, 10)
        path.lineTo(8.5, 14.5)
        p.drawPath(path)
        p.drawLine(QPointF(4.5, 10), QPointF(14.5, 10))
        p.drawArc(QRectF(9.5, 10, 10, 9), 90 * 16, -180 * 16)
    elif name == "redo":
        path = QPainterPath()
        path.moveTo(15.5, 5.5)
        path.lineTo(20, 10)
        path.lineTo(15.5, 14.5)
        p.drawPath(path)
        p.drawLine(QPointF(19.5, 10), QPointF(9.5, 10))
        p.drawArc(QRectF(4.5, 10, 10, 9), 90 * 16, 180 * 16)
    elif name == "trash":
        p.drawLine(QPointF(4.5, 6.5), QPointF(19.5, 6.5))
        p.drawLine(QPointF(9, 4), QPointF(15, 4))
        p.drawRoundedRect(QRectF(6.5, 6.5, 11, 13.5), 1.8, 1.8)
        p.drawLine(QPointF(10, 10.5), QPointF(10, 16.5))
        p.drawLine(QPointF(14, 10.5), QPointF(14, 16.5))
    elif name == "rect":
        p.drawRoundedRect(QRectF(4, 5.5, 16, 13), 2, 2)
    elif name == "circle":
        p.drawEllipse(QPointF(12, 12), 7.5, 7.5)
    elif name == "pan":
        p.drawLine(QPointF(12, 3.5), QPointF(12, 20.5))
        p.drawLine(QPointF(3.5, 12), QPointF(20.5, 12))
        for dx, dy in ((0, -1), (0, 1), (-1, 0), (1, 0)):
            cx, cy = 12 + dx * 8.5, 12 + dy * 8.5
            if dy != 0:
                p.drawLine(QPointF(cx - 2.3, cy - dy * 2.3), QPointF(cx, cy))
                p.drawLine(QPointF(cx + 2.3, cy - dy * 2.3), QPointF(cx, cy))
            else:
                p.drawLine(QPointF(cx - dx * 2.3, cy - 2.3), QPointF(cx, cy))
                p.drawLine(QPointF(cx - dx * 2.3, cy + 2.3), QPointF(cx, cy))
    elif name == "play":
        path = QPainterPath()
        path.moveTo(7, 4.8)
        path.lineTo(19, 12)
        path.lineTo(7, 19.2)
        path.closeSubpath()
        p.drawPath(path)
    elif name == "sliders":
        for y, knob in ((6.5, 9), (12, 15.5), (17.5, 11)):
            p.drawLine(QPointF(4, y), QPointF(20, y))
            p.setBrush(color)
            p.drawEllipse(QPointF(knob, y), 2.1, 2.1)
            p.setBrush(Qt.BrushStyle.NoBrush)
    elif name == "sparkles":
        star = QPainterPath()
        star.moveTo(11, 3)
        star.lineTo(12.8, 8.8)
        star.lineTo(18.5, 10.5)
        star.lineTo(12.8, 12.2)
        star.lineTo(11, 18)
        star.lineTo(9.2, 12.2)
        star.lineTo(3.5, 10.5)
        star.lineTo(9.2, 8.8)
        star.closeSubpath()
        p.drawPath(star)
        p.drawLine(QPointF(18.5, 16), QPointF(18.5, 20))
        p.drawLine(QPointF(16.5, 18), QPointF(20.5, 18))
    elif name == "lock":
        p.drawRoundedRect(QRectF(5, 10.5, 14, 10), 2.2, 2.2)
        p.drawArc(QRectF(8, 4.2, 8, 9), 0, 180 * 16)
    elif name == "unlock":
        p.drawRoundedRect(QRectF(5, 10.5, 14, 10), 2.2, 2.2)
        p.drawArc(QRectF(8, 4.2, 8, 9), 0, 155 * 16)
        p.drawLine(QPointF(8, 8.5), QPointF(8, 10.5))
    else:
        p.drawEllipse(QPointF(12, 12), 6.5, 6.5)


def get_pixmap(name: str, color: str | None = None, size: int = 16) -> QPixmap:
    col_hex = color or COLORS["muted"]
    key = (name, col_hex.lower(), int(size))
    cached = _PIXMAP_CACHE.get(key)
    if cached is not None:
        return cached

    dpr = 2
    px = max(8, int(size)) * dpr
    pm = QPixmap(px, px)
    pm.fill(Qt.GlobalColor.transparent)
    painter = QPainter(pm)
    painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
    scale = px / 24.0
    painter.scale(scale, scale)
    _draw_icon(painter, name, QColor(col_hex))
    painter.end()
    pm.setDevicePixelRatio(dpr)
    _PIXMAP_CACHE[key] = pm
    return pm


def get_icon(name: str, color: str | None = None, size: int = 16) -> QIcon:
    return QIcon(get_pixmap(name, color=color, size=size))


def get_emblem_pixmap(name: str, size: int = 72) -> QPixmap:
    key = (name, int(size))
    cached = _EMBLEM_CACHE.get(key)
    if cached is not None:
        return cached

    dpr = 2
    px = max(32, int(size)) * dpr
    pm = QPixmap(px, px)
    pm.fill(Qt.GlobalColor.transparent)
    p = QPainter(pm)
    p.setRenderHint(QPainter.RenderHint.Antialiasing, True)
    s = px / 96.0
    p.scale(s, s)

    # Shared studio obsidian disc + soft ambient halo
    halo = QRadialGradient(48, 48, 44)
    if name in ("booth_hero", "update_sparkle"):
        halo.setColorAt(0.0, QColor(246, 176, 142, 72))
        halo.setColorAt(0.55, QColor(110, 199, 214, 28))
        halo.setColorAt(1.0, QColor(13, 16, 21, 0))
    else:
        halo.setColorAt(0.0, QColor(110, 199, 214, 52))
        halo.setColorAt(0.6, QColor(236, 148, 111, 24))
        halo.setColorAt(1.0, QColor(13, 16, 21, 0))
    p.setPen(Qt.PenStyle.NoPen)
    p.setBrush(halo)
    p.drawEllipse(QRectF(4, 4, 88, 88))

    tile_grad = QLinearGradient(16, 16, 80, 80)
    tile_grad.setColorAt(0.0, QColor("#212736"))
    tile_grad.setColorAt(1.0, QColor("#12161e"))
    p.setBrush(tile_grad)
    p.setPen(QPen(QColor("#364156"), 1.6))
    p.drawRoundedRect(QRectF(17, 17, 62, 62), 18, 18)

    peach_grad = QLinearGradient(28, 28, 68, 68)
    peach_grad.setColorAt(0.0, QColor("#f9c1a4"))
    peach_grad.setColorAt(1.0, QColor("#d97851"))
    cool = QColor(COLORS["cool"])

    if name == "booth_hero":
        # Stylized VRChat garment hanger + shopping tag
        p.setPen(_pen(QColor("#f6b08e"), 2.4))
        p.setBrush(Qt.BrushStyle.NoBrush)
        p.drawArc(QRectF(41, 28, 14, 12), 10 * 16, 190 * 16)
        garment = QPainterPath()
        garment.moveTo(48, 40)
        garment.lineTo(29, 53)
        garment.lineTo(35, 67)
        garment.lineTo(61, 67)
        garment.lineTo(67, 53)
        garment.closeSubpath()
        p.setBrush(peach_grad)
        p.setPen(QPen(QColor("#ffd7c2"), 1.2))
        p.drawPath(garment)
        p.setBrush(cool)
        p.setPen(Qt.PenStyle.NoPen)
        p.drawEllipse(QPointF(68, 30), 6.5, 6.5)
    elif name == "update_sparkle":
        star = QPainterPath()
        star.moveTo(48, 24)
        star.lineTo(54, 42)
        star.lineTo(72, 48)
        star.lineTo(54, 54)
        star.lineTo(48, 72)
        star.lineTo(42, 54)
        star.lineTo(24, 48)
        star.lineTo(42, 42)
        star.closeSubpath()
        p.setBrush(peach_grad)
        p.setPen(QPen(QColor("#ffe0cf"), 1.2))
        p.drawPath(star)
        p.setBrush(cool)
        p.setPen(Qt.PenStyle.NoPen)
        p.drawEllipse(QPointF(68, 30), 4.2, 4.2)
        p.drawEllipse(QPointF(30, 66), 3.0, 3.0)
    elif name == "empty_library":
        # Stylized isometric cube
        top = QPainterPath()
        top.moveTo(48, 27)
        top.lineTo(68, 38)
        top.lineTo(48, 49)
        top.lineTo(28, 38)
        top.closeSubpath()
        p.setBrush(peach_grad)
        p.setPen(QPen(QColor("#ffd7c2"), 1.1))
        p.drawPath(top)
        left = QPainterPath()
        left.moveTo(28, 38)
        left.lineTo(48, 49)
        left.lineTo(48, 70)
        left.lineTo(28, 59)
        left.closeSubpath()
        p.setBrush(QColor("#2c374c"))
        p.setPen(QPen(QColor("#485873"), 1.1))
        p.drawPath(left)
        right = QPainterPath()
        right.moveTo(68, 38)
        right.lineTo(48, 49)
        right.lineTo(48, 70)
        right.lineTo(68, 59)
        right.closeSubpath()
        p.setBrush(QColor("#1c323a"))
        p.setPen(QPen(cool, 1.1))
        p.drawPath(right)
    elif name == "empty_authoring":
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(QColor("#2a3448"))
        p.drawRoundedRect(QRectF(28, 50, 10, 18), 3, 3)
        p.setBrush(peach_grad)
        p.drawRoundedRect(QRectF(43, 32, 10, 36), 3, 3)
        p.setBrush(cool)
        p.drawRoundedRect(QRectF(58, 42, 10, 26), 3, 3)
    else:  # empty_workbench
        p.setPen(_pen(QColor("#f6b08e"), 2.2))
        p.setBrush(QColor(236, 148, 111, 28))
        p.drawRoundedRect(QRectF(28, 30, 40, 30), 6, 6)
        p.setPen(_pen(cool, 2.0))
        p.drawEllipse(QPointF(48, 45), 9, 9)
        p.setBrush(peach_grad)
        p.setPen(Qt.PenStyle.NoPen)
        p.drawEllipse(QPointF(68, 30), 4.8, 4.8)

    p.end()
    pm.setDevicePixelRatio(dpr)
    _EMBLEM_CACHE[key] = pm
    return pm
