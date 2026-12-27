"""官方背景动画：帧包编解码、官方 feed 解析与自动更新决策回归测试。"""

from __future__ import annotations

import json
from pathlib import Path
from types import SimpleNamespace

from wuwa_switch import background as bg
from wuwa_switch import gameupdate


def _fake_pack(frames: int = 2) -> bytes:
    return bg.encode_pack([b"\xff\xd8fake" + bytes([i]) + b"\xff\xd9" for i in range(frames)], 32, 24, 12)


def test_pack_roundtrip_and_validation(tmp_path):
    pack = _fake_pack(3)
    assert pack[:4] == b"WWBG"
    assert bg.is_valid_pack(pack)
    path = tmp_path / "pack.bin"
    path.write_bytes(pack)
    assert bg.is_valid_pack_file(str(path))

    # 损坏的索引、头部和缺失文件都应判定无效
    broken = bytearray(pack)
    broken[28] = 0xFF
    broken[29] = 0xFF
    assert not bg.is_valid_pack(bytes(broken))
    broken_path = tmp_path / "broken.bin"
    broken_path.write_bytes(bytes(broken))
    assert not bg.is_valid_pack_file(str(broken_path))
    assert not bg.is_valid_pack_file(str(tmp_path / "missing.bin"))
    assert not bg.is_valid_pack(b"not a background")


def test_build_config_url():
    assert bg.build_config_url(
        "https://cdn.example/game/G153/official/index.json?t=1",
        "55e70d83ec9d454ebb8d06e0cc2fc29c",
    ) == "https://cdn.example/game/G153/official/background/55e70d83ec9d454ebb8d06e0cc2fc29c/zh-Hans.json"
    assert bg.build_config_url(
        "https://cdn.example/index.json", "abc", "zh-Hant",
    ).endswith("/background/abc/zh-Hant.json")
    assert bg.build_config_url("", "abc") == ""
    assert bg.build_config_url("https://cdn.example/index.json", "") == ""


def test_feed_config_and_video_url():
    feed = {
        "functionSwitch": 1,
        "backgroundFile": "https://cdn.example/bg.mp4",
        "backgroundFileType": 2,
        "firstFrameImage": "https://cdn.example/first.webp",
        "slogan": "https://cdn.example/slogan.png",
    }
    parsed = bg.BackgroundFeedConfig.parse(json.dumps(feed))
    assert parsed.enabled and parsed.background_file == "https://cdn.example/bg.mp4"
    assert bg.extract_video_url(json.dumps(feed)) == "https://cdn.example/bg.mp4"
    assert bg.extract_video_url(json.dumps({**feed, "functionSwitch": 0})) == ""
    assert bg.extract_video_url(json.dumps({**feed, "backgroundFile": "file:///C:/a.mp4"})) == ""
    assert bg.extract_video_url("not json") == ""


def test_parse_index_background_code():
    raw = json.dumps({
        "config": {
            "predownloadSwitch": 1,
            "functionCode": {"background": "05191d37fc48463db6324b78996f7459"},
        },
        "resourcePacks": {},
    })
    index = gameupdate.parse_index(raw, "https://cdn.example/official/index.json")
    assert index.background_function_code == "05191d37fc48463db6324b78996f7459"
    assert index.config_url == "https://cdn.example/official/index.json"


def test_state_roundtrip_and_known_urls(tmp_path):
    state_file = tmp_path / "state.json"
    state = bg.BackgroundUpdateState(
        source_md5="aaaa", source="cache", width=2048, height=1216, count=144, fps=12,
    )
    for i in range(12):
        state.remember_url("https://cdn.example/old-{}.mp4".format(i))
    state.remember_url("https://cdn.example/new.mp4")
    state.save(str(state_file))
    loaded = bg.BackgroundUpdateState.load(str(state_file))
    assert loaded is not None
    assert loaded.knows_url("https://cdn.example/new.mp4")
    assert loaded.knows_url("https://cdn.example/old-11.mp4")
    assert not loaded.knows_url("https://cdn.example/old-0.mp4")
    assert len(loaded.urls) == 8
    assert loaded.count == 144 and loaded.source == "cache"
    assert bg.BackgroundUpdateState.load(str(tmp_path / "missing.json")) is None


