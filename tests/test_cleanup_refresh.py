"""清理档位资源后重新统计占用空间。"""

from __future__ import annotations

import os

import pytest

from wuwa_switch.region import Region


def _imports():
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    pytest.importorskip("PySide6")
    from PySide6.QtWidgets import QApplication

    QApplication.instance() or QApplication([])
    from wuwa_switch.core import ManagerStatus, RegionSnapshotInfo
    from wuwa_switch.ui import main_window as mw

    return mw, ManagerStatus, RegionSnapshotInfo


def test_cleanup_dialog_deleted_tier_requests_size_rescan(monkeypatch):
    mw, _, _ = _imports()
    from wuwa_switch.ui import cleanup_dialog as cd

    class FakeDialog:
        def __init__(self, region, parent):
            self._deleted_keys = ["global:sd"]

        def exec(self):
            return 0

    monkeypatch.setattr(cd, "CleanupDialog", FakeDialog)
    monkeypatch.setattr(mw, "align_to_parent", lambda *a, **k: None)

    win = mw.MainWindow.__new__(mw.MainWindow)
    win._selected = Region.GLOBAL
    win._launch_tiers = {}
    win._integrity_busy = False
    win._invalidate_integrity = lambda clear=False: None
    win._start_integrity_check = lambda: None
    calls = []
    win._refresh = lambda include_sizes=False: calls.append(include_sizes)

    win._on_cleanup()
    assert calls == [True]


def test_cleanup_dialog_without_deletion_does_not_rescan(monkeypatch):
    mw, _, _ = _imports()
    from wuwa_switch.ui import cleanup_dialog as cd

    class FakeDialog:
        def __init__(self, region, parent):
            self._deleted_keys = []

        def exec(self):
            return 0

    monkeypatch.setattr(cd, "CleanupDialog", FakeDialog)
    monkeypatch.setattr(mw, "align_to_parent", lambda *a, **k: None)

    win = mw.MainWindow.__new__(mw.MainWindow)
    win._selected = Region.GLOBAL
    win._launch_tiers = {}
    win._integrity_busy = False
    calls = []
    win._refresh = lambda include_sizes=False: calls.append(include_sizes)

    win._on_cleanup()
    assert calls == []


def test_size_refresh_during_poll_is_replayed_after_completion():
    mw, ManagerStatus, RegionSnapshotInfo = _imports()

    win = mw.MainWindow.__new__(mw.MainWindow)
    win._refreshing = False
    win._refresh_sizes_pending = False
    win._status = None
    win._settings = None
    win._user_selected = True
    win._selected = Region.CHINA
    win._launch_tiers = {}
    win._flash = lambda *a, **k: None
    win.update = lambda: None
    pending = []
    win._run_bg = lambda fn, on_ok, on_err=None, show_error=True: pending.append((fn, on_ok, on_err))

    # 轮询中的 _refresh(False) 正在进行时，清理完成请求 _refresh(True)
    win._refresh(False)
    assert win._refreshing and len(pending) == 1
    win._refresh(True)
    assert len(pending) == 1
    assert win._refresh_sizes_pending is True

    _, on_ok, _ = pending.pop(0)
    on_ok((ManagerStatus(regions=[RegionSnapshotInfo(region=Region.CHINA, game_bytes=100)]), None))
    # 完成后自动补跑一次带大小统计的刷新
    assert len(pending) == 1 and win._refreshing

    _, on_ok2, _ = pending.pop(0)
    fresh = ManagerStatus(regions=[RegionSnapshotInfo(region=Region.CHINA, game_bytes=137_430_000_000)])
    on_ok2((fresh, None))
    assert win._status is fresh
    assert win._status.regions[0].game_bytes == 137_430_000_000
    assert not win._refreshing
    assert pending == []


def test_poll_refresh_keeps_previous_size_when_sizes_skipped():
    mw, ManagerStatus, RegionSnapshotInfo = _imports()

    win = mw.MainWindow.__new__(mw.MainWindow)
    win._refreshing = False
    win._refresh_sizes_pending = False
    win._status = ManagerStatus(regions=[RegionSnapshotInfo(region=Region.CHINA, game_bytes=137_430_000_000, game_files=100)])
    win._settings = None
    win._user_selected = True
    win._selected = Region.CHINA
    win._launch_tiers = {}
    win._flash = lambda *a, **k: None
    win.update = lambda: None
    pending = []
    win._run_bg = lambda fn, on_ok, on_err=None, show_error=True: pending.append((fn, on_ok, on_err))

    win._refresh(False)
    _, on_ok, _ = pending.pop(0)
    on_ok((ManagerStatus(regions=[RegionSnapshotInfo(region=Region.CHINA)]), None))
    assert win._status.regions[0].game_bytes == 137_430_000_000
