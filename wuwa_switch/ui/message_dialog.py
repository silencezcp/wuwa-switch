"""统一风格的消息、确认与文本输入弹窗：替代系统 QMessageBox / QInputDialog。"""

from __future__ import annotations

import html

from PySide6.QtCore import QRectF, Qt
from PySide6.QtGui import QColor, QFontMetricsF, QLinearGradient, QPainter, QRadialGradient, QTextDocument
from PySide6.QtWidgets import QDialog, QLineEdit, QPushButton, QWidget

from .painter import (
    AMBER,
    DANGER,
    GL_A,
    GL_B,
    _font,
    _glow,
    _grad,
    _mix,
    _rect,
    _round_path,
    _spaced,
    _stroke_round,
    _text_center,
)
from .windowing import align_to_parent

WIDTH = 660.0
PAD_X = 32.0
PAD_TOP = 26.0
PAD_BOTTOM = 26.0
BADGE = 56.0
GAP = 18.0
TEXT_X = PAD_X + BADGE + GAP
TEXT_W = WIDTH - TEXT_X - PAD_X
BTN_H = 40.0

F_KIND = _font(11, True)
F_TITLE = _font(18, True)
F_BODY = _font(13)
F_GLYPH = _font(26, True)
F_BTN = _font(13.5, True)
F_INPUT = _font(13)

_KINDS = {
    "question": {"glyph": "?", "accent": GL_A, "label": "请确认"},
    "warning": {"glyph": "!", "accent": AMBER, "label": "注意"},
    "error": {"glyph": "!", "accent": DANGER, "label": "错误"},
    "info": {"glyph": "i", "accent": GL_B, "label": "提示"},
}

_OK_COLOR = "#f4f9ff"
_BODY_COLOR = "#bccadf"


def _doc(text: str, font, color: str, line_height: int) -> QTextDocument:
    doc = QTextDocument()
    doc.setDocumentMargin(0)
    doc.setDefaultFont(font)
    safe = html.escape(text).replace("\n", "<br>")
    doc.setHtml('<div style="color:%s; line-height:%d%%;">%s</div>' % (color, line_height, safe))
    doc.setTextWidth(TEXT_W)
    return doc


def _button_width(text: str) -> float:
    fm = QFontMetricsF(F_BTN)
    return max(104.0, fm.horizontalAdvance(text) + 52.0)


