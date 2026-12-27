"""设置 / 资源扫描 / 路径识别测试。"""

from __future__ import annotations

import os
import stat
import tempfile
from pathlib import Path

import pytest

from wuwa_switch import native
from wuwa_switch.core import ManagerOptions, SwitchException
from wuwa_switch.settings import (
    AppSettings,
    AppSettingsStore,
    ResourceTierScanner,
    SettingsApplier,
    SettingsPathResolver,
    detect_client_beside_launcher,
    normalize_tier,
)


def _write(path: str, content: str) -> None:
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="") as handle:
        handle.write(content)


def test_normalize_tier():
    assert normalize_tier(" UHD ") == "uhd"
    assert normalize_tier("hd") == "hd"
    assert normalize_tier("SD") == "sd"
    assert normalize_tier("ultra") is None
    assert normalize_tier(None) is None
    assert normalize_tier("") is None


def test_settings_roundtrip(tmp_path):
    options = ManagerOptions(app_root=str(tmp_path))
    settings = AppSettings(
        china_client_dir=r"E:\Wuthering Waves\Wuthering Waves Game",
        global_client_dir=r"E:\OverSea\KuroGames Launcher\Wuthering Waves Game",
        china_launcher_dir=r"E:\Wuthering Waves",
        global_launcher_dir=r"E:\OverSea\KuroGames Launcher",
        china_launch_tier="SD",
        global_launch_tier="bad",
    )
    AppSettingsStore.write_file(options, settings)
    path = AppSettingsStore.settings_file(options)
    with open(path, "r", encoding="utf-8") as handle:
        import json

        raw = json.load(handle)
    assert raw["schema"] == "wuwa-switch-settings"
    assert raw["version"] == 1
    assert raw["chinaLaunchTier"] == "sd"
    assert raw["globalLaunchTier"] == ""
    assert "+" in raw["updatedAt"] and ":" in raw["updatedAt"]

    loaded = AppSettingsStore.try_load(options)
    assert loaded is not None
    assert loaded.china_client_dir == settings.china_client_dir
    assert loaded.global_launcher_dir == settings.global_launcher_dir
    assert loaded.china_launch_tier == "sd"
    assert loaded.global_launch_tier == ""

    AppSettingsStore.delete_file(options)
    assert AppSettingsStore.try_load(options) is None


def test_settings_rejects_other_schema_and_missing_fields(tmp_path):
    options = ManagerOptions(app_root=str(tmp_path))
    _write(os.path.join(str(tmp_path), "settings.json"), '{"schema":"other"}')
    assert AppSettingsStore.try_load(options) is None
    _write(
        os.path.join(str(tmp_path), "settings.json"),
        '{"schema":"wuwa-switch-settings","chinaClientDir":"a","globalClientDir":"b"}',
    )
    assert AppSettingsStore.try_load(options) is None


def test_resource_scan_prefers_configured_and_present(tmp_path):
    client = tmp_path / "game"
    (client / "Client" / "Binaries" / "Win64").mkdir(parents=True)
    (client / "Wuthering Waves.exe").write_text("exe", encoding="utf-8")
    (client / "Client" / "Binaries" / "Win64" / "Client-Win64-Shipping.exe").write_text("exe", encoding="utf-8")
    (client / "Client" / "Content" / "UHD").mkdir(parents=True)
    (client / "Client" / "Content" / "UHD" / "pakchunk1.pak").write_text("x", encoding="utf-8")
    (client / "Client" / "Content" / "HD").mkdir(parents=True)
    # HD 无 pak 文件 → 不算实体证据
    (client / "launcherDownloadConfig.json").write_text(
        '{"appId":"50004","version":"","bundles":{"UHD":{"version":"3.8.0","state":""},"HD":{"version":"3.8.0"},"SD":{"version":"3.8.0"}}}',
        encoding="utf-8",
    )
    info = ResourceTierScanner.scan(str(client))
    assert info.exists and info.looks_like_game
    assert info.app_id == "50004"
    assert info.version == "3.8.0"
    # 与 C# 原实现保持一致的扫描规则：bundles 片段按第一个 '}' 截断，
    # 因此配置里只识别到排在最前面的 UHD；实体证据也只有 UHD（HD 目录没有 pak）。
    assert info.installed_tiers == ["UHD"]
    assert info.preferred_tier == "UHD"
    assert info.error == ""
    assert info.tier_summary == "UHD"


def test_resource_scan_empty_and_missing(tmp_path):
    assert "为空" in ResourceTierScanner.scan("").error
    assert "不存在" in ResourceTierScanner.scan(str(tmp_path / "missing")).error
    info = ResourceTierScanner.scan(str(tmp_path))
    assert info.exists and not info.looks_like_game
    assert "缺少" in info.error


