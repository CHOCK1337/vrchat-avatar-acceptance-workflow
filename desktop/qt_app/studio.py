"""Studio landing page and native Qt transitions."""
import math
from PySide6.QtCore import (QPointF, QRectF, Qt, QEasingCurve, QVariantAnimation, QSettings)
from PySide6.QtGui import QColor, QPainter, QPen, QPainterPath, QFont, QPolygonF
from PySide6.QtWidgets import (QWidget, QFrame, QVBoxLayout, QHBoxLayout, QLabel,
    QPushButton, QGraphicsOpacityEffect, QSizePolicy)
from qt_app.theme import COLORS
from qt_app.icons import get_icon


def motion():
    return QSettings("AvatarWorkbench", "Studio").value("motion", True, type=bool)


def transition(stack, page):
    previous = getattr(stack, "_overlay", None)
    if previous is not None:
        previous.hide()
        previous.deleteLater()
        stack._overlay = None
    if stack.currentWidget() == page or not stack.isVisible() or not motion():
        stack.setCurrentWidget(page)
        return
    image = stack.currentWidget().grab()
    stack.setCurrentWidget(page)
    veil = QLabel(stack)
    stack._overlay = veil
    veil.setPixmap(image)
    veil.setGeometry(stack.rect())
    veil.setAttribute(Qt.WA_TransparentForMouseEvents)
    opacity = QGraphicsOpacityEffect(veil)
    veil.setGraphicsEffect(opacity)
    anim = QVariantAnimation(veil)
    anim.setDuration(205)
    anim.setEasingCurve(QEasingCurve.OutCubic)
    anim.setStartValue(1.)
    anim.setEndValue(0.)

    def draw(t):
        opacity.setOpacity(t)
        veil.move(int((t-1)*16), 0)

    def release():
        if stack._overlay == veil:
            stack._overlay = None
        veil.deleteLater()

    anim.valueChanged.connect(draw)
    anim.finished.connect(release)
    draw(1.)
    veil.show()
    anim.start()


