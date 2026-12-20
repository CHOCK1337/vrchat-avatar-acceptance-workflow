"""Native QPainter screenshot defect annotator widget (zero browser/HTML canvas)."""
from __future__ import annotations

from dataclasses import dataclass
from pathlib import Path

from PySide6.QtCore import QBuffer, QIODevice, QPointF, QRectF, Qt, Signal
from PySide6.QtGui import (
    QColor,
    QFont,
    QImage,
    QKeyEvent,
    QMouseEvent,
    QPainter,
    QPen,
    QWheelEvent,
)
from PySide6.QtWidgets import QWidget

ANNOTATION_COLORS = ["#f3a481", "#f08080", "#f0c36b", "#7fd6a4"]


@dataclass
class AnnotationShape:
    kind: str  # "rect" | "circle"
    color: str
    rect: QRectF  # normalized [0..1]


class ScreenshotAnnotatorWidget(QWidget):
    """Interactive zoom/pan image canvas supporting box and circle defect annotation."""

    annotations_changed = Signal(object, object)  # (norm_rect_dict | None, pixel_rect_dict | None)
    image_dropped = Signal(str)

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setMinimumSize(260, 200)
        self.setFocusPolicy(Qt.FocusPolicy.StrongFocus)
        self.setMouseTracking(True)
        self.setAcceptDrops(True)

        self._image: QImage | None = None
        self._image_path: str = ""
        self._tool: str = "rect"  # "rect" | "circle" | "pan"
        self._color: str = ANNOTATION_COLORS[0]

        self._shapes: list[AnnotationShape] = []
        self._redo_stack: list[AnnotationShape] = []
        self._draft: AnnotationShape | None = None

        self._scale: float = 1.0
        self._offset = QPointF(0.0, 0.0)
        self._user_zoomed: bool = False

        self._drag_mode: str = ""  # "draw" | "pan"
        self._drag_start_pos = QPointF()
        self._drag_start_offset = QPointF()
        self._drag_start_norm = QPointF()
        self._space_down: bool = False
        self._update_cursor()

    def _update_cursor(self) -> None:
        if self._tool == "pan" or self._space_down:
            self.setCursor(
                Qt.CursorShape.ClosedHandCursor
                if self._drag_mode == "pan"
                else Qt.CursorShape.OpenHandCursor
            )
        else:
            self.setCursor(Qt.CursorShape.CrossCursor)

    def has_image(self) -> bool:
        return self._image is not None and not self._image.isNull()

    def image_path(self) -> str:
        return self._image_path

    def annotation_count(self) -> int:
        return len(self._shapes)

    def set_tool(self, tool: str) -> None:
        if tool in ("rect", "circle", "pan"):
            self._tool = tool
            self._update_cursor()

    def set_color(self, hex_color: str) -> None:
        if hex_color:
            self._color = hex_color

    def set_image(self, path: str | None) -> bool:
        self._shapes.clear()
        self._redo_stack.clear()
        self._draft = None
        self._user_zoomed = False
        if not path:
            self._image = None
            self._image_path = ""
            self.update()
            self._emit_changed()
            return False
        img = QImage(str(path))
        if img.isNull():
            self._image = None
            self._image_path = ""
            self.update()
            self._emit_changed()
            return False
        self._image = img
        self._image_path = str(path)
        self.fit_view()
        self._emit_changed()
        return True

    def set_qimage(self, image: QImage | None, virtual_path: str = "") -> bool:
        self._shapes.clear()
        self._redo_stack.clear()
        self._draft = None
        self._user_zoomed = False
        if image is None or image.isNull():
            self._image = None
            self._image_path = ""
            self.update()
            self._emit_changed()
            return False
        self._image = image.copy()
        self._image_path = virtual_path
        self.fit_view()
        self._emit_changed()
        return True

    def fit_view(self) -> None:
        if not self.has_image():
            self.update()
            return
        img = self._image
        assert img is not None
        pad = 16.0
        avail_w = max(20.0, self.width() - pad * 2)
        avail_h = max(20.0, self.height() - pad * 2)
        sx = avail_w / max(1, img.width())
        sy = avail_h / max(1, img.height())
        self._scale = max(0.05, min(4.0, min(sx, sy)))
        draw_w = img.width() * self._scale
        draw_h = img.height() * self._scale
        self._offset = QPointF((self.width() - draw_w) * 0.5, (self.height() - draw_h) * 0.5)
        self._user_zoomed = False
        self.update()

    def zoom_in(self) -> None:
        self._zoom_at(QPointF(self.width() * 0.5, self.height() * 0.5), 1.18)

    def zoom_out(self) -> None:
        self._zoom_at(QPointF(self.width() * 0.5, self.height() * 0.5), 1.0 / 1.18)

    def _zoom_at(self, view_pt: QPointF, factor: float) -> None:
        if not self.has_image():
            return
        next_scale = max(0.1, min(10.0, self._scale * factor))
        ratio = next_scale / self._scale
        self._offset = QPointF(
            view_pt.x() - (view_pt.x() - self._offset.x()) * ratio,
            view_pt.y() - (view_pt.y() - self._offset.y()) * ratio,
        )
        self._scale = next_scale
        self._user_zoomed = True
        self.update()

    def add_normalized_shape(self, kind: str, x: float, y: float, w: float, h: float, color: str | None = None) -> None:
        """Programmatic shape insertion (also handy for tests and presets)."""
        rx = max(0.0, min(1.0, float(x)))
        ry = max(0.0, min(1.0, float(y)))
        rw = max(0.005, min(1.0 - rx, float(w)))
        rh = max(0.005, min(1.0 - ry, float(h)))
        self._shapes.append(AnnotationShape(kind if kind in ("rect", "circle") else "rect", color or self._color, QRectF(rx, ry, rw, rh)))
        self._redo_stack.clear()
        self.update()
        self._emit_changed()

    def undo(self) -> None:
        if self._shapes:
            self._redo_stack.append(self._shapes.pop())
            self.update()
            self._emit_changed()

    def redo(self) -> None:
        if self._redo_stack:
            self._shapes.append(self._redo_stack.pop())
            self.update()
            self._emit_changed()

    def clear_annotations(self) -> None:
        if self._shapes or self._draft:
            self._shapes.clear()
            self._redo_stack.clear()
            self._draft = None
            self.update()
            self._emit_changed()

    def get_primary_rects(self) -> tuple[dict | None, dict | None]:
        """Return (normalized_rect, pixel_rect) with keys {x, y, w, h} matching services."""
        if not self.has_image() or not self._shapes:
            return None, None
        img = self._image
        assert img is not None
        r = self._shapes[-1].rect
        norm = {
            "x": round(r.x(), 4),
            "y": round(r.y(), 4),
            "w": round(r.width(), 4),
            "h": round(r.height(), 4),
        }
        pix = {
            "x": int(round(r.x() * img.width())),
            "y": int(round(r.y() * img.height())),
            "w": max(1, int(round(r.width() * img.width()))),
            "h": max(1, int(round(r.height() * img.height()))),
        }
        return norm, pix

    def export_annotated_png_bytes(self) -> bytes | None:
        """Render the loaded screenshot + all annotations into PNG bytes."""
        if not self.has_image():
            return None
        img = self._image
        assert img is not None
        out = img.convertToFormat(QImage.Format.Format_ARGB32)
        painter = QPainter(out)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        lw = max(2.0, min(out.width(), out.height()) * 0.0045)
        for idx, shape in enumerate(self._shapes, start=1):
            self._draw_shape(painter, shape, 0.0, 0.0, float(out.width()), float(out.height()), lw, str(idx))
        painter.end()

        buf = QBuffer()
        buf.open(QIODevice.OpenModeFlag.WriteOnly)
        ok = out.save(buf, "PNG")
        data = bytes(buf.data()) if ok else b""
        buf.close()
        return data or None

    def _emit_changed(self) -> None:
        norm, pix = self.get_primary_rects()
        self.annotations_changed.emit(norm, pix)

    def _view_to_norm(self, pt: QPointF) -> QPointF:
        img = self._image
        if img is None:
            return QPointF(0.0, 0.0)
        ix = (pt.x() - self._offset.x()) / max(1e-6, self._scale)
        iy = (pt.y() - self._offset.y()) / max(1e-6, self._scale)
        nx = max(0.0, min(1.0, ix / max(1, img.width())))
        ny = max(0.0, min(1.0, iy / max(1, img.height())))
        return QPointF(nx, ny)

    def _draw_shape(
        self,
        painter: QPainter,
        shape: AnnotationShape,
        ox: float,
        oy: float,
        draw_w: float,
        draw_h: float,
        line_width: float,
        label: str,
    ) -> None:
        r = shape.rect
        target = QRectF(ox + r.x() * draw_w, oy + r.y() * draw_h, r.width() * draw_w, r.height() * draw_h)
        stroke = QColor(shape.color or ANNOTATION_COLORS[0])
        fill = QColor(stroke)
        fill.setAlpha(36)
        pen = QPen(stroke, line_width)
        painter.setPen(pen)
        painter.setBrush(fill)
        if shape.kind == "circle":
            painter.drawEllipse(target)
        else:
            painter.drawRect(target)

        if label:
            font = QFont("Microsoft YaHei UI")
            font.setPointSize(max(8, int(line_width * 3.1)))
            font.setBold(True)
            painter.setFont(font)
            fm = painter.fontMetrics()
            tw = fm.horizontalAdvance(label) + 10.0
            th = max(18.0, fm.height() + 4.0)
            ty = max(oy, target.top() - th)
            badge_rect = QRectF(target.left(), ty, tw, th)
            painter.setPen(Qt.PenStyle.NoPen)
            painter.setBrush(stroke)
            painter.drawRoundedRect(badge_rect, 3.0, 3.0)
            painter.setPen(QColor("#24170f"))
            painter.drawText(badge_rect, Qt.AlignmentFlag.AlignCenter, label)

    def resizeEvent(self, event) -> None:  # noqa: N802
        super().resizeEvent(event)
        if self.has_image() and not self._user_zoomed:
            self.fit_view()

    def paintEvent(self, _event) -> None:  # noqa: N802
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        painter.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform, True)

        painter.fillRect(self.rect(), QColor("#0d1015"))
        # Subtle studio dot grid backdrop
        painter.setPen(QColor(46, 55, 72, 95))
        step = 24
        for gx in range(12, self.width(), step):
            for gy in range(12, self.height(), step):
                painter.drawPoint(gx, gy)

        if not self.has_image():
            card_rect = QRectF(self.rect().adjusted(28, 28, -28, -28))
            pen = QPen(QColor(62, 72, 93, 190), 1.4, Qt.PenStyle.DashLine)
            painter.setPen(pen)
            painter.setBrush(QColor(20, 24, 32, 165))
            painter.drawRoundedRect(card_rect, 12, 12)
            painter.setPen(QColor("#f2f5f9"))
            font = QFont("Microsoft YaHei UI", 11)
            font.setBold(True)
            painter.setFont(font)
            painter.drawText(
                self.rect().adjusted(20, 0, -20, -22),
                Qt.AlignmentFlag.AlignCenter,
                "拖入 PNG / JPG 截图，或点击上方「导入截图」开始圈选缺陷",
            )
            painter.setPen(QColor("#798599"))
            font.setPointSize(9)
            font.setBold(False)
            painter.setFont(font)
            painter.drawText(
                self.rect().adjusted(20, 28, -20, 0),
                Qt.AlignmentFlag.AlignCenter,
                "支持方框与圆圈标注 · 滚轮缩放 · 右键或空格拖拽平移",
            )
            painter.setPen(QPen(QColor("#222834"), 1.0))
            painter.setBrush(Qt.BrushStyle.NoBrush)
            painter.drawRoundedRect(QRectF(0.5, 0.5, self.width() - 1.0, self.height() - 1.0), 8.0, 8.0)
            painter.end()
            return

        img = self._image
        assert img is not None
        draw_w = img.width() * self._scale
        draw_h = img.height() * self._scale
        ox, oy = self._offset.x(), self._offset.y()

        # Soft layered drop shadow & crisp frame
        painter.fillRect(QRectF(ox + 6, oy + 8, draw_w, draw_h), QColor(0, 0, 0, 95))
        painter.fillRect(QRectF(ox + 2, oy + 3, draw_w, draw_h), QColor(0, 0, 0, 120))
        painter.drawImage(QRectF(ox, oy, draw_w, draw_h), img)
        painter.setPen(QPen(QColor("#3e485d"), 1.0))
        painter.setBrush(Qt.BrushStyle.NoBrush)
        painter.drawRect(QRectF(ox - 0.5, oy - 0.5, draw_w + 1.0, draw_h + 1.0))

        for idx, shape in enumerate(self._shapes, start=1):
            self._draw_shape(painter, shape, ox, oy, draw_w, draw_h, 2.5, str(idx))
        if self._draft is not None:
            self._draw_shape(painter, self._draft, ox, oy, draw_w, draw_h, 2.2, str(len(self._shapes) + 1))

        # Bottom-left frosted pill HUD
        pct = int(round(self._scale * 100))
        hud_text = f"{img.width()}×{img.height()}  ·  {pct}%  ·  {len(self._shapes)} 处标注"
        _norm, pix = self.get_primary_rects()
        if pix:
            hud_text += f"  ·  [{pix['x']},{pix['y']} {pix['w']}×{pix['h']}]"
        hud_font = QFont("Consolas", 8)
        painter.setFont(hud_font)
        fm = painter.fontMetrics()
        hw = fm.horizontalAdvance(hud_text) + 28
        hh = fm.height() + 10
        hud_rect = QRectF(10, self.height() - hh - 10, hw, hh)
        painter.setPen(QPen(QColor(62, 72, 93, 190), 1.0))
        painter.setBrush(QColor(15, 19, 27, 218))
        painter.drawRoundedRect(hud_rect, hh * 0.5, hh * 0.5)
        painter.setPen(Qt.PenStyle.NoPen)
        painter.setBrush(QColor("#f6b08e" if self._shapes else "#6ec7d6"))
        painter.drawEllipse(QPointF(hud_rect.left() + 11, hud_rect.center().y()), 3.2, 3.2)
        painter.setPen(QColor("#dbe2ed"))
        painter.drawText(hud_rect.adjusted(14, 0, -4, 0), Qt.AlignmentFlag.AlignCenter, hud_text)

        painter.setPen(QPen(QColor("#2d3545"), 1.0))
        painter.setBrush(Qt.BrushStyle.NoBrush)
        painter.drawRoundedRect(QRectF(0.5, 0.5, self.width() - 1.0, self.height() - 1.0), 8.0, 8.0)
        painter.end()

    def mousePressEvent(self, event: QMouseEvent) -> None:  # noqa: N802
        if not self.has_image():
            return
        pos = event.position()
        btn = event.button()
        if btn in (Qt.MouseButton.MiddleButton, Qt.MouseButton.RightButton) or self._tool == "pan" or self._space_down:
            self._drag_mode = "pan"
            self._drag_start_pos = pos
            self._drag_start_offset = QPointF(self._offset)
            self._update_cursor()
            return
        if btn == Qt.MouseButton.LeftButton:
            norm = self._view_to_norm(pos)
            self._drag_mode = "draw"
            self._drag_start_norm = norm
            self._draft = AnnotationShape(
                "circle" if self._tool == "circle" else "rect",
                self._color,
                QRectF(norm.x(), norm.y(), 0.0, 0.0),
            )
            self.update()

    def mouseMoveEvent(self, event: QMouseEvent) -> None:  # noqa: N802
        if not self._drag_mode or not self.has_image():
            return
        pos = event.position()
        if self._drag_mode == "pan":
            delta = pos - self._drag_start_pos
            self._offset = self._drag_start_offset + delta
            self._user_zoomed = True
            self.update()
        elif self._drag_mode == "draw" and self._draft is not None:
            norm = self._view_to_norm(pos)
            x = min(self._drag_start_norm.x(), norm.x())
            y = min(self._drag_start_norm.y(), norm.y())
            w = abs(norm.x() - self._drag_start_norm.x())
            h = abs(norm.y() - self._drag_start_norm.y())
            self._draft.rect = QRectF(x, y, w, h)
            self.update()

    def mouseReleaseEvent(self, _event: QMouseEvent) -> None:  # noqa: N802
        if not self._drag_mode:
            return
        mode = self._drag_mode
        self._drag_mode = ""
        self._update_cursor()
        if mode == "draw" and self._draft is not None:
            r = self._draft.rect
            if r.width() >= 0.008 and r.height() >= 0.008:
                self._shapes.append(self._draft)
                self._redo_stack.clear()
                self._emit_changed()
            self._draft = None
            self.update()

    def wheelEvent(self, event: QWheelEvent) -> None:  # noqa: N802
        if not self.has_image():
            return
        delta = event.angleDelta().y()
        if delta != 0:
            self._zoom_at(event.position(), 1.15 if delta > 0 else 1.0 / 1.15)
            event.accept()

    def keyPressEvent(self, event: QKeyEvent) -> None:  # noqa: N802
        if event.key() == Qt.Key.Key_Space and not event.isAutoRepeat():
            self._space_down = True
            self._update_cursor()
        super().keyPressEvent(event)

    def keyReleaseEvent(self, event: QKeyEvent) -> None:  # noqa: N802
        if event.key() == Qt.Key.Key_Space and not event.isAutoRepeat():
            self._space_down = False
            self._update_cursor()
        super().keyReleaseEvent(event)

    def dragEnterEvent(self, event) -> None:  # noqa: N802
        if event.mimeData().hasUrls():
            for url in event.mimeData().urls():
                if url.isLocalFile() and Path(url.toLocalFile()).suffix.lower() in (".png", ".jpg", ".jpeg", ".webp"):
                    event.acceptProposedAction()
                    return
        event.ignore()

    def dropEvent(self, event) -> None:  # noqa: N802
        for url in event.mimeData().urls():
            if url.isLocalFile():
                p = Path(url.toLocalFile())
                if p.suffix.lower() in (".png", ".jpg", ".jpeg", ".webp") and p.is_file():
                    self.image_dropped.emit(str(p))
                    event.acceptProposedAction()
                    return
