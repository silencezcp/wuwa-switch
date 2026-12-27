"""官方启动器高清动态背景（移植自原版 C# 的 BackgroundAnimation / BackgroundMedia）。

官方 index.json → config.functionCode.background → background/<code>/zh-Hans.json
→ backgroundFile（H.264，12 秒无缝循环）。视频经 Windows Media Foundation 解码后，
打包为 WWBG 帧包（2048x1216 @ 12fps 高质量 JPEG 帧），缓存到 <app_root>/bg/current.bin。

应用每次核对官方版本时都会跟随官方背景 feed：官方大版本更新背景后自动下载、转换并
热切换；内置帧包 assets/bg/official-bg.bin 作为首次离线的回退。
"""

from __future__ import annotations

import ctypes
import gzip
import hashlib
import json
import os
import struct
import threading
import time
import urllib.parse
import urllib.request
import uuid
from collections import OrderedDict
from ctypes import POINTER, byref, c_int, c_int64, c_long, c_ubyte, c_uint32, c_uint64, c_void_p, c_wchar_p, wintypes
from dataclasses import dataclass, field
from datetime import datetime

USER_AGENT = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WuWaSwitch/1.0"

FRAME_RATE = 12
FRAME_WIDTH = 2048
FRAME_HEIGHT = 1216
JPEG_QUALITY = 85
# 内置官方背景视频 assets/bg/official-bg.mp4（20261218 版）：首次启动本地转帧包，
# 官方 feed 与内置视频内容一致时无需重新下载，直接使用内置视频生成/复用缓存。
BUILTIN_VIDEO_URL = (
    "https://hw-pcdownload-qcloud.aki-game.net/launcher/game/50009/G153/google/assets/background/"
    "20261218/21ebf09e76a4456ea3eb196486157b51.mp4"
)
EMBEDDED_SOURCE_MD5 = "3d4d196eacf4faf33040f148e656914e"

STATE_SCHEMA = "wuwa-switch-background"

DECISION_SKIP = "skip"
DECISION_UPDATE_URL_ONLY = "update_url_only"
DECISION_USE_EMBEDDED = "use_embedded"
DECISION_CONVERT = "convert"


# --------------------------------------------------------------------------- WWBG 帧包
def encode_pack(frames: list[bytes], width: int, height: int, fps: int) -> bytes:
    if not frames:
        raise ValueError("背景动画没有可写入的帧。")
    if width <= 0 or height <= 0 or fps <= 0:
        raise ValueError("背景动画尺寸或帧率无效。")
    count = len(frames)
    data_start = 28 + count * 12
    total = data_start
    for frame in frames:
        if not frame:
            raise ValueError("背景动画存在空帧。")
        total += len(frame)
    pack = bytearray(total)
    pack[0:4] = b"WWBG"
    struct.pack_into("<iiiii", pack, 4, 1, count, width, height, fps)
    table = 28
    lengths = 28 + count * 8
    offset = data_start
    for i, frame in enumerate(frames):
        struct.pack_into("<q", pack, table + i * 8, offset)
        struct.pack_into("<i", pack, lengths + i * 4, len(frame))
        pack[offset:offset + len(frame)] = frame
        offset += len(frame)
    return bytes(pack)


def _pack_header(pack: bytes | bytearray) -> tuple[int, int, int, int, int]:
    if len(pack) < 28 or bytes(pack[0:4]) != b"WWBG":
        raise ValueError("动图帧资源头无效。")
    version, count, width, height, fps = struct.unpack_from("<iiiii", pack, 4)
    if version != 1 or count <= 0 or width <= 0 or height <= 0 or fps <= 0:
        raise ValueError("动图帧资源参数无效。")
    data_start = 28 + count * 12
    if len(pack) < data_start:
        raise ValueError("动图帧索引超出资源长度。")
    return count, width, height, fps, data_start


def is_valid_pack(pack: bytes | bytearray | None) -> bool:
    if not pack:
        return False
    try:
        count, _w, _h, _fps, data_start = _pack_header(pack)
        for i in range(count):
            offset = struct.unpack_from("<q", pack, 28 + i * 8)[0]
            length = struct.unpack_from("<i", pack, 28 + count * 8 + i * 4)[0]
            if offset < data_start or length <= 0 or offset + length > len(pack):
                return False
        return True
    except Exception:  # noqa: BLE001
        return False


def is_valid_pack_file(path: str) -> bool:
    try:
        if not path or not os.path.isfile(path):
            return False
        size = os.path.getsize(path)
        if size < 28:
            return False
        with open(path, "rb") as handle:
            header = handle.read(28)
            if len(header) != 28 or header[0:4] != b"WWBG":
                return False
            version, count, width, height, fps = struct.unpack_from("<iiiii", header, 4)
            if version != 1 or count <= 0 or width <= 0 or height <= 0 or fps <= 0:
                return False
            data_start = 28 + count * 12
            if size < data_start:
                return False
            table = handle.read(count * 12)
            if len(table) != count * 12:
                return False
            for i in range(count):
                offset = struct.unpack_from("<q", table, i * 8)[0]
                length = struct.unpack_from("<i", table, count * 8 + i * 4)[0]
                if offset < data_start or length <= 0 or offset + length > size:
                    return False
        return True
    except Exception:  # noqa: BLE001
        return False


