"""Publish the built executables as a Gitee Release matching VERSION."""
from __future__ import annotations

import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OWNER = "silence95"
REPO = "WuWa-Switch"
API = "https://gitee.com/api/v5/repos/" + OWNER + "/" + REPO
ASSETS = ["dist/WuWaSwitch.exe", "dist/WuWaCli.exe"]


def request(url: str, method: str = "GET", data: bytes | None = None, headers: dict | None = None):
    req = urllib.request.Request(url, data=data, headers=headers or {}, method=method)
    with urllib.request.urlopen(req, timeout=300) as resp:
        return json.loads(resp.read().decode("utf-8") or "{}")


def multipart(token: str, file_path: Path) -> tuple[bytes, str]:
    boundary = "----WuWaRelease" + uuid.uuid4().hex
    name = file_path.name
    body = bytearray()
    body.extend(("--" + boundary + "\r\n").encode())
    body.extend(('Content-Disposition: form-data; name="access_token"\r\n\r\n' + token + "\r\n").encode())
    body.extend(("--" + boundary + "\r\n").encode())
    body.extend(('Content-Disposition: form-data; name="file"; filename="' + name + '"\r\n').encode())
    body.extend(b"Content-Type: application/octet-stream\r\n\r\n")
    body.extend(file_path.read_bytes())
    body.extend(("\r\n--" + boundary + "--\r\n").encode())
    return bytes(body), "multipart/form-data; boundary=" + boundary


def load_token() -> str:
    token = os.environ.get("GITEE_TOKEN", "").strip()
    if token:
        return token
    if os.name == "nt":
        try:
            import winreg
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, "Environment") as key:
                token, _ = winreg.QueryValueEx(key, "GITEE_TOKEN")
                return str(token).strip()
        except OSError:
            pass
    return ""


def main() -> int:
    token = load_token()
    if not token:
        print("[release] GITEE_TOKEN 未设置，跳过发行版上传。")
        return 0
    version = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
    tag = "v" + version
    encoded_token = urllib.parse.quote(token)

    releases = request(API + "/releases?access_token=" + encoded_token)
    release = next((r for r in releases if str(r.get("tag_name", "")).lower() == tag.lower()), None)
    if release is None:
        payload = {
            "access_token": token,
            "tag_name": tag,
            "name": "鸣潮 · 双服切换台 " + version,
            "body": "WuWa Switch " + version + " 自动发布。",
            "target_commitish": "main",
            "prerelease": False,
        }
        data = json.dumps(payload).encode("utf-8")
        release = request(API + "/releases", "POST", data, {"Content-Type": "application/json"})
        print("[release] created", tag)
    else:
        print("[release] updated", tag)

    rid = release["id"]
    attach_url = API + "/releases/" + str(rid) + "/attach_files?access_token=" + encoded_token
    attached = request(attach_url)
    existing: dict[str, list[int]] = {}
    for a in attached if isinstance(attached, list) else []:
        if a.get("id") is not None and a.get("name"):
            existing.setdefault(a["name"], []).append(a["id"])
    for rel in ASSETS:
        path = ROOT / rel
        if not path.exists():
            print("[release] missing", path)
            continue
        for old_id in existing.get(path.name, []):
            try:
                request(API + "/releases/" + str(rid) + "/attach_files/" + str(old_id) +
                        "?access_token=" + encoded_token, "DELETE")
            except Exception as exc:
                print("[release] delete old asset warning:", exc)
        data, content_type = multipart(token, path)
        result = request(API + "/releases/" + str(rid) + "/attach_files", "POST", data,
                         {"Content-Type": content_type, "Content-Length": str(len(data))})
        print("[release] uploaded", path.name, "->", result.get("browser_download_url", ""))
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except urllib.error.HTTPError as err:
        print("[release] HTTP", err.code, err.read().decode("utf-8", "replace")[:300])
        sys.exit(1)
    except Exception as err:
        print("[release] error:", err)
        sys.exit(1)
