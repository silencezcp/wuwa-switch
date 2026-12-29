"""工具箱后端：启动/下载偏好、游玩统计、库街区签到与数据中心（角色/深塔/海墟/探索）。

库街区接口协议参考开源项目 McKuro（MIT）与 WutheringWavesTool 的实现：
- 签到/角色列表使用库街区 Android 客户端请求头（token + devCode）；
- 角色数据/深塔/海墟使用数据中心 H5 请求头（b-at 令牌 + WebView UA + Origin）；
- 所有工具数据只保存在本机应用目录。
"""

from __future__ import annotations

import base64
import datetime as dt
import hashlib
import http.client
import json
import os
import re
import shutil
import socket
import struct
import subprocess
import tempfile
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from dataclasses import dataclass, field

from .settings import data_file

TOOLBOX_FILE = "toolbox.json"
PLAYTIME_FILE = "playtime.json"
KURO_ACCOUNTS_FILE = "kuro-accounts.json"

KURO_BASE = "https://api.kurobbs.com"
KURO_WEB_LOGIN_URL = "https://www.kurobbs.com/mc"
PARAM_SERVER_ID = "76402e5b20be2c39f095a152090afddc"
KURO_MOBILE_RE = re.compile(r"^1[3-9]\d{9}$")
KURO_CODE_RE = re.compile(r"^\d{4,8}$")
WEBVIEW_UA = (
    "Mozilla/5.0 (Linux; Android 9; 2509FPN0BC Build/PQ3B.190801.07131748; wv) "
    "AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 "
    "Chrome/91.0.4472.114 Safari/537.36 Kuro/3.1.2 KuroGameBox/3.1.2"
)
BROWSER_UA = (
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
    "(KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36"
)


class ToolboxException(Exception):
    pass


class KuroException(ToolboxException):
    pass


def default_app_root() -> str:
    return os.environ.get("WUWA_SWITCH_HOME") or r"E:\WuWa Switch"


def _atomic_write_json(path: str, data) -> None:
    os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8", newline="") as fh:
        json.dump(data, fh, ensure_ascii=False, separators=(",", ":"))
    os.replace(tmp, path)


# --------------------------------------------------------------------------- 启动参数与偏好
@dataclass
class ToolboxSettings:
    use_dx11: bool = False
    extra_launch_args: str = ""
    download_workers: int = 8
    download_limit_mbps: float = 0.0
    auto_sign_enabled: bool = False
    auto_sign_hour: int = 8
    last_auto_sign: str = ""
    notify_game_start: bool = True
    notify_game_stop: bool = True
    notify_season: bool = True
    last_season_notify: str = ""
    minimize_after_launch: str = "none"
    restore_on_game_exit: bool = True
    custom_launch_exe: str = ""

    def __post_init__(self) -> None:
        try:
            self.download_workers = max(1, min(8, int(self.download_workers or 8)))
        except (TypeError, ValueError):
            self.download_workers = 8
        try:
            self.download_limit_mbps = max(0.0, float(self.download_limit_mbps or 0.0))
        except (TypeError, ValueError):
            self.download_limit_mbps = 0.0
        try:
            self.auto_sign_hour = max(0, min(23, int(self.auto_sign_hour if self.auto_sign_hour is not None else 8)))
        except (TypeError, ValueError):
            self.auto_sign_hour = 8
        self.use_dx11 = bool(self.use_dx11)
        self.extra_launch_args = str(self.extra_launch_args or "").strip()
        self.auto_sign_enabled = bool(self.auto_sign_enabled)
        self.last_auto_sign = str(self.last_auto_sign or "")
        self.notify_game_start = bool(self.notify_game_start)
        self.notify_game_stop = bool(self.notify_game_stop)
        self.notify_season = bool(self.notify_season)
        self.last_season_notify = str(self.last_season_notify or "")
        self.minimize_after_launch = str(self.minimize_after_launch or "none").strip().lower()
        if self.minimize_after_launch not in ("none", "taskbar", "tray"):
            self.minimize_after_launch = "none"
        self.restore_on_game_exit = bool(self.restore_on_game_exit)
        self.custom_launch_exe = str(self.custom_launch_exe or "").strip()

    @classmethod
    def load(cls, app_root: str | None = None) -> "ToolboxSettings":
        path = data_file(app_root or default_app_root(), TOOLBOX_FILE)
        try:
            with open(path, "r", encoding="utf-8") as fh:
                root = json.load(fh)
            if isinstance(root, dict):
                return cls(**{k: root[k] for k in cls.__dataclass_fields__ if k in root})
        except Exception:
            pass
        return cls()

    def save(self, app_root: str | None = None) -> None:
        path = data_file(app_root or default_app_root(), TOOLBOX_FILE)
        _atomic_write_json(path, {k: getattr(self, k) for k in self.__dataclass_fields__})

    @property
    def download_limit_bytes(self) -> int:
        return int(self.download_limit_mbps * 1024 * 1024)


def strip_krqlv(extra_arguments: str) -> str:
    """剥离自定义参数里的 -krqlv 项（资源档位由档位设置统一管理）。"""
    text = (extra_arguments or "").strip()
    if not text:
        return ""
    tokens = text.split()
    kept: list[str] = []
    i = 0
    while i < len(tokens):
        token = tokens[i]
        if token.lower().startswith("-krqlv"):
            rest = token[len("-krqlv"):]
            if rest == "":
                # 空格写法：-krqlv hd
                if i + 1 < len(tokens) and not tokens[i + 1].startswith("-"):
                    i += 2
                    continue
            elif rest.startswith("="):
                i += 1
                continue
            else:
                kept.append(token)
                i += 1
                continue
            i += 1
            continue
        kept.append(token)
        i += 1
    return " ".join(kept)


def build_launch_arguments(tier: str, settings: ToolboxSettings | None = None) -> str:
    """组装直接启动游戏的命令行参数，参考 McKuro LaunchArguments。"""
    level = (tier or "hd").strip().lower()
    if level not in ("uhd", "hd", "sd"):
        level = "hd"
    parts = ["-krqlv=" + level]
    if settings is not None and settings.use_dx11:
        parts.append("-dx11")
    extra = strip_krqlv(settings.extra_launch_args if settings is not None else "")
    if extra:
        parts.append(extra)
    return " ".join(parts)


# --------------------------------------------------------------------------- 下载限速
class RateLimiter:
    """所有并发下载共享的令牌桶限速器（bytes_per_second=0 表示不限速）。"""

    def __init__(self, bytes_per_second: int = 0):
        self._limit = max(0, int(bytes_per_second or 0))
        self._lock = threading.Lock()
        self._budget = 0.0
        self._last = time.monotonic()

    def consume(self, count: int, control: "DownloadControl | None" = None) -> None:
        if count <= 0 or self._limit <= 0:
            return
        while True:
            if control is not None:
                control.wait_if_paused()
            with self._lock:
                limit = self._limit
                if limit <= 0:
                    return
                now = time.monotonic()
                self._budget = min(float(max(limit, count)), self._budget + (now - self._last) * limit)
                self._last = now
                if self._budget >= count:
                    self._budget -= count
                    return
                wait = min(0.25, max(0.005, (count - self._budget) / limit))
            time.sleep(wait)


