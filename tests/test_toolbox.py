"""工具箱：启动参数、下载设置、游玩统计、库街区签到与数据中心解析测试。"""

from __future__ import annotations

import json
import time

import pytest


def test_build_launch_arguments_and_strip_krqlv():
    from wuwa_switch.toolbox import ToolboxSettings, build_launch_arguments, strip_krqlv

    assert build_launch_arguments("UHD") == "-krqlv=uhd"
    assert build_launch_arguments("bad") == "-krqlv=hd"
    s = ToolboxSettings(use_dx11=True, extra_launch_args="-console -krqlv=sd -fullscreen -krqlv hd")
    assert build_launch_arguments("hd", s) == "-krqlv=hd -dx11 -console -fullscreen"
    assert strip_krqlv("-krqlv=uhd -a") == "-a"
    assert strip_krqlv("-krqlv uhd -a") == "-a"
    assert strip_krqlv("-krqlvhd -a") == "-krqlvhd -a"
    assert strip_krqlv("  ") == ""


def test_toolbox_settings_roundtrip_and_clamp(tmp_path):
    from wuwa_switch.toolbox import ToolboxSettings

    s = ToolboxSettings(download_workers=99, download_limit_mbps=-3, auto_sign_hour=30, notify_game_start=False)
    assert s.download_workers == 8 and s.download_limit_mbps == 0.0 and s.auto_sign_hour == 23
    s.extra_launch_args = " -test "
    s.save(str(tmp_path))
    loaded = ToolboxSettings.load(str(tmp_path))
    assert loaded.extra_launch_args == "-test"
    assert loaded.notify_game_start is False
    assert loaded.download_workers == 8


def test_rate_limiter_zero_limit_is_noop_and_limits_large_chunks():
    from wuwa_switch.toolbox import RateLimiter

    RateLimiter(0).consume(10_000_000)
    limiter = RateLimiter(100_000)
    start = time.monotonic()
    limiter.consume(50_000)
    limiter.consume(50_000)
    limiter.consume(50_000)
    # 前两块消耗初始额度，第三块需要等待约 0.5 秒（允许误差）
    assert time.monotonic() - start >= 0.3


def test_playtime_tracker_records_session_and_analyze(tmp_path):
    from wuwa_switch.toolbox import PlayTimeTracker, analyze_sessions

    tracker = PlayTimeTracker(str(tmp_path))
    base = 1_767_000_000.0
    started, stopped = tracker.update(True, now=base)
    assert started and not stopped
    assert tracker.update(True, now=base + 60) == (False, False)
    assert tracker.update(False, now=base + 120) == (False, True)
    stats = tracker.stats(now=base + 200)
    assert stats.total_seconds == 120
    assert sum(stats.last7_seconds) == 120
    assert stats.today_seconds == 120
    assert len(stats.heat_seconds) == 7 and len(stats.heat_seconds[0]) == 24
    assert any(v > 0 for row in stats.heat_seconds for v in row)

    # 重启后仍可读取上次记录，且跨小时分段统计正确
    tracker2 = PlayTimeTracker(str(tmp_path))
    assert len(tracker2.sessions) == 1
    sessions = [{"start": base, "end": base + 5400}]  # 1.5 小时，横跨 2 个小时
    stats2 = analyze_sessions(sessions, now=base + 7200)
    assert stats2.total_seconds == 5400
    assert sum(sum(row) for row in stats2.heat_seconds) >= 5400


def test_kuro_refresh_and_sign_with_fake_api(tmp_path, monkeypatch):
    from wuwa_switch import toolbox

    calls = []

    def fake_post(url, headers, body_pairs, timeout=20.0):
        calls.append((url, dict(headers), list(body_pairs)))
        if url.endswith("/gamer/role/list"):
            return {
                "code": 200,
                "data": [
                    {"userId": "42", "gameId": 3, "serverId": "s1", "roleId": "r1", "roleName": "漂泊者", "gameLevel": 80},
                    {"userId": "42", "gameId": 3, "serverId": "s1", "roleId": "r2", "roleName": "今汐", "gameLevel": 90},
                ],
            }
        if url.endswith("/encourage/signIn/v2"):
            role_id = dict(body_pairs).get("roleId")
            return {"code": 0, "msg": "签到成功"} if role_id == "r1" else {"code": 1511, "msg": "今日已签到"}
        raise AssertionError(url)

    monkeypatch.setattr(toolbox, "_post_json", fake_post)
    store = toolbox.KuroStore(str(tmp_path))
    account = store.add("tok-1234567890", "主号")
    toolbox.kuro_refresh_account(store, account)
    assert account["userId"] == "42"
    assert len(account["roles"]) == 2
    assert (tmp_path / "kuro-accounts.json").exists()
    assert calls[0][2] == [("gameId", "3")]
    assert calls[0][1].get("token") == "tok-1234567890"

    lines = toolbox.kuro_sign_account(account)
    assert len(lines) == 2
    assert "签到成功" in lines[0] and "今日已签到" in lines[1]
    sign_call = calls[-1]
    assert sign_call[0].endswith("/encourage/signIn/v2")
    body = dict(sign_call[2])
    assert body["roleId"] == "r2" and body["serverId"] == "s1" and body["userId"] == "42"
    assert len(body["reqMonth"]) == 2