class MessageDialog(QDialog):
    """应用统一风格的消息 / 确认 / 输入弹窗（无边框深色面板）。"""

    def __init__(
        self,
        parent: QWidget | None = None,
        *,
        kind: str = "question",
        title: str = "",
        body: str = "",
        ok_text: str = "确定",
        cancel_text: str | None = None,
        danger: bool = False,
        default_ok: bool = False,
        input_default: str | None = None,
        input_placeholder: str = "",
    ) -> None:
        super().__init__(parent)
        cfg = _KINDS.get(kind, _KINDS["info"])
        self._accent = DANGER if danger else cfg["accent"]
        self._glyph = "!" if danger else cfg["glyph"]
        self._label = "危险操作" if danger else cfg["label"]
        self.confirmed = False

        self.setWindowTitle(title)
        self.setWindowFlags(Qt.WindowType.Dialog | Qt.WindowType.FramelessWindowHint)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setModal(True)

        self._title_doc = _doc(title, F_TITLE, _OK_COLOR, 132) if title else None
        self._body_doc = _doc(body, F_BODY, _BODY_COLOR, 162) if body else None

        self._badge_top = PAD_TOP - 4.0
        content_top = PAD_TOP + 11.0 + 7.0
        y = content_top
        self._title_top = y
        if self._title_doc is not None:
            y += self._title_doc.size().height() + (12.0 if self._body_doc is not None else 0.0)
        else:
            y += (7.0 if self._body_doc is not None else 0.0)
        self._body_top = y
        if self._body_doc is not None:
            y += self._body_doc.size().height()
        content_bottom = max(y, self._badge_top + BADGE)

        self._edit: QLineEdit | None = None
        if input_default is not None:
            content_bottom += 18.0
            self._edit = QLineEdit(self)
            self._edit.setGeometry(int(TEXT_X), int(content_bottom), int(TEXT_W), 42)
            self._edit.setFont(F_INPUT)
            self._edit.setPlaceholderText(input_placeholder)
            self._edit.setText(input_default)
            self._edit.setClearButtonEnabled(False)
            self._edit.selectAll()
            content_bottom += 42.0

        row_top = content_bottom + 26.0
        height = row_top + BTN_H + PAD_BOTTOM
        self.setFixedSize(int(WIDTH), int(round(height)))

        self._ok = QPushButton(ok_text, self)
        self._ok.setObjectName("dialogPrimary")
        if danger:
            self._ok.setProperty("kind", "danger")
        self._ok.setFont(F_BTN)
        self._ok.setFixedHeight(int(BTN_H))
        self._ok.setCursor(Qt.CursorShape.PointingHandCursor)
        self._ok.clicked.connect(self._on_ok)

        self._cancel: QPushButton | None = None
        right = WIDTH - PAD_X
        ok_w = _button_width(ok_text)
        self._ok.setGeometry(int(right - ok_w), int(row_top), int(ok_w), int(BTN_H))
        right -= ok_w
        if cancel_text is not None:
            self._cancel = QPushButton(cancel_text, self)
            self._cancel.setObjectName("dialogButton")
            self._cancel.setFont(F_BTN)
            self._cancel.setFixedHeight(int(BTN_H))
            self._cancel.setCursor(Qt.CursorShape.PointingHandCursor)
            self._cancel.clicked.connect(self._on_cancel)
            cancel_w = _button_width(cancel_text)
            right -= 10.0 + cancel_w
            self._cancel.setGeometry(int(right), int(row_top), int(cancel_w), int(BTN_H))

        if self._cancel is not None and (self._edit is not None or not default_ok):
            self._cancel.setDefault(True)
            self._ok.setAutoDefault(True)
            if not self._edit:
                self._cancel.setFocus()
        else:
            self._ok.setDefault(True)
            if self._edit is not None:
                self._edit.setFocus()

        if parent is not None:
            align_to_parent(self)

    # ------------------------------------------------------------------ 交互
    def _on_ok(self) -> None:
        self.confirmed = True
        self.accept()

    def _on_cancel(self) -> None:
        self.confirmed = False
        self.reject()

    @property
    def text_value(self) -> str:
        return self._edit.text() if self._edit is not None else ""

    def paintEvent(self, event):  # noqa: N802
        w, h = float(self.width()), float(self.height())
        p = QPainter(self)
        p.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        p.setRenderHint(QPainter.RenderHint.TextAntialiasing, True)
        p.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform, True)
        p.setClipPath(_round_path(_rect(0.8, 0.8, w - 1.6, h - 1.6), 21.5))

        full = _rect(0, 0, w, h)
        p.fillRect(full, _grad(full, (12, 20, 36), (6, 10, 20), 112))
        _glow(p, TEXT_X - 8, PAD_TOP + 24, 190, self._accent, 36)
        _glow(p, w - 36, h - 16, 200, GL_B, 16)
        p.setClipping(False)
        ar, ag, ab = self._accent
        _stroke_round(p, _rect(0.8, 0.8, w - 1.6, h - 1.6), 21.5, QColor(ar, ag, ab, 96), 1.2)

        # 图标徽标
        cx = PAD_X + BADGE / 2.0
        cy = self._badge_top + BADGE / 2.0
        _glow(p, cx, cy, 40.0, self._accent, 62)
        ring = _rect(cx - 24.0, cy - 24.0, 48.0, 48.0)
        radial = QRadialGradient(cx - 8.0, cy - 10.0, 44.0)
        radial.setColorAt(0.0, QColor(ar, ag, ab, 70))
        radial.setColorAt(0.6, QColor(ar, ag, ab, 24))
        radial.setColorAt(1.0, QColor(10, 20, 34, 236))
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(radial)
        p.drawEllipse(ring)
        _stroke_round(p, ring, 24.0, QColor(ar, ag, ab, 190), 1.6)
        glyph_color = _mix(self._accent, (255, 255, 255), 0.42)
        _text_center(p, _rect(cx - 24.0, cy - 25.0, 48.0, 48.0), self._glyph, F_GLYPH, glyph_color)

        kind_color = _mix(self._accent, (255, 255, 255), 0.18)
        _spaced(p, TEXT_X, PAD_TOP, self._label, F_KIND, kind_color, 1.4)

        if self._title_doc is not None:
            p.save()
            p.translate(TEXT_X, self._title_top)
            self._title_doc.drawContents(p)
            p.restore()
        if self._body_doc is not None:
            p.save()
            p.translate(TEXT_X, self._body_top)
            self._body_doc.drawContents(p)
            p.restore()
        p.end()

    # ------------------------------------------------------------------ 拖动窗口
    def mousePressEvent(self, event) -> None:  # noqa: N802
        if event.button() == Qt.MouseButton.LeftButton:
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()
        super().mousePressEvent(event)

    def mouseMoveEvent(self, event) -> None:  # noqa: N802
        offset = getattr(self, "_drag_offset", None)
        if offset is not None and event.buttons() & Qt.MouseButton.LeftButton:
            self.move(event.globalPosition().toPoint() - offset)
        super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event) -> None:  # noqa: N802
        self._drag_offset = None
        super().mouseReleaseEvent(event)


def confirm(
    parent: QWidget | None,
    title: str,
    detail: str = "",
    *,
    ok_text: str = "确定",
    cancel_text: str = "取消",
    danger: bool = False,
    default_ok: bool = False,
) -> bool:
    dialog = MessageDialog(
        parent, kind="question", title=title, body=detail, ok_text=ok_text,
        cancel_text=cancel_text, danger=danger, default_ok=default_ok,
    )
    return dialog.exec() == QDialog.DialogCode.Accepted


def warning(parent: QWidget | None, title: str, detail: str = "") -> None:
    MessageDialog(parent, kind="warning", title=title, body=detail, ok_text="确定").exec()


def error(parent: QWidget | None, title: str, detail: str = "") -> None:
    MessageDialog(parent, kind="error", title=title, body=detail, ok_text="确定").exec()


def info(parent: QWidget | None, title: str, detail: str = "") -> None:
    MessageDialog(parent, kind="info", title=title, body=detail, ok_text="确定").exec()


def ask_text(
    parent: QWidget | None,
    title: str,
    label: str = "",
    default: str = "",
    *,
    placeholder: str = "",
    ok_text: str = "确定",
    cancel_text: str = "取消",
) -> tuple[str, bool]:
    dialog = MessageDialog(
        parent, kind="question", title=title, body=label, ok_text=ok_text,
        cancel_text=cancel_text, default_ok=True, input_default=default,
        input_placeholder=placeholder,
    )
    accepted = dialog.exec() == QDialog.DialogCode.Accepted
    return (dialog.text_value if accepted else "", accepted)
