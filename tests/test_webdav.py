"""WebDAV 设置默认值测试。"""

from __future__ import annotations

import json

from wuwa_switch import webdav as wd

JIANGGUO_URL = "https://dav.jianguoyun.com/dav/"


def test_default_url_is_jianguoyun():
    assert wd.DEFAULT_URL == JIANGGUO_URL
    assert wd.WebDavSettings().url == JIANGGUO_URL


def test_load_settings_defaults_url(tmp_path):
    assert wd.load_settings(str(tmp_path)).url == JIANGGUO_URL

    path = tmp_path / "webdav-settings.json"
    path.write_text(json.dumps({"schema": wd.SETTINGS_SCHEMA, "url": ""}), encoding="utf-8")
    assert wd.load_settings(str(tmp_path)).url == JIANGGUO_URL

    # 用户自定义地址保持不变
    wd.save_settings(str(tmp_path), wd.WebDavSettings(url="https://dav.example.com/dav/", username="u", password="p"))
    assert wd.load_settings(str(tmp_path)).url == "https://dav.example.com/dav/"

    # 保存时未填地址则写入默认地址
    path.write_text(json.dumps({"schema": wd.SETTINGS_SCHEMA, "url": ""}), encoding="utf-8")
    loaded = wd.load_settings(str(tmp_path))
    wd.save_settings(str(tmp_path), loaded)
    assert json.loads(path.read_text(encoding="utf-8"))["url"] == JIANGGUO_URL