class DownloadControl:
    """下载暂停/继续控制器（线程安全，可同时用于档位下载与预下载）。"""

    def __init__(self) -> None:
        self._resume = threading.Event()
        self._resume.set()

    def pause(self) -> None:
        self._resume.clear()

    def resume(self) -> None:
        self._resume.set()

    def toggle(self) -> bool:
        """切换暂停状态，返回切换后是否为暂停。"""
        if self._resume.is_set():
            self._resume.clear()
            return True
        self._resume.set()
        return False

    @property
    def paused(self) -> bool:
        return not self._resume.is_set()

    def wait_if_paused(self) -> None:
        while not self._resume.is_set():
            self._resume.wait(0.2)


# --------------------------------------------------------------------------- 游玩统计
@dataclass
class PlayTimeStats:
    today_seconds: int = 0
    total_seconds: int = 0
    dates: list[str] = field(default_factory=list)
    last7_seconds: list[int] = field(default_factory=list)
    heat_seconds: list[list[int]] = field(default_factory=list)
    longest_seconds: int = 0
    peak_hour: int = -1
    active_days: int = 0
    recent: list[tuple[int, int, int]] = field(default_factory=list)


def analyze_sessions(sessions: list[dict], now: float | None = None) -> PlayTimeStats:
    now = time.time() if now is None else now
    today = dt.datetime.fromtimestamp(now).date()
    days = [today - dt.timedelta(days=6 - i) for i in range(7)]
    day_keys = [d.isoformat() for d in days]
    per_day = {key: 0.0 for key in day_keys}
    heat = [[0.0] * 24 for _ in range(7)]
    total = 0.0
    longest = 0.0
    recent: list[tuple[int, int, int]] = []
    active_dates: set[str] = set()
    for item in sessions or []:
        try:
            start = float(item.get("start") or 0)
            end = float(item.get("end") or start)
        except (TypeError, ValueError, AttributeError):
            continue
        if start <= 0 or end <= start:
            continue
        if end > now:
            end = now
        if end <= start:
            continue
        total += end - start
        longest = max(longest, end - start)
        active_dates.add(dt.datetime.fromtimestamp(start).date().isoformat())
        recent.append((int(start), int(end), int(end - start)))
        cur = start
        guard = 0
        while cur < end and guard < 24 * 400:
            guard += 1
            moment = dt.datetime.fromtimestamp(cur)
            hour_start = moment.replace(minute=0, second=0, microsecond=0)
            next_hour = (hour_start + dt.timedelta(hours=1)).timestamp()
            seg_end = min(end, next_hour)
            seg = seg_end - cur
            if seg <= 0:
                break
            key = moment.date().isoformat()
            if key in per_day:
                per_day[key] += seg
                try:
                    idx = day_keys.index(key)
                    heat[idx][moment.hour] += seg
                except ValueError:
                    pass
            cur = seg_end
    hour_totals = [sum(row[h] for row in heat) for h in range(24)]
    peak_hour = -1
    if any(hour_totals):
        peak_hour = max(range(24), key=lambda h: hour_totals[h])
    recent.sort(key=lambda item: item[0], reverse=True)
    return PlayTimeStats(
        today_seconds=int(per_day.get(today.isoformat(), 0.0)),
        total_seconds=int(total),
        dates=day_keys,
        last7_seconds=[int(per_day[key]) for key in day_keys],
        heat_seconds=[[int(v) for v in row] for row in heat],
        longest_seconds=int(longest),
        peak_hour=peak_hour,
        active_days=len(active_dates),
        recent=recent[:10],
    )


class PlayTimeTracker:
    """记录游戏运行时段，崩溃最多丢失 15 秒（心跳落盘）。"""

    def __init__(self, app_root: str | None = None):
        self.path = data_file(app_root or default_app_root(), PLAYTIME_FILE)
        self._lock = threading.Lock()
        self.sessions: list[dict] = self._load()
        self._open_index: int | None = None
        for i in range(len(self.sessions) - 1, -1, -1):
            if self.sessions[i].get("open"):
                self._open_index = i
                break
        self._last_save = time.time()

    def _load(self) -> list[dict]:
        try:
            with open(self.path, "r", encoding="utf-8") as fh:
                root = json.load(fh)
            sessions = root.get("sessions") if isinstance(root, dict) else root
            if isinstance(sessions, list):
                return [s for s in sessions if isinstance(s, dict)]
        except Exception:
            pass
        return []

    def _save(self) -> None:
        try:
            # 只保留最近 4000 条记录，避免文件无限增长
            if len(self.sessions) > 4000:
                self.sessions = self.sessions[-4000:]
                self._open_index = len(self.sessions) - 1 if self._open_index is not None else None
            _atomic_write_json(self.path, {"sessions": self.sessions})
        except OSError:
            pass

    def update(self, running: bool, now: float | None = None) -> tuple[bool, bool]:
        now = time.time() if now is None else now
        with self._lock:
            started = stopped = False
            if running:
                if self._open_index is None:
                    self.sessions.append({"start": int(now), "end": int(now), "open": True})
                    self._open_index = len(self.sessions) - 1
                    self._save()
                    self._last_save = now
                    started = True
                else:
                    self.sessions[self._open_index]["end"] = int(now)
                    if now - self._last_save >= 15:
                        self._save()
                        self._last_save = now
            else:
                if self._open_index is not None:
                    self.sessions[self._open_index]["end"] = int(now)
                    self.sessions[self._open_index]["open"] = False
                    self._open_index = None
                    self._save()
                    self._last_save = now
                    stopped = True
            return started, stopped

    def stats(self, now: float | None = None) -> PlayTimeStats:
        with self._lock:
            snapshot = [dict(s) for s in self.sessions]
        return analyze_sessions(snapshot, now=now)


# --------------------------------------------------------------------------- 库街区基础
def _form(pairs) -> str:
    return urllib.parse.urlencode([(str(k), "" if v is None else str(v)) for k, v in pairs])


def _post_json(url: str, headers: dict, body_pairs, timeout: float = 20.0) -> dict:
    data = _form(body_pairs).encode("utf-8")
    req_headers = {"Accept": "application/json, text/plain, */*", "Content-Type": "application/x-www-form-urlencoded"}
    req_headers.update(headers)
    req = urllib.request.Request(url, data=data, headers=req_headers, method="POST")
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read()
            status = getattr(resp, "status", 200)
    except urllib.error.HTTPError as exc:
        raw = exc.read() or b""
        status = exc.code
    except Exception as exc:  # noqa: BLE001
        raise KuroException("网络请求失败：" + str(exc)) from exc
    text = raw.decode("utf-8", errors="replace").strip()
    try:
        parsed = json.loads(text)
    except ValueError as exc:
        raise KuroException("接口返回无法解析（HTTP {}）".format(status)) from exc
    if not isinstance(parsed, dict):
        raise KuroException("接口返回格式异常")
    if parsed.get("geeTest"):
        raise KuroException("触发库街区风控（极验验证），请稍后再试")
    return parsed