def test_decide_matrix():
    state = bg.BackgroundUpdateState(
        url="https://cdn.example/old.mp4", source_md5="aaaa", source="cache",
    )
    # 相同 URL 且缓存有效 → 跳过
    assert bg.decide(state, "https://cdn.example/old.mp4", "dddd", True, "bbbb") == bg.DECISION_SKIP
    # 新 URL 但内容相同 → 只更新来源
    assert bg.decide(state, "https://cdn.example/new.mp4", "aaaa", True, "bbbb") == bg.DECISION_UPDATE_URL_ONLY
    # 内容等于内置版本 → 复用内置
    assert bg.decide(state, "https://cdn.example/new.mp4", "bbbb", True, "bbbb") == bg.DECISION_USE_EMBEDDED
    # 全新内容 → 下载转换
    assert bg.decide(state, "https://cdn.example/new.mp4", "cccc", True, "bbbb") == bg.DECISION_CONVERT
    # 缓存缺失时同样需要转换
    assert bg.decide(state, "https://cdn.example/old.mp4", "cccc", False, "bbbb") == bg.DECISION_CONVERT


def _simulate_refresh(monkeypatch, tmp_path, *, downloaded_md5: str, embedded_md5: str,
                      url: str = "https://cdn.example/bg.mp4"):
    video = tmp_path / "download.mp4"
    video.write_bytes(b"video-" + downloaded_md5.encode())
    builtin = tmp_path / "builtin.mp4"
    builtin.write_bytes(b"video-" + embedded_md5.encode())

    monkeypatch.setattr(bg, "resolve_video_url", lambda _index: url)
    monkeypatch.setattr(bg, "download_file", lambda _url, dest, **kwargs: video.write_bytes(video.read_bytes()))
    monkeypatch.setattr(bg, "builtin_video_path", lambda: str(builtin))
    monkeypatch.setattr(bg, "EMBEDDED_SOURCE_MD5", embedded_md5)
    monkeypatch.setattr(bg, "md5_file", lambda path: embedded_md5 if Path(path) == builtin else downloaded_md5)
    patched = _fake_pack(4)
    converted = []
    monkeypatch.setattr(bg, "build_pack_from_video", lambda path, *_a, **_k: (converted.append(path), patched)[1])
    options = SimpleNamespace(app_root=str(tmp_path / "app"))
    result = bg.refresh(options, object())
    return result, options, converted


def test_refresh_embedded_then_convert(monkeypatch, tmp_path):
    # 首次：官方视频 MD5 与内置视频一致 → 直接用内置视频转帧包并写入缓存
    result, options, converted = _simulate_refresh(
        monkeypatch, tmp_path, downloaded_md5="bbbb", embedded_md5="bbbb",
    )
    assert result.changed is True
    assert result.source == "cache"
    assert converted == [str(tmp_path / "builtin.mp4")]
    pack_file = tmp_path / "app" / "bg" / "current.bin"
    assert pack_file.is_file() and bg.is_valid_pack_file(str(pack_file))
    state = json.loads((tmp_path / "app" / "bg" / "state.json").read_text(encoding="utf-8"))
    assert state["source"] == "cache" and state["count"] == 4
    assert state["url"] == "https://cdn.example/bg.mp4"

    # 相同 URL 且缓存有效 → 直接跳过
    again, _, _ = _simulate_refresh(monkeypatch, tmp_path, downloaded_md5="bbbb", embedded_md5="bbbb")
    assert again.changed is False
    assert again.message == "背景已是最新"

    # 模拟官方换新视频：URL 与内容都变化 → 用下载的视频转换并替换缓存
    result2, _, converted2 = _simulate_refresh(
        monkeypatch, tmp_path, downloaded_md5="cccc", embedded_md5="bbbb",
        url="https://cdn.example/bg2.mp4",
    )
    assert result2.changed is True
    assert len(converted2) == 1 and converted2[0].endswith("source.tmp")
    state2 = json.loads((tmp_path / "app" / "bg" / "state.json").read_text(encoding="utf-8"))
    assert state2["source"] == "cache" and state2["sourceMd5"] == "cccc"
    assert "https://cdn.example/bg2.mp4" in state2["urls"]

    # 新缓存就绪后再次刷新同一 URL → 跳过
    result3, _, _ = _simulate_refresh(
        monkeypatch, tmp_path, downloaded_md5="cccc", embedded_md5="bbbb",
        url="https://cdn.example/bg2.mp4",
    )
    assert result3.changed is False
    assert result3.message == "背景已是最新"


