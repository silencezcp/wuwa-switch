"""路径设置对话框：启动器/客户端文件夹、自动识别客户端、画质档位。"""

from __future__ import annotations

import os

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (
    QComboBox,
    QDialog,
    QFileDialog,
    QGridLayout,
    QGroupBox,
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QMessageBox,
    QPushButton,
    QVBoxLayout,
)

from ..core import SwitchException
from ..region import Region
from ..settings import (
    AppSettings,
    SettingsApplier,
    SettingsPathResolver,
    detect_client_beside_launcher,
    normalize_tier,
)

_TIER_LABELS = ("自动（按已安装档位）", "UHD", "HD", "SD")
_TIER_VALUES = ("", "uhd", "hd", "sd")


class _RegionFields:
    def __init__(self, region: Region):
        self.region = region
        self.launcher_edit: QLineEdit | None = None
        self.client_edit: QLineEdit | None = None
        self.client_button: QPushButton | None = None
        self.tier_combo: QComboBox | None = None
        self.auto_detected = False


class SettingsDialog(QDialog):
    def __init__(self, settings: AppSettings, parent=None):
        super().__init__(parent)
        self.setWindowTitle("路径设置")
        self.setModal(True)
        self.setMinimumWidth(820)
        self._initial = settings.clone()
        self._fields: dict[Region, _RegionFields] = {}
        self.result_status = None

        root = QVBoxLayout(self)
        root.setContentsMargins(24, 20, 24, 18)
        root.setSpacing(10)

        title = QLabel("路径设置")
        title.setObjectName("dialogTitle")
        root.addWidget(title)
        hint = QLabel(
            "指定两套客户端的启动器与客户端文件夹。启动器旁边有 Wuthering Waves Game 时会自动识别客户端；"
            "保存后重新连接活动入口，当前生效区服保持不变。"
        )
        hint.setObjectName("dialogHint")
        hint.setWordWrap(True)
        root.addWidget(hint)

        root.addWidget(self._build_group(Region.CHINA, settings.china_launcher_dir, settings.china_client_dir, settings.china_launch_tier))
        root.addWidget(self._build_group(Region.GLOBAL, settings.global_launcher_dir, settings.global_client_dir, settings.global_launch_tier))

        buttons = QHBoxLayout()
        buttons.addStretch(1)
        cancel = QPushButton("取消")
        cancel.setObjectName("dialogButton")
        cancel.clicked.connect(self.reject)
        buttons.addWidget(cancel)
        save = QPushButton("保存")
        save.setObjectName("dialogPrimary")
        save.setDefault(True)
        save.clicked.connect(self._on_save)
        buttons.addWidget(save)
        root.addSpacing(6)
        root.addLayout(buttons)

    # ------------------------------------------------------------------ 构建
    def _build_group(self, region: Region, launcher_dir: str, client_dir: str, tier: str) -> QGroupBox:
        fields = _RegionFields(region)
        self._fields[region] = fields

        group = QGroupBox("国服" if region is Region.CHINA else "国际服")
        grid = QGridLayout(group)
        grid.setHorizontalSpacing(10)
        grid.setVerticalSpacing(10)
        grid.setColumnStretch(1, 1)

        launcher_label = QLabel("启动器文件夹")
        launcher_label.setObjectName("fieldLabel")
        fields.launcher_edit = QLineEdit(launcher_dir)
        fields.launcher_edit.setPlaceholderText("例如 E:\\Wuthering Waves")
        launcher_browse = QPushButton("浏览…")
        launcher_browse.setObjectName("dialogButton")
        launcher_browse.clicked.connect(lambda _=False, f=fields: self._browse_launcher(f))
        grid.addWidget(launcher_label, 0, 0)
        grid.addWidget(fields.launcher_edit, 0, 1)
        grid.addWidget(launcher_browse, 0, 2)

        client_label = QLabel("客户端文件夹")
        client_label.setObjectName("fieldLabel")
        fields.client_edit = QLineEdit(client_dir)
        fields.client_edit.setPlaceholderText("启动器旁的 Wuthering Waves Game，或手动指定")
        fields.client_button = QPushButton("浏览…")
        fields.client_button.setObjectName("dialogButton")
        fields.client_button.clicked.connect(lambda _=False, f=fields: self._browse_client(f))
        grid.addWidget(client_label, 1, 0)
        grid.addWidget(fields.client_edit, 1, 1)
        grid.addWidget(fields.client_button, 1, 2)

        tier_label = QLabel("画质档位（-krqlv）")
        tier_label.setObjectName("fieldLabel")
        fields.tier_combo = QComboBox()
        for text in _TIER_LABELS:
            fields.tier_combo.addItem(text)
        normalized = normalize_tier(tier)
        if normalized in _TIER_VALUES:
            fields.tier_combo.setCurrentIndex(_TIER_VALUES.index(normalized))
        else:
            fields.tier_combo.setCurrentIndex(0)
        grid.addWidget(tier_label, 2, 0)
        grid.addWidget(fields.tier_combo, 2, 1, 1, 2, Qt.AlignmentFlag.AlignLeft)

        fields.launcher_edit.textChanged.connect(lambda _text, f=fields: self._apply_auto_detect(f))
        self._apply_auto_detect(fields)
        return group

    # ------------------------------------------------------------------ 自动识别
    def _apply_auto_detect(self, fields: _RegionFields) -> None:
        launcher_dir = SettingsPathResolver.clean_input(fields.launcher_edit.text())
        detected = detect_client_beside_launcher(launcher_dir)
        if detected:
            fields.auto_detected = True
            if fields.client_edit.text() != detected:
                fields.client_edit.blockSignals(True)
                fields.client_edit.setText(detected)
                fields.client_edit.blockSignals(False)
            fields.client_edit.setReadOnly(True)
            fields.client_button.setText("自动识别")
            fields.client_button.setEnabled(False)
        else:
            fields.auto_detected = False
            fields.client_edit.setReadOnly(False)
            fields.client_button.setText("浏览…")
            fields.client_button.setEnabled(True)

    def _browse_launcher(self, fields: _RegionFields) -> None:
        current = SettingsPathResolver.clean_input(fields.launcher_edit.text())
        chosen = QFileDialog.getExistingDirectory(self, "选择启动器文件夹", current if os.path.isdir(current) else "")
        if chosen:
            fields.launcher_edit.setText(os.path.normpath(chosen))

    def _browse_client(self, fields: _RegionFields) -> None:
        if fields.auto_detected:
            return
        current = SettingsPathResolver.clean_input(fields.client_edit.text())
        chosen = QFileDialog.getExistingDirectory(self, "选择客户端文件夹", current if os.path.isdir(current) else "")
        if chosen:
            fields.client_edit.setText(os.path.normpath(chosen))

    # ------------------------------------------------------------------ 保存
    def _collect(self, fields: _RegionFields):
        launcher = SettingsPathResolver.canonical_launcher(fields.launcher_edit.text())
        client = SettingsPathResolver.canonical_client(fields.client_edit.text())
        index = fields.tier_combo.currentIndex()
        tier = _TIER_VALUES[index] if 0 <= index < len(_TIER_VALUES) else ""
        return launcher, client, tier

    def _on_save(self) -> None:
        cn_launcher, cn_client, cn_tier = self._collect(self._fields[Region.CHINA])
        gl_launcher, gl_client, gl_tier = self._collect(self._fields[Region.GLOBAL])
        cleaned = [SettingsPathResolver.clean_input(v) for v in (cn_launcher, cn_client, gl_launcher, gl_client)]
        if not all(cleaned):
            QMessageBox.warning(self, "路径设置", "国服与国际服的启动器文件夹、客户端文件夹都必须填写。")
            return
        desired = AppSettings(
            china_client_dir=cn_client,
            global_client_dir=gl_client,
            china_launcher_dir=cn_launcher,
            global_launcher_dir=gl_launcher,
            china_launch_tier=cn_tier,
            global_launch_tier=gl_tier,
        )
        try:
            status, _repaired = SettingsApplier.apply(desired)
        except SwitchException as exc:
            QMessageBox.critical(self, "保存失败", str(exc))
            return
        except Exception as exc:  # noqa: BLE001
            QMessageBox.critical(self, "保存失败", "保存设置时发生错误：" + str(exc))
            return
        self.result_status = status
        self.accept()
