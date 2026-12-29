import json

import pytest

from wuwa_switch import gacha_data as gd

LINK = (
    "https://aki-gm-resources.aki-game.com/aki/gacha/index.html"
    "#/record?player_id=100001&record_id=r1&svr_id=cn&resources_id=c1&lang=zh-Hans"
)


def test_gacha_api_exception_exposes_message():
    exc = gd.GachaApiException(-1, "链接已失效")
    assert exc.code == -1
    assert exc.message == "链接已失效"
    assert str(exc) == "链接已失效"


def test_parse_api_response_error_code_raises_api_exception():
    with pytest.raises(gd.GachaApiException) as info:
        gd.parse_api_response(json.dumps({"code": -1, "message": ""}), 1)
    assert info.value.code == -1
    assert "链接已失效" in str(info.value)

    with pytest.raises(gd.GachaApiException) as info2:
        gd.parse_api_response(json.dumps({"code": 500, "message": "服务繁忙"}), 1)
    assert info2.value.code == 500
    assert "500" in str(info2.value) and "服务繁忙" in str(info2.value)


def test_sync_from_url_expired_link_raises_readable_error(tmp_path, monkeypatch):
    calls = []

    def fake_post(url, body, timeout=15.0):
        calls.append(body.get("cardPoolType"))
        return json.dumps({"code": -1, "message": ""})

    monkeypatch.setattr(gd, "_post", fake_post)
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    store = gd.GachaStore(str(tmp_path))
    with pytest.raises(gd.GachaException) as info:
        gd.sync_from_url(store, LINK)
    assert "链接已失效" in str(info.value)
    assert calls == ["1"]


def test_sync_from_url_partial_errors_are_readable(tmp_path, monkeypatch):
    def fake_post(url, body, timeout=15.0):
        pool = body.get("cardPoolType")
        if pool == "1":
            return json.dumps({"code": 0, "data": [
                {"cardPoolType": "角色活动唤取", "resourceId": 1304, "qualityLevel": 4,
                 "resourceType": "角色", "name": "今汐", "count": 1, "time": "2026-12-29 10:00:00"},
            ]})
        return json.dumps({"code": 500, "message": "服务繁忙"})

    monkeypatch.setattr(gd, "_post", fake_post)
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    store = gd.GachaStore(str(tmp_path))
    result = gd.sync_from_url(store, LINK)
    assert result.received == 1 and result.partial
    assert any("服务繁忙" in warning for warning in result.warnings)
    assert all("has no attribute" not in warning for warning in result.warnings)


GLOBAL_LINK = LINK.replace("player_id=100001", "player_id=500001")


def test_link_expired_message_identifies_region(tmp_path, monkeypatch):
    seen_urls = []

    def fake_post(url, body, timeout=15.0):
        seen_urls.append(url)
        return json.dumps({"code": -1, "message": ""})

    monkeypatch.setattr(gd, "_post", fake_post)
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    store = gd.GachaStore(str(tmp_path))

    with pytest.raises(gd.GachaLinkExpired) as info:
        gd.sync_from_url(store, LINK)
    text = str(info.value)
    assert text.startswith("国服抽卡记录链接已失效")
    assert "***001" in text
    assert info.value.region == "cn"

    with pytest.raises(gd.GachaLinkExpired) as info2:
        gd.sync_from_url(store, GLOBAL_LINK)
    text2 = str(info2.value)
    assert text2.startswith("国际服抽卡记录链接已失效")
    assert info2.value.region == "global"
    assert "aki-game2.com" in seen_urls[0] and "aki-game2.net" in seen_urls[1]


def _candidates():
    import datetime as dt

    now = dt.datetime.now()
    cn = gd.parse_link(LINK)
    gl = gd.parse_link(GLOBAL_LINK)
    return [
        ("cn.log", now, "cn", cn),
        ("global.log", now - dt.timedelta(minutes=5), "global", gl),
    ]


def test_sync_latest_falls_back_to_other_region_when_newest_expired(tmp_path, monkeypatch):
    monkeypatch.setattr(gd, "scan_game_logs", _candidates)
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    tried = []

    def fake_post(url, body, timeout=15.0):
        tried.append((url, body.get("playerId")))
        if body.get("playerId") == "100001":
            return json.dumps({"code": -1, "message": ""})
        return json.dumps({"code": 0, "data": [
            {"cardPoolType": "角色活动唤取", "resourceId": 1304, "qualityLevel": 4,
             "resourceType": "角色", "name": "今汐", "count": 1, "time": "2026-12-29 10:00:00"},
        ]})

    monkeypatch.setattr(gd, "_post", fake_post)
    store = gd.GachaStore(str(tmp_path))
    result = gd.sync_latest_from_logs(store)
    assert result.region == "global" and result.uid == "500001"
    assert tried[0][1] == "100001" and any(pid == "500001" for _url, pid in tried)