def _device_headers(account: dict | None) -> dict:
    headers = {
        "Accept-Language": "zh-CN,zh;q=0.9,en-US;q=0.8,en;q=0.7",
        "source": (account or {}).get("source") or "android",
        "devCode": (account or {}).get("deviceId") or "",
        "version": "3.1.2",
        "versionCode": "30102",
        "lang": "zh-Hans",
        "countryCode": "CN",
        "channelId": "8",
        "User-Agent": "okhttp/3.11.0",
    }
    if account and account.get("token"):
        headers["token"] = account["token"]
    return headers


# --------------------------------------------------------------------------- 库街区账号存储
class KuroStore:
    def __init__(self, app_root: str | None = None):
        self.path = data_file(app_root or default_app_root(), KURO_ACCOUNTS_FILE)
        self.accounts: list[dict] = self._load()

    def _load(self) -> list[dict]:
        try:
            with open(self.path, "r", encoding="utf-8") as fh:
                root = json.load(fh)
            if isinstance(root, list):
                return [a for a in root if isinstance(a, dict) and a.get("token")]
        except Exception:
            pass
        return []

    def save(self) -> None:
        _atomic_write_json(self.path, self.accounts)

    @staticmethod
    def token_id(token: str) -> str:
        return hashlib.md5(token.encode("utf-8")).hexdigest()[:12]

    def find(self, account_id: str) -> dict | None:
        return next((a for a in self.accounts if a.get("id") == account_id), None)

    def add(self, token: str, label: str = "", source: str = "android", device_id: str = "") -> dict:
        token = (token or "").strip()
        if not token:
            raise KuroException("登录状态无效，请重新登录")
        account_id = self.token_id(token)
        account = self.find(account_id)
        if account is None:
            account = {
                "id": account_id,
                "token": token,
                "deviceId": device_id or uuid.uuid4().hex,
                "label": (label or "").strip(),
                "userId": "",
                "roles": [],
                "source": source or "android",
            }
            self.accounts.append(account)
        else:
            if label.strip():
                account["label"] = label.strip()
            if device_id:
                account["deviceId"] = device_id
            account["source"] = source or account.get("source") or "android"
        return account

    def remove(self, account_id: str) -> None:
        self.accounts = [a for a in self.accounts if a.get("id") != account_id]
        self.save()


def kuro_fetch_roles(account: dict) -> list[dict]:
    env = _post_json(
        KURO_BASE + "/gamer/role/list", _device_headers(account), [("gameId", "3")]
    )
    code = env.get("code")
    if code != 200:
        raise KuroException("获取角色列表失败：{}（code={}）".format(env.get("msg") or "", code))
    data = env.get("data")
    roles = [r for r in (data or []) if isinstance(r, dict) and r.get("roleId")]
    if not roles:
        raise KuroException("该 token 下没有找到鸣潮角色")
    return roles


def _app_login_headers(device_id: str) -> dict:
    """换取库街区 App（android）登录态所用的请求头。"""
    return {
        "Accept-Language": "zh-CN,zh;q=0.9,en-US;q=0.8,en;q=0.7",
        "osVersion": "Android",
        "devCode": device_id,
        "distinct_id": uuid.uuid4().hex,
        "countryCode": "CN",
        "model": "23127PN0CC",
        "source": "android",
        "lang": "zh-Hans",
        "version": "3.1.2",
        "versionCode": "30102",
        "channelId": "2",
        "User-Agent": "okhttp/3.11.0",
    }


def kuro_app_login_sms(mobile: str, code: str) -> dict:
    """用手机验证码向库街区换取 App（android）登录态，可访问角色数据/深塔/签到。"""
    mobile = (mobile or "").strip()
    code = (code or "").strip()
    if not KURO_MOBILE_RE.match(mobile):
        raise KuroException("请输入正确的 11 位手机号")
    if not KURO_CODE_RE.match(code):
        raise KuroException("请输入短信里的数字验证码")
    device_id = uuid.uuid4().hex
    env = _post_json(
        KURO_BASE + "/user/sdkLogin",
        _app_login_headers(device_id),
        [("mobile", mobile), ("code", code), ("devCode", device_id), ("gameList", "")],
    )
    if str(env.get("code")) != "200":
        raise KuroException(str(env.get("msg") or "换取 App 登录态失败（code={}）".format(env.get("code"))))
    data = env.get("data") if isinstance(env.get("data"), dict) else {}
    token = str(data.get("token") or data.get("accessToken") or env.get("token") or "")
    if not token:
        raise KuroException("库街区未返回 App 登录态，请重试")
    return {"token": token, "userId": str(data.get("userId") or ""), "deviceId": device_id}


def parse_kuro_login_payload(text: str) -> tuple[str, str] | None:
    """解析库街区官方网页登录提交的 mobile / code（支持表单与 JSON）。"""
    text = (text or "").strip()
    if not text:
        return None
    mobile = code = ""
    if text.startswith("{"):
        try:
            data = json.loads(text)
        except ValueError:
            data = None
        if isinstance(data, dict):
            mobile = str(data.get("mobile") or data.get("phone") or "")
            code = str(data.get("code") or data.get("verifyCode") or "")
    else:
        values = urllib.parse.parse_qs(text, keep_blank_values=True)
        mobile = (values.get("mobile") or values.get("phone") or [""])[0]
        code = (values.get("code") or values.get("verifyCode") or [""])[0]
    mobile = mobile.strip()
    code = code.strip()
    if KURO_MOBILE_RE.match(mobile) and KURO_CODE_RE.match(code):
        return mobile, code
    return None


def kuro_login_complete(store: KuroStore, token: str, source: str = "android",
                        device_id: str = "", label: str = "") -> dict:
    """登录拿到 token 后校验角色并写入本机账号列表（同账号重复登录会更新原记录）。"""
    token = (token or "").strip()
    if not token:
        raise KuroException("登录状态无效，请重新登录")
    source = source or "android"
    device_id = (device_id or "").strip() or uuid.uuid4().hex
    label = (label or "").strip()
    probe = {
        "id": KuroStore.token_id(token),
        "token": token,
        "deviceId": device_id,
        "label": label,
        "source": source,
    }
    roles = kuro_fetch_roles(probe)
    user_id = str(roles[0].get("userId") or "")
    existing = store.find(probe["id"])
    if existing is None and user_id:
        existing = next((a for a in store.accounts if str(a.get("userId") or "") == user_id), None)
    if existing is None:
        account = store.add(token, label, source=source, device_id=device_id)
    else:
        existing["token"] = token
        existing["deviceId"] = device_id
        existing["source"] = source
        if label:
            existing["label"] = label
        account = existing
    account["roles"] = roles
    account["userId"] = user_id or str(account.get("userId") or "")
    if not account.get("label"):
        names = [str(r.get("roleName") or "") for r in roles if r.get("roleName")]
        account["label"] = "/".join(names[:2]) if names else "库街区账号"
    store.save()
    return account


