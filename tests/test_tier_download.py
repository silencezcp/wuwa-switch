"""档位按钮资源核对与下载量提示测试。"""

from __future__ import annotations

import hashlib
import json
import os

import pytest


def _pack(version: str = "4.0.0"):
    from wuwa_switch.predownload import PackInfo

    return PackInfo(name="hd", version=version, index_file="hd.json", index_file_md5="",
                    base_url="http://cdn.example/hd/")


def _manifest(entries):
    return json.dumps({"resource": entries}).encode("utf-8")


def _md5(data: bytes) -> str:
    return hashlib.md5(data).hexdigest()


def test_plan_tier_download_computes_missing_items_and_total(tmp_path, monkeypatch):
    from wuwa_switch import predownload as pd
    from wuwa_switch import tier_download as td
    from wuwa_switch.core import ManagerOptions
    from wuwa_switch.region import Region

    client_dir = tmp_path / "client"
    (client_dir / "Client" / "Content" / "HD").mkdir(parents=True)
    (client_dir / "Client" / "Content" / "HD" / "same.pak").write_bytes(b"x" * 512)
    (client_dir / "Client" / "Content" / "HD" / "size.pak").write_bytes(b"y" * 10)
    entries = [
        {"dest": "Client/Content/HD/missing.pak", "md5": _md5(b"a" * 1024), "size": 1024},
        {"dest": "Client/Content/HD/same.pak", "md5": _md5(b"x" * 512), "size": 512},
        {"dest": "Client/Content/HD/size.pak", "md5": _md5(b"y" * 2048), "size": 2048},
    ]
    manifest = _manifest(entries)

    monkeypatch.setattr(td, "resolve_client_dir", lambda *_a, **_k: str(client_dir))
    monkeypatch.setattr(td, "local_app_id", lambda _dir: "10003")
    monkeypatch.setattr(td, "read_channel", lambda *_a, **_k: object())
    monkeypatch.setattr(pd, "fetch_index", lambda _ch: ("http://cdn.example/", {"hd": _pack()}, {}, False))
    monkeypatch.setattr(pd, "http_bytes", lambda _url, timeout=30: manifest)

    plan = td.plan_tier_download(ManagerOptions(app_root=str(tmp_path / "app")), Region.CHINA, "HD")
    assert plan.version == "4.0.0"
    assert plan.file_count == 3
    assert sorted(item.entry.dest for item in plan.items) == [
        "Client/Content/HD/missing.pak", "Client/Content/HD/size.pak"]
    assert plan.total_bytes == 1024 + 2048


def test_plan_tier_download_rejects_unknown_tier():
    from wuwa_switch import tier_download as td
    from wuwa_switch.core import ManagerOptions
    from wuwa_switch.region import Region

    with pytest.raises(RuntimeError, match="未知的画质档位"):
        td.plan_tier_download(ManagerOptions.create_unconfigured_defaults(), Region.CHINA, "4k")


def test_describe_offer_mentions_download_amount_and_tiers():
    from wuwa_switch import tier_download as td
    from wuwa_switch.integrity import TierReport
    from wuwa_switch.predownload import ResourcePlan
    from wuwa_switch.region import Region

    plan = ResourcePlan(region=Region.CHINA, tier="hd", version="4.0.0", from_version="",
                        root_dir="C:/game", client_dir="C:/game", cdn_url="http://cdn/")
    plan.total_bytes = 53761252559
    plan.items = [object()] * 110
    for region, expected in ((Region.CHINA, "国服"), (Region.GLOBAL, "国际服")):
        text = td.describe_offer(region, "hd", plan, ["UHD"], None)
        assert expected + "客户端当前只扫描到 UHD 资源" in text
        assert "需要下载：110 项 / 50.07 GB（版本 4.0.0）" in text
        assert "是否现在用本工具内置的官方资源通道下载 HD 资源包" in text
        assert "实验性档位" not in text

    global_text = td.describe_offer(Region.GLOBAL, "sd", plan, ["UHD"], None)
    assert "实验性档位" in global_text

    partial = TierReport(checked=True, complete=False, missing=2, size_mismatch=1, md5_mismatch=0)
    text = td.describe_offer(Region.CHINA, "hd", plan, ["UHD"], partial)
    assert "已下载一部分" in text and "缺 2 项 / 大小不符 1 项" in text
    assert "官方资源通道补全 HD 资源包" in text