class Pattern(QFrame):
    """A framed editorial portrait with a slowly drawn orbital stitch."""
    def __init__(self, state, choose):
        super().__init__()
        from pathlib import Path
        import sys
        from PySide6.QtGui import QPixmap
        self.setMinimumHeight(244)
        self.setSizePolicy(QSizePolicy.Expanding, QSizePolicy.Expanding)
        source = Path(getattr(sys, "_MEIPASS", Path(__file__).resolve().parents[1]))
        self.photo = QPixmap(str(source / "assets/studio-avatar.png"))
        self.scaled = QPixmap()
        self.phase = .28
        self.anim = QVariantAnimation(self)
        self.anim.setStartValue(0.)
        self.anim.setEndValue(1.)
        self.anim.setDuration(12500)
        self.anim.setLoopCount(-1)
        self.anim.valueChanged.connect(self.advance)
        self.state = state
        self.choose = choose
        self.box = QVBoxLayout(self)
        self.box.setSpacing(12)
        self.box.addStretch()
        self.head = QLabel("选择 Unity 工程")
        self.head.setStyleSheet("color:#232038;font-size:36px;font-weight:700;")
        self.box.addWidget(self.head)
        self.detail = QLabel()
        self.detail.setStyleSheet("font-size:15px;color:#5c5971;")
        self.box.addWidget(self.detail)
        self.box.addSpacing(12)
        row = QHBoxLayout()
        row.setSpacing(12)
        self.launch = QPushButton()
        self.launch.setProperty("variant", "primary")
        self.launch.setFixedHeight(44)
        self.launch.setMinimumWidth(150)
        self.launch.setStyleSheet("font-size:15px;padding:0 20px;font-weight:600;")
        self.launch.setCursor(Qt.PointingHandCursor)
        self.launch.clicked.connect(self.start)
        row.addWidget(self.launch)
        second = QPushButton("工程管理")
        second.setFixedHeight(44)
        second.setStyleSheet("""QPushButton{font-size:14px;background:#ffffff;color:#383548;padding:0 20px;}
            QPushButton:hover{background:#f9f8ff;color:#5543be;}""")
        second.clicked.connect(lambda:state.navigate_requested.emit("projects"))
        second.setCursor(Qt.PointingHandCursor)
        row.addWidget(second)
        row.addStretch()
        self.box.addLayout(row)
        self.box.addStretch()
        self.sync()
        state.projects_changed.connect(self.sync)

    def sync(self, *_):
        proj = self.state.active_project_dict()
        if proj:
            name = proj["name"]
            self.head.setTextFormat(Qt.PlainText)
            self.head.setText(self.head.fontMetrics().elidedText(name,Qt.ElideMiddle, max(320,int(self.width()*.4))))
            self.head.setToolTip(proj["project_path"])
            self.detail.setText("继续上次的工程，查看截图和改模反馈。")
            self.launch.setText("  继续改模")
            self.launch.setIcon(get_icon("workbench", "#ffffff", 18))
        else:
            self.head.setText("开始改模")
            self.detail.setText("选择本地工程，给角色换装、调整细节。")
            self.launch.setText("  选择 Unity 工程")
            self.launch.setIcon(get_icon("folder", "#ffffff", 18))

    def start(self):
        if self.state.active_project:
            self.state.navigate_requested.emit("workbench")
        else:
            self.choose()

    def resizeEvent(self, event):
        self.box.setContentsMargins(48 if self.width()>930 else 32, 16, 16, 16)
        self.sync()
        super().resizeEvent(event)

    def showEvent(self, event):
        if motion():
            self.anim.start()

    def hideEvent(self, event):
        self.anim.stop()

    def advance(self, t):
        self.phase = t
        if self.isVisible():
            self.update()

    def paintEvent(self, event):
        p = QPainter(self)
        p.setRenderHints(QPainter.Antialiasing | QPainter.SmoothPixmapTransform)
        w,h = self.width(),self.height()
        frame=QPainterPath()
        frame.addRoundedRect(QRectF(0,0,w,h),20,20)
        p.setClipPath(frame)
        p.fillPath(frame,QColor("#eeecf8"))
        t=self.phase*math.tau
        x=.746*w
        y=.48*h
        radius=min(.212*w,.64*h)
        p.setPen(Qt.NoPen)
        p.setBrush(QColor("#e4e0f4"))
        p.drawEllipse(QPointF(x,y),radius,radius)
        p.setBrush(QColor("#dcd6ef"))
        p.drawEllipse(QPointF(x,y),radius*.84,radius*.84)
        p.save()
        p.translate(x,y)
        p.rotate(-22+3*math.sin(t))
        p.setBrush(Qt.NoBrush)
        for j in range(2):
            p.setPen(QPen(QColor("#ffffff" if not j else "#b7aedf"),1.2 if not j else .8))
            p.drawEllipse(QPointF(0,0),radius*(1.64+j*.04),radius*(.59+j*.09))
        p.restore()
        for a,b,size,n in [(x-radius*1.07,y-radius*.28,11,0),(x+radius*.97,y-radius*.45,14,1),
                           (x-radius*1.28,y+radius*.13,5,2),(x+radius*.85,y-radius*.64,4,3)]:
            p.save()
            p.translate(a,b+math.sin(t+n*.8)*5.)
            p.rotate(math.sin(t+n)*12)
            p.scale(size, size)
            star=QPainterPath(QPointF(-1,0))
            star.quadTo(-.12,-.12,0,-1)
            star.quadTo(.12,-.12,1,0)
            star.quadTo(.12,.12,0,1)
            star.quadTo(-.12,.12,-1,0)
            p.fillPath(star,QColor("#a397dc" if n in (0,3) else "#ffffff"))
            p.restore()
        if not self.photo.isNull():
            width = int(min(w*.60, h*1.59))
            dpr = self.devicePixelRatioF()
            if self.scaled.width()!=int(width*dpr):
                self.scaled=self.photo.scaledToWidth(int(width*dpr), Qt.SmoothTransformation)
                self.scaled.setDevicePixelRatio(dpr)
            p.drawPixmap(QPointF(x-width*.45,max(8.,h-self.scaled.height()/dpr)),self.scaled)
        p.end()