def test_sync_latest_reports_both_regions_expired(tmp_path, monkeypatch):
    monkeypatch.setattr(gd, "scan_game_logs", _candidates)
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    monkeypatch.setattr(gd, "_post", lambda url, body, timeout=15.0: json.dumps({"code": -1, "message": ""}))
    store = gd.GachaStore(str(tmp_path))
    with pytest.raises(gd.GachaException) as info:
        gd.sync_latest_from_logs(store)
    text = str(info.value)
    assert "国服和国际服" in text and "均已失效" in text


def test_sync_latest_single_region_expired_names_it(tmp_path, monkeypatch):
    import datetime as dt

    now = dt.datetime.now()
    monkeypatch.setattr(gd, "scan_game_logs", lambda: [("cn.log", now, "cn", gd.parse_link(LINK))])
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    monkeypatch.setattr(gd, "_post", lambda url, body, timeout=15.0: json.dumps({"code": -1, "message": ""}))
    store = gd.GachaStore(str(tmp_path))
    with pytest.raises(gd.GachaException) as info:
        gd.sync_latest_from_logs(store)
    text = str(info.value)
    assert text.startswith("国服抽卡记录链接已失效") and "国际服" not in text


GLOBAL_LINK = LINK.replace("player_id=100001", "player_id=500001")


def test_link_expired_message_identifies_region(tmp_path, monkeypatch):
    seen_urls = []

    def fake_post(url, body, timeout=15.0):
        seen_urls.append(url)
        return json.dumps({"code": -1, "message": ""})

    monkeypatch.setattr(gd, "_post", fake_post)
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    store = gd.GachaStore(str(tmp_path))

    with pytest.raises(gd.GachaLinkExpired) as info:
        gd.sync_from_url(store, LINK)
    text = str(info.value)
    assert text.startswith("国服抽卡记录链接已失效")
    assert "***001" in text
    assert info.value.region == "cn"

    with pytest.raises(gd.GachaLinkExpired) as info2:
        gd.sync_from_url(store, GLOBAL_LINK)
    text2 = str(info2.value)
    assert text2.startswith("国际服抽卡记录链接已失效")
    assert info2.value.region == "global"
    assert "aki-game2.com" in seen_urls[0] and "aki-game2.net" in seen_urls[1]


def _candidates():
    import datetime as dt

    now = dt.datetime.now()
    cn = gd.parse_link(LINK)
    gl = gd.parse_link(GLOBAL_LINK)
    return [
        ("cn.log", now, "cn", cn),
        ("global.log", now - dt.timedelta(minutes=5), "global", gl),
    ]


def test_sync_latest_falls_back_to_other_region_when_newest_expired(tmp_path, monkeypatch):
    monkeypatch.setattr(gd, "scan_game_logs", _candidates)
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    tried = []

    def fake_post(url, body, timeout=15.0):
        tried.append((url, body.get("playerId")))
        if body.get("playerId") == "100001":
            return json.dumps({"code": -1, "message": ""})
        return json.dumps({"code": 0, "data": [
            {"cardPoolType": "角色活动唤取", "resourceId": 1304, "qualityLevel": 4,
             "resourceType": "角色", "name": "今汐", "count": 1, "time": "2026-12-29 10:00:00"},
        ]})

    monkeypatch.setattr(gd, "_post", fake_post)
    store = gd.GachaStore(str(tmp_path))
    result = gd.sync_latest_from_logs(store)
    assert result.region == "global" and result.uid == "500001"
    assert tried[0][1] == "100001" and any(pid == "500001" for _url, pid in tried)


def test_sync_latest_reports_both_regions_expired(tmp_path, monkeypatch):
    monkeypatch.setattr(gd, "scan_game_logs", _candidates)
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    monkeypatch.setattr(gd, "_post", lambda url, body, timeout=15.0: json.dumps({"code": -1, "message": ""}))
    store = gd.GachaStore(str(tmp_path))
    with pytest.raises(gd.GachaException) as info:
        gd.sync_latest_from_logs(store)
    text = str(info.value)
    assert "国服和国际服" in text and "均已失效" in text


def test_sync_latest_single_region_expired_names_it(tmp_path, monkeypatch):
    import datetime as dt

    now = dt.datetime.now()
    monkeypatch.setattr(gd, "scan_game_logs", lambda: [("cn.log", now, "cn", gd.parse_link(LINK))])
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    monkeypatch.setattr(gd, "_post", lambda url, body, timeout=15.0: json.dumps({"code": -1, "message": ""}))
    store = gd.GachaStore(str(tmp_path))
    with pytest.raises(gd.GachaException) as info:
        gd.sync_latest_from_logs(store)
    text = str(info.value)
    assert text.startswith("国服抽卡记录链接已失效") and "国际服" not in text


def test_extract_log_links_parses_creation_timestamp():
    import datetime as dt

    log = (
        "[2026.12.29-23.58.01:123][1][GameThread] nothing\n"
        "[2026.12.30-00.46.09:057][754][GameThread] Display: OpenWebView [sdkJson: {\"url\":\""
        + LINK + "\"}]\n"
    )
    links = gd.extract_log_links(log)
    assert len(links) == 1
    expected = dt.datetime(2026, 12, 30, 0, 46, 9, 57000).timestamp()
    assert abs(links[0].created_at - expected) < 0.01
    assert gd.extract_log_links("no timestamp " + LINK)[0].created_at == 0.0