def test_refresh_update_url_only(monkeypatch, tmp_path):
    app = tmp_path / "app"
    (app / "bg").mkdir(parents=True)
    (app / "bg" / "current.bin").write_bytes(_fake_pack(4))
    state = bg.BackgroundUpdateState(
        url="https://cdn.example/old.mp4", source_md5="aaaa", source="cache",
        width=2048, height=1216, count=4, fps=12,
    )
    state.remember_url("https://cdn.example/old.mp4")
    state.save(str(app / "bg" / "state.json"))
    options = SimpleNamespace(app_root=str(app))

    monkeypatch.setattr(bg, "md5_file", lambda _path: "aaaa")
    monkeypatch.setattr(bg, "resolve_video_url", lambda _index: "https://cdn.example/new.mp4")
    monkeypatch.setattr(bg, "download_file", lambda _url, dest, **kw: open(dest, "wb").write(b"video"))
    converted = []
    monkeypatch.setattr(bg, "build_pack_from_video", lambda *a, **k: converted.append(a) or b"")

    out = bg.refresh(options, object())
    assert out.message == "背景内容未变，只更新来源地址"
    assert out.changed is False
    assert converted == []
    saved = json.loads((app / "bg" / "state.json").read_text(encoding="utf-8"))
    assert "https://cdn.example/new.mp4" in saved["urls"]


def test_prepare_builtin(monkeypatch, tmp_path):
    builtin = tmp_path / "builtin.mp4"
    builtin.write_bytes(b"builtin-video")
    options = SimpleNamespace(app_root=str(tmp_path / "app"))
    monkeypatch.setattr(bg, "builtin_video_path", lambda: str(builtin))
    monkeypatch.setattr(bg, "md5_file", lambda _path: "eeee")
    monkeypatch.setattr(bg, "build_pack_from_video", lambda *_a, **_k: _fake_pack(3))
    messages = []

    result = bg.prepare_builtin(options, progress=messages.append)
    assert result.changed is True and result.source == "cache"
    pack_file = tmp_path / "app" / "bg" / "current.bin"
    assert bg.is_valid_pack_file(str(pack_file))
    assert any("帧" in message for message in messages)
    state = json.loads((tmp_path / "app" / "bg" / "state.json").read_text(encoding="utf-8"))
    assert state["source"] == "cache" and state["count"] == 3
    assert state["url"] == bg.BUILTIN_VIDEO_URL and state["sourceMd5"] == "eeee"

    # 缓存已就绪时不再重复转换
    called = []
    monkeypatch.setattr(bg, "build_pack_from_video", lambda *a, **k: called.append(1) or b"")
    again = bg.prepare_builtin(options)
    assert again.changed is False
    assert called == []

    # 内置视频缺失且无缓存 → 不生成
    (tmp_path / "app" / "bg" / "current.bin").unlink()
    monkeypatch.setattr(bg, "builtin_video_path", lambda: str(tmp_path / "missing.mp4"))
    missing = bg.prepare_builtin(options)
    assert missing.changed is False
    assert not (tmp_path / "app" / "bg" / "current.bin").exists()


def test_animation_draws_frames():
    from PySide6.QtCore import QBuffer, QIODevice, QRectF
    from PySide6.QtGui import QColor, QImage, QPainter

    frames = []
    for color in (QColor(255, 0, 0), QColor(0, 255, 0)):
        image = QImage(32, 24, QImage.Format.Format_RGB32)
        image.fill(color)
        board = QBuffer()
        board.open(QIODevice.OpenModeFlag.WriteOnly)
        image.save(board, "JPG", 90)
        frames.append(bytes(board.data()))
        board.close()
    pack = bg.encode_pack(frames, 32, 24, 12)

    animation = bg.BackgroundAnimation(pack)
    assert animation.frame_count == 2 and animation.fps == 12
    canvas = QImage(64, 48, QImage.Format.Format_RGB32)
    canvas.fill(QColor(0, 0, 0))
    painter = QPainter(canvas)
    animation.draw(painter, QRectF(0, 0, 64, 48), 0.0)
    painter.end()
    assert canvas.pixelColor(32, 24).red() > 150
    painter = QPainter(canvas)
    animation.draw(painter, QRectF(0, 0, 64, 48), 1.0 / 12.0)
    painter.end()
    assert canvas.pixelColor(32, 24).green() > 100
    animation.dispose()


def test_load_default_animation_reads_cache(tmp_path):
    options = SimpleNamespace(app_root=str(tmp_path / "app"))
    assert bg.load_default_animation(options) is None

    (tmp_path / "app" / "bg").mkdir(parents=True)
    (tmp_path / "app" / "bg" / "current.bin").write_bytes(_fake_pack(5))
    animation = bg.load_default_animation(options)
    assert animation is not None and animation.frame_count == 5
    animation.dispose()

    # 缓存损坏时返回 None，由界面回退静态背景
    (tmp_path / "app" / "bg" / "current.bin").write_bytes(b"broken")
    assert bg.load_default_animation(options) is None
