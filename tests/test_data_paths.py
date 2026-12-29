"""用户数据 JSON 统一迁移到 data/userdata 的回归测试。"""
from __future__ import annotations

import json

from wuwa_switch import account, core, redeem, settings, toolbox
from wuwa_switch.region import Region
from wuwa_switch.settings import USER_DATA_DIR, data_file

LEGACY_NAMES = (
    "settings.json",
    "state.json",
    "account-cache.json",
    "redeem-codes.json",
    "toolbox.json",
    "playtime.json",
    "kuro-accounts.json",
    "tower-history.json",
)


def test_data_file_migrates_all_legacy_json_without_loss(tmp_path):
    root = str(tmp_path)
    for name in LEGACY_NAMES:
        (tmp_path / name).write_text(json.dumps({"name": name, "v": 1}), encoding="utf-8")

    for name in LEGACY_NAMES:
        path = data_file(root, name)
        assert path == str(tmp_path / USER_DATA_DIR / name)
        assert json.loads(open(path, encoding="utf-8").read()) == {"name": name, "v": 1}
        assert not (tmp_path / name).exists()

    assert (tmp_path / "data" / "userdata").is_dir()


def test_data_file_keeps_newer_existing_data_and_does_not_delete_legacy(tmp_path):
    root = str(tmp_path)
    (tmp_path / "toolbox.json").write_text('{"from": "old"}', encoding="utf-8")
    new_dir = tmp_path / USER_DATA_DIR
    new_dir.mkdir(parents=True)
    (new_dir / "toolbox.json").write_text('{"from": "new"}', encoding="utf-8")

    path = data_file(root, "toolbox.json")
    assert json.loads(open(path, encoding="utf-8").read()) == {"from": "new"}
    assert (tmp_path / "toolbox.json").exists()


def test_modules_read_legacy_files_through_data_file(tmp_path):
    root = str(tmp_path)
    (tmp_path / "settings.json").write_text(json.dumps({
        "schema": settings.SETTINGS_SCHEMA,
        "version": 1,
        "chinaClientDir": "C:\\cn",
        "globalClientDir": "C:\\gl",
        "chinaLauncherDir": "C:\\lc",
        "globalLauncherDir": "C:\\lg",
        "chinaLaunchTier": "UHD",
        "globalLaunchTier": "HD",
    }), encoding="utf-8")
    (tmp_path / "state.json").write_text('{"active": "global"}', encoding="utf-8")
    (tmp_path / "kuro-accounts.json").write_text(json.dumps([{"token": "tok", "label": "旧账号"}]), encoding="utf-8")
    (tmp_path / "redeem-codes.json").write_text(
        json.dumps({"schema": redeem.SCHEMA, "codes": [{"code": "ABC123", "expiresUtcMs": 9999999999999}]}),
        encoding="utf-8",
    )

    options = core.ManagerOptions.create_unconfigured_defaults()
    options.app_root = root
    assert settings.AppSettingsStore.try_load(options).china_client_dir == "C:\\cn"
    assert core.Manager(options)._try_read_state_active() is Region.GLOBAL
    assert account.cache_path(root) == str(tmp_path / USER_DATA_DIR / "account-cache.json")
    assert toolbox.KuroStore(root).accounts[0]["label"] == "旧账号"
    assert [row.code for row in redeem.load_cache(data_file(root, "redeem-codes.json"))] == ["ABC123"]
    assert not (tmp_path / "settings.json").exists()
    assert not (tmp_path / "kuro-accounts.json").exists()