def test_kujiequ_client_flow_and_report_format(monkeypatch):
    from wuwa_switch import toolbox

    seen = {}

    def fake_post(url, headers, body_pairs, timeout=20.0):
        seen[url] = (dict(headers), list(body_pairs))
        if url.endswith("/aki/roleBox/requestToken"):
            assert headers.get("token") == "tok"
            assert "b-at" not in headers
            return {"code": 200, "data": json.dumps({"accessToken": "AT-1"})}
        assert headers.get("b-at") == "AT-1"
        if url.endswith("/refreshData"):
            return {"code": 200, "data": True}
        if url.endswith("/roleData"):
            return {"code": 200, "data": json.dumps({"roleList": [
                {"roleName": "今汐", "level": 90, "starLevel": 5, "attributeName": "衍射", "weaponTypeName": "迅刀", "chainUnlockNum": 2, "breach": 6},
            ]})}
        if url.endswith("/towerDataDetail"):
            return {"code": 200, "data": json.dumps({
                "isUnlock": True, "seasonEndTime": 2 * 86400000,
                "difficultyList": [
                    {"difficulty": 1, "difficultyName": "稳定区", "towerAreaList": [
                        {"areaName": "残响之塔", "star": 6, "maxStar": 6, "floorList": [{"floor": 1, "star": 3}]},
                    ]},
                ],
            })}
        if url.endswith("/newTowerDetail"):
            return {"code": 200, "data": json.dumps({
                "isUnlock": True, "endTime": 5 * 86400000,
                "modeDetails": [{"modeId": 0, "score": 5500, "passBoss": 2, "bossCount": 2, "teams": [{"round": 1, "score": 5500, "passBoss": 2, "bossCount": 2}]}],
            })}
        if url.endswith("/slashDetail"):
            return {"code": 10902, "data": json.dumps({
                "seasonEndTime": 10 * 86400000,
                "difficultyList": [{"difficulty": 1, "allScore": 3000, "maxScore": 5000, "challengeList": [
                    {"challengeId": 1, "challengeName": "海隙", "rank": "S", "score": 3000, "halfList": [{"score": 1500}]},
                ]}],
            })}
        if url.endswith("/challengeIndex"):
            return {"code": 200, "data": json.dumps({
                "challengeList": [{"sort": 130, "country": {"countryName": "演武"}, "indexList": [
                    {"bossId": 1, "bossName": "无冠者", "difficulty": 6, "sort": 10},
                ]}],
            })}
        if url.endswith("/exploreIndex"):
            return {"code": 200, "data": json.dumps({
                "exploreList": [{"country": {"countryName": "今州"}, "countryProgress": "45.2", "areaInfoList": [
                    {"areaName": "今州城", "areaProgress": 88.5, "itemList": [{"name": "奇藏", "progress": 70.0}]},
                ]}],
            })}
        raise AssertionError(url)

    monkeypatch.setattr(toolbox, "_post_json", fake_post)
    account = {"token": "tok", "deviceId": "dev-1", "userId": "42", "roles": []}
    role = {"roleId": "r1", "gameId": 3, "serverId": "s1", "userId": "42", "roleName": "漂泊者"}
    client = toolbox.KujiequClient(account, role)
    assert client.request_access() == "AT-1"
    rows = client.role_list()
    assert rows and rows[0]["roleName"] == "今汐"
    assert dict(seen[toolbox.KURO_BASE + "/aki/roleBox/akiBox/roleData"][1])["roleId"] == "r1"

    text, warning = toolbox.format_tower_report(client.tower(), client.new_tower(), client.slash(), client.challenge_index(), client.explore_index())
    assert "残响之塔" in text and "6 / 6" in text
    assert "稳定区" in text
    assert "稳态" in text and "5500" in text
    assert "再生海域" in text and "第1关" in text and "3000" in text
    assert "演武" in text and "无冠者" in text and "6/6" in text
    assert "今州" in text and "45.2%" in text and "奇藏 70.0%" in text
    assert "逆境深塔赛季即将结束" in warning

    text2, warning2 = toolbox.format_tower_report(None, None, None, None, None)
    assert "未解锁或本期暂无记录" in text2 and warning2 == ""