def kuro_refresh_account(store: KuroStore, account: dict) -> dict:
    roles = kuro_fetch_roles(account)
    account["roles"] = roles
    account["userId"] = str(roles[0].get("userId") or account.get("userId") or "")
    if not account.get("label"):
        names = [str(r.get("roleName") or "") for r in roles if r.get("roleName")]
        account["label"] = "/".join(names[:2]) if names else "库街区账号"
    store.save()
    return account


def kuro_sign_account(account: dict, log=None) -> list[str]:
    roles = account.get("roles") or kuro_fetch_roles(account)
    results: list[str] = []
    month = "{:02d}".format(dt.date.today().month)
    for role in roles:
        name = str(role.get("roleName") or "未知角色")
        try:
            env = _post_json(
                KURO_BASE + "/encourage/signIn/v2",
                _device_headers(account),
                [
                    ("gameId", str(role.get("gameId") or 3)),
                    ("serverId", role.get("serverId") or ""),
                    ("roleId", role.get("roleId") or ""),
                    ("userId", role.get("userId") or account.get("userId") or ""),
                    ("reqMonth", month),
                ],
            )
            code = env.get("code")
            msg = str(env.get("msg") or "")
            if code == 0:
                line = "{}：签到成功 {}".format(name, msg).strip()
            elif code == 1511:
                line = "{}：今日已签到 {}".format(name, msg).strip()
            else:
                line = "{}：签到失败 code={} {}".format(name, code, msg).strip()
        except Exception as exc:  # noqa: BLE001
            line = "{}：签到异常 {}".format(name, exc)
        results.append(line)
        if log:
            log(line)
    return results


# --------------------------------------------------------------------------- 库街区官方网页验证码登录
_EDGE_RELATIVE_PATHS = (
    r"Microsoft\Edge\Application\msedge.exe",
)
_JS_LOGIN_STATE = (
    "(()=>{try{return JSON.stringify({t:localStorage.getItem('auth_token')||'',"
    "a:localStorage.getItem('auth')||'',d:localStorage.getItem('dc')||''});}"
    "catch(e){return '';}})()"
)
_JS_OPEN_LOGIN = (
    "(()=>{try{if(document.querySelector('input[placeholder*=\"手机\"]'))return 'dialog';"
    "const b=[...document.querySelectorAll('button')].find(x=>x.textContent.trim().includes('立即登录'));"
    "if(b){b.click();return 'clicked';}return 'waiting';}catch(e){return 'waiting';}})()"
)


def _browser_in_application_dir(app_dir: str, exe_name: str) -> str | None:
    """兼容 Chromium 浏览器安装在 Application\\<版本>\\<exe> 的情况。"""
    direct = os.path.join(app_dir, exe_name)
    if os.path.isfile(direct):
        return direct
    if not os.path.isdir(app_dir):
        return None
    versioned = []
    try:
        names = os.listdir(app_dir)
    except OSError:
        names = []
    for name in names:
        candidate = os.path.join(app_dir, name, exe_name)
        if not os.path.isfile(candidate):
            continue
        parts = tuple(int(p) for p in name.split(".") if p.isdigit())
        versioned.append((parts, candidate))
    if not versioned:
        return None
    versioned.sort(key=lambda item: item[0])
    return versioned[-1][1]


def find_login_browser() -> str | None:
    """查找可用于官方网页登录的 Chromium 浏览器（Edge / Chrome）。"""
    roots = (
        ("PROGRAMFILES(X86)", "PROGRAMFILES", "LOCALAPPDATA"),
        ("PROGRAMFILES", "PROGRAMFILES(X86)", "LOCALAPPDATA"),
    )
    for env_names, folder, exe_name in (
        (roots[0], ("Microsoft", "Edge", "Application"), "msedge.exe"),
        (roots[1], ("Google", "Chrome", "Application"), "chrome.exe"),
    ):
        for env_name in env_names:
            base = os.environ.get(env_name)
            if not base:
                continue
            found = _browser_in_application_dir(os.path.join(base, *folder), exe_name)
            if found:
                return found
    for command in ("msedge", "chrome"):
        found = shutil.which(command)
        if found:
            return found
    return None


def extract_kuro_web_auth(auth_token: str = "", auth_json: str = "", dev_code: str = "") -> dict | None:
    """从库街区网页 localStorage 的 auth_token / auth / dc 中提取登录态。"""
    token = (auth_token or "").strip()
    info: dict = {}
    if auth_json:
        try:
            parsed = json.loads(auth_json)
            if isinstance(parsed, dict):
                info = parsed
        except ValueError:
            info = {}
    if not token:
        token = str(info.get("token") or info.get("accessToken") or "").strip()
    if not token:
        return None
    return {
        "token": token,
        "userId": str(info.get("userId") or ""),
        "deviceId": (dev_code or "").strip() or uuid.uuid4().hex,
    }


