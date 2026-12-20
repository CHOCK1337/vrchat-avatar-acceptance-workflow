"""Small native motion layer. No embedded browser or external art files."""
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


class Pattern(QWidget):
    """Jacket pattern and a moving cutting guide in local design coordinates."""
    def __init__(self):
        super().__init__()
        self.setSizePolicy(QSizePolicy.Expanding, QSizePolicy.Expanding)
        self.setMinimumSize(282, 264)
        self.phase = .38
        self.anim = QVariantAnimation(self)
        self.anim.setStartValue(0.)
        self.anim.setEndValue(1.)
        self.anim.setDuration(5100)
        self.anim.setLoopCount(-1)
        self.anim.valueChanged.connect(self.advance)

    def showEvent(self, event):
        if motion():
            self.anim.start()

    def hideEvent(self, event):
        self.anim.stop()

    def advance(self, t):
        self.phase = t
        self.update()

    def paintEvent(self, event):
        p = QPainter(self)
        p.setRenderHint(QPainter.Antialiasing)
        p.translate(self.width()/2, self.height()/2)
        k = min(self.width()/365, self.height()/320, 1.65)
        p.scale(k, k)
        accent = COLORS["accent"]

        def line(x, y, u, v, color="#696969", thick=.9, dash=False):
            pen = QPen(QColor(color), thick)
            if dash:
                pen.setDashPattern([3., 4.])
            p.setPen(pen)
            p.drawLine(QPointF(x,y), QPointF(u,v))

        def piece(points, fill, edge="#b8b8b8", weight=1.05):
            p.setPen(QPen(QColor(edge), weight))
            p.setBrush(QColor(fill))
            p.drawPolygon(QPolygonF([QPointF(*v) for v in points]))

        for x in range(-160,161,16):
            for y in range(-144,145,16):
                p.fillRect(QRectF(x,y,1.4,1.4), QColor("#414141"))
        for sign in [-1,1]:
            line(-161,sign*117,161,sign*117,"#535353",.8,True)
            line(sign*144,-134,sign*144,135,"#535353",.8,True)
            for dy in [-117,117]:
                line(sign*144-4,dy,sign*144+4,dy,"#aaaaaa")
                line(sign*144,dy-4,sign*144,dy+4,"#aaaaaa")
        p.save()
        p.translate(0, 3.5*math.sin(self.phase*math.tau))
        piece([(-32,-99),(0,-113),(32,-99),(29,-64),(0,-55),(-29,-64)], "#292929")
        for side in [-1, 1]:
            p.save()
            p.scale(side, 1)
            piece([(54,-72),(87,-61),(99,-35),(112,7),(133,64),(128,82),(96,94),(79,59),(57,10)],"#383838")
            piece([(95,91),(128,79),(131,94),(99,107)],"#252525")
            piece([(0,-72),(32,-91),(76,-66),(68,-20),(72,22),(68,86),(57,95),(0,95)],"#474747")
            piece([(0,91),(66,87),(65,103),(0,107)],"#303030")
            piece([(0,-73),(29,-105),(44,-86),(24,-47)],"#5c5c5c", "#d0d0d0")
            piece([(0,-73),(23,-47),(12,-26),(0,-40)],"#303030")
            line(75,-66,60,-24, "#999999")
            line(60,-24,65,76,"#888888",.95,True)
            line(0,-22,61,-31,"#bebebe")
            line(6,-17,57,-25,"#999999",.8,True)
            line(31,-44,43,-68,"#9c9c9c",.7,True)
            line(88,-30,121,73, "#adadad",.9,True)
            piece([(17,50),(50,24),(55,34),(22,59)],"#383838")
            line(23,53,51,31,accent,1.2)
            line(20,-65,20,-8,accent,1.15)
            line(20,-8,20,-2,accent,2.6)
            for n in range(6,64,4):
                line(n,94-n*.046,n,105-n*.046,"#656565",.7)
            for n in range(102,129,4):
                line(n,91-(n-99)*.37,n+3,104-(n-99)*.37,"#656565",.7)
            line(2,-67,2,105,"#dedede",1,True)
            p.restore()
        line(0,-70,0,106,accent,1.5)
        piece([(-3,-54),(3,-54),(2,-40),(-2,-40)], "#333333",accent)
        p.restore()
        t = (1-math.cos(self.phase*math.tau))*.5
        y = t*224-112
        line(-145,y,145,y,"#99efad8d",1)
        for x in [-144,144]:
            p.setPen(QPen(QColor(accent),1))
            p.setBrush(QColor("#39302b"))
            p.drawEllipse(QPointF(x,y),3.5,3.5)
        p.setFont(QFont("Consolas", 9))
        p.setPen(QColor("#ababab"))
        p.drawText(QPointF(-134,138),"01   /   FRONT")
        p.drawText(QPointF(92,138),"1 : 1")
        p.end()