def test_fetch_official_events(monkeypatch):
    from wuwa_switch import toolbox

    def fake_post(url, headers, body_pairs, timeout=20.0):
        assert url.endswith("/forum/companyEvent/findEventList")
        assert int(dict(body_pairs)["eventType"]) == 1
        assert headers.get("source") == "h5"
        return {"code": 200, "data": {"list": [
            {"postId": "123", "postTitle": "版本活动", "shelveTime": 1767000000000, "eventType": 1},
        ]}}

    monkeypatch.setattr(toolbox, "_post_json", fake_post)
    items = toolbox.fetch_official_events(1, 15)
    assert len(items) == 1
    assert items[0]["title"] == "版本活动"
    assert items[0]["url"] == "https://www.kurobbs.com/mc/post/123"
    assert len(items[0]["time"]) == 10


def test_toolbox_dialog_constructs_offscreen(tmp_path, monkeypatch):
    import os

    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    pytest.importorskip("PySide6")
    from PySide6.QtWidgets import QApplication

    QApplication.instance() or QApplication([])
    monkeypatch.setenv("WUWA_SWITCH_HOME", str(tmp_path))
    from wuwa_switch.ui.toolbox_dialog import ToolboxDialog

    dialog = ToolboxDialog(None)
    try:
        assert len(dialog._cards) == 9
        assert dialog.body_stack.currentIndex() == 0
        dialog.show()
        QApplication.processEvents()
        for key in list(dialog._cards):
            dialog._open_card(key)
            QApplication.processEvents()
            assert dialog.body_stack.currentIndex() == 1
            dialog._go_home()
            QApplication.processEvents()
            assert dialog.body_stack.currentIndex() == 0
    finally:
        dialog.close()


def test_download_control_pause_and_resume():
    import threading

    from wuwa_switch.toolbox import DownloadControl

    control = DownloadControl()
    assert not control.paused
    control.pause()
    assert control.paused
    done = []
    worker = threading.Thread(target=lambda: (control.wait_if_paused(), done.append(1)))
    worker.start()
    time.sleep(0.15)
    assert not done
    control.resume()
    worker.join(1.5)
    assert done == [1]
    assert control.toggle() is True and control.paused
    assert control.toggle() is False and not control.paused


def test_playtime_insights_fields():
    from wuwa_switch.toolbox import analyze_sessions

    start = 1_767_000_000.0
    sessions = [
        {"start": start, "end": start + 3600},
        {"start": start + 7200, "end": start + 7200 + 600},
        {"start": start + 200_000, "end": start + 200_000 + 1800},
    ]
    stats = analyze_sessions(sessions, now=start + 210_000)
    assert stats.longest_seconds == 3600
    assert stats.active_days == 2
    assert stats.recent and stats.recent[0][2] == 1800
    assert stats.peak_hour >= 0