class Shortcut(QPushButton):
    """Entire tile is one keyboard-accessible action."""
    def __init__(self,state,tab,icon,title,desc):
        super().__init__()
        self.setCursor(Qt.PointingHandCursor)
        self.setAccessibleName(title)
        self.setSizePolicy(QSizePolicy.Expanding, QSizePolicy.Expanding)
        self.setMinimumHeight(122)
        self.setMaximumHeight(172)
        self.setStyleSheet("""QPushButton {background:white;border:0;border-radius:16px;}
            QPushButton:hover{background:#f0eefa;} QPushButton:pressed{background:#e8e5f6;}""")
        box=QVBoxLayout(self)
        box.setContentsMargins(20,16,20,16)
        box.setSpacing(5)
        top=QHBoxLayout()
        glyph=QLabel()
        glyph.setPixmap(get_icon(icon,COLORS["accent"],22).pixmap(22,22))
        glyph.setAlignment(Qt.AlignCenter)
        glyph.setFixedSize(40,40)
        glyph.setStyleSheet("background:#f1eefc;border-radius:12px;")
        arrow=QLabel()
        arrow.setPixmap(get_icon('arrow',COLORS['faint'],18).pixmap(18,18))
        top.addWidget(glyph)
        top.addStretch()
        top.addWidget(arrow)
        box.addLayout(top)
        box.addStretch()
        cap=QLabel(title)
        cap.setStyleSheet("font-size:17px;font-weight:600;")
        label=QLabel(desc)
        label.setProperty("role","muted")
        box.addWidget(cap)
        box.addWidget(label)
        for child in self.findChildren(QLabel):
            child.setAttribute(Qt.WA_TransparentForMouseEvents)
        self.clicked.connect(lambda:state.navigate_requested.emit(tab))


def welcome(state, choose):
    page = QWidget()
    outer = QVBoxLayout(page)
    outer.setContentsMargins(0,0,0,0)
    outer.setSpacing(0)
    outer.addWidget(Pattern(state,choose), 7)
    outer.addSpacing(24)
    head=QLabel("常用工具")
    head.setStyleSheet("font-size:19px;font-weight:600;")
    outer.addWidget(head)
    outer.addSpacing(16)
    grid=QHBoxLayout()
    grid.setSpacing(16)
    for tab,icon,title,desc in [
            ("library","cube","素材库","浏览本地衣装与 3D 网格"),
            ("daily","daily","BOOTH 日报","查看免费和热门新品"),
            ("authoring","sliders","作者复核","对照适配结果，检查穿模")]:
        grid.addWidget(Shortcut(state,tab,icon,title,desc),1)
    outer.addLayout(grid,3)
    outer.addSpacing(16)
    adapters=QFrame()
    adapters.setStyleSheet("QFrame#Adapters {background:#ffffff; border-radius:14px;}")
    adapters.setObjectName('Adapters')
    row=QHBoxLayout(adapters)
    row.setContentsMargins(20,12,16,12)
    row.setSpacing(14)
    tag=QLabel("已安装")
    tag.setProperty('role','muted')
    row.addWidget(tag)
    for name in ('codex','antigravity','dsh'):
        info=state.editions.get(name)
        if not info:
            continue
        glyph=QLabel()
        glyph.setPixmap(get_icon(name,"#514f62",18).pixmap(18,18))
        row.addSpacing(6)
        row.addWidget(glyph)
        detail=QLabel(info["label"])
        detail.setStyleSheet("font-size:14px;font-weight:600;")
        row.addWidget(detail)
        version=QLabel(info["version"])
        version.setProperty('role','faint')
        row.addWidget(version)
    row.addStretch()
    manage=QPushButton("连接诊断")
    manage.setCursor(Qt.PointingHandCursor)
    manage.setProperty("variant","ghost")
    manage.setStyleSheet("color:#5947bb;")
    manage.clicked.connect(lambda:state.navigate_requested.emit("projects"))
    row.addWidget(manage)
    outer.addWidget(adapters)
    return page