class _CdpWebSocket:
    """最小化 Chrome DevTools Protocol WebSocket 客户端（仅标准库）。"""

    def __init__(self, url: str, timeout: float = 10.0):
        parsed = urllib.parse.urlsplit(url)
        self.sock = socket.create_connection((parsed.hostname, parsed.port), timeout=timeout)
        key = base64.b64encode(os.urandom(16)).decode("ascii")
        path = parsed.path + ("?" + parsed.query if parsed.query else "")
        request = (
            "GET {} HTTP/1.1\r\nHost: {}:{}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
            "Sec-WebSocket-Key: {}\r\nSec-WebSocket-Version: 13\r\nOrigin: http://127.0.0.1:{}\r\n\r\n"
        ).format(path, parsed.hostname, parsed.port, key, parsed.port)
        self.sock.sendall(request.encode("ascii"))
        buf = b""
        while b"\r\n\r\n" not in buf:
            chunk = self.sock.recv(4096)
            if not chunk:
                raise KuroException("无法连接登录窗口调试通道")
            buf += chunk
        head, rest = buf.split(b"\r\n\r\n", 1)
        if b" 101 " not in head.split(b"\r\n", 1)[0]:
            raise KuroException("无法连接登录窗口调试通道")
        self._buf = rest
        self._next_id = 0
        self.events: list[dict] = []

    def close(self) -> None:
        try:
            self.sock.close()
        except OSError:
            pass

    def _exact(self, size: int) -> bytes:
        while len(self._buf) < size:
            chunk = self.sock.recv(65536)
            if not chunk:
                raise KuroException("登录窗口已关闭")
            self._buf += chunk
        out, self._buf = self._buf[:size], self._buf[size:]
        return out

    def _send_frame(self, opcode: int, payload: bytes) -> None:
        header = bytearray([0x80 | (opcode & 0x0F)])
        size = len(payload)
        if size < 126:
            header.append(0x80 | size)
        elif size < 65536:
            header.append(0x80 | 126)
            header += struct.pack(">H", size)
        else:
            header.append(0x80 | 127)
            header += struct.pack(">Q", size)
        mask = os.urandom(4)
        masked = bytes(b ^ mask[i % 4] for i, b in enumerate(payload))
        self.sock.sendall(bytes(header) + mask + masked)

    def _recv_message(self) -> str:
        chunks: list[bytes] = []
        while True:
            b1, b2 = self._exact(2)
            opcode = b1 & 0x0F
            size = b2 & 0x7F
            if size == 126:
                size = struct.unpack(">H", self._exact(2))[0]
            elif size == 127:
                size = struct.unpack(">Q", self._exact(8))[0]
            mask = self._exact(4) if b2 & 0x80 else None
            payload = self._exact(size)
            if mask:
                payload = bytes(b ^ mask[i % 4] for i, b in enumerate(payload))
            if opcode == 0x9:
                self._send_frame(0xA, payload)
                continue
            if opcode == 0x8:
                raise KuroException("登录窗口已关闭")
            if opcode == 0xA:
                continue
            chunks.append(payload)
            if b1 & 0x80:
                return b"".join(chunks).decode("utf-8", "replace")

    def call(self, method: str, params: dict | None = None, timeout: float = 15.0) -> dict:
        self.sock.settimeout(timeout)
        self._next_id += 1
        message_id = self._next_id
        self._send_frame(0x1, json.dumps({"id": message_id, "method": method, "params": params or {}}).encode("utf-8"))
        while True:
            try:
                message = json.loads(self._recv_message())
            except socket.timeout as exc:
                raise KuroException("登录窗口响应超时") from exc
            if message.get("id") != message_id:
                if "method" in message:
                    self.events.append(message)
                    if len(self.events) > 200:
                        del self.events[:100]
                continue
            if message.get("error"):
                raise KuroException("登录窗口通信失败：" + str(message["error"].get("message") or message["error"]))
            return message

    def evaluate(self, expression: str):
        reply = self.call("Runtime.evaluate", {"expression": expression, "returnByValue": True})
        result = reply.get("result") or {}
        if result.get("exceptionDetails"):
            return None
        return (result.get("result") or {}).get("value")


def _cdp_json(port: int, path: str, timeout: float = 2.0):
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=timeout)
    try:
        conn.request("GET", path)
        resp = conn.getresponse()
        raw = resp.read()
    finally:
        conn.close()
    return json.loads(raw.decode("utf-8", "replace"))


def _kill_edge_profile(profile_dir: str, pid: int) -> None:
    needle = profile_dir.lower()
    try:
        import psutil

        for proc in psutil.process_iter(["pid", "cmdline"]):
            try:
                cmdline = " ".join(proc.info.get("cmdline") or [])
            except Exception:
                continue
            if needle in cmdline.lower():
                try:
                    proc.kill()
                except Exception:
                    pass
    except Exception:
        pass
    try:
        if pid:
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(pid)],
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=5)
    except Exception:
        pass


def _paused_request_post_data(request: dict) -> str:
    data = request.get("postData")
    if data:
        return str(data)
    raw = bytearray()
    for entry in request.get("postDataEntries") or []:
        encoded = entry.get("bytes") if isinstance(entry, dict) else None
        if not encoded:
            continue
        try:
            raw += base64.b64decode(encoded)
        except Exception:
            pass
    return raw.decode("utf-8", "replace")