def test_detect_upscalers_and_tower_history(tmp_path):
    from wuwa_switch import toolbox

    win64 = tmp_path / "Client" / "Binaries" / "Win64"
    win64.mkdir(parents=True)
    (win64 / "nvngx_dlss.dll").write_bytes(b"dlss")
    (win64 / "libxess.dll").write_bytes(b"xess")
    (win64 / "other.dll").write_bytes(b"x")
    rows = toolbox.detect_upscalers(str(tmp_path))
    files = [r["file"] for r in rows]
    assert files == ["nvngx_dlss.dll", "libxess.dll"]
    assert rows[0]["name"] == "DLSS 超分辨率" and rows[1]["name"] == "XeSS"
    assert toolbox.detect_upscalers(str(tmp_path / "missing")) == []

    tower = {"isUnlock": True, "seasonEndTime": 2 * 86400000,
             "difficultyList": [{"difficulty": 3, "towerAreaList": [{"star": 6, "maxStar": 12}]}]}
    new_tower = {"isUnlock": True, "endTime": 5 * 86400000,
                 "modeDetails": [{"modeId": 0, "score": 5500}]}
    slash = {"seasonEndTime": 9 * 86400000,
             "difficultyList": [{"difficulty": 1, "allScore": 3000}]}
    first = toolbox.save_tower_history(str(tmp_path), tower, new_tower, slash)
    second = toolbox.save_tower_history(str(tmp_path), tower, new_tower, slash)
    assert len(first) == 3 and len(second) == 3
    modes = {item["mode"]: item["summary"] for item in second}
    assert "6 / 12" in modes["逆境深塔"]
    assert "5500" in modes["终焉矩阵"]
    assert "3000" in modes["再生海域"]
    loaded = toolbox.load_tower_history(str(tmp_path))
    assert len(loaded) == 3


def test_toolbox_settings_new_fields_roundtrip(tmp_path):
    from wuwa_switch.toolbox import ToolboxSettings

    s = ToolboxSettings(minimize_after_launch="invalid", restore_on_game_exit=False, custom_launch_exe=" custom.exe ")
    assert s.minimize_after_launch == "none"
    assert s.custom_launch_exe == "custom.exe"
    s.minimize_after_launch = "tray"
    s.save(str(tmp_path))
    loaded = ToolboxSettings.load(str(tmp_path))
    assert loaded.minimize_after_launch == "tray"
    assert loaded.restore_on_game_exit is False
    assert loaded.custom_launch_exe == "custom.exe"


def test_kuro_sms_login_flow_and_account_dedup(tmp_path, monkeypatch):
    from wuwa_switch import toolbox

    calls = []

    def fake_post(url, headers, body_pairs, timeout=20.0):
        calls.append((url, dict(headers), dict(body_pairs)))
        if url.endswith("/user/getSmsCode"):
            assert headers.get("source") == "android"
            assert headers.get("devCode") == "dev-40"
            return {"code": 200, "msg": "短信已发送", "data": {}}
        if url.endswith("/user/sdkLogin"):
            body = dict(body_pairs)
            assert body["mobile"] == "13800138000"
            assert body["code"] == "123456"
            assert body["devCode"] == "dev-40"
            assert headers.get("devCode") == "dev-40"
            return {"code": 200, "data": {"token": "tok-new", "userId": "77"}}
        if url.endswith("/gamer/role/list"):
            assert headers.get("token") in ("tok-new", "tok-new-2")
            assert headers.get("source") == "android"
            assert headers.get("devCode") in ("dev-40", "dev-41")
            return {"code": 200, "data": [
                {"userId": "77", "gameId": 3, "serverId": "s1", "roleId": "r1", "roleName": "今汐", "gameLevel": 90},
            ]}
        raise AssertionError(url)

    monkeypatch.setattr(toolbox, "_post_json", fake_post)
    assert "短信" in toolbox.kuro_send_sms_code("13800138000", "dev-40")
    result = toolbox.kuro_login_sms("13800138000", "123456", "dev-40")
    assert result == {"token": "tok-new", "userId": "77"}

    store = toolbox.KuroStore(str(tmp_path))
    account = toolbox.kuro_login_complete(store, "tok-new", source="android", device_id="dev-40", label="主号")
    assert account["source"] == "android"
    assert account["deviceId"] == "dev-40"
    assert account["label"] == "主号"
    assert account["userId"] == "77"
    assert account["roles"][0]["roleName"] == "今汐"
    assert (tmp_path / "kuro-accounts.json").exists()

    # 同一库街区账号重新登录拿到新 token 时更新原记录，不产生重复账号
    again = toolbox.kuro_login_complete(store, "tok-new-2", source="android", device_id="dev-41")
    assert len(store.accounts) == 1
    assert again["id"] == account["id"]
    assert again["token"] == "tok-new-2"
    assert again["label"] == "主号"
    assert again["source"] == "android"

    # 输入校验
    with pytest.raises(toolbox.KuroException):
        toolbox.kuro_send_sms_code("12345", "dev-40")
    with pytest.raises(toolbox.KuroException):
        toolbox.kuro_login_sms("13800138000", "abc", "dev-40")


