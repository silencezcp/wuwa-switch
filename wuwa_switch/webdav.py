"""抽卡档案 WebDAV 云同步：设置持久化、连接测试、合并同步与远端恢复。"""

from __future__ import annotations

import base64
import ctypes
import datetime as dt
import json
import os
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass, field

from . import gacha_data as gd

SETTINGS_SCHEMA = "wuwa-switch-webdav-settings"
MANIFEST_SCHEMA = "wuwa-switch-webdav-manifest"
ENTROPY = b"WuWa-Switch-webdav"
DEFAULT_TIMEOUT = 30.0
CREDENTIAL_NOTE = "坚果云：账户信息 → 安全 → 第三方应用管理 → 添加应用密码；密码经 DPAPI 加密保存在本机，不会明文写入。"
DEFAULT_STATUS = "填写配置后点「测试连接」验证；「立即同步」会先合并远端记录再上传，不会覆盖本地数据。"


class _DataBlob(ctypes.Structure):
    _fields_ = [("cbData", ctypes.c_uint32), ("pbData", ctypes.POINTER(ctypes.c_ubyte))]


def _dpapi(plain: bytes, protect: bool) -> bytes:
    crypt32 = ctypes.windll.crypt32
    kernel32 = ctypes.windll.kernel32
    fn = crypt32.CryptProtectData if protect else crypt32.CryptUnprotectData
    buf_in = ctypes.create_string_buffer(plain, len(plain))
    buf_ent = ctypes.create_string_buffer(ENTROPY, len(ENTROPY))
    inp = _DataBlob(len(plain), ctypes.cast(buf_in, ctypes.POINTER(ctypes.c_ubyte)))
    ent = _DataBlob(len(ENTROPY), ctypes.cast(buf_ent, ctypes.POINTER(ctypes.c_ubyte)))
    out = _DataBlob()
    ok = fn(ctypes.byref(inp), None, ctypes.byref(ent), None, None, 0, ctypes.byref(out))
    if not ok:
        raise OSError("DPAPI 调用失败")
    try:
        return ctypes.string_at(out.pbData, out.cbData)
    finally:
        kernel32.LocalFree(out.pbData)


def _xor(data: bytes) -> bytes:
    key = (os.environ.get("COMPUTERNAME", "") + "|" + os.environ.get("USERNAME", "")).encode("utf-8")
    return bytes(b ^ key[i % len(key)] for i, b in enumerate(data)) if key else data


def protect(plain: str) -> str:
    if not plain:
        return ""
    try:
        return "dpapi:" + base64.b64encode(_dpapi(plain.encode("utf-8"), True)).decode("ascii")
    except OSError:
        return "obf:" + base64.b64encode(_xor(plain.encode("utf-8"))).decode("ascii")


def unprotect(stored: str) -> str:
    if not stored:
        return ""
    try:
        if stored.startswith("dpapi:"):
            return _dpapi(base64.b64decode(stored[6:]), False).decode("utf-8")
        if stored.startswith("obf:"):
            return _xor(base64.b64decode(stored[4:])).decode("utf-8")
    except Exception:  # noqa: BLE001 - 凭据不可读时按空密码处理
        pass
    return ""


DEFAULT_URL = "https://dav.jianguoyun.com/dav/"


@dataclass
class WebDavSettings:
    url: str = DEFAULT_URL
    remote_dir: str = "wuwa-gacha"
    username: str = ""
    password: str = ""
    auto_sync: bool = False
    last_sync_at: str = ""
    encrypted_password: str = ""

    @property
    def is_configured(self) -> bool:
        return bool(self.url.strip() and self.username.strip() and self.password)

    def clone(self) -> "WebDavSettings":
        return WebDavSettings(self.url, self.remote_dir, self.username, self.password,
                              self.auto_sync, self.last_sync_at, self.encrypted_password)

    def should_auto_sync(self, new_records: int) -> bool:
        return self.auto_sync and self.is_configured and new_records > 0


