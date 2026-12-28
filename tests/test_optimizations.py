"""下载断点续传、后台动画暂停与日志滚动测试。"""

from __future__ import annotations

import hashlib
import os
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from types import SimpleNamespace

import pytest


class _RangeHandler(BaseHTTPRequestHandler):
    def log_message(self, *args):  # noqa: D401 - 静默测试服务
        return

    def do_GET(self):  # noqa: N802
        srv = self.server
        srv.requests.append(dict(self.headers))
        rng = self.headers.get("Range")
        start = 0
        if srv.support_range and rng and rng.startswith("bytes="):
            start = int(rng[len("bytes="):].split("-")[0])
        body = srv.payload[start:]
        if srv.support_range and start > 0:
            self.send_response(206)
            self.send_header("Content-Range", "bytes {}-{}/{}".format(start, len(srv.payload) - 1, len(srv.payload)))
        else:
            self.send_response(200)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        if srv.cut_first and len(srv.requests) == 1 and start == 0:
            self.wfile.write(body[:1000])
            self.wfile.flush()
            self.close_connection = True
            return
        self.wfile.write(body)


def _serve(payload: bytes, *, support_range: bool = True, cut_first: bool = False):
    server = ThreadingHTTPServer(("127.0.0.1", 0), _RangeHandler)
    server.payload = payload
    server.support_range = support_range
    server.cut_first = cut_first
    server.requests = []
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    return server


def _item(tmp_path, payload: bytes, url: str):
    from wuwa_switch.predownload import DownloadItem, ManifestEntry

    entry = ManifestEntry(dest="Client/Content/HD/a.bin", md5=hashlib.md5(payload).hexdigest(), size=len(payload))
    return DownloadItem(entry=entry, url=url, local_path=str(tmp_path / "out" / "a.bin"), reason="missing")


def _run(item):
    from wuwa_switch.predownload import DownloadResult, _download_one

    result = DownloadResult()
    completed = [0]
    _download_one(item, [0], {}, [0], completed, result, threading.Lock(), None)
    return result, completed[0]


def test_download_resumes_from_partial_temp_file(tmp_path):
    payload = (b"0123456789abcdef" * 512)
    server = _serve(payload)
    try:
        item = _item(tmp_path, payload, "http://127.0.0.1:{}/a.bin".format(server.server_address[1]))
        tmp = item.local_path + ".temp"
        os.makedirs(os.path.dirname(tmp), exist_ok=True)
        with open(tmp, "wb") as handle:
            handle.write(payload[:3000])
        result, completed = _run(item)
    finally:
        server.shutdown()
        server.server_close()

    assert result.downloaded == 1 and result.failed == 0 and completed == 1
    assert open(item.local_path, "rb").read() == payload
    assert not os.path.exists(tmp)
    assert server.requests[0].get("Range") == "bytes=3000-"


def test_download_falls_back_when_server_ignores_range(tmp_path):
    payload = b"abcdefghij" * 600
    server = _serve(payload, support_range=False)
    try:
        item = _item(tmp_path, payload, "http://127.0.0.1:{}/a.bin".format(server.server_address[1]))
        tmp = item.local_path + ".temp"
        os.makedirs(os.path.dirname(tmp), exist_ok=True)
        with open(tmp, "wb") as handle:
            handle.write(payload[:2000])
        result, _completed = _run(item)
    finally:
        server.shutdown()
        server.server_close()

    assert result.downloaded == 1 and result.failed == 0
    assert open(item.local_path, "rb").read() == payload
    assert server.requests[0].get("Range") == "bytes=2000-"


def test_download_retries_with_resume_after_interruption(tmp_path):
    payload = b"xyz-" * 2000
    server = _serve(payload, support_range=True, cut_first=True)
    try:
        item = _item(tmp_path, payload, "http://127.0.0.1:{}/a.bin".format(server.server_address[1]))
        result, _completed = _run(item)
    finally:
        server.shutdown()
        server.server_close()

    assert result.downloaded == 1 and result.failed == 0
    assert open(item.local_path, "rb").read() == payload
    assert len(server.requests) == 2
    assert "Range" not in server.requests[0]
    assert server.requests[1].get("Range") == "bytes=1000-"


def test_sync_anim_timer_pauses_when_minimized_or_hidden():
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    pytest.importorskip("PySide6")
    from wuwa_switch.ui.main_window import MainWindow

    class FakeAnim:
        def __init__(self):
            self.active = True
            self.starts = 0
            self.stops = 0

        def isActive(self):  # noqa: N802
            return self.active

        def start(self):
            self.active = True
            self.starts += 1

        def stop(self):
            self.active = False
            self.stops += 1

    class FakeWin:
        visible = True
        minimized = False

        def __init__(self):
            self._anim = FakeAnim()
            self._poll = FakeAnim()
            self._status = None

        def isVisible(self):  # noqa: N802
            return self.visible

        def isMinimized(self):  # noqa: N802
            return self.minimized

    win = FakeWin()
    MainWindow._sync_anim_timer(win)
    assert win._anim.active and win._poll.active

    win.minimized = True
    MainWindow._sync_anim_timer(win)
    assert not win._anim.active and win._anim.stops == 1
    assert not win._poll.active and win._poll.stops == 1

    win.minimized = False
    MainWindow._sync_anim_timer(win)
    assert win._anim.active and win._anim.starts == 1
    assert win._poll.active and win._poll.starts == 1

    win.visible = False
    MainWindow._sync_anim_timer(win)
    assert not win._anim.active and win._anim.stops == 2
    assert not win._poll.active and win._poll.stops == 2


def test_manager_log_rotates_at_size_limit(tmp_path):
    from wuwa_switch.core import Manager

    log_file = tmp_path / "logs" / "manager.log"
    log_file.parent.mkdir(parents=True)
    log_file.write_text("x" * 256, encoding="utf-8")

    manager = object.__new__(Manager)
    manager._options = SimpleNamespace(log_file=str(log_file))
    manager._LOG_ROTATE_BYTES = 128
    manager.log("rotate me")

    rotated = tmp_path / "logs" / "manager.log.1"
    assert rotated.read_text(encoding="utf-8") == "x" * 256
    current = log_file.read_text(encoding="utf-8")
    assert "rotate me" in current and "xxxx" not in current

    manager.log("second line")
    assert rotated.read_text(encoding="utf-8") == "x" * 256
    assert "second line" in log_file.read_text(encoding="utf-8")
