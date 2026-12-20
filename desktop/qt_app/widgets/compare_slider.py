"""Studio-grade Before/After curtain comparison slider and side-by-side viewer."""
from __future__ import annotations

from PySide6.QtCore import QPointF, QRectF, Qt
from PySide6.QtGui import QColor, QFont, QImage, QLinearGradient, QMouseEvent, QPainter, QPen
from PySide6.QtWidgets import QWidget


class ImageCompareWidget(QWidget):
    """Compares two local images via glowing draggable curtain wipe or side-by-side split."""

    def __init__(self, parent: QWidget | None = None) -> None:
        super().__init__(parent)
        self.setMinimumHeight(250)
        self._before: QImage | None = None
        self._after: QImage | None = None
        self._before_label: str = "前图"
        self._after_label: str = "后图"
        self._mode: str = "curtain"  # "curtain" | "side_by_side"
        self._split: float = 0.5
        self._dragging: bool = False
        self.setCursor(Qt.CursorShape.SplitHCursor)

    def set_images(
        self,
        before_path: str | None,
        after_path: str | None,
        before_label: str = "前图",
        after_label: str = "后图",
    ) -> None:
        self._before = QImage(str(before_path)) if before_path else None
        if self._before is not None and self._before.isNull():
            self._before = None
        self._after = QImage(str(after_path)) if after_path else None
        if self._after is not None and self._after.isNull():
            self._after = None
        self._before_label = before_label or "前图"
        self._after_label = after_label or "后图"
        self.update()

    def set_mode(self, mode: str) -> None:
        if mode in ("curtain", "side_by_side"):
            self._mode = mode
            self.setCursor(Qt.CursorShape.SplitHCursor if mode == "curtain" else Qt.CursorShape.ArrowCursor)
            self.update()

    def set_split_ratio(self, ratio: float) -> None:
        self._split = max(0.0, min(1.0, float(ratio)))
        self.update()

    def _fit_rect(self, bounds: QRectF, img: QImage) -> QRectF:
        if img.width() <= 0 or img.height() <= 0:
            return bounds
        sx = bounds.width() / img.width()
        sy = bounds.height() / img.height()
        s = min(sx, sy)
        w = img.width() * s
        h = img.height() * s
        return QRectF(bounds.x() + (bounds.width() - w) * 0.5, bounds.y() + (bounds.height() - h) * 0.5, w, h)

    def _draw_tag(self, painter: QPainter, text: str, x: float, y: float, dot_color: str, align_right: bool = False) -> None:
        font = QFont("Microsoft YaHei UI", 8)
        font.setBold(True)
        painter.setFont(font)
        fm = painter.fontMetrics()
        tw = min(280.0, fm.horizontalAdvance(text) + 28.0)
        th = fm.height() + 8.0
        rx = x - tw if align_right else x
        rect = QRectF(rx, y, tw, th)
        painter.setPen(QPen(QColor(62, 72, 93, 195), 1.0))
        painter.setBrush(QColor(15, 19, 27, 218))
        painter.drawRoundedRect(rect, th * 0.5, th * 0.5)
        painter.setPen(Qt.PenStyle.NoPen)
        painter.setBrush(QColor(dot_color))
        painter.drawEllipse(QPointF(rect.left() + 10.5, rect.center().y()), 3.2, 3.2)
        painter.setPen(QColor("#f2f5f9"))
        elided = fm.elidedText(text, Qt.TextElideMode.ElideMiddle, int(tw - 24))
        painter.drawText(rect.adjusted(14, 0, -4, 0), Qt.AlignmentFlag.AlignCenter, elided)

    def paintEvent(self, _event) -> None:  # noqa: N802
        painter = QPainter(self)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        painter.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform, True)

        outer = QRectF(self.rect())
        painter.setPen(QPen(QColor("#2d3545"), 1.0))
        if self._before is None and self._after is None:
            painter.setPen(Qt.NoPen)
            painter.setBrush(QColor("#f7f7fa"))
        else:
            painter.setBrush(QColor("#0d1015"))
        painter.drawRoundedRect(outer.adjusted(0.5, 0.5, -0.5, -0.5), 10.0, 10.0)

        if self._before is None and self._after is None:
            painter.setPen(QColor("#798599"))
            painter.setFont(QFont("Microsoft YaHei UI", 10))
            painter.drawText(outer, Qt.AlignmentFlag.AlignCenter, "在 Unity 中生成预览截图后，即可拖动查看改模前后的差异。")
            painter.end()
            return

        inner = outer.adjusted(3, 3, -3, -3)
        if self._mode == "side_by_side":
            gap = 8.0
            half_w = (inner.width() - gap) * 0.5
            left_box = QRectF(inner.x(), inner.y(), half_w, inner.height())
            right_box = QRectF(inner.x() + half_w + gap, inner.y(), half_w, inner.height())
            if self._before is not None:
                painter.drawImage(self._fit_rect(left_box, self._before), self._before)
            if self._after is not None:
                painter.drawImage(self._fit_rect(right_box, self._after), self._after)
            painter.setPen(QPen(QColor("#2d3545"), 1.0))
            painter.drawLine(QPointF(inner.x() + half_w + gap * 0.5, inner.top()), QPointF(inner.x() + half_w + gap * 0.5, inner.bottom()))
            self._draw_tag(painter, f"修改前 · {self._before_label}", left_box.left() + 10, left_box.top() + 10, "#6ec7d6", False)
            self._draw_tag(painter, f"修改后 · {self._after_label}", right_box.right() - 10, right_box.top() + 10, "#79dda5", True)
            painter.end()
            return

        # Curtain wipe mode
        split_x = inner.left() + inner.width() * self._split
        if self._after is not None:
            painter.drawImage(self._fit_rect(inner, self._after), self._after)
        if self._before is not None:
            painter.save()
            painter.setClipRect(QRectF(inner.left(), inner.top(), max(0.0, split_x - inner.left()), inner.height()))
            painter.drawImage(self._fit_rect(inner, self._before), self._before)
            painter.restore()

        # Glowing warm-peach curtain divider line
        painter.setPen(QPen(QColor(236, 148, 111, 75), 7.0))
        painter.drawLine(QPointF(split_x, inner.top()), QPointF(split_x, inner.bottom()))
        painter.setPen(QPen(QColor("#f6b08e"), 2.0))
        painter.drawLine(QPointF(split_x, inner.top()), QPointF(split_x, inner.bottom()))

        # Gradient glowing circular handle
        cy = inner.center().y()
        hr = 16.0
        painter.setPen(Qt.PenStyle.NoPen)
        painter.setBrush(QColor(236, 148, 111, 65))
        painter.drawEllipse(QPointF(split_x, cy), hr + 5.0, hr + 5.0)

        hgrad = QLinearGradient(split_x, cy - hr, split_x, cy + hr)
        hgrad.setColorAt(0.0, QColor("#f9bc9e"))
        hgrad.setColorAt(1.0, QColor("#de7f57"))
        handle_rect = QRectF(split_x - hr, cy - hr, hr * 2, hr * 2)
        painter.setPen(QPen(QColor("#f2f5f9"), 2.0))
        painter.setBrush(hgrad)
        painter.drawEllipse(handle_rect)

        painter.setPen(QColor("#1f130c"))
        hfont = QFont("Microsoft YaHei UI", 11)
        hfont.setBold(True)
        painter.setFont(hfont)
        painter.drawText(handle_rect, Qt.AlignmentFlag.AlignCenter, "⇄")

        self._draw_tag(painter, f"修改前 · {self._before_label}", inner.left() + 10, inner.top() + 10, "#6ec7d6", False)
        self._draw_tag(painter, f"修改后 · {self._after_label}", inner.right() - 10, inner.top() + 10, "#79dda5", True)
        painter.end()

    def mousePressEvent(self, event: QMouseEvent) -> None:  # noqa: N802
        if self._mode == "curtain" and event.button() == Qt.MouseButton.LeftButton:
            self._dragging = True
            self.set_split_ratio(event.position().x() / max(1.0, float(self.width())))

    def mouseMoveEvent(self, event: QMouseEvent) -> None:  # noqa: N802
        if self._dragging and self._mode == "curtain":
            self.set_split_ratio(event.position().x() / max(1.0, float(self.width())))

    def mouseReleaseEvent(self, _event: QMouseEvent) -> None:  # noqa: N802
        self._dragging = False