# --------------------------------------------------------------------------- 官方 feed
@dataclass
class BackgroundFeedConfig:
    enabled: bool = False
    background_file: str = ""
    background_file_type: int = 0
    first_frame_image: str = ""
    slogan: str = ""

    @classmethod
    def parse(cls, text: str) -> "BackgroundFeedConfig":
        if not text or not text.strip():
            raise ValueError("官方背景配置为空。")
        root = json.loads(text)
        if not isinstance(root, dict):
            raise ValueError("官方背景配置无效。")
        return cls(
            enabled=_as_int(root.get("functionSwitch")) != 0,
            background_file=str(root.get("backgroundFile") or "").strip(),
            background_file_type=_as_int(root.get("backgroundFileType")),
            first_frame_image=str(root.get("firstFrameImage") or ""),
            slogan=str(root.get("slogan") or ""),
        )


def _as_int(value) -> int:
    if isinstance(value, bool):
        return int(value)
    try:
        return int(value)
    except (TypeError, ValueError):
        return 0


def is_http_url(url: str) -> bool:
    if not url or not url.strip():
        return False
    value = url.strip().lower()
    return value.startswith("http://") or value.startswith("https://")


def build_config_url(index_url: str, function_code: str, locale: str = "zh-Hans") -> str:
    if not index_url or not index_url.strip() or not function_code or not function_code.strip():
        return ""
    url = index_url.strip()
    query = url.find("?")
    if query >= 0:
        url = url[:query]
    cut = url.rfind("/")
    if cut <= 0:
        return ""
    directory = url[:cut + 1]
    lang = locale.strip() if locale and locale.strip() else "zh-Hans"
    code = urllib.parse.quote(function_code.strip(), safe="")
    return directory + "background/" + code + "/" + lang + ".json"


def extract_video_url(json_text: str) -> str:
    try:
        feed = BackgroundFeedConfig.parse(json_text)
    except Exception:  # noqa: BLE001
        return ""
    if not feed.enabled or not is_http_url(feed.background_file):
        return ""
    return feed.background_file.strip()


