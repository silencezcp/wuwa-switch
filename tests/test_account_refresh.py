"""实时账号数据刷新节流：点击卡片只切换显示，不重复向官方接口查询。"""

from __future__ import annotations

import os

import pytest

from wuwa_switch import account
from wuwa_switch.region import Region


def _snap(region, name="tester", is_live=True):
    data = account.AccountData(name=name, player_id=1, max_energy=240, as_of_unix_ms=1000)
    return account.AccountSnapshot(region=region, data=data, is_live=is_live, refreshed_at="12:00:00")


def _make_window(monkeypatch):
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    pytest.importorskip("PySide6")
    from PySide6.QtWidgets import QApplication

    QApplication.instance() or QApplication([])
    from wuwa_switch.ui import main_window as mw

    win = mw.MainWindow.__new__(mw.MainWindow)
    win._selected = Region.CHINA
    win._status = None
    win._account_snapshots = {}
    win._account_errors = {}
    win._account_busy = False
    win._account_busy_region = None
    win._account_last_attempt = {}
    win.update = lambda: None
    win._flash = lambda *a, **k: None
    win._start_update_check = lambda: None

    pending = []
    win._run_bg = lambda fn, on_ok, on_err=None, show_error=True: pending.append((fn, on_ok, on_err))
    return win, mw, pending


def _complete(pending):
    fn, on_ok, on_err = pending.pop(0)
    on_ok(fn())


def test_select_card_shows_local_cache_without_live_refresh(monkeypatch):
    win, mw, pending = _make_window(monkeypatch)
    cached = {Region.GLOBAL: _snap(Region.GLOBAL, "global-cache", is_live=True)}
    live_calls = []
    monkeypatch.setattr(mw, "load_cached_snapshot", lambda region: cached.get(region))
    monkeypatch.setattr(mw, "snapshot_for", lambda region, allow_live=True: live_calls.append(region))
    monkeypatch.setattr(mw.time, "time", lambda: 10_000.0)

    win._select(Region.GLOBAL)
    win._select(Region.CHINA)
    win._select(Region.GLOBAL)
    assert live_calls == []
    assert pending == []
    assert win._account_snapshots[Region.GLOBAL].data.name == "global-cache"


def test_refresh_uses_cache_then_throttles_for_five_minutes(monkeypatch):
    win, mw, pending = _make_window(monkeypatch)
    cached = {Region.CHINA: _snap(Region.CHINA, "local-cache", is_live=True)}
    live = {Region.CHINA: _snap(Region.CHINA, "live", is_live=True)}
    calls = []
    now = [10_000.0]
    monkeypatch.setattr(mw, "load_cached_snapshot", lambda region: cached.get(region))
    monkeypatch.setattr(mw.time, "time", lambda: now[0])

    def fake_snapshot(region, allow_live=True):
        calls.append(region)
        return live.get(region)

    monkeypatch.setattr(mw, "snapshot_for", fake_snapshot)

    # 首次：立即显示本地缓存，同时后台向官方查询（先当前区，再补另一区）
    win._refresh_accounts()
    assert win._account_snapshots[Region.CHINA].data.name == "local-cache"
    assert len(pending) == 1 and win._account_busy
    assert calls == []
    _complete(pending)
    assert calls == [Region.CHINA]
    assert win._account_snapshots[Region.CHINA].data.name == "live"
    assert len(pending) == 1  # 另一区首次也补查一次
    _complete(pending)
    assert calls == [Region.CHINA, Region.GLOBAL]
    assert pending == []
    assert not win._account_busy

    # 5 分钟内重复调用（含点击切换后刷新）不会再次查询
    now[0] += 120
    win._refresh_accounts()
    win._refresh_accounts(Region.CHINA)
    win._refresh_due_account()
    assert calls == [Region.CHINA, Region.GLOBAL]
    assert pending == []

    # 手动刷新强制生效
    win._refresh_accounts(force=True)
    assert len(pending) == 1
    _complete(pending)
    assert calls == [Region.CHINA, Region.GLOBAL, Region.CHINA]

    # 超过 5 分钟后周期刷新恢复
    now[0] += 301
    win._refresh_due_account()
    assert calls[-1] == Region.CHINA
    assert len(pending) == 1


def test_refresh_error_is_also_throttled(monkeypatch):
    win, mw, pending = _make_window(monkeypatch)
    monkeypatch.setattr(mw, "load_cached_snapshot", lambda region: _snap(region, "cache"))
    monkeypatch.setattr(mw.time, "time", lambda: 10_000.0)
    calls = []

    def fake_snapshot(region, allow_live=True):
        calls.append(region)
        return None

    monkeypatch.setattr(mw, "snapshot_for", fake_snapshot)

    win._refresh_accounts()
    fn, on_ok, on_err = pending.pop(0)
    on_err("网络不可用")
    assert win._account_errors[Region.CHINA] == "网络不可用"
    assert len(pending) == 1  # 另一区首次补查
    fn2, on_ok2, on_err2 = pending.pop(0)
    on_err2("网络不可用")

    # 失败后同样 5 分钟内不重试
    win._refresh_accounts()
    assert pending == []
    assert calls == []
