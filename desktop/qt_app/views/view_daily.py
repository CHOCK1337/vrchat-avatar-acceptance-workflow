"""Native, on-demand BOOTH Daily gallery."""
from collections import OrderedDict
from PySide6.QtCore import Qt, QTimer, QSize, QEasingCurve, QVariantAnimation
from PySide6.QtGui import QPixmap, QPainter, QPainterPath, QColor
from PySide6.QtWidgets import (QWidget, QLabel, QPushButton, QHBoxLayout, QVBoxLayout,
    QFrame, QComboBox, QLineEdit, QGridLayout, QScrollArea, QSizePolicy, QCheckBox)
from qt_app.theme import COLORS
from qt_app.workers import run_async
from services import daily_service as daily


class Photo(QPushButton):
    def __init__(self, title):
        super().__init__()
        self.setObjectName("Cover")
        self.setCursor(Qt.PointingHandCursor)
        self.setAccessibleName("在 BOOTH 打开 " + title)
        self.setSizePolicy(QSizePolicy.Ignored, QSizePolicy.Fixed)
        self.setFixedHeight(174)
        self.pic = QPixmap()
        self.msg = "加载图片…"
        self.zoom = QVariantAnimation(self)
        self.zoom.setStartValue(1.)
        self.zoom.setEndValue(1.055)
        self.zoom.setDuration(210)
        self.zoom.setEasingCurve(QEasingCurve.OutCubic)
        self.zoom.valueChanged.connect(lambda _: self.update())

    def enterEvent(self, event):
        from qt_app.studio import motion
        if not motion():
            return super().enterEvent(event)
        self.zoom.setDirection(QVariantAnimation.Forward)
        self.zoom.start()
        super().enterEvent(event)

    def leaveEvent(self, event):
        from qt_app.studio import motion
        if not motion():
            return super().leaveEvent(event)
        self.zoom.setDirection(QVariantAnimation.Backward)
        self.zoom.start()
        super().leaveEvent(event)

    def paintEvent(self, event):
        p = QPainter(self)
        p.setRenderHints(QPainter.Antialiasing | QPainter.SmoothPixmapTransform)
        clip = QPainterPath()
        clip.addRoundedRect(self.rect().toRectF(), 12, 12)
        p.setClipPath(clip)
        p.fillRect(self.rect(), QColor(COLORS["control"]))
        if self.pic.isNull():
            p.setPen(QColor(COLORS["faint"]))
            p.drawText(self.rect(), Qt.AlignCenter, self.msg)
        else:
            size = self.size() * float(self.zoom.currentValue() or 1)
            fit = self.pic.size().scaled(size, Qt.KeepAspectRatioByExpanding)
            p.drawPixmap((self.width()-fit.width())//2, (self.height()-fit.height())//2,
                         fit.width(), fit.height(), self.pic)
        p.end()


class ProductName(QLabel):
    """Wrap CJK titles to exactly two lines, keeping the complete title in the tooltip."""

    def __init__(self, title):
        super().__init__()
        self.title = " ".join(title.split())
        self.setTextFormat(Qt.PlainText)
        self.setAlignment(Qt.AlignLeft | Qt.AlignVCenter)
        self.setAccessibleName(self.title)

    def resizeEvent(self, event):
        super().resizeEvent(event)
        fm = self.fontMetrics()
        width = self.contentsRect().width()
        first = fm.elidedText(self.title, Qt.ElideRight, width)
        if first == self.title:
            self.setText(first)
        else:
            # Measure the actual prefix to avoid splitting Unicode surrogate pairs.
            end = 0
            while end < len(self.title) and fm.horizontalAdvance(self.title[:end+1]) <= width:
                end += 1
            if end and self.title[end:end+1] in ("】", "）", "」", "、", "。", ")", "]"):
                end -= 1
            self.setText(self.title[:end] + "\n" + fm.elidedText(self.title[end:].lstrip(), Qt.ElideRight, width))