def settings_file(gacha_root: str) -> str:
    return os.path.join(gacha_root, "webdav-settings.json")


def load_settings(gacha_root: str) -> WebDavSettings:
    result = WebDavSettings()
    path = settings_file(gacha_root)
    if not os.path.isfile(path):
        return result
    try:
        with open(path, encoding="utf-8") as fh:
            root = json.load(fh)
        if not isinstance(root, dict) or root.get("schema") != SETTINGS_SCHEMA:
            return result
        result.url = str(root.get("url") or "").strip() or DEFAULT_URL
        result.remote_dir = str(root.get("remoteDir") or "wuwa-gacha").strip() or "wuwa-gacha"
        result.username = str(root.get("username") or "")
        result.encrypted_password = str(root.get("password") or "")
        result.password = unprotect(result.encrypted_password)
        result.auto_sync = bool(root.get("autoSync"))
        result.last_sync_at = str(root.get("lastSyncAt") or "")
    except (OSError, ValueError):
        return WebDavSettings()
    return result


def save_settings(gacha_root: str, settings: WebDavSettings) -> None:
    os.makedirs(gacha_root, exist_ok=True)
    root = {
        "schema": SETTINGS_SCHEMA,
        "version": 1,
        "updatedAt": dt.datetime.now().astimezone().isoformat(timespec="seconds"),
        "url": settings.url or "",
        "remoteDir": (settings.remote_dir or "wuwa-gacha").strip() or "wuwa-gacha",
        "username": settings.username or "",
        "password": (settings.encrypted_password if not settings.password and settings.encrypted_password
                     else protect(settings.password or "")),
        "autoSync": bool(settings.auto_sync),
        "lastSyncAt": settings.last_sync_at or "",
    }
    path = settings_file(gacha_root)
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as fh:
        json.dump(root, fh, ensure_ascii=False, separators=(",", ":"))
    os.replace(tmp, path)


@dataclass
class WebDavResponse:
    status_code: int
    body: str = ""
    etag: str = ""
    last_modified: str = ""


@dataclass
class SyncResult:
    success: bool = False
    accounts_pushed: int = 0
    accounts_pulled: int = 0
    records_added: int = 0
    message: str = ""
    details: list[str] = field(default_factory=list)


def describe_http_error(code: int) -> str:
    if code == 401:
        return "认证失败（HTTP 401）：请确认用户名是注册邮箱，密码是第三方应用密码而非登录密码。"
    if code == 403:
        return "没有权限（HTTP 403）：请确认坚果云网页端已为该应用密码勾选 WebDAV 权限，且授权目录包含此处路径。"
    if code == 404:
        return "远端路径不存在（HTTP 404）。"
    if code == 405:
        return "方法不被允许（HTTP 405）。"
    if code == 507:
        return "网盘空间不足（HTTP 507）。"
    return "WebDAV 服务器返回 HTTP {}。".format(code)