def test_kuro_send_sms_captcha_and_errors(monkeypatch):
    from wuwa_switch import toolbox

    monkeypatch.setattr(
        toolbox, "_post_json",
        lambda url, headers, body_pairs, timeout=20.0: {"code": 200, "data": {"geeTest": {"gt": "abc"}}},
    )
    with pytest.raises(toolbox.KuroCaptchaRequired):
        toolbox.kuro_send_sms_code("13800138000", "dev")

    def risk(url, headers, body_pairs, timeout=20.0):
        raise toolbox.KuroException("触发库街区风控（极验验证），请稍后再试")

    monkeypatch.setattr(toolbox, "_post_json", risk)
    with pytest.raises(toolbox.KuroCaptchaRequired):
        toolbox.kuro_send_sms_code("13800138000", "dev")

    monkeypatch.setattr(
        toolbox, "_post_json",
        lambda url, headers, body_pairs, timeout=20.0: {"code": 500, "msg": "发送过于频繁"},
    )
    with pytest.raises(toolbox.KuroException) as info:
        toolbox.kuro_send_sms_code("13800138000", "dev")
    assert not isinstance(info.value, toolbox.KuroCaptchaRequired)
    assert "过于频繁" in str(info.value)

    monkeypatch.setattr(
        toolbox, "_post_json",
        lambda url, headers, body_pairs, timeout=20.0: {"code": 1001, "msg": "验证码错误"},
    )
    with pytest.raises(toolbox.KuroException) as info:
        toolbox.kuro_login_sms("13800138000", "000000", "dev")
    assert "验证码错误" in str(info.value)


def test_kuro_source_headers_and_web_auth_extract(monkeypatch):
    from wuwa_switch import toolbox

    android = toolbox._device_headers({"token": "t", "deviceId": "d"})
    h5 = toolbox._device_headers({"token": "t", "deviceId": "d", "source": "h5"})
    assert android["source"] == "android" and h5["source"] == "h5"
    assert h5["token"] == "t" and h5["devCode"] == "d"

    client = toolbox.KujiequClient(
        {"token": "t", "deviceId": "d", "source": "h5", "userId": "42"},
        {"roleId": "r1", "userId": "42"},
    )
    assert client._token_headers()["source"] == "h5"
    client_android = toolbox.KujiequClient({"token": "t", "deviceId": "d"}, {"roleId": "r1"})
    assert client_android._token_headers()["source"] == "android"

    auth = toolbox.extract_kuro_web_auth("tok-1", '{"token":"tok-1","userId":42}', "dc-1")
    assert auth == {"token": "tok-1", "userId": "42", "deviceId": "dc-1"}
    fallback = toolbox.extract_kuro_web_auth("", '{"token":"tok-2","userId":"7"}', "")
    assert fallback["token"] == "tok-2" and fallback["userId"] == "7" and len(fallback["deviceId"]) >= 16
    assert toolbox.extract_kuro_web_auth("", "", "") is None
    generated = toolbox.extract_kuro_web_auth("tok-3", "", "")
    assert generated["token"] == "tok-3" and generated["deviceId"]


def test_kuro_login_dialog_validation_offscreen(tmp_path):
    import os

    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    pytest.importorskip("PySide6")
    from PySide6.QtWidgets import QApplication

    QApplication.instance() or QApplication([])
    from wuwa_switch.ui.toolbox_dialog import KuroLoginDialog

    dialog = KuroLoginDialog(str(tmp_path), "主号")
    try:
        assert "库街区" in dialog.windowTitle()
        assert dialog.login_btn.text() == "登录"
        assert "网页" in dialog.web_btn.text()
        dialog.mobile_edit.setText("12345")
        dialog._send_code()
        assert "11 位手机号" in dialog.status_label.text()
        assert not dialog._countdown_timer.isActive()
        dialog.mobile_edit.setText("13800138000")
        dialog.code_edit.setText("")
        dialog._login()
        assert "数字验证码" in dialog.status_label.text()
    finally:
        dialog.close()

    dialog2 = KuroLoginDialog(str(tmp_path))
    try:
        events = []
        dialog2.use_web.connect(lambda: events.append("web"))
        dialog2._choose_web()
        assert events == ["web"]
    finally:
        dialog2.close()