def test_unavailable_tier_click_offers_download_instead_of_selecting(monkeypatch):
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    pytest.importorskip("PySide6")
    from PySide6.QtWidgets import QApplication

    QApplication.instance() or QApplication([])
    from wuwa_switch.region import Region
    from wuwa_switch.ui.main_window import MainWindow

    win = MainWindow.__new__(MainWindow)
    win._launch_tiers = {}
    calls = []
    win._tier_available = lambda region, tier: False
    win._offer_tier_download = lambda region, tier: calls.append(("offer", region, tier))
    win._apply_launch_tier = lambda region, tier: calls.append(("apply", region, tier))

    win._select_launch_tier(Region.CHINA, "hd")
    assert calls == [("offer", Region.CHINA, "hd")]
    assert Region.CHINA not in win._launch_tiers

    win._tier_available = lambda region, tier: True
    win._select_launch_tier(Region.CHINA, "hd")
    assert calls[-1] == ("apply", Region.CHINA, "hd")


def test_start_tier_download_completes_and_switches_tier(monkeypatch):
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    pytest.importorskip("PySide6")
    from PySide6.QtWidgets import QApplication

    QApplication.instance() or QApplication([])
    from wuwa_switch import tier_download as td
    from wuwa_switch.predownload import DownloadResult, ResourcePlan
    from wuwa_switch.region import Region
    from wuwa_switch.ui.main_window import MainWindow

    plan = ResourcePlan(region=Region.CHINA, tier="hd", version="4.0.0", from_version="",
                        root_dir="C:/game", client_dir="C:/game", cdn_url="http://cdn/")
    plan.total_bytes = 1024
    plan.items = [object(), object()]
    seen = {}

    class FakeManager:
        def inspect(self, include_sizes=False):
            seen["inspected"] = include_sizes
            return "fresh-status"

    def fake_execute(_plan, progress, *_args, **_kwargs):
        progress(512, 1024, 1, 2)
        seen["progress"] = True
        return DownloadResult(downloaded=2, bytes=1024)

    monkeypatch.setattr(td, "execute_tier_download", fake_execute)
    win = MainWindow.__new__(MainWindow)
    win._busy = False
    win._busy_text = ""
    win._busy_detail = ""
    win._tier_dl_active = False
    win._tier_dl_label = ""
    win._tier_dl_state = {}
    win._tier_dl_prev = (0.0, 0)
    win._tier_dl_speed = 0.0
    win._now = 0.0
    win._manager = FakeManager()
    win._status = "old-status"
    win._integrity = {(Region.CHINA, "hd"): object()}
    win.update = lambda: None
    win._refresh = lambda *_a, **_k: None
    win._apply_launch_tier = lambda region, tier: seen.setdefault("applied", (region, tier))
    win._flash = lambda message, **kwargs: seen.setdefault("flash", message)
    win._show_warning = lambda title, message: seen.setdefault("warning", (title, message))
    win._run_bg = lambda fn, on_ok, on_err=None, show_error=True: on_ok(fn())

    win._start_tier_download(Region.CHINA, "hd", plan)

    assert seen["inspected"] is False
    assert seen["applied"] == (Region.CHINA, "hd")
    assert seen["flash"].startswith("HD 资源下载完成（2 项 / 1 KB）")
    assert seen["progress"] is True
    assert win._busy is False and win._tier_dl_active is False
    assert win._status == "fresh-status"
    assert (Region.CHINA, "hd") not in win._integrity
    assert "warning" not in seen


def test_tier_available_blocks_incomplete_report_and_click_verifies_missing_report():
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    pytest.importorskip("PySide6")
    from PySide6.QtWidgets import QApplication

    QApplication.instance() or QApplication([])
    from wuwa_switch.core import ManagerStatus, RegionSnapshotInfo
    from wuwa_switch.integrity import TierReport
    from wuwa_switch.region import Region
    from wuwa_switch.ui.main_window import MainWindow

    win = MainWindow.__new__(MainWindow)
    win._integrity_busy = False
    win._busy = False
    win._status = ManagerStatus(regions=[
        RegionSnapshotInfo(region=Region.GLOBAL, installed_tiers=["UHD", "SD"], resource_tier="UHD"),
    ])
    win._integrity = {(Region.GLOBAL, "sd"): TierReport(
        tier="sd", checked=True, complete=False, missing=3, missing_bytes=300)}
    assert win._tier_available(Region.GLOBAL, "sd") is False
    assert win._tier_available(Region.GLOBAL, "uhd") is True

    win._integrity[(Region.GLOBAL, "sd")] = TierReport(tier="sd", checked=True, complete=True)
    assert win._tier_available(Region.GLOBAL, "sd") is True

    # 报告尚未生成时先按需校验，不会直接切换档位
    calls = []
    win._integrity = {}
    win._launch_tiers = {}
    win._verify_tier_and_select = lambda region, tier: calls.append((region, tier))
    win._apply_launch_tier = lambda region, tier: calls.append(("apply", region, tier))
    win._offer_tier_download = lambda region, tier: calls.append(("offer", region, tier))
    win._select_launch_tier(Region.GLOBAL, "sd")
    assert calls == [(Region.GLOBAL, "sd")]