class WebDavSync:
    def __init__(self, settings: WebDavSettings, store: gd.GachaStore, timeout: float = DEFAULT_TIMEOUT):
        self._s = settings
        self._store = store
        self._timeout = timeout

    def _base_url(self) -> str:
        url = (self._s.url or "").strip().rstrip("/")
        remote = (self._s.remote_dir or "").strip().strip("/")
        if urllib.parse.urlparse(remote).scheme:
            remote = "wuwa-gacha"
        return url if not remote else url + "/" + remote

    def _send(self, method: str, url: str, body: bytes | None = None,
              content_type: str | None = None) -> WebDavResponse:
        req = urllib.request.Request(url, data=body, method=method)
        if content_type:
            req.add_header("Content-Type", content_type)
        if self._s.username or self._s.password:
            token = base64.b64encode("{}:{}".format(self._s.username, self._s.password).encode("utf-8")).decode("ascii")
            req.add_header("Authorization", "Basic " + token)
        if method == "PROPFIND":
            req.add_header("Depth", "0")
        try:
            with urllib.request.urlopen(req, timeout=self._timeout) as resp:
                return WebDavResponse(resp.status, resp.read().decode("utf-8", errors="replace"),
                                      resp.headers.get("ETag", ""), resp.headers.get("Last-Modified", ""))
        except urllib.error.HTTPError as exc:
            return WebDavResponse(exc.code, exc.read().decode("utf-8", errors="replace"),
                                  exc.headers.get("ETag", ""), exc.headers.get("Last-Modified", ""))
        except urllib.error.URLError as exc:
            raise gd.GachaException("无法连接 WebDAV 服务器：" + str(exc.reason)) from exc

    @staticmethod
    def _ok(code: int) -> bool:
        return 200 <= code < 300

    def _ensure_directories(self, base_url: str) -> None:
        root = (self._s.url or "").strip().rstrip("/")
        remote = (self._s.remote_dir or "").strip().strip("/")
        if urllib.parse.urlparse(remote).scheme:
            remote = "wuwa-gacha"
        current = root
        for segment in [s for s in remote.split("/") if s]:
            current += "/" + urllib.parse.quote(segment, safe="")
            resp = self._send("MKCOL", current)
            if not self._ok(resp.status_code) and resp.status_code != 405:
                raise gd.GachaException("无法创建远端目录 " + current + "：" + describe_http_error(resp.status_code))

    def test_connection(self) -> SyncResult:
        result = SyncResult()
        try:
            base = self._base_url()
            if not base.startswith(("http://", "https://")):
                result.message = "请先填写有效的服务器地址（http:// 或 https://）。"
                return result
            resp = self._send("PROPFIND", base)
            if resp.status_code in (404, 405):
                self._ensure_directories(base)
                resp = self._send("PROPFIND", base)
            if not self._ok(resp.status_code):
                result.message = describe_http_error(resp.status_code)
                return result
            result.success = True
            result.message = "连接成功，可读写远端目录：" + base
        except gd.GachaException as exc:
            result.message = str(exc)
        except Exception as exc:  # noqa: BLE001 - 统一回传状态栏
            result.message = "连接测试失败：" + str(exc)
        return result

    def _record_url(self, uid: str) -> str:
        return self._base_url() + "/records/" + urllib.parse.quote(uid, safe="") + ".json"

    def _manifest_url(self) -> str:
        return self._base_url() + "/manifest.json"

    def _get_text(self, url: str) -> str:
        resp = self._send("GET", url)
        if resp.status_code == 404:
            return ""
        if not self._ok(resp.status_code):
            raise gd.GachaException("读取 " + url + " 失败：" + describe_http_error(resp.status_code))
        return resp.body

    @staticmethod
    def _parse_manifest(text: str) -> list[str]:
        if not (text or "").strip():
            return []
        try:
            root = json.loads(text)
        except ValueError as exc:
            raise gd.GachaException("远端清单无法解析。") from exc
        if not isinstance(root, dict):
            return []
        out = []
        for item in root.get("accounts") or []:
            if isinstance(item, dict):
                uid = str(item.get("uid") or "")
                if uid and uid not in out:
                    out.append(uid)
        return out

    def _ensure_collection(self, url: str) -> None:
        resp = self._send("MKCOL", url)
        if not self._ok(resp.status_code) and resp.status_code != 405:
            self._ensure_directories(self._base_url())
            resp = self._send("MKCOL", url)
            if not self._ok(resp.status_code) and resp.status_code != 405:
                raise gd.GachaException("无法创建远端 records 目录：" + describe_http_error(resp.status_code))

    @staticmethod
    def _native_export(account: gd.GachaAccount) -> dict:
        payload = {"uid": account.uid, "region": account.region or gd.region_from_uid(account.uid)}
        for rec in account.records:
            try:
                pool = int(rec.pool_id)
            except ValueError:
                continue
            payload.setdefault(str(pool), []).append({
                "poolId": rec.pool_id, "poolName": rec.pool_name or "", "resourceId": rec.resource_id,
                "qualityLevel": rec.quality, "resourceType": rec.resource_type or "",
                "name": rec.name or "", "count": rec.count, "time": rec.time,
            })
        return payload

    def _write_manifest(self, archive: gd.GachaArchive) -> None:
        root = {
            "schema": MANIFEST_SCHEMA,
            "version": 1,
            "updatedAt": dt.datetime.now().astimezone().isoformat(timespec="seconds"),
            "app": "WuWa Switch",
            "accounts": [{
                "uid": a.uid,
                "records": len(a.records),
                "file": "records/" + urllib.parse.quote(a.uid, safe="") + ".json",
            } for a in sorted(archive.accounts, key=lambda a: a.uid)],
        }
        data = json.dumps(root, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        resp = self._send("PUT", self._manifest_url(), data, "application/json; charset=utf-8")
        if not self._ok(resp.status_code):
            raise gd.GachaException("上传 manifest.json 失败：" + describe_http_error(resp.status_code))

    def sync(self) -> SyncResult:
        result = SyncResult()
        try:
            base = self._base_url()
            self._ensure_directories(base)
            uids = self._parse_manifest(self._get_text(self._manifest_url()))
            added = 0
            for uid in uids:
                text = self._get_text(self._record_url(uid))
                if not text:
                    result.details.append("{}：远端文件为空，已跳过".format(gd.mask_uid(uid)))
                    continue
                got, inc, _ = gd.import_json(self._store, text)
                added += inc
                result.accounts_pulled += 1
                result.details.append("{}：远端 {} 条，新增 {} 条".format(gd.mask_uid(uid), got, inc))
            result.records_added = added
            archive = self._store.load()
            self._ensure_collection(base + "/records")
            for account in sorted(archive.accounts, key=lambda a: a.uid):
                data = json.dumps(self._native_export(account), ensure_ascii=False, separators=(",", ":")).encode("utf-8")
                put = self._send("PUT", self._record_url(account.uid), data, "application/json; charset=utf-8")
                if not self._ok(put.status_code):
                    raise gd.GachaException("上传 {} 失败：{}".format(gd.mask_uid(account.uid),
                                                                    describe_http_error(put.status_code)))
                result.accounts_pushed += 1
            self._write_manifest(archive)
            result.success = True
            result.message = "同步完成：拉取 {} 个账号，本地新增 {} 条记录，上传 {} 个账号。".format(
                result.accounts_pulled, added, result.accounts_pushed)
        except gd.GachaException as exc:
            result.message = str(exc)
        except Exception as exc:  # noqa: BLE001
            result.message = "WebDAV 同步失败：" + str(exc)
        return result

    def restore(self) -> SyncResult:
        result = SyncResult()
        try:
            manifest = self._get_text(self._manifest_url())
            if not manifest:
                result.message = "远端没有可恢复的抽卡档案（manifest.json 不存在）。"
                return result
            uids = self._parse_manifest(manifest)
            if not uids:
                result.message = "远端档案中没有账号记录。"
                return result
            added = 0
            for uid in uids:
                text = self._get_text(self._record_url(uid))
                if not text:
                    continue
                _, inc, _ = gd.import_json(self._store, text)
                added += inc
                result.accounts_pulled += 1
                result.details.append("{}：新增 {} 条".format(gd.mask_uid(uid), inc))
            result.records_added = added
            result.success = True
            result.message = "恢复完成：从远端读取 {} 个账号，本地新增 {} 条记录（原有记录已保留）。".format(
                result.accounts_pulled, added)
        except gd.GachaException as exc:
            result.message = str(exc)
        except Exception as exc:  # noqa: BLE001
            result.message = "WebDAV 恢复失败：" + str(exc)
        return result