def test_link_expiry_state_valid_expired_and_fallback():
    import datetime as dt

    now = dt.datetime(2026, 12, 30, 1, 0, 0).timestamp()
    account = gd.GachaAccount(uid="100001", link_created_at=now - 600)
    text, state = gd.link_expiry_state(account, now=now)
    assert state == "valid" and text == "预计 01:20 失效"

    account.link_created_at = now - 31 * 60
    text, state = gd.link_expiry_state(account, now=now)
    assert state == "expired" and text == "已失效"

    legacy = gd.GachaAccount(uid="100002", last_sync_at="2026-12-30 00:20:00 +0800")
    text, state = gd.link_expiry_state(legacy, now=now)
    assert state == "expired" and text == "已失效"
    legacy.last_sync_at = "2026-12-30 00:50:00 +0800"
    text, state = gd.link_expiry_state(legacy, now=now)
    assert state == "valid" and text == "预计 01:20 失效"

    assert gd.link_expiry_state(gd.GachaAccount(uid="100003"), now=now) == ("", "unknown")


def test_sync_from_url_stores_link_created_time_and_roundtrips(tmp_path, monkeypatch):
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    monkeypatch.setattr(gd, "_post", lambda url, body, timeout=15.0: json.dumps({"code": 0, "data": []}))
    store = gd.GachaStore(str(tmp_path))
    created = 1_767_100_000.0
    gd.sync_from_url(store, LINK, link_time=created)
    loaded = store.load()
    account = loaded.find("100001")
    assert account is not None and account.link_created_at == created
    raw = json.loads((tmp_path / "gacha-data.json").read_text(encoding="utf-8"))
    assert raw["accounts"][0]["linkCreatedAt"] == created


def test_account_tabs_fit_within_width():
    from wuwa_switch.ui.gacha_dialog import _tab_rects
    from wuwa_switch.ui.painter import BASE_W

    for count in range(1, 6):
        rects = _tab_rects(count)
        assert len(rects) == count
        assert rects[0].x() == 40 and rects[-1].right() <= BASE_W - 40 + 0.01
        for left, right in zip(rects, rects[1:]):
            assert left.right() < right.x()


def test_extract_log_links_parses_creation_timestamp():
    import datetime as dt

    log = (
        "[2026.12.29-23.58.01:123][1][GameThread] nothing\n"
        "[2026.12.30-00.46.09:057][754][GameThread] Display: OpenWebView [sdkJson: {\"url\":\""
        + LINK + "\"}]\n"
    )
    links = gd.extract_log_links(log)
    assert len(links) == 1
    expected = dt.datetime(2026, 12, 30, 0, 46, 9, 57000).timestamp()
    assert abs(links[0].created_at - expected) < 0.01
    assert gd.extract_log_links("no timestamp " + LINK)[0].created_at == 0.0


def test_link_expiry_state_valid_expired_and_fallback():
    import datetime as dt

    now = dt.datetime(2026, 12, 30, 1, 0, 0).timestamp()
    account = gd.GachaAccount(uid="100001", link_created_at=now - 600)
    text, state = gd.link_expiry_state(account, now=now)
    assert state == "valid" and text == "预计 01:20 失效"

    account.link_created_at = now - 31 * 60
    text, state = gd.link_expiry_state(account, now=now)
    assert state == "expired" and text == "已失效"

    legacy = gd.GachaAccount(uid="100002", last_sync_at="2026-12-30 00:20:00 +0800")
    text, state = gd.link_expiry_state(legacy, now=now)
    assert state == "expired" and text == "已失效"
    legacy.last_sync_at = "2026-12-30 00:50:00 +0800"
    text, state = gd.link_expiry_state(legacy, now=now)
    assert state == "valid" and text == "预计 01:20 失效"

    assert gd.link_expiry_state(gd.GachaAccount(uid="100003"), now=now) == ("", "unknown")


def test_sync_from_url_stores_link_created_time_and_roundtrips(tmp_path, monkeypatch):
    monkeypatch.setattr(gd.time, "sleep", lambda _v: None)
    monkeypatch.setattr(gd, "_post", lambda url, body, timeout=15.0: json.dumps({"code": 0, "data": []}))
    store = gd.GachaStore(str(tmp_path))
    created = 1_767_100_000.0
    gd.sync_from_url(store, LINK, link_time=created)
    loaded = store.load()
    account = loaded.find("100001")
    assert account is not None and account.link_created_at == created
    raw = json.loads((tmp_path / "gacha-data.json").read_text(encoding="utf-8"))
    assert raw["accounts"][0]["linkCreatedAt"] == created


def test_account_tabs_fit_within_width():
    from wuwa_switch.ui.gacha_dialog import _tab_rects
    from wuwa_switch.ui.painter import BASE_W

    for count in range(1, 6):
        rects = _tab_rects(count)
        assert len(rects) == count
        assert rects[0].x() == 40 and rects[-1].right() <= BASE_W - 40 + 0.01
        for left, right in zip(rects, rects[1:]):
            assert left.right() < right.x()