def kuro_web_login(timeout: float = 300.0, poll_interval: float = 0.7,
                   cancel_event: threading.Event | None = None) -> dict:
    """打开库街区官方网页（Edge / Chrome 应用窗口），由用户完成手机验证码登录。

    官方网页登录提交时会被拦截，改用同一手机验证码向库街区换取 App（android）登录态，
    以便角色数据 / 深塔 / 签到都能访问。返回 {"token", "userId", "deviceId"}。
    """
    browser = find_login_browser()
    if not browser:
        raise KuroException("未找到 Microsoft Edge 或 Google Chrome，无法打开官方登录页")
    probe = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    probe.bind(("127.0.0.1", 0))
    port = probe.getsockname()[1]
    probe.close()
    profile_dir = tempfile.mkdtemp(prefix="wuwa-kuro-login-")
    args = [
        browser,
        "--app=" + KURO_WEB_LOGIN_URL,
        "--remote-debugging-port={}".format(port),
        "--remote-allow-origins=*",
        "--user-data-dir=" + profile_dir,
        "--no-first-run",
        "--no-default-browser-check",
        "--disable-sync",
        "--disable-extensions",
        "--disable-features=msEdgeFirstRunExperience,msEdgeSyncConfirmation,msEdgeSignin,msImplicitSignin",
        "--window-size=1100,780",
    ]
    proc = subprocess.Popen(args, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    deadline = time.monotonic() + max(30.0, float(timeout))
    ws: _CdpWebSocket | None = None
    try:
        target = None
        start = time.monotonic()
        while time.monotonic() - start < 25.0:
            if cancel_event is not None and cancel_event.is_set():
                raise KuroException("已取消登录")
            try:
                targets = _cdp_json(port, "/json/list")
            except Exception:
                if time.monotonic() - start > 10.0:
                    break
                time.sleep(0.25)
                continue
            pages = [t for t in targets if t.get("type") == "page" and t.get("webSocketDebuggerUrl")]
            target = next((t for t in pages if "kurobbs.com" in (t.get("url") or "")), None)
            if target is None and pages:
                target = pages[0]
            if target is not None:
                break
            time.sleep(0.25)
        if target is None:
            raise KuroException("未能打开库街区官方登录页")
        ws = _CdpWebSocket(target["webSocketDebuggerUrl"])
        try:
            ws.call("Fetch.enable", {
                "patterns": [{"urlPattern": "*api.kurobbs.com/user/sdkLogin*", "requestStage": "Request"}]
            })
        except KuroException:
            pass
        last_app_error = ""
        while time.monotonic() < deadline:
            if cancel_event is not None and cancel_event.is_set():
                raise KuroException("已取消登录")
            try:
                # 先处理被拦截的官方网页登录请求：用同一手机验证码换 App 登录态
                while ws.events:
                    event = ws.events.pop(0)
                    if event.get("method") != "Fetch.requestPaused":
                        continue
                    params = event.get("params") or {}
                    request = params.get("request") or {}
                    request_id = params.get("requestId")
                    url = str(request.get("url") or "")
                    method = str(request.get("method") or "").upper()
                    if "/user/sdkLogin" in url and method == "POST":
                        payload = parse_kuro_login_payload(_paused_request_post_data(request))
                        if payload is not None:
                            try:
                                auth = kuro_app_login_sms(payload[0], payload[1])
                            except KuroException as exc:
                                last_app_error = str(exc)
                                # 换取失败时放行给官方页面处理（例如提示验证码错误），继续等待
                                try:
                                    ws.call("Fetch.continueRequest", {"requestId": request_id})
                                except KuroException:
                                    pass
                                continue
                            try:
                                ws.call("Fetch.failRequest", {"requestId": request_id, "errorReason": "Aborted"})
                            except KuroException:
                                pass
                            return auth
                    try:
                        ws.call("Fetch.continueRequest", {"requestId": request_id})
                    except KuroException:
                        pass
                raw_state = ws.evaluate(_JS_LOGIN_STATE)
                if raw_state:
                    try:
                        state = json.loads(raw_state)
                    except ValueError:
                        state = {}
                    if isinstance(state, dict):
                        auth = extract_kuro_web_auth(state.get("t") or "", state.get("a") or "", state.get("d") or "")
                        if auth is not None:
                            if last_app_error:
                                raise KuroException("未能获取 App 登录态：" + last_app_error)
                            return auth
                ws.evaluate(_JS_OPEN_LOGIN)
            except KuroException as exc:
                if "登录窗口已关闭" in str(exc) or "未能获取 App" in str(exc):
                    raise
                raise KuroException("官方登录页连接中断，请重试") from exc
            time.sleep(poll_interval)
        raise KuroException("等待登录超时，请重新尝试")
    finally:
        if ws is not None:
            try:
                ws.call("Browser.close", timeout=1.5)
            except Exception:
                pass
            ws.close()
        _kill_edge_profile(profile_dir, proc.pid)
        for _ in range(10):
            shutil.rmtree(profile_dir, ignore_errors=True)
            if not os.path.exists(profile_dir):
                break
            time.sleep(0.15)


# --------------------------------------------------------------------------- 数据中心（角色/深塔/海墟）
class KujiequClient:
    """库街区数据中心接口客户端（角色养成 / 深塔 / 海墟 / 全息 / 地图探索）。"""

    def __init__(self, account: dict, role: dict):
        self.account = account
        self.role = role
        self.access_token = ""
        self.role_id = str(role.get("roleId") or "")
        self.user_id = str(role.get("userId") or account.get("userId") or "")

    def _token_headers(self) -> dict:
        return {
            "Accept-Language": "zh-CN,zh;q=0.9,en-US;q=0.8,en;q=0.7",
            "devCode": WEBVIEW_UA,
            "did": self.account.get("deviceId") or "",
            "source": self.account.get("source") or "android",
            "token": self.account.get("token") or "",
            "Connection": "keep-alive",
            "B-At": "",
            "User-Agent": WEBVIEW_UA,
            "Origin": "https://web-static.kurobbs.com",
            "X-Requested-With": "com.kurogame.kjq",
        }

    def _web_headers(self) -> dict:
        return {
            "Accept-Language": "zh-CN,zh;q=0.9,en-US;q=0.8,en;q=0.7",
            "User-Agent": WEBVIEW_UA,
            "did": self.account.get("deviceId") or "",
            "source": "android",
            "devCode": WEBVIEW_UA,
            "Origin": "https://web-static.kurobbs.com",
            "X-Requested-With": "com.kurogame.kjq",
            "b-at": self.access_token,
        }

    def request_access(self) -> str:
        if (self.account.get("source") or "android") != "android":
            raise KuroException("当前账号是旧版网页登录态，无法读取角色与深塔数据，请在「库街区签到」重新点击「网页验证码登录」")
        query = urllib.parse.urlencode({
            "serverId": PARAM_SERVER_ID,
            "roleId": self.role_id,
            "userId": self.user_id,
        })
        env = _post_json(KURO_BASE + "/aki/roleBox/requestToken?" + query, self._token_headers(), [])
        code = env.get("code")
        if str(code) == "10901":
            raise KuroException("当前登录态无法访问角色与深塔数据，请在「库街区签到」重新点击「网页验证码登录」")
        if str(code) == "220":
            raise KuroException("库街区登录态已过期，请在「库街区签到」重新点击「网页验证码登录」")
        data = _unwrap_json(env.get("data"))
        token = str(data.get("accessToken") or "") if isinstance(data, dict) else ""
        if not token:
            raise KuroException("换取数据中心令牌失败：{}（code={}）".format(env.get("msg") or "", code))
        self.access_token = token
        return token

    def _post(self, path: str, pairs) -> dict:
        env = _post_json(KURO_BASE + path, self._web_headers(), pairs)
        code = env.get("code")
        if code != 200 and code != 10902 and not env.get("success"):
            raise KuroException("接口 {} 返回 code={} {}".format(path.rsplit("/", 1)[-1], code, env.get("msg") or ""))
        return env

    def _data(self, path: str, pairs):
        env = self._post(path, pairs)
        return _unwrap_json(env.get("data"))

    def refresh_data(self) -> bool:
        try:
            env = _post_json(
                KURO_BASE + "/aki/roleBox/akiBox/refreshData",
                self._web_headers(),
                [("gameId", "3"), ("roleId", self.role_id), ("serverId", PARAM_SERVER_ID)],
            )
            return env.get("code") == 200
        except Exception:
            return False

    def role_list(self) -> list[dict]:
        self.refresh_data()
        data = self._data(
            "/aki/roleBox/akiBox/roleData",
            [
                ("gameId", "3"),
                ("roleId", self.role_id),
                ("serverId", PARAM_SERVER_ID),
                ("channelId", "19"),
                ("countryCode", "1"),
            ],
        )
        if isinstance(data, dict):
            rows = data.get("roleList")
            if isinstance(rows, list):
                return [r for r in rows if isinstance(r, dict)]
        return []

    def tower(self):
        return self._data(
            "/aki/roleBox/akiBox/towerDataDetail",
            [("serverId", PARAM_SERVER_ID), ("roleId", self.role_id), ("gameId", "3")],
        )

    def new_tower(self):
        return self._data(
            "/aki/roleBox/akiBox/newTowerDetail",
            [("serverId", PARAM_SERVER_ID), ("roleId", self.role_id)],
        )

    def slash(self):
        return self._data(
            "/aki/roleBox/akiBox/slashDetail",
            [("gameId", "3"), ("serverId", PARAM_SERVER_ID), ("roleId", self.role_id)],
        )

    def challenge_index(self):
        return self._data(
            "/aki/roleBox/akiBox/challengeIndex",
            [
                ("gameId", "3"),
                ("roleId", self.role_id),
                ("serverId", PARAM_SERVER_ID),
                ("channelId", "19"),
                ("countryCode", "1"),
            ],
        )

    def explore_index(self):
        return self._data(
            "/aki/roleBox/akiBox/exploreIndex",
            [("gameId", "3"), ("serverId", PARAM_SERVER_ID), ("roleId", self.role_id)],
        )


def _unwrap_json(data):
    if isinstance(data, str):
        text = data.strip()
        if not text or text == "null":
            return None
        try:
            return json.loads(text)
        except ValueError:
            return None
    return data


# --------------------------------------------------------------------------- 结果格式化
def format_remaining(millis) -> str:
    try:
        ms = int(millis)
    except (TypeError, ValueError):
        return ""
    if ms <= 0:
        return "本期已结束"
    days = ms // 86400000
    hours = (ms % 86400000) // 3600000
    return "剩余 {} 天 {} 小时".format(days, hours)


def format_tower_report(tower, new_tower, slash, hologram_index, explore) -> tuple[str, str]:
    """返回（格式化文本, 赛季临期提醒文案）。"""
    lines: list[str] = []
    near_expire = ""

    def note_season(label: str, millis) -> None:
        nonlocal near_expire
        try:
            ms = int(millis)
        except (TypeError, ValueError):
            return
        if 0 < ms <= 3 * 86400000 and not near_expire:
            near_expire = "{}赛季即将结束（{}）".format(label, format_remaining(ms))

    lines.append("【逆境深塔】")
    if not isinstance(tower, dict) or not tower.get("isUnlock", True) and not tower.get("difficultyList"):
        lines.append("未解锁或本期暂无记录")
    else:
        note_season("逆境深塔", tower.get("seasonEndTime"))
        remain = format_remaining(tower.get("seasonEndTime"))
        if remain:
            lines.append("周期：" + remain)
        diffs = [d for d in (tower.get("difficultyList") or []) if isinstance(d, dict)]
        diffs.sort(key=lambda d: (0 if int(d.get("difficulty") or 0) == 3 else 1, -int(d.get("difficulty") or 0)))
        for diff in diffs:
            lines.append("  · {}：".format(diff.get("difficultyName") or "难度 {}".format(diff.get("difficulty"))))
            for area in diff.get("towerAreaList") or []:
                if not isinstance(area, dict):
                    continue
                star = area.get("star", 0)
                max_star = area.get("maxStar", 0)
                lines.append("      {}  {} / {} ★".format(area.get("areaName") or "区域", star, max_star))
                floors = [f for f in (area.get("floorList") or []) if isinstance(f, dict)]
                floors.sort(key=lambda f: int(f.get("floor") or 0))
                if floors:
                    parts = ["第{}层 {}★".format(f.get("floor"), f.get("star", 0)) for f in floors]
                    lines.append("        " + " | ".join(parts))
    lines.append("")

    lines.append("【终焉矩阵】")
    if not isinstance(new_tower, dict) or (new_tower.get("isUnlock") is False):
        lines.append("未解锁或本期暂无记录")
    else:
        note_season("终焉矩阵", new_tower.get("endTime"))
        remain = format_remaining(new_tower.get("endTime"))
        if remain:
            lines.append("周期：" + remain)
        modes = [m for m in (new_tower.get("modeDetails") or []) if isinstance(m, dict)]
        if not modes:
            lines.append("暂无通关记录")
        for mode in modes:
            name = {0: "稳态", 1: "奇点"}.get(int(mode.get("modeId") or 0), "模式 {}".format(mode.get("modeId")))
            lines.append(
                "  · {}：{} 分（已通过 {} / {}）".format(
                    name, mode.get("score", 0), mode.get("passBoss", 0), mode.get("bossCount", 0)
                )
            )
            for team in mode.get("teams") or []:
                if not isinstance(team, dict):
                    continue
                lines.append(
                    "      第{}轮  {} 分（{}/{}）".format(
                        team.get("round", 0), team.get("score", 0), team.get("passBoss", 0), team.get("bossCount", 0)
                    )
                )
    lines.append("")

    lines.append("【再生海域（海墟）】")
    if not isinstance(slash, dict):
        lines.append("未解锁或本期暂无记录")
    else:
        note_season("冥歌海墟", slash.get("seasonEndTime"))
        remain = format_remaining(slash.get("seasonEndTime"))
        if remain:
            lines.append("周期：" + remain)
        diffs = [d for d in (slash.get("difficultyList") or []) if isinstance(d, dict)]
        diffs.sort(key=lambda d: -int(d.get("difficulty") or 0))
        shown = False
        for diff in diffs:
            level = int(diff.get("difficulty") or 0)
            if level not in (1, 2):
                continue
            shown = True
            lines.append(
                "  · {}：{} / {} 分".format(
                    "无尽湍渊" if level == 2 else "再生海域", diff.get("allScore", 0), diff.get("maxScore", 0)
                )
            )
            for ch in diff.get("challengeList") or []:
                if not isinstance(ch, dict):
                    continue
                halves = []
                for half in ch.get("halfList") or []:
                    if isinstance(half, dict):
                        halves.append(str(half.get("score", 0)))
                extra = "（上/下半：" + "/".join(halves) + "）" if halves else ""
                lines.append(
                    "      第{}关 {}  {} 分 {} {}{}".format(
                        ch.get("challengeId", 0), ch.get("challengeName") or "", ch.get("score", 0),
                        ch.get("rank") or "", extra, ""
                    ).rstrip()
                )
        if not shown:
            lines.append("暂无通关记录")
    lines.append("")

    lines.append("【全息战略】")
    if not isinstance(hologram_index, dict):
        lines.append("暂无数据")
    else:
        groups = [g for g in (hologram_index.get("challengeList") or []) if isinstance(g, dict)]
        groups.sort(key=lambda g: -int(g.get("sort") or 0))
        if not groups:
            lines.append("暂无数据")
        # 同地区分组取第一个出现的 countryId，避免重复展示 boss
        seen_boss: set = set()
        for group in groups:
            country = group.get("country") or {}
            bosses = [b for b in (group.get("indexList") or []) if isinstance(b, dict)]
            bosses.sort(key=lambda b: -int(b.get("sort") or 0))
            bosses = [b for b in bosses if b.get("bossId") not in seen_boss]
            if not bosses:
                continue
            seen_boss.update(b.get("bossId") for b in bosses)
            lines.append("  · {}：".format(country.get("countryName") or "地区"))
            for boss in bosses:
                lines.append(
                    "      {}  已通关 {}/6".format(boss.get("bossName") or "BOSS", boss.get("difficulty", 0))
                )
    lines.append("")

    lines.append("【地图探索度】")
    if not isinstance(explore, dict):
        lines.append("暂无数据")
    else:
        countries = [c for c in (explore.get("exploreList") or []) if isinstance(c, dict)]
        if not countries:
            lines.append("暂无数据")
        for entry in countries:
            country = entry.get("country") or {}
            progress = str(entry.get("countryProgress") or "").strip()
            lines.append("  · {}：{}%".format(country.get("countryName") or "地区", progress or "--"))
            for area in entry.get("areaInfoList") or []:
                if not isinstance(area, dict):
                    continue
                try:
                    area_pct = float(area.get("areaProgress") or 0)
                except (TypeError, ValueError):
                    area_pct = 0.0
                lines.append("      {}  {:.1f}%".format(area.get("areaName") or "区域", area_pct))
                items = []
                for item in area.get("itemList") or []:
                    if isinstance(item, dict):
                        try:
                            item_pct = float(item.get("progress") or 0)
                        except (TypeError, ValueError):
                            item_pct = 0.0
                        items.append("{} {:.1f}%".format(item.get("name") or "探索物", item_pct))
                if items:
                    lines.append("        " + " · ".join(items))
    return "\n".join(lines).rstrip(), near_expire


def fetch_official_events(event_type: int, page_size: int = 15, game_id: int = 3) -> list[dict]:
    env = _post_json(
        KURO_BASE + "/forum/companyEvent/findEventList",
        {"source": "h5", "User-Agent": BROWSER_UA},
        [("eventType", event_type), ("gameId", game_id), ("pageSize", page_size)],
    )
    if env.get("code") != 200:
        raise KuroException("获取官方资讯失败：{}（code={}）".format(env.get("msg") or "", env.get("code")))
    data = env.get("data") or {}
    items = data.get("list") if isinstance(data, dict) else None
    result = []
    for item in items or []:
        if not isinstance(item, dict):
            continue
        shelf = item.get("shelveTime") or 0
        try:
            when = dt.datetime.fromtimestamp(int(shelf) / 1000.0).strftime("%Y-%m-%d")
        except (TypeError, ValueError, OSError):
            when = ""
        result.append({
            "postId": str(item.get("postId") or ""),
            "title": str(item.get("postTitle") or ""),
            "cover": str(item.get("coverUrl") or ""),
            "time": when,
            "url": "https://www.kurobbs.com/mc/post/" + str(item.get("postId") or ""),
        })
    return result


# --------------------------------------------------------------------------- 启动器增强：DLSS / XeSS 检测
_UPSCALER_FILES = {
    "nvngx_dlss.dll": "DLSS 超分辨率",
    "nvngx_dlssg.dll": "DLSS 帧生成",
    "nvngx_dlssd.dll": "DLSS 光线重建",
    "libxess.dll": "XeSS",
    "libxess_dx11.dll": "XeSS DX11",
    "libxess_fg.dll": "XeSS 帧生成",
    "libxell.dll": "XeLL 低延迟",
}


def detect_upscalers(game_dir: str) -> list[dict]:
    """扫描游戏目录内常见 DLSS / XeSS 运行库及版本。"""
    if not game_dir or not os.path.isdir(game_dir):
        return []
    from .native import get_file_version

    found: dict[str, dict] = {}
    scan_roots = []
    binaries = os.path.join(game_dir, "Client", "Binaries")
    if os.path.isdir(binaries):
        scan_roots.append(binaries)
    third_party = os.path.join(game_dir, "Engine", "Binaries", "ThirdParty")
    if os.path.isdir(third_party):
        scan_roots.append(third_party)
    for root in scan_roots:
        for base, dirs, files in os.walk(root):
            dirs[:] = [d for d in dirs if d.lower() not in ("content", "saved")]
            for name in files:
                key = name.lower()
                if key in _UPSCALER_FILES and key not in found:
                    path = os.path.join(base, name)
                    found[key] = {
                        "file": name,
                        "name": _UPSCALER_FILES[key],
                        "path": path,
                        "version": get_file_version(path) or "未知版本",
                        "size": os.path.getsize(path) if os.path.isfile(path) else 0,
                    }
    order = list(_UPSCALER_FILES)
    return sorted(found.values(), key=lambda item: order.index(item["file"].lower()))


# --------------------------------------------------------------------------- 深塔/海墟往期记录
TOWER_HISTORY_FILE = "tower-history.json"


def load_tower_history(app_root: str | None = None) -> list[dict]:
    path = data_file(app_root or default_app_root(), TOWER_HISTORY_FILE)
    try:
        with open(path, "r", encoding="utf-8") as fh:
            data = json.load(fh)
        if isinstance(data, list):
            return [item for item in data if isinstance(item, dict)]
    except Exception:
        pass
    return []


def _remaining_ms(value) -> int:
    try:
        ms = int(value)
        return ms if ms > 0 else 0
    except (TypeError, ValueError):
        return 0


def save_tower_history(app_root: str | None, tower, new_tower, slash) -> list[dict]:
    """把本次赛季快照合并进往期记录（按玩法 + 结束时间就近去重），返回历史列表。"""
    history = load_tower_history(app_root)
    now = dt.datetime.now()
    entries: list[dict] = []
    if isinstance(tower, dict) and (tow := tower.get("difficultyList")):
        stars = 0
        total = 0
        for diff in tow or []:
            if not isinstance(diff, dict):
                continue
            for area in diff.get("towerAreaList") or []:
                if isinstance(area, dict):
                    stars += int(area.get("star") or 0)
                    total += int(area.get("maxStar") or 0)
        entries.append({
            "mode": "逆境深塔",
            "endAt": now.timestamp() + _remaining_ms(tower.get("seasonEndTime")) / 1000.0,
            "summary": "{} / {} ★".format(stars, total),
        })
    if isinstance(new_tower, dict) and new_tower.get("modeDetails"):
        parts = []
        for mode in new_tower.get("modeDetails") or []:
            if isinstance(mode, dict):
                parts.append("{} {} 分".format({0: "稳态", 1: "奇点"}.get(int(mode.get("modeId") or 0), "模式"), mode.get("score", 0)))
        entries.append({
            "mode": "终焉矩阵",
            "endAt": now.timestamp() + _remaining_ms(new_tower.get("endTime")) / 1000.0,
            "summary": " · ".join(parts) or "暂无记录",
        })
    if isinstance(slash, dict) and slash.get("difficultyList"):
        best = []
        for diff in slash.get("difficultyList") or []:
            if isinstance(diff, dict) and int(diff.get("difficulty") or 0) in (1, 2):
                best.append("{} {} 分".format("湍渊" if int(diff.get("difficulty") or 0) == 2 else "再生", diff.get("allScore", 0)))
        entries.append({
            "mode": "再生海域",
            "endAt": now.timestamp() + _remaining_ms(slash.get("seasonEndTime")) / 1000.0,
            "summary": " · ".join(best) or "暂无记录",
        })
    changed = False
    for entry in entries:
        duplicate = False
        for old in history:
            if old.get("mode") == entry["mode"] and abs(float(old.get("endAt") or 0) - entry["endAt"]) < 3 * 86400:
                old.update(entry)
                old["updated"] = now.strftime("%Y-%m-%d %H:%M")
                duplicate = True
                break
        if not duplicate:
            entry["updated"] = now.strftime("%Y-%m-%d %H:%M")
            history.append(entry)
        changed = True
    if changed:
        history.sort(key=lambda item: float(item.get("endAt") or 0))
        history = history[-60:]
        try:
            _atomic_write_json(data_file(app_root or default_app_root(), TOWER_HISTORY_FILE), history)
        except OSError:
            pass
    return history


# --------------------------------------------------------------------------- 加密存储辅助（仅做本地混淆）
def obfuscate(text: str) -> str:
    try:
        return base64.b64encode(text.encode("utf-8")).decode("ascii")
    except Exception:
        return ""
