"""核心逻辑测试（移植自 C# 版 tests/Tests.cs 的 5 个场景）。"""

from __future__ import annotations

import os
import shutil
import uuid

import pytest

from wuwa_switch import native
from wuwa_switch.core import Manager, ManagerOptions, SwitchException
from wuwa_switch.region import Region


def _write(path: str, content: str) -> None:
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="") as handle:
        handle.write(content)


def _read(path: str) -> str:
    with open(path, "r", encoding="utf-8") as handle:
        return handle.read()


def _delete_tree(path: str) -> None:
    """删除目录树；对目录联接仅删除链接本身，不进入其目标。"""
    if not os.path.lexists(path):
        return
    if native.is_reparse_point(path):
        native.remove_junction(path)
        return
    for name in os.listdir(path):
        entry = os.path.join(path, name)
        if native.is_reparse_point(entry):
            native.remove_junction(entry)
        elif os.path.isdir(entry):
            _delete_tree(entry)
        else:
            os.remove(entry)
    os.rmdir(path)


class Fixture:
    def __init__(self):
        self.root = os.path.join(
            os.environ.get("TEMP", "."), "WuWaSwitchTests-" + uuid.uuid4().hex
        )
        self.cn_launcher = os.path.join(self.root, "KuroGames Launcher")
        self.global_launcher = os.path.join(
            self.root, "KuroGames Launcher oversea", "KuroGames Launcher"
        )
        self.options = ManagerOptions(
            app_root=os.path.join(self.root, "WuWa Switch"),
            launcher_china_dir=self.cn_launcher,
            launcher_global_dir=self.global_launcher,
        )
        self.options.china_legacy_source_override = ""
        self.running: list[str] = []
        self.manager = Manager(self.options, lambda: list(self.running))
        self._make_launcher(self.cn_launcher, "cn", "10003", "SD", "3.8.0", 128)
        self._make_launcher(self.global_launcher, "global", "50004", "UHD", "3.8.0", 256)

    @staticmethod
    def _make_launcher(root: str, key: str, app_id: str, tier: str, version: str, payload: int):
        os.makedirs(root, exist_ok=True)
        _write(os.path.join(root, "launcher.exe"), "official-launcher-" + key)
        _write(os.path.join(root, "uninst.exe"), "official-uninstall-" + key)
        _write(os.path.join(root, "3.2.0.2", "launcher_main.exe"), "official-main-" + key)
        game = os.path.join(root, "Wuthering Waves Game")
        _write(os.path.join(game, "Wuthering Waves.exe"), "game-exe-" + key)
        _write(
            os.path.join(game, "Client", "Binaries", "Win64", "Client-Win64-Shipping.exe"),
            "client-" + key,
        )
        _write(
            os.path.join(game, "Client", "Content", "Paks", "pakchunk0-WindowsNoEditor.pak"),
            chr(ord("a") + len(key)) * payload,
        )
        _write(
            os.path.join(game, "launcherDownloadConfig.json"),
            '{"appId":"' + app_id + '","version":"","state":"","bundles":{"' + tier
            + '":{"version":"' + version + '","state":"","resourcePacks":["common","'
            + tier.lower() + '"]}}}',
        )

    def cleanup(self) -> None:
        if os.environ.get("WUWA_TEST_KEEP") == "1":
            return
        try:
            status = self.manager.inspect(False)
            if all(info.snapshot_exists for info in status.regions):
                try:
                    self.manager.restore_legacy()
                except Exception:
                    pass
            _delete_tree(self.root)
        except Exception:
            pass


@pytest.fixture
def fx():
    fixture = Fixture()
    try:
        yield fixture
    finally:
        fixture.cleanup()


def expect_blocked(action, name: str):
    with pytest.raises(SwitchException):
        action()
    return name


def test_initial_inspect(fx):
    status = fx.manager.inspect(True)
    assert not status.is_ready
    assert status.can_migrate
    assert status.active_key is None
    cn = status.for_region(Region.CHINA)
    gl = status.for_region(Region.GLOBAL)
    assert cn.game_version == "3.8.0" and cn.resource_tier == "SD"
    assert gl.resource_tier == "UHD" and gl.app_id == "50004"
    assert cn.game_files == 4
    assert gl.game_bytes > 256
    assert cn.installed_tiers == ["SD"]
    assert gl.installed_tiers == ["UHD"]