def test_kuro_sms_login_flow_and_account_dedup(tmp_path, monkeypatch):
    from wuwa_switch import toolbox

    calls = []

    def fake_post(url, headers, body_pairs, timeout=20.0):
        calls.append((url, dict(headers), dict(body_pairs)))
        if url.endswith("/user/getSmsCode"):
            assert headers.get("source") == "android"
            assert headers.get("devCode") == "dev-40"
            return {"code": 200, "msg": "短信已发送", "data": {}}
        if url.endswith("/user/sdkLogin"):
            body = dict(body_pairs)
            assert body["mobile"] == "13800138000"
            assert body["code"] == "123456"
            assert body["devCode"] == "dev-40"
            assert headers.get("devCode") == "dev-40"
            return {"code": 200, "data": {"token": "tok-new", "userId": "77"}}
        if url.endswith("/gamer/role/list"):
            assert headers.get("token") in ("tok-new", "tok-new-2")
            assert headers.get("source") == "android"
            assert headers.get("devCode") in ("dev-40", "dev-41")
            return {"code": 200, "data": [
                {"userId": "77", "gameId": 3, "serverId": "s1", "roleId": "r1", "roleName": "今汐", "gameLevel": 90},
            ]}
        raise AssertionError(url)

    monkeypatch.setattr(toolbox, "_post_json", fake_post)
    assert "短信" in toolbox.kuro_send_sms_code("13800138000", "dev-40")
    result = toolbox.kuro_login_sms("13800138000", "123456", "dev-40")
    assert result == {"token": "tok-new", "userId": "77"}

    store = toolbox.KuroStore(str(tmp_path))
    account = toolbox.kuro_login_complete(store, "tok-new", source="android", device_id="dev-40", label="主号")
    assert account["source"] == "android"
    assert account["deviceId"] == "dev-40"
    assert account["label"] == "主号"
    assert account["userId"] == "77"
    assert account["roles"][0]["roleName"] == "今汐"
    assert (tmp_path / "kuro-accounts.json").exists()

    # 同一库街区账号重新登录拿到新 token 时更新原记录，不产生重复账号
    again = toolbox.kuro_login_complete(store, "tok-new-2", source="android", device_id="dev-41")
    assert len(store.accounts) == 1
    assert again["id"] == account["id"]
    assert again["token"] == "tok-new-2"
    assert again["label"] == "主号"
    assert again["source"] == "android"

    # 输入校验
    with pytest.raises(toolbox.KuroException):
        toolbox.kuro_send_sms_code("12345", "dev-40")
    with pytest.raises(toolbox.KuroException):
        toolbox.kuro_login_sms("13800138000", "abc", "dev-40")


def test_kuro_send_sms_captcha_and_errors(monkeypatch):
    from wuwa_switch import toolbox

    monkeypatch.setattr(
        toolbox, "_post_json",
        lambda url, headers, body_pairs, timeout=20.0: {"code": 200, "data": {"geeTest": {"gt": "abc"}}},
    )
    with pytest.raises(toolbox.KuroCaptchaRequired):
        toolbox.kuro_send_sms_code("13800138000", "dev")

    def risk(url, headers, body_pairs, timeout=20.0):
        raise toolbox.KuroException("触发库街区风控（极验验证），请稍后再试")

    monkeypatch.setattr(toolbox, "_post_json", risk)
    with pytest.raises(toolbox.KuroCaptchaRequired):
        toolbox.kuro_send_sms_code("13800138000", "dev")

    monkeypatch.setattr(
        toolbox, "_post_json",
        lambda url, headers, body_pairs, timeout=20.0: {"code": 500, "msg": "发送过于频繁"},
    )
    with pytest.raises(toolbox.KuroException) as info:
        toolbox.kuro_send_sms_code("13800138000", "dev")
    assert not isinstance(info.value, toolbox.KuroCaptchaRequired)
    assert "过于频繁" in str(info.value)

    monkeypatch.setattr(
        toolbox, "_post_json",
        lambda url, headers, body_pairs, timeout=20.0: {"code": 1001, "msg": "验证码错误"},
    )
    with pytest.raises(toolbox.KuroException) as info:
        toolbox.kuro_login_sms("13800138000", "000000", "dev")
    assert "验证码错误" in str(info.value)


