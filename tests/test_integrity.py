"""资源校验引擎测试：按官方清单核对文件、缓存清单与持久化指纹。"""

from __future__ import annotations

import hashlib
import json

import pytest


def _md5(data: bytes) -> str:
    return hashlib.md5(data).hexdigest()


def _pack(manifest_md5: str):
    from wuwa_switch.predownload import PackInfo

    return PackInfo(name="hd", version="4.0.0", index_file="hd.json",
                    index_file_md5=manifest_md5, base_url="http://cdn.example/hd/")


def test_check_tier_reports_missing_and_size_mismatch(tmp_path, monkeypatch):
    from wuwa_switch import integrity, predownload as pd
    from wuwa_switch.core import ManagerOptions
    from wuwa_switch.region import Region

    client = tmp_path / "client"
    (client / "Client" / "Content" / "HD").mkdir(parents=True)
    (client / "Client" / "Content" / "HD" / "ok.pak").write_bytes(b"x" * 512)
    (client / "Client" / "Content" / "HD" / "short.pak").write_bytes(b"y" * 10)
    entries = [
        {"dest": "Client/Content/HD/ok.pak", "md5": _md5(b"x" * 512), "size": 512},
        {"dest": "Client/Content/HD/short.pak", "md5": _md5(b"y" * 2048), "size": 2048},
        {"dest": "Client/Content/HD/gone.pak", "md5": _md5(b"z" * 1024), "size": 1024},
    ]
    raw = json.dumps({"resource": entries}).encode("utf-8")
    monkeypatch.setattr(pd, "http_bytes", lambda url, timeout=30: raw)
    options = ManagerOptions(app_root=str(tmp_path / "app"))
    packs = {"hd": _pack(_md5(raw))}

    report = integrity.check_tier(
        options, Region.CHINA, "hd", index_cdn="http://cdn.example/",
        packs=packs, client_dir=str(client))
    assert report.checked is True
    assert report.complete is False
    assert report.total == 3
    assert report.missing == 1
    assert report.size_mismatch == 1
    assert report.md5_mismatch == 0
    assert report.missing_bytes == 1024 + 2048

    # 第二次校验命中本地清单缓存，不再访问网络
    def fail(_url, timeout=30):
        raise AssertionError("manifest cache was not reused")

    monkeypatch.setattr(pd, "http_bytes", fail)
    again = integrity.check_tier(
        options, Region.CHINA, "hd", index_cdn="http://cdn.example/",
        packs=packs, client_dir=str(client))
    assert again.checked is True
    assert (again.missing, again.size_mismatch, again.total) == (1, 1, 3)


def test_check_tier_complete_when_all_sizes_match(tmp_path, monkeypatch):
    from wuwa_switch import integrity, predownload as pd
    from wuwa_switch.core import ManagerOptions
    from wuwa_switch.region import Region

    client = tmp_path / "client"
    (client / "Client" / "Content" / "SD").mkdir(parents=True)
    (client / "Client" / "Content" / "SD" / "a.pak").write_bytes(b"a" * 100)
    raw = json.dumps({"resource": [
        {"dest": "Client/Content/SD/a.pak", "md5": _md5(b"a" * 100), "size": 100},
    ]}).encode("utf-8")
    monkeypatch.setattr(pd, "http_bytes", lambda url, timeout=30: raw)
    options = ManagerOptions(app_root=str(tmp_path / "app"))
    packs = {"sd": _pack(_md5(raw))}
    report = integrity.check_tier(
        options, Region.GLOBAL, "sd", index_cdn="http://cdn.example/",
        packs=packs, client_dir=str(client))
    assert report.checked is True and report.complete is True
    assert report.total == 1 and report.missing == 0


def test_flag_roundtrip_and_fingerprint(tmp_path):
    from wuwa_switch import integrity
    from wuwa_switch.core import ManagerOptions
    from wuwa_switch.region import Region

    cn = tmp_path / "cn"
    gl = tmp_path / "global"
    cn.mkdir()
    gl.mkdir()
    for client in (cn, gl):
        (client / "launcherDownloadConfig.json").write_text(
            json.dumps({"bundles": {"SD": {"version": "4.0.0"}}}), encoding="utf-8")
    options = ManagerOptions(
        app_root=str(tmp_path / "app"),
        china_snapshot_dir_override=str(cn),
        global_snapshot_dir_override=str(gl),
    )
    reports = {
        (Region.CHINA, "sd"): integrity.TierReport(tier="sd", checked=True, complete=True, total=2),
        (Region.GLOBAL, "sd"): integrity.TierReport(
            tier="sd", checked=True, complete=False, total=2, missing=1, missing_bytes=100),
    }
    fingerprints = integrity.build_fingerprints(options)
    integrity.save_reports(options, reports, fingerprints)

    flag = integrity.load_flag(options)
    assert flag is not None
    assert flag["reports"][(Region.GLOBAL, "sd")].missing == 1
    assert flag["reports"][(Region.GLOBAL, "sd")].checked is True
    assert integrity.flag_matches(flag, fingerprints) is True

    (cn / "launcherDownloadConfig.json").write_text(
        json.dumps({"bundles": {"SD": {"version": "4.1.0"}}}), encoding="utf-8")
    changed = integrity.build_fingerprints(options)
    assert integrity.flag_matches(flag, changed) is False


def test_check_all_marks_failed_tiers_when_index_unavailable(tmp_path, monkeypatch):
    from wuwa_switch import integrity
    from wuwa_switch.core import ManagerOptions

    options = ManagerOptions(app_root=str(tmp_path / "app"))

    def fail(*_a, **_k):
        raise RuntimeError("network down")

    monkeypatch.setattr(integrity, "load_official_index", fail)
    seen = []
    reports = integrity.check_all(options, progress=lambda r, t, rep: seen.append((r, t)))
    assert len(reports) == 6 and len(seen) == 6
    for report in reports.values():
        assert report.checked is False
        assert "network down" in report.error