def test_migrate_switch_restore(fx):
    options = fx.options
    cn_launcher = os.path.join(fx.cn_launcher, "launcher.exe")
    gl_launcher = os.path.join(fx.global_launcher, "launcher.exe")
    cn_marker = os.path.join(options.snapshot_dir(Region.CHINA), "Client", "Binaries", "Win64", "Client-Win64-Shipping.exe")
    gl_marker = os.path.join(options.snapshot_dir(Region.GLOBAL), "Client", "Content", "Paks", "pakchunk0-WindowsNoEditor.pak")
    cn_alias = options.legacy_game_dir(Region.CHINA)
    gl_alias = options.legacy_game_dir(Region.GLOBAL)

    status = fx.manager.migrate(Region.GLOBAL)
    assert status.is_ready and status.active_key == "global"
    assert os.path.isdir(options.snapshot_dir(Region.CHINA)) and os.path.isdir(options.snapshot_dir(Region.GLOBAL))
    assert os.path.isdir(cn_alias) and os.path.isdir(gl_alias)
    assert not os.listdir(cn_alias) or native.same_path(native.resolve_final_path(cn_alias), options.snapshot_dir(Region.GLOBAL))
    assert native.same_path(native.resolve_final_path(gl_alias), options.snapshot_dir(Region.GLOBAL))
    assert native.is_reparse_point(cn_alias) and native.is_reparse_point(gl_alias)
    assert _read(cn_launcher) == "official-launcher-cn" and _read(gl_launcher) == "official-launcher-global"
    assert _read(cn_marker).startswith("client-")
    assert _read(gl_marker)[0] == "g"
    assert "10003" not in _read(os.path.join(cn_alias, "launcherDownloadConfig.json"))

    status = fx.manager.switch_to(Region.CHINA)
    assert status.is_ready and status.active_key == "cn"
    assert native.same_path(native.resolve_final_path(cn_alias), options.snapshot_dir(Region.CHINA))
    assert native.same_path(native.resolve_final_path(gl_alias), options.snapshot_dir(Region.CHINA))
    assert "10003" in _read(os.path.join(gl_alias, "launcherDownloadConfig.json"))
    assert os.path.isdir(options.snapshot_dir(Region.GLOBAL)) and _read(gl_marker)[0] == "g"

    # 模拟官方启动器更新自身和活动快照
    _write(cn_launcher, "official-launcher-cn-updated")
    _write(os.path.join(options.snapshot_dir(Region.GLOBAL), "launcher.exe"), "updated-through-global-launcher")
    _write(os.path.join(options.snapshot_dir(Region.CHINA), "Client", "Content", "Paks", "cn-new-update.pak"), "updated-cn-payload")
    status = fx.manager.switch_to(Region.GLOBAL)
    assert status.active_key == "global" and status.for_region(Region.CHINA).resource_tier == "SD"
    assert _read(cn_launcher) == "official-launcher-cn-updated"
    assert _read(os.path.join(fx.cn_launcher, "3.2.0.2", "launcher_main.exe")) == "official-main-cn"
    assert _read(os.path.join(options.snapshot_dir(Region.CHINA), "Client", "Content", "Paks", "cn-new-update.pak")) == "updated-cn-payload"
    assert _read(os.path.join(options.snapshot_dir(Region.GLOBAL), "launcher.exe")) == "updated-through-global-launcher"
    assert not os.path.exists(os.path.join(gl_alias, "Client", "Content", "Paks", "cn-new-update.pak"))
    assert os.path.isfile(options.state_file) and '"active": "global"' in _read(options.state_file)
    assert os.path.isfile(options.log_file) and "SWITCH cn -> global" in _read(options.log_file)

    # 仅删除活动联接，Repair 应能重建且不动数据
    native.remove_junction(options.active_link)
    broken = fx.manager.inspect(False)
    assert all(info.snapshot_exists for info in broken.regions) and not broken.is_ready
    repaired_status = fx.manager.repair()
    assert repaired_status.is_ready and repaired_status.active_key == "global"
    assert os.path.isfile(os.path.join(cn_alias, "launcher.exe"))

    restored = fx.manager.restore_legacy()
    assert not restored.is_ready and restored.can_migrate
    assert restored.for_region(Region.CHINA).legacy_is_real_directory
    assert restored.for_region(Region.GLOBAL).legacy_is_real_directory
    assert not native.is_reparse_point(cn_alias) and not native.is_reparse_point(gl_alias)
    assert _read(os.path.join(cn_alias, "Client", "Content", "Paks", "cn-new-update.pak")) == "updated-cn-payload"
    assert _read(cn_launcher) == "official-launcher-cn-updated" and _read(gl_launcher) == "official-launcher-global"
    assert not os.path.exists(options.state_file)