def test_kuro_source_headers_and_web_auth_extract(monkeypatch):
    from wuwa_switch import toolbox

    android = toolbox._device_headers({"token": "t", "deviceId": "d"})
    h5 = toolbox._device_headers({"token": "t", "deviceId": "d", "source": "h5"})
    assert android["source"] == "android" and h5["source"] == "h5"
    assert h5["token"] == "t" and h5["devCode"] == "d"

    client = toolbox.KujiequClient(
        {"token": "t", "deviceId": "d", "source": "h5", "userId": "42"},
        {"roleId": "r1", "userId": "42"},
    )
    assert client._token_headers()["source"] == "h5"
    client_android = toolbox.KujiequClient({"token": "t", "deviceId": "d"}, {"roleId": "r1"})
    assert client_android._token_headers()["source"] == "android"

    auth = toolbox.extract_kuro_web_auth("tok-1", '{"token":"tok-1","userId":42}', "dc-1")
    assert auth == {"token": "tok-1", "userId": "42", "deviceId": "dc-1"}
    fallback = toolbox.extract_kuro_web_auth("", '{"token":"tok-2","userId":"7"}', "")
    assert fallback["token"] == "tok-2" and fallback["userId"] == "7" and len(fallback["deviceId"]) >= 16
    assert toolbox.extract_kuro_web_auth("", "", "") is None
    generated = toolbox.extract_kuro_web_auth("tok-3", "", "")
    assert generated["token"] == "tok-3" and generated["deviceId"]


def test_kuro_login_dialog_validation_offscreen(tmp_path):
    import os

    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    pytest.importorskip("PySide6")
    from PySide6.QtWidgets import QApplication

    QApplication.instance() or QApplication([])
    from wuwa_switch.ui.toolbox_dialog import KuroLoginDialog

    dialog = KuroLoginDialog(str(tmp_path), "主号")
    try:
        assert "库街区" in dialog.windowTitle()
        assert dialog.login_btn.text() == "登录"
        assert "网页" in dialog.web_btn.text()
        dialog.mobile_edit.setText("12345")
        dialog._send_code()
        assert "11 位手机号" in dialog.status_label.text()
        assert not dialog._countdown_timer.isActive()
        dialog.mobile_edit.setText("13800138000")
        dialog.code_edit.setText("")
        dialog._login()
        assert "数字验证码" in dialog.status_label.text()
    finally:
        dialog.close()

    dialog2 = KuroLoginDialog(str(tmp_path))
    try:
        events = []
        dialog2.use_web.connect(lambda: events.append("web"))
        dialog2._choose_web()
        assert events == ["web"]
    finally:
        dialog2.close()


def test_browser_application_dir_versioned_lookup(tmp_path):
    from wuwa_switch import toolbox

    edge_app = tmp_path / "Microsoft" / "Edge" / "Application"
    old = edge_app / "158.0.1.1"
    new = edge_app / "159.0.4402.78"
    old.mkdir(parents=True)
    new.mkdir(parents=True)
    (old / "msedge.exe").write_bytes(b"old")
    (new / "msedge.exe").write_bytes(b"new")
    assert toolbox._browser_in_application_dir(str(edge_app), "msedge.exe") == str(new / "msedge.exe")

    chrome_app = tmp_path / "Google" / "Chrome" / "Application"
    chrome_app.mkdir(parents=True)
    (chrome_app / "chrome.exe").write_bytes(b"chrome")
    assert toolbox._browser_in_application_dir(str(chrome_app), "chrome.exe") == str(chrome_app / "chrome.exe")
    assert toolbox._browser_in_application_dir(str(tmp_path / "missing"), "chrome.exe") is None


def test_browser_application_dir_versioned_lookup(tmp_path):
    from wuwa_switch import toolbox

    edge_app = tmp_path / "Microsoft" / "Edge" / "Application"
    old = edge_app / "158.0.1.1"
    new = edge_app / "159.0.4402.78"
    old.mkdir(parents=True)
    new.mkdir(parents=True)
    (old / "msedge.exe").write_bytes(b"old")
    (new / "msedge.exe").write_bytes(b"new")
    assert toolbox._browser_in_application_dir(str(edge_app), "msedge.exe") == str(new / "msedge.exe")

    chrome_app = tmp_path / "Google" / "Chrome" / "Application"
    chrome_app.mkdir(parents=True)
    (chrome_app / "chrome.exe").write_bytes(b"chrome")
    assert toolbox._browser_in_application_dir(str(chrome_app), "chrome.exe") == str(chrome_app / "chrome.exe")
    assert toolbox._browser_in_application_dir(str(tmp_path / "missing"), "chrome.exe") is None