def _http_text(url: str, timeout: int = 15) -> str:
    req = urllib.request.Request(url, headers={"Accept": "*/*", "User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        raw = resp.read()
    if raw[:2] == b"\x1f\x8b":
        raw = gzip.decompress(raw)
    return raw.decode("utf-8", "replace")


def download_file(url: str, dest: str, timeout: int = 180, attempts: int = 3) -> None:
    last: Exception | None = None
    for attempt in range(attempts):
        try:
            req = urllib.request.Request(url, headers={"Accept": "*/*", "User-Agent": USER_AGENT})
            with urllib.request.urlopen(req, timeout=timeout) as resp, open(dest, "wb") as out:
                while True:
                    chunk = resp.read(256 * 1024)
                    if not chunk:
                        break
                    out.write(chunk)
            return
        except Exception as exc:  # noqa: BLE001 - 网络抖动时重试
            last = exc
            if attempt + 1 >= attempts:
                break
            time.sleep(1.5 * (attempt + 1))
    raise RuntimeError("下载官方背景失败：" + str(last))


def md5_file(path: str) -> str:
    digest = hashlib.md5()
    with open(path, "rb") as handle:
        while True:
            chunk = handle.read(1024 * 1024)
            if not chunk:
                break
            digest.update(chunk)
    return digest.hexdigest()


# --------------------------------------------------------------------------- 更新状态
@dataclass
class BackgroundUpdateState:
    url: str = ""
    source_md5: str = ""
    source: str = ""
    width: int = 0
    height: int = 0
    count: int = 0
    fps: int = 0
    updated_at: str = ""
    urls: list[str] = field(default_factory=list)

    def knows_url(self, url: str) -> bool:
        if not url or not url.strip():
            return False
        value = url.strip().lower()
        if (self.url or "").strip().lower() == value:
            return True
        return any((known or "").strip().lower() == value for known in self.urls)

    def remember_url(self, url: str) -> None:
        value = (url or "").strip()
        if not value:
            return
        self.url = value
        next_urls = [value]
        for known in self.urls:
            if len(next_urls) >= 8:
                break
            item = (known or "").strip()
            if not item or item.lower() == value.lower():
                continue
            if all(item.lower() != existing.lower() for existing in next_urls):
                next_urls.append(item)
        self.urls = next_urls

    @classmethod
    def load(cls, path: str) -> "BackgroundUpdateState | None":
        if not path or not os.path.isfile(path):
            return None
        try:
            with open(path, "r", encoding="utf-8") as handle:
                root = json.load(handle)
            if not isinstance(root, dict) or root.get("schema") != STATE_SCHEMA:
                return None
            state = cls(
                url=str(root.get("url") or ""),
                source_md5=str(root.get("sourceMd5") or ""),
                source=str(root.get("source") or ""),
                width=_as_int(root.get("width")),
                height=_as_int(root.get("height")),
                count=_as_int(root.get("count")),
                fps=_as_int(root.get("fps")),
                updated_at=str(root.get("updatedAt") or ""),
            )
            urls = root.get("urls")
            if isinstance(urls, list):
                for item in urls:
                    value = str(item or "").strip()
                    if value and value.lower() != state.url.strip().lower() and value not in state.urls:
                        state.urls.append(value)
            if not state.url or not state.source:
                return None
            state.remember_url(state.url)
            return state
        except Exception:  # noqa: BLE001
            return None

    def save(self, path: str) -> None:
        directory = os.path.dirname(path)
        if directory:
            os.makedirs(directory, exist_ok=True)
        self.remember_url(self.url)
        root = {
            "schema": STATE_SCHEMA,
            "version": 1,
            "url": self.url,
            "urls": self.urls,
            "sourceMd5": self.source_md5,
            "source": self.source,
            "width": self.width,
            "height": self.height,
            "count": self.count,
            "fps": self.fps,
            "updatedAt": datetime.now().astimezone().strftime("%Y-%m-%dT%H:%M:%S%z"),
        }
        temp = path + ".tmp"
        with open(temp, "w", encoding="utf-8") as handle:
            json.dump(root, handle, ensure_ascii=False)
        os.replace(temp, path)


@dataclass
class BackgroundUpdateResult:
    changed: bool = False
    source: str = ""
    message: str = ""


def decide(state: BackgroundUpdateState | None, video_url: str, downloaded_md5: str,
           cache_ready: bool, embedded_md5: str) -> str:
    same_url = state is not None and state.knows_url(video_url)
    source = (state.source or "").strip().lower() if state is not None else ""
    state_ready = state is not None and source == "cache" and cache_ready
    if same_url and state_ready:
        return DECISION_SKIP
    same_content = (
        state is not None
        and bool(downloaded_md5)
        and (state.source_md5 or "").strip().lower() == downloaded_md5.strip().lower()
    )
    if same_content and state_ready:
        return DECISION_UPDATE_URL_ONLY
    if downloaded_md5 and embedded_md5 and downloaded_md5.strip().lower() == embedded_md5.strip().lower():
        return DECISION_USE_EMBEDDED
    return DECISION_CONVERT


def resolve_video_url(index) -> str:
    if index is None:
        return ""
    config_url = str(getattr(index, "config_url", "") or "").strip()
    code = str(getattr(index, "background_function_code", "") or "").strip()
    if not config_url or not code:
        return ""
    for locale in ("zh-Hans", "zh-Hant"):
        url = build_config_url(config_url, code, locale)
        if not url:
            continue
        try:
            video = extract_video_url(_http_text(url))
        except Exception:  # noqa: BLE001
            continue
        if video:
            return video
    return ""


# --------------------------------------------------------------------------- 缓存路径
def cache_dir(options) -> str:
    return os.path.join(str(getattr(options, "app_root", "") or "."), "bg")


def pack_path(options) -> str:
    return os.path.join(cache_dir(options), "current.bin")


def state_path(options) -> str:
    return os.path.join(cache_dir(options), "state.json")


def _project_root() -> str:
    return os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def builtin_video_path() -> str:
    return os.path.join(_project_root(), "assets", "bg", "official-bg.mp4")


# --------------------------------------------------------------------------- Windows Media Foundation 解码
class _GUID(ctypes.Structure):
    _fields_ = [
        ("Data1", wintypes.DWORD),
        ("Data2", wintypes.WORD),
        ("Data3", wintypes.WORD),
        ("Data4", c_ubyte * 8),
    ]

    @classmethod
    def parse(cls, text: str) -> "_GUID":
        value = uuid.UUID(text)
        return cls(value.time_low, value.time_mid, value.time_hi_version, (c_ubyte * 8)(*value.bytes[8:]))


_HRESULT = c_long
_HANDLE = c_void_p

_KEY_MAJOR_TYPE = _GUID.parse("48eba18e-f8c9-4687-bf11-0a74c9f96a8f")
_KEY_SUBTYPE = _GUID.parse("f7e34c9a-42e8-4714-b74b-cb29d72c35e5")
_KEY_FRAME_SIZE = _GUID.parse("1652c33d-d6b2-4012-b834-72030849a37d")
_KEY_DEFAULT_STRIDE = _GUID.parse("644b4e48-1e02-4516-b0eb-c01ca9d49ac6")
_VALUE_VIDEO = _GUID.parse("73646976-0000-0010-8000-00aa00389b71")
_VALUE_RGB32 = _GUID.parse("00000016-0000-0010-8000-00aa00389b71")
_KEY_ENABLE_VIDEO_PROCESSING = _GUID.parse("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d")

_MF_VERSION = 0x00020070
_FIRST_VIDEO = 0xFFFFFFFC
_ALL_STREAMS = 0xFFFFFFFE
_FLAG_CURRENT_MEDIA_TYPE_CHANGED = 0x1
_FLAG_END_OF_STREAM = 0x2

# COM 接口方法在 vtable 中的槽位（含 IUnknown 的 QueryInterface/AddRef/Release）。
_SLOT_RELEASE = 2
_SLOT_ATTRIBUTES_GET_UINT32 = 7
_SLOT_ATTRIBUTES_GET_UINT64 = 8
_SLOT_ATTRIBUTES_SET_UINT32 = 21
_SLOT_ATTRIBUTES_SET_UINT64 = 22
_SLOT_ATTRIBUTES_SET_GUID = 24
_SLOT_SAMPLE_GET_BUFFER_COUNT = 39
_SLOT_SAMPLE_GET_BUFFER_BY_INDEX = 40
_SLOT_SAMPLE_CONVERT_TO_CONTIGUOUS_BUFFER = 41
_SLOT_BUFFER_LOCK = 3
_SLOT_BUFFER_UNLOCK = 4
_SLOT_READER_GET_CURRENT_MEDIA_TYPE = 6
_SLOT_READER_SET_CURRENT_MEDIA_TYPE = 7
_SLOT_READER_READ_SAMPLE = 9
_SLOT_READER_SET_STREAM_SELECTION = 4


def _mf_modules():
    try:
        mfplat = ctypes.WinDLL("mfplat")
        mfreadwrite = ctypes.WinDLL("mfreadwrite")
    except OSError as exc:
        raise RuntimeError("Windows 媒体组件不可用：" + str(exc)) from exc
    mfplat.MFStartup.argtypes = [c_uint32, c_uint32]
    mfplat.MFStartup.restype = _HRESULT
    mfplat.MFShutdown.argtypes = []
    mfplat.MFShutdown.restype = _HRESULT
    mfplat.MFCreateAttributes.argtypes = [POINTER(_HANDLE), c_uint32]
    mfplat.MFCreateAttributes.restype = _HRESULT
    mfplat.MFCreateMediaType.argtypes = [POINTER(_HANDLE)]
    mfplat.MFCreateMediaType.restype = _HRESULT
    mfreadwrite.MFCreateSourceReaderFromURL.argtypes = [c_wchar_p, _HANDLE, POINTER(_HANDLE)]
    mfreadwrite.MFCreateSourceReaderFromURL.restype = _HRESULT
    return mfplat, mfreadwrite


def _com_method(ptr, slot: int, restype, *argtypes):
    address = ptr.value if isinstance(ptr, c_void_p) else int(ptr)
    vtable = ctypes.cast(address, POINTER(POINTER(_HANDLE))).contents
    proto = ctypes.WINFUNCTYPE(restype, _HANDLE, *argtypes)
    return proto(vtable[slot])


def _com_release(ptr) -> None:
    if ptr:
        try:
            _com_method(ptr, _SLOT_RELEASE, ctypes.c_ulong)(ptr)
        except Exception:  # noqa: BLE001
            pass


def _mf_check(hr: int, step: str) -> None:
    if hr < 0:
        raise RuntimeError("背景视频解码失败（" + step + "，0x" + format(hr & 0xFFFFFFFF, "08X") + "）。")


def _read_video_geometry(reader) -> tuple[int, int, int]:
    media_type = _HANDLE()
    _mf_check(
        _com_method(reader, _SLOT_READER_GET_CURRENT_MEDIA_TYPE, _HRESULT, c_uint32, POINTER(_HANDLE))(
            reader, _FIRST_VIDEO, byref(media_type)),
        "GetCurrentMediaType",
    )
    try:
        size = c_uint64(0)
        _mf_check(
            _com_method(media_type, _SLOT_ATTRIBUTES_GET_UINT64, _HRESULT, c_void_p, POINTER(c_uint64))(
                media_type, byref(_KEY_FRAME_SIZE), byref(size)),
            "GetUINT64(MT_FRAME_SIZE)",
        )
        width = size.value >> 32
        height = size.value & 0xFFFFFFFF
        stride = width * 4
        raw_stride = c_uint32(0)
        hr = _com_method(media_type, _SLOT_ATTRIBUTES_GET_UINT32, _HRESULT, c_void_p, POINTER(c_uint32))(
            media_type, byref(_KEY_DEFAULT_STRIDE), byref(raw_stride))
        if hr >= 0:
            candidate = ctypes.c_int32(raw_stride.value).value
            if candidate != 0:
                magnitude = abs(candidate)
                if width * 4 <= magnitude <= width * 4 + 4096:
                    stride = candidate
        if width <= 0 or height <= 0:
            raise RuntimeError("背景视频尺寸无效。")
        return width, height, stride
    finally:
        _com_release(media_type)


def _encode_jpeg(image, quality: int) -> bytes:
    from PySide6.QtCore import QBuffer, QIODevice

    buffer = QBuffer()
    if not buffer.open(QIODevice.OpenModeFlag.WriteOnly):
        raise RuntimeError("背景帧缓冲区不可用。")
    try:
        if not image.save(buffer, "JPG", quality):
            raise RuntimeError("背景帧 JPEG 编码失败。")
        data = bytes(buffer.data())
    finally:
        buffer.close()
    if not data:
        raise RuntimeError("背景帧 JPEG 编码为空。")
    return data


def _decode_video_frames(video_path: str, target_width: int, target_height: int, fps: int,
                         progress=None, limit: int = 0) -> list[bytes]:
    """用 Windows Media Foundation 解码 H.264 背景视频并按 fps 抽帧为 JPEG。"""
    if os.name != "nt":
        raise RuntimeError("官方背景转换仅支持 Windows。")
    if not video_path or not os.path.isfile(video_path):
        raise RuntimeError("找不到要转换的官方背景视频。")
    mfplat, mfreadwrite = _mf_modules()
    startup = mfplat.MFStartup(_MF_VERSION, 0)
    _mf_check(startup, "MFStartup")
    attributes = _HANDLE()
    reader = _HANDLE()
    output_type = _HANDLE()
    frames: list[bytes] = []
    try:
        _mf_check(mfplat.MFCreateAttributes(byref(attributes), 2), "MFCreateAttributes")
        _mf_check(
            _com_method(attributes, _SLOT_ATTRIBUTES_SET_UINT32, _HRESULT, c_void_p, c_uint32)(
                attributes, byref(_KEY_ENABLE_VIDEO_PROCESSING), 1),
            "EnableVideoProcessing",
        )
        absolute = os.path.abspath(video_path)
        _mf_check(mfreadwrite.MFCreateSourceReaderFromURL(absolute, attributes, byref(reader)),
                  "MFCreateSourceReaderFromURL")
        _mf_check(
            _com_method(reader, _SLOT_READER_SET_STREAM_SELECTION, _HRESULT, c_uint32, c_int)(
                reader, _ALL_STREAMS, 0),
            "SetStreamSelection(all)",
        )
        _mf_check(
            _com_method(reader, _SLOT_READER_SET_STREAM_SELECTION, _HRESULT, c_uint32, c_int)(
                reader, _FIRST_VIDEO, 1),
            "SetStreamSelection(video)",
        )

        _mf_check(mfplat.MFCreateMediaType(byref(output_type)), "MFCreateMediaType")
        _mf_check(
            _com_method(output_type, _SLOT_ATTRIBUTES_SET_GUID, _HRESULT, c_void_p, c_void_p)(
                output_type, byref(_KEY_MAJOR_TYPE), byref(_VALUE_VIDEO)),
            "SetGUID(MT_MAJOR_TYPE)",
        )
        _mf_check(
            _com_method(output_type, _SLOT_ATTRIBUTES_SET_GUID, _HRESULT, c_void_p, c_void_p)(
                output_type, byref(_KEY_SUBTYPE), byref(_VALUE_RGB32)),
            "SetGUID(MT_SUBTYPE)",
        )
        requested = ((target_width & 0xFFFFFFFF) << 32) | (target_height & 0xFFFFFFFF)
        _mf_check(
            _com_method(output_type, _SLOT_ATTRIBUTES_SET_UINT64, _HRESULT, c_void_p, c_uint64)(
                output_type, byref(_KEY_FRAME_SIZE), requested),
            "SetUINT64(MT_FRAME_SIZE)",
        )
        hr = _com_method(reader, _SLOT_READER_SET_CURRENT_MEDIA_TYPE, _HRESULT, c_uint32, c_void_p, _HANDLE)(
            reader, _FIRST_VIDEO, None, output_type)
        _com_release(output_type)
        output_type = _HANDLE()
        if hr < 0:
            # 部分解码器不接受带缩放的目标类型：先按原生分辨率解码，再在 Qt 中缩放。
            _mf_check(mfplat.MFCreateMediaType(byref(output_type)), "MFCreateMediaType(native)")
            _mf_check(
                _com_method(output_type, _SLOT_ATTRIBUTES_SET_GUID, _HRESULT, c_void_p, c_void_p)(
                    output_type, byref(_KEY_MAJOR_TYPE), byref(_VALUE_VIDEO)),
                "SetGUID(MT_MAJOR_TYPE)",
            )
            _mf_check(
                _com_method(output_type, _SLOT_ATTRIBUTES_SET_GUID, _HRESULT, c_void_p, c_void_p)(
                    output_type, byref(_KEY_SUBTYPE), byref(_VALUE_RGB32)),
                "SetGUID(MT_SUBTYPE)",
            )
            _mf_check(
                _com_method(reader, _SLOT_READER_SET_CURRENT_MEDIA_TYPE, _HRESULT, c_uint32, c_void_p, _HANDLE)(
                    reader, _FIRST_VIDEO, None, output_type),
                "SetCurrentMediaType(native)",
            )
            _com_release(output_type)
            output_type = _HANDLE()

        width, height, stride = _read_video_geometry(reader)
        interval = 10_000_000 // fps
        next_target = -1
        samples = 0
        while True:
            actual_index = c_uint32(0)
            stream_flags = c_uint32(0)
            timestamp = c_int64(0)
            sample = _HANDLE()
            _mf_check(
                _com_method(reader, _SLOT_READER_READ_SAMPLE, _HRESULT, c_uint32, c_uint32,
                            POINTER(c_uint32), POINTER(c_uint32), POINTER(c_int64), POINTER(_HANDLE))(
                    reader, _FIRST_VIDEO, 0, byref(actual_index), byref(stream_flags),
                    byref(timestamp), byref(sample)),
                "ReadSample",
            )
            if (stream_flags.value & _FLAG_END_OF_STREAM) or not sample:
                _com_release(sample)
                break
            try:
                if stream_flags.value & _FLAG_CURRENT_MEDIA_TYPE_CHANGED:
                    width, height, stride = _read_video_geometry(reader)
                # 某些 MP4 轨道的首个样本带少量编辑列表偏移：以首个时间戳为采样网格原点。
                if next_target < 0:
                    next_target = timestamp.value
                if timestamp.value >= next_target:
                    jpeg = _capture_frame(sample, width, height, stride, target_width, target_height)
                    if jpeg:
                        frames.append(jpeg)
                        if progress is not None and len(frames) % 12 == 0:
                            progress("正在生成背景帧 " + str(len(frames)) + "…")
                        if limit and len(frames) >= limit:
                            break
                    next_target += interval
                    while next_target <= timestamp.value:
                        next_target += interval
            finally:
                _com_release(sample)
            samples += 1
            if samples > 100000:
                break
        if not frames:
            raise RuntimeError("背景视频中没有解码出任何画面。")
        return frames
    finally:
        _com_release(output_type)
        _com_release(reader)
        _com_release(attributes)
        try:
            mfplat.MFShutdown()
        except Exception:  # noqa: BLE001
            pass


def _capture_frame(sample, width: int, height: int, stride: int,
                   target_width: int, target_height: int) -> bytes | None:
    from PySide6.QtCore import Qt
    from PySide6.QtGui import QImage

    buffer = _HANDLE()
    convert_hr = _com_method(sample, _SLOT_SAMPLE_CONVERT_TO_CONTIGUOUS_BUFFER, _HRESULT, POINTER(_HANDLE))(
        sample, byref(buffer))
    if convert_hr < 0:
        buffer = _HANDLE()
        _com_method(sample, _SLOT_SAMPLE_GET_BUFFER_BY_INDEX, _HRESULT, c_uint32, POINTER(_HANDLE))(
            sample, 0, byref(buffer))
        if not buffer:
            raise RuntimeError("背景视频解码失败（无法取得样本缓冲）。")
    try:
        pointer = _HANDLE()
        max_length = c_uint32(0)
        current_length = c_uint32(0)
        _mf_check(
            _com_method(buffer, _SLOT_BUFFER_LOCK, _HRESULT, POINTER(_HANDLE), POINTER(c_uint32), POINTER(c_uint32))(
                buffer, byref(pointer), byref(max_length), byref(current_length)),
            "Lock",
        )
        try:
            base = pointer.value or 0
            abs_stride = abs(stride)
            if abs_stride * height > current_length.value + abs_stride:
                stride = width * 4
                abs_stride = stride
            row_bytes = min(width * 4, abs_stride)
            if stride >= 0 and row_bytes == width * 4:
                raw = ctypes.string_at(base, row_bytes * height)
            else:
                chunks = []
                for y in range(height):
                    source_offset = (y * abs_stride) if stride >= 0 else ((height - 1 - y) * abs_stride)
                    chunks.append(ctypes.string_at(base + source_offset, row_bytes))
                raw = b"".join(chunks)
        finally:
            try:
                _com_method(buffer, _SLOT_BUFFER_UNLOCK, _HRESULT)(buffer)
            except Exception:  # noqa: BLE001
                pass
    finally:
        _com_release(buffer)

    image = QImage(raw, width, height, width * 4, QImage.Format.Format_RGB32)
    if image.isNull():
        raise RuntimeError("背景视频帧无法转换为图像。")
    if width != target_width or height != target_height:
        image = image.scaled(target_width, target_height, Qt.AspectRatioMode.IgnoreAspectRatio,
                             Qt.TransformationMode.SmoothTransformation)
    return _encode_jpeg(image, JPEG_QUALITY)


def build_pack_from_video(video_path: str, width: int = FRAME_WIDTH, height: int = FRAME_HEIGHT,
                          fps: int = FRAME_RATE, progress=None) -> bytes:
    frames = _decode_video_frames(video_path, width, height, fps, progress=progress)
    pack = encode_pack(frames, width, height, fps)
    if not is_valid_pack(pack):
        raise RuntimeError("生成的背景帧包无效。")
    return pack


# --------------------------------------------------------------------------- 自动更新
def _convert_into_cache(video_path: str, options, video_url: str, digest: str, emit) -> int:
    """把视频转为 WWBG 帧包写入 current.bin 并保存状态，返回帧数。"""
    pack = pack_path(options)
    temp_pack = os.path.join(cache_dir(options), "current.tmp")
    emit("正在转换官方背景动画…")
    built = build_pack_from_video(
        video_path, FRAME_WIDTH, FRAME_HEIGHT, FRAME_RATE,
        progress=lambda message: emit(message),
    )
    with open(temp_pack, "wb") as handle:
        handle.write(built)
    os.replace(temp_pack, pack)
    count = struct.unpack_from("<i", built, 8)[0]
    applied = BackgroundUpdateState(
        url=video_url,
        source_md5=digest,
        source="cache",
        width=FRAME_WIDTH,
        height=FRAME_HEIGHT,
        count=count,
        fps=FRAME_RATE,
    )
    applied.remember_url(video_url)
    applied.save(state_path(options))
    emit("已切换官方背景动画（" + str(count) + " 帧）")
    return count


def refresh(options, index, log=None) -> BackgroundUpdateResult:
    """跟随官方背景 feed：官方大版本换背景后下载视频、转帧包并替换缓存。"""
    def emit(message: str) -> None:
        if log is not None:
            try:
                log(message)
            except Exception:  # noqa: BLE001
                pass

    result = BackgroundUpdateResult()
    if options is None:
        return result
    video_url = resolve_video_url(index)
    if not video_url:
        result.message = "未获取到官方背景配置"
        return result

    directory = cache_dir(options)
    pack = pack_path(options)
    state_file = state_path(options)
    state = BackgroundUpdateState.load(state_file)
    source = (state.source or "").strip().lower() if state is not None else ""
    cache_ready = state is not None and source == "cache" and is_valid_pack_file(pack)
    if state is not None and state.knows_url(video_url) and cache_ready:
        result.source = state.source
        result.message = "背景已是最新"
        return result

    os.makedirs(directory, exist_ok=True)
    video_path = os.path.join(directory, "source.tmp")
    temp_pack = os.path.join(directory, "current.tmp")
    for stale in (video_path, temp_pack):
        try:
            if os.path.isfile(stale):
                os.remove(stale)
        except OSError:
            pass
    try:
        emit("发现官方背景配置：" + video_url)
        download_file(video_url, video_path)
        digest = md5_file(video_path)
        decision = decide(state, video_url, digest, cache_ready, EMBEDDED_SOURCE_MD5)
        if decision == DECISION_SKIP:
            result.source = state.source if state is not None else ""
            return result
        if decision == DECISION_UPDATE_URL_ONLY:
            state.remember_url(video_url)
            state.save(state_file)
            result.source = state.source
            result.message = "背景内容未变，只更新来源地址"
            return result

        convert_source = video_path
        if decision == DECISION_USE_EMBEDDED:
            # 官方视频与内置视频内容一致：直接用内置视频转换，省去重复下载
            builtin = builtin_video_path()
            try:
                if os.path.isfile(builtin) and md5_file(builtin).lower() == digest.lower():
                    convert_source = builtin
            except OSError:
                pass
        _convert_into_cache(convert_source, options, video_url, digest, emit)
        result.changed = True
        result.source = "cache"
        result.message = "已切换新版官方背景动画"
        return result
    finally:
        for temp in (video_path, temp_pack):
            try:
                if os.path.isfile(temp):
                    os.remove(temp)
            except OSError:
                pass


def prepare_builtin(options, progress=None) -> BackgroundUpdateResult:
    """首次运行没有缓存时，用内置官方背景视频在本地生成高清动画帧包（无需联网）。"""
    result = BackgroundUpdateResult()
    if options is None:
        return result
    pack = pack_path(options)
    if is_valid_pack_file(pack):
        result.source = "cache"
        result.message = "背景缓存已就绪"
        return result
    video = builtin_video_path()
    if not os.path.isfile(video):
        result.message = "未找到内置官方背景视频"
        return result
    directory = cache_dir(options)
    os.makedirs(directory, exist_ok=True)
    temp_pack = os.path.join(directory, "current.tmp")

    def emit(message: str) -> None:
        if progress is not None:
            try:
                progress(message)
            except Exception:  # noqa: BLE001
                pass

    try:
        emit("正在生成官方高清背景动画…")
        built = build_pack_from_video(
            video, FRAME_WIDTH, FRAME_HEIGHT, FRAME_RATE,
            progress=lambda message: emit(message),
        )
        with open(temp_pack, "wb") as handle:
            handle.write(built)
        os.replace(temp_pack, pack)
        digest = md5_file(video)
        count = struct.unpack_from("<i", built, 8)[0]
        state = BackgroundUpdateState(
            url=BUILTIN_VIDEO_URL,
            source_md5=digest,
            source="cache",
            width=FRAME_WIDTH,
            height=FRAME_HEIGHT,
            count=count,
            fps=FRAME_RATE,
        )
        state.remember_url(BUILTIN_VIDEO_URL)
        state.save(state_path(options))
        result.changed = True
        result.source = "cache"
        result.message = "已生成内置官方背景动画"
        emit(result.message + "（" + str(count) + " 帧）")
        return result
    finally:
        try:
            if os.path.isfile(temp_pack):
                os.remove(temp_pack)
        except OSError:
            pass


# --------------------------------------------------------------------------- 动画播放
class BackgroundAnimation:
    """WWBG 帧包播放器：按需解码当前帧，后台预取下一帧，12 帧 LRU 缓存。"""

    CACHE_LIMIT = 12

    def __init__(self, pack: bytes):
        if not pack:
            raise ValueError("动图帧资源为空。")
        count, width, height, fps, data_start = _pack_header(pack)
        offsets: list[int] = []
        lengths: list[int] = []
        for i in range(count):
            offset = struct.unpack_from("<q", pack, 28 + i * 8)[0]
            length = struct.unpack_from("<i", pack, 28 + count * 8 + i * 4)[0]
            if offset < data_start or length <= 0 or offset + length > len(pack):
                raise ValueError("动图帧索引损坏。")
            offsets.append(offset)
            lengths.append(length)
        self._pack = pack
        self._offsets = offsets
        self._lengths = lengths
        self._count = count
        self._width = width
        self._height = height
        self._fps = fps
        self._lock = threading.Lock()
        self._cache: "OrderedDict[int, object]" = OrderedDict()
        self._active = (-1, -1)
        self._want = (-1, -1)
        self._wake = threading.Event()
        self._stop = False
        self._disposed = False
        self._origin: float | None = None
        self._worker: threading.Thread | None = None

    @property
    def frame_count(self) -> int:
        return self._count

    @property
    def fps(self) -> int:
        return self._fps

    @property
    def width(self) -> int:
        return self._width

    @property
    def height(self) -> int:
        return self._height

    @classmethod
    def from_file(cls, path: str) -> "BackgroundAnimation | None":
        try:
            if not path or not os.path.isfile(path):
                return None
            with open(path, "rb") as handle:
                data = handle.read()
            return cls(data)
        except Exception:  # noqa: BLE001
            return None

    @classmethod
    def from_bytes(cls, data: bytes) -> "BackgroundAnimation | None":
        try:
            return cls(data)
        except Exception:  # noqa: BLE001
            return None

    def _decode(self, index: int):
        from PySide6.QtGui import QImage

        try:
            offset = self._offsets[index]
            length = self._lengths[index]
            image = QImage.fromData(self._pack[offset:offset + length], "JPG")
            if image.isNull():
                return None
            return image
        except Exception:  # noqa: BLE001
            return None

    def _trim_locked(self) -> None:
        while len(self._cache) > self.CACHE_LIMIT:
            victim = next(iter(self._cache))
            if victim in self._active:
                if all(key in self._active for key in self._cache):
                    break
                self._cache.move_to_end(victim)
                continue
            self._cache.pop(victim, None)

    def _get_frame_locked(self, index: int):
        cached = self._cache.get(index)
        if cached is not None:
            self._cache.move_to_end(index)
            return cached
        image = self._decode(index)
        if image is None:
            return None
        self._cache[index] = image
        self._trim_locked()
        return image

    def _decode_into(self, index: int) -> None:
        if index < 0 or index >= self._count:
            return
        with self._lock:
            if self._disposed or index in self._cache:
                return
        image = self._decode(index)
        if image is None:
            return
        with self._lock:
            if self._disposed or index in self._cache:
                return
            self._cache[index] = image
            self._trim_locked()

    def _ensure_worker(self) -> None:
        if self._worker is not None:
            return
        self._worker = threading.Thread(target=self._worker_loop, name="WuWaSwitch.BackgroundPrefetch", daemon=True)
        self._worker.start()

    def _worker_loop(self) -> None:
        while True:
            self._wake.wait(0.4)
            self._wake.clear()
            if self._stop:
                return
            with self._lock:
                if self._disposed:
                    return
                want_a, want_b = self._want
            self._decode_into(want_a)
            self._decode_into(want_b)

    def _cover_source(self, dest_aspect: float):
        from PySide6.QtCore import QRectF

        frame_aspect = self._width / self._height
        if frame_aspect > dest_aspect:
            width = self._height * dest_aspect
            return QRectF((self._width - width) / 2.0, 0.0, width, float(self._height))
        height = self._width / dest_aspect
        return QRectF(0.0, (self._height - height) / 2.0, float(self._width), height)

    def draw(self, painter, dest, now: float) -> None:
        """在 dest（QRectF）按 cover 方式绘制当前帧（原版 12fps 无缝循环）。"""
        if self._disposed or self._count <= 0:
            return
        dest_width = dest.width()
        dest_height = dest.height()
        if dest_width <= 0 or dest_height <= 0:
            return
        if self._origin is None:
            self._origin = now
        position = (now - self._origin) * self._fps
        if position < 0:
            position = 0.0
        index = int(position) % self._count
        following = (index + 1) % self._count
        source = self._cover_source(dest_width / dest_height)
        with self._lock:
            if self._disposed:
                return
            self._active = (index, following)
            frame = self._get_frame_locked(index)
        if frame is not None:
            painter.drawImage(dest, frame, source)
        with self._lock:
            self._want = (following, (following + 1) % self._count)
        if self._worker is None:
            self._ensure_worker()
        self._wake.set()

    def dispose(self) -> None:
        if self._disposed:
            return
        self._disposed = True
        self._stop = True
        self._wake.set()
        with self._lock:
            self._cache.clear()


def load_animation_file(path: str) -> BackgroundAnimation | None:
    return BackgroundAnimation.from_file(path)


def load_default_animation(options=None) -> BackgroundAnimation | None:
    """加载自动更新/首次生成写入的缓存帧包；没有或损坏时返回 None（回退静态背景）。"""
    if options is None:
        try:
            from .core import ManagerOptions

            options = ManagerOptions.defaults()
        except Exception:  # noqa: BLE001
            options = None
    if options is None:
        return None
    return BackgroundAnimation.from_file(pack_path(options))