def welcome(state, choose):
    page = QWidget()
    outer = QVBoxLayout(page)
    outer.setContentsMargins(32, 24, 32, 24)
    outer.setSpacing(24)
    hero = QFrame()
    hero.setStyleSheet("QFrame#Hero {background:#191919; border:1px solid #303030;border-radius:20px;}")
    hero.setObjectName("Hero")
    row = QHBoxLayout(hero)
    row.setContentsMargins(40, 16, 24, 16)
    left = QVBoxLayout()
    left.setSpacing(12)
    left.addStretch()

    def text(s, size, key, weight=400):
        label = QLabel(s)
        label.setStyleSheet(f"color:{COLORS[key]};font-size:{size}px;font-weight:{weight};background:transparent;")
        left.addWidget(label)
        return label

    text("VRCHAT    /    AVATAR WORKBENCH", 12, "accent", 600)
    text("从一个工程开始", 34, "text", 600)
    text("选择 Unity 工程，接入你常用的客户端。\n再挑选衣装、标出需要调整的部位。", 15, "muted")
    left.addSpacing(12)
    enter = QPushButton(" 选择 Unity 工程")
    enter.setIcon(get_icon("folder", COLORS["on_fill"], 16))
    enter.setMinimumHeight(40)
    enter.setMinimumWidth(168)
    enter.setProperty("variant", "primary")
    enter.clicked.connect(choose)
    left.addWidget(enter, 0, Qt.AlignLeft)
    left.addStretch()
    row.addLayout(left, 4)
    row.addWidget(Pattern(), 5)
    outer.addWidget(hero, 5)
    items = QHBoxLayout()
    items.setSpacing(16)
    for tab, icon, name, hint in [
            ("library", "library", "本地素材库", "查看衣装和 3D 网格"),
            ("daily", "booth", "BOOTH 日报", "发现免费和热门新品"),
            ("projects", "projects", "工程与诊断", "接入客户端或修复连接")]:
        btn = QPushButton()
        btn.setAccessibleName(name)
        btn.setMinimumHeight(112)
        btn.setCursor(Qt.PointingHandCursor)
        btn.setStyleSheet("""QPushButton {background:#1c1c1c;border:1px solid #303030;border-radius:16px;}
            QPushButton:hover {background:#242424;border-color:#84614f;}
            QPushButton:pressed {background:#303030;} QLabel {background:transparent;}""")
        col = QVBoxLayout(btn)
        col.setContentsMargins(20, 16, 20, 16)
        col.setSpacing(4)
        symbol = QLabel()
        symbol.setPixmap(get_icon(icon, COLORS["accent"], 19).pixmap(19,19))
        cap = QLabel(name)
        cap.setStyleSheet("font-size:16px;font-weight:600;")
        desc = QLabel(hint)
        desc.setProperty("role", "muted")
        for label in (symbol, cap, desc):
            label.setAttribute(Qt.WA_TransparentForMouseEvents)
            col.addWidget(label)
        btn.clicked.connect(lambda _=False, k=tab: state.navigate_requested.emit(k))
        items.addWidget(btn, 1)
    outer.addLayout(items)
    return page