def test_running_process_guard(fx):
    options = fx.options
    fx.running.append("Wuthering Waves")
    status = fx.manager.inspect(False)
    assert status.game_running
    with pytest.raises(SwitchException):
        fx.manager.migrate(Region.CHINA)
    cn_alias = options.legacy_game_dir(Region.CHINA)
    gl_alias = options.legacy_game_dir(Region.GLOBAL)
    assert os.path.isdir(cn_alias) and not native.is_reparse_point(cn_alias)
    assert os.path.isdir(gl_alias) and not native.is_reparse_point(gl_alias)
    fx.running.clear()
    fx.manager.migrate(Region.CHINA)
    fx.running.append("launcher_main")
    with pytest.raises(SwitchException):
        fx.manager.switch_to(Region.GLOBAL)
    assert fx.manager.inspect(False).active_key == "cn"
    fx.running.clear()
    fx.running.append("Client-Win64-Shipping")
    with pytest.raises(SwitchException):
        fx.manager.switch_to(Region.GLOBAL)
    assert fx.manager.inspect(False).active_key == "cn"
    fx.running.clear()
    fx.running.append("launcher_updater")
    with pytest.raises(SwitchException):
        fx.manager.switch_to(Region.GLOBAL)
    fx.running.clear()
    assert fx.manager.switch_to(Region.GLOBAL).active_key == "global"
    with pytest.raises(SwitchException):
        fx.manager.launch_official(Region.CHINA)


def test_refuses_foreign_directory(fx):
    options = fx.options
    fx.manager.migrate(Region.GLOBAL)
    cn_alias = options.legacy_game_dir(Region.CHINA)
    native.remove_junction(cn_alias)
    sentinel = os.path.join(cn_alias, "do-not-delete.txt")
    _write(sentinel, "user data")
    with pytest.raises(SwitchException):
        fx.manager.switch_to(Region.CHINA)
    assert os.path.isfile(sentinel) and _read(sentinel) == "user data"
    shutil.rmtree(cn_alias)
    # 恢复联接供 fixture 清理
    native.create_junction(cn_alias, options.active_link)


def test_alternate_source_and_launcher_residue(fx):
    options = fx.options
    alternate = os.path.join(fx.root, "Wuthering Waves", "Wuthering Waves Game")
    os.makedirs(os.path.dirname(alternate), exist_ok=True)
    shutil.move(os.path.join(fx.cn_launcher, "Wuthering Waves Game"), alternate)
    options.china_legacy_source_override = alternate
    cn_alias = options.legacy_game_dir(Region.CHINA)
    residue_dir = os.path.join(cn_alias, "launcherDownload", "uhd", "3.8.0")
    _write(os.path.join(residue_dir, "gameResources.json"), "official-residue")
    _write(os.path.join(alternate, "Client", "Content", "UHD", "pakchunk70-UHD-WindowsNoEditor.pak"), "cn-uhd-payload")

    before = fx.manager.inspect(True)
    assert before.can_migrate
    assert before.for_region(Region.CHINA).game_version == "3.8.0"
    assert before.for_region(Region.CHINA).game_files == 5
    assert before.for_region(Region.CHINA).legacy_path == alternate
    ready = fx.manager.migrate(Region.GLOBAL)
    assert ready.is_ready and ready.active_key == "global"
    assert native.same_path(native.resolve_final_path(cn_alias), options.snapshot_dir(Region.GLOBAL))
    assert not os.path.exists(alternate) and os.path.isdir(options.snapshot_dir(Region.CHINA))
    backup_root = os.path.join(options.app_root, "backup")
    residue_backups = [n for n in os.listdir(backup_root) if n.lower().startswith("launcher-residue-cn-")]
    assert len(residue_backups) == 1
    backup = os.path.join(backup_root, residue_backups[0])
    assert _read(os.path.join(backup, "launcherDownload", "uhd", "3.8.0", "gameResources.json")) == "official-residue"
    cn = fx.manager.switch_to(Region.CHINA)
    gl_alias = options.legacy_game_dir(Region.GLOBAL)
    assert cn.active_key == "cn"
    assert _read(os.path.join(gl_alias, "Client", "Content", "UHD", "pakchunk70-UHD-WindowsNoEditor.pak")) == "cn-uhd-payload"
    restored = fx.manager.restore_legacy()
    assert restored.can_migrate and restored.for_region(Region.CHINA).legacy_path == alternate
    assert os.path.isdir(alternate)
    assert not native.is_reparse_point(cn_alias)
    assert _read(os.path.join(residue_dir, "gameResources.json")) == "official-residue"