class DailyView(QWidget):
    def __init__(self, state, parent=None):
        super().__init__(parent)
        self.state = state
        self.report = {}
        self.photos = OrderedDict()
        self.buttons = {}
        self.page = self.generation = self.request = 0
        self.current = "free"
        self.loaded = False
        outer = QVBoxLayout(self)
        outer.setContentsMargins(0, 0, 0, 0)
        outer.setSpacing(12)
        head = QHBoxLayout()
        self.status = QLabel()
        self.status.setProperty("role", "heading")
        self.status.setTextFormat(Qt.PlainText)
        head.addWidget(self.status, 1)
        self.dates = QComboBox()
        self.dates.addItem("最新一期", "")
        self.dates.activated.connect(lambda _: self.reload())
        self.refresh = QPushButton("刷新")
        self.refresh.clicked.connect(lambda: self.reload(True))
        head.addWidget(self.dates)
        head.addWidget(self.refresh)
        outer.addLayout(head)
        bar = QHBoxLayout()
        self.tabs = {}
        for key, caption in daily.GROUPS.items():
            btn = QPushButton(caption)
            btn.setCheckable(True)
            btn.setProperty("chip","true")
            btn.clicked.connect(lambda _=False, k=key: self.select(k))
            bar.addWidget(btn)
            self.tabs[key] = btn
        self.translate = QCheckBox("中文标题")
        self.translate.setChecked(True)
        self.translate.toggled.connect(lambda: self.render())
        bar.addStretch()
        bar.addWidget(self.translate)
        self.search = QLineEdit()
        self.search.setClearButtonEnabled(True)
        self.search.setPlaceholderText("搜商品、店铺或分类")
        self.search.setMinimumWidth(220)
        self.search.setMaximumWidth(350)
        self.search.textChanged.connect(lambda: self.select(self.current))
        bar.addWidget(self.search)
        outer.addLayout(bar)
        self.area = QScrollArea()
        self.area.setFrameShape(QFrame.NoFrame)
        self.area.setWidgetResizable(True)
        self.area.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        outer.addWidget(self.area, 1)
        bottom = QHBoxLayout()
        credit = QPushButton("开源项目致谢  ·  Loliice / booth-daily  ↗")
        credit.setProperty("variant", "ghost")
        credit.setToolTip("公开日报来自 Loliice/booth-daily，仓库未注明许可证。商品与图片归原作者。")
        credit.clicked.connect(lambda: state.open_external_url(daily.SOURCE))
        bottom.addWidget(credit)
        bottom.addStretch()
        self.prev = QPushButton("上一页")
        self.next = QPushButton("下一页")
        self.number = QLabel()
        self.prev.clicked.connect(lambda: self.move_page(-1))
        self.next.clicked.connect(lambda: self.move_page(1))
        for widget in (self.prev, self.number, self.next):
            bottom.addWidget(widget)
        outer.addLayout(bottom)
        state.staging_changed.connect(self.sync_buttons)
        self.select("free")

    def on_activated(self):
        if not self.loaded:
            self.loaded = True
            self.reload()
            run_async(daily.load_archive, on_success=self.archive, owner=self)

    def archive(self, dates):
        for day in dates:
            self.dates.addItem(day, day)

    def reload(self, refresh=False):
        self.request += 1
        req = self.request
        self.status.setText("正在读取日报…")
        self.refresh.setEnabled(False)
        self.report = {}
        self.render()

        def ok(report):
            if req != self.request:
                return
            self.report = report
            tip = "离线缓存" if report.get("offline") else "缓存" if report.get("cached") else "刚刚更新"
            self.status.setText(f'{report["day"]}    ·    {tip}')
            self.status.setToolTip(report.get("offline", ""))
            self.select(self.current)

        def fail(err):
            if req == self.request:
                self.status.setText("加载失败，请检查网络后刷新")
                self.status.setToolTip(str(err))
                self.loaded = False

        run_async(daily.load_daily, self.dates.currentData(), refresh, on_success=ok, on_error=fail,
                  on_finally=lambda: self.refresh.setEnabled(True) if req == self.request else None, owner=self)

    def select(self, key):
        self.current, self.page = key, 0
        self.render()

    def move_page(self, delta):
        self.page += delta
        self.render()

    def sync_buttons(self, *_):
        for key, btn in self.buttons.items():
            chosen = self.state.is_booth_ref_staged(key)
            btn.setText("已选" if chosen else "选用")
            btn.setChecked(chosen)

    def render(self):
        self.generation += 1
        self.buttons.clear()
        query = self.search.text().strip().casefold()
        rows = [i for i in self.report.get("items", []) if not query or
                query in " ".join(i[k] for k in ("name", "zh", "id", "category", "shop")).casefold()]
        for key, btn in self.tabs.items():
            btn.setChecked(self.current == key)
            btn.setText(f"{daily.GROUPS[key]}  {sum(i['group'] == key for i in rows)}")
        rows = [i for i in rows if i["group"] == self.current]
        pages = max(1, (len(rows)+7)//8)
        self.page = max(0, min(self.page, pages-1))
        self.number.setText(f"  {self.page+1} / {pages}  ")
        self.prev.setEnabled(self.page > 0)
        self.next.setEnabled(self.page+1 < pages)
        content = QWidget()
        grid = QGridLayout(content)
        grid.setContentsMargins(0, 0, 4, 0)
        grid.setSpacing(16)
        for col in range(4):
            grid.setColumnStretch(col, 1)
        if not rows:
            note = QLabel("没有匹配的商品" if self.report else "免费、热门与部分免费商品将在这里显示")
            note.setAlignment(Qt.AlignCenter)
            grid.addWidget(note, 0, 0, 1, 4)
        for j, item in enumerate(rows[8*self.page:8*self.page+8]):
            card = QFrame()
            card.setProperty("panel", "true")
            card.setSizePolicy(QSizePolicy.Ignored, QSizePolicy.Preferred)
            lay = QVBoxLayout(card)
            lay.setContentsMargins(10, 10, 10, 10)
            lay.setSpacing(6)
            title = item["zh"] if self.translate.isChecked() and item["zh"] else item["name"]
            photo = Photo(title)
            photo.setFixedHeight(max(145, min(248, (self.area.height()-224)//2)))
            photo.setToolTip(item["name"])
            photo.clicked.connect(lambda _=False, url=item["url"]: self.state.open_external_url(url))
            lay.addWidget(photo)
            label = ProductName(title)
            label.setFixedHeight(42)
            label.setSizePolicy(QSizePolicy.Ignored, QSizePolicy.Fixed)
            label.setToolTip(title + "\n" + item["name"])
            lay.addWidget(label)
            line = QHBoxLayout()
            info = QLabel()
            info.setTextFormat(Qt.PlainText)
            info.setSizePolicy(QSizePolicy.Ignored, QSizePolicy.Preferred)
            price = "免费" if item["group"] == "free" else item["price"] or "查看价格"
            info.setText(info.fontMetrics().elidedText(price + "  ·  " + item["shop"], Qt.ElideRight, 128))
            info.setProperty("role", "muted")
            info.setToolTip(item["shop"] + "  " + item["category"])
            line.addWidget(info, 1)
            btn = QPushButton()
            btn.setCheckable(True)
            btn.setProperty("chip","true")
            btn.setToolTip("作为商品参考加入改模需求")
            btn.clicked.connect(lambda _=False, row=item: self.state.toggle_staged_booth_ref(row))
            line.addWidget(btn)
            lay.addLayout(line)
            self.buttons[item["id"]] = btn
            grid.addWidget(card, j//4, j%4)
            self.fill(photo, item["image"])
        if rows:
            grid.setRowStretch(2, 1)
        self.area.setWidget(content)
        self.area.verticalScrollBar().setValue(0)
        self.sync_buttons()

    def resizeEvent(self, event):
        super().resizeEvent(event)
        for photo in self.area.findChildren(Photo):
            photo.setFixedHeight(max(145, min(248, (self.area.height()-224)//2)))

    def fill(self, photo, url):
        version = self.generation

        def show(pic):
            if version == self.generation:
                photo.pic = pic
                photo.msg = "点击查看商品"
                photo.update()

        def loaded(data):
            pic = QPixmap()
            if pic.loadFromData(data):
                self.photos[url] = pic.scaled(QSize(600,600), Qt.KeepAspectRatio, Qt.SmoothTransformation)
                if len(self.photos) > 48:
                    self.photos.popitem(last=False)
                show(self.photos[url])
            else:
                show(pic)

        if url in self.photos:
            show(self.photos[url])
        else:
            QTimer.singleShot(130, lambda: run_async(daily.thumbnail, url, on_success=loaded,
                              on_error=lambda _: show(QPixmap()), owner=photo) if version == self.generation else None)