def test_choose_launch_tier():
    class Info:
        resource_tier = "uhd"
        installed_tiers = ["UHD", "HD"]

    info = Info()
    assert ResourceTierScanner.choose_launch_tier(info, None) == "uhd"
    assert ResourceTierScanner.choose_launch_tier(info, "HD") == "hd"
    with pytest.raises(SwitchException):
        ResourceTierScanner.choose_launch_tier(info, "sd")
    with pytest.raises(SwitchException):
        ResourceTierScanner.choose_launch_tier(info, "4k")
    empty = type("Empty", (), {"resource_tier": "", "installed_tiers": []})()
    with pytest.raises(SwitchException):
        ResourceTierScanner.choose_launch_tier(empty, None)
    with pytest.raises(SwitchException):
        ResourceTierScanner.choose_launch_tier(None, None)


def test_path_resolver_and_detection(tmp_path):
    raw = '  "' + str(tmp_path / "x") + '"  '
    assert SettingsPathResolver.canonical_launcher(raw) == os.path.abspath(str(tmp_path / "x"))
    assert SettingsPathResolver.clean_input('"a"') == "a"
    launcher = tmp_path / "launcher"
    (launcher / "Wuthering Waves Game").mkdir(parents=True)
    assert detect_client_beside_launcher(str(launcher)) == str(launcher / "Wuthering Waves Game")
    assert detect_client_beside_launcher(str(tmp_path / "nope")) == ""


def _delete_tree_safe(path: str) -> None:
    """安全删除目录树：遇到目录联接（含悬空联接）只删除联接本身。"""
    if not os.path.lexists(path):
        return
    try:
        if native.is_reparse_point(path):
            os.rmdir(path)
            return
    except OSError:
        pass
    if os.path.isdir(path):
        for name in os.listdir(path):
            _delete_tree_safe(os.path.join(path, name))
        os.rmdir(path)
    else:
        os.chmod(path, stat.S_IWRITE)
        os.remove(path)


def test_apply_settings_updates_file_and_preserves_previous_active(monkeypatch):
    """设置应用：在隔离的 WUWA_SWITCH_HOME 下写入并保持原活动区服。"""
    base = Path(tempfile.mkdtemp(prefix="wuwa-settings-test-"))
    try:
        _apply_settings_case(monkeypatch, base)
    finally:
        _delete_tree_safe(str(base))


def _apply_settings_case(monkeypatch, tmp_path):
    root = tmp_path / "home"
    monkeypatch.setenv("WUWA_SWITCH_HOME", str(root))
    options = ManagerOptions.create_unconfigured_defaults()
    assert options.app_root == str(root)

    desired = AppSettings(
        china_client_dir=str(tmp_path / "cn-client"),
        global_client_dir=str(tmp_path / "global-client"),
        china_launcher_dir=str(tmp_path / "cn-launcher"),
        global_launcher_dir=str(tmp_path / "global-launcher"),
        china_launch_tier="uhd",
        global_launch_tier="hd",
    )
    # 目录都不存在：应用应失败并把 settings.json 回滚（此前不存在 → 仍不存在）
    with pytest.raises(SwitchException):
        SettingsApplier.apply(desired, process_names=lambda: [])
    assert not os.path.exists(AppSettingsStore.settings_file(options))

    # 再造出两套完整客户端目录，让设置应用成功（处于未整理状态 → 走 repair）
    for region, launcher_key in (("China", "cn"), ("Global", "global")):
        client = tmp_path / ("cn-client" if launcher_key == "cn" else "global-client")
        (client / "Client" / "Binaries" / "Win64").mkdir(parents=True)
        (client / "Wuthering Waves.exe").write_text("exe", encoding="utf-8")
        (client / "Client" / "Binaries" / "Win64" / "Client-Win64-Shipping.exe").write_text("exe", encoding="utf-8")
        tier = "UHD" if launcher_key == "cn" else "HD"
        (client / "Client" / "Content" / tier).mkdir(parents=True)
        (client / "Client" / "Content" / tier / "pak.pak").write_text("x", encoding="utf-8")
        (client / "launcherDownloadConfig.json").write_text(
            '{"appId":"1","bundles":{"' + tier + '":{"version":"1.0.0"}}}', encoding="utf-8"
        )
        launcher_dir = tmp_path / ("cn-launcher" if launcher_key == "cn" else "global-launcher")
        launcher_dir.mkdir(parents=True)
        (launcher_dir / "launcher.exe").write_text("launcher", encoding="utf-8")

    status, repaired = SettingsApplier.apply(desired, process_names=lambda: [])
    assert status.is_ready
    assert repaired
    assert status.active_key in ("cn", "global")
    loaded = AppSettingsStore.try_load(options)
    assert loaded is not None
    assert loaded.china_launch_tier == "uhd" and loaded.global_launch_tier == "hd"

    # 清理：只移除目录联接本身（不还原到可能存在的真实 E 盘路径），避免临时目录残留联接
    from wuwa_switch import native

    links = [os.path.join(str(root), "active", "game"),
             str(tmp_path / "cn-launcher" / "Wuthering Waves Game"),
             str(tmp_path / "global-launcher" / "Wuthering Waves Game")]
    for link in links:
        if os.path.lexists(link) and native.is_reparse_point(link):
            native.remove_junction(link)
