"""Publish the PyAppify build artifacts as a Gitee Release matching VERSION.

用法：
    python tools/publish_release.py            上传 dist/WuWa-Switch-Setup.exe 与便携包
    python tools/publish_release.py --if-ready 仅在当前 VERSION 的产物已生成时上传（供 git 钩子使用）
"""
from __future__ import annotations

import argparse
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


def request(url: str, method: str = "GET", data: bytes | None = None, headers: dict | None = None):
    req = urllib.request.Request(url, data=data, headers=headers or {}, method=method)
    with urllib.request.urlopen(req, timeout=600) as resp:
        payload = resp.read().decode("utf-8")
        return json.loads(payload) if payload else {}


def multipart(token: str, file_path: Path) -> tuple[bytes, str]:
    boundary = "----WuWaRelease" + uuid.uuid4().hex
    name = file_path.name
    body = bytearray()
    body.extend(("--" + boundary + "\r\n").encode())
    body.extend(('Content-Disposition: form-data; name="access_token"\r\n\r\n' + token + "\r\n").encode())
    body.extend(("--" + boundary + "\r\n").encode())
    body.extend(('Content-Disposition: form-data; name="file"; filename="' + name + '"\r\n').encode())
    body.extend(b"Content-Type: application/octet-stream\r\n\r\n")
    with open(file_path, "rb") as handle:
        while True:
            chunk = handle.read(1024 * 1024)
            if not chunk:
                break
            body.extend(chunk)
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


def read_version() -> str:
    return (ROOT / "VERSION").read_text(encoding="utf-8").strip()


def asset_paths(version: str) -> list[Path]:
    # 单独启动器 exe 不再上传：Setup.exe 与便携包均已内嵌 WuWa-Switch.exe
    return [
        ROOT / "dist" / "WuWa-Switch-Setup.exe",
        ROOT / "dist" / ("WuWa-Switch-" + version + "-portable.zip"),
    ]


def release_notes(version: str) -> str:
    """从 CHANGELOG.zh-CN.md 中提取当前版本的条目作为发行说明。"""
    changelog = ROOT / "CHANGELOG.zh-CN.md"
    notes: list[str] = []
    try:
        lines = changelog.read_text(encoding="utf-8").splitlines()
    except OSError:
        return "WuWa Switch " + version + " 自动发布。"
    inside = False
    for line in lines:
        stripped = line.strip()
        if stripped.startswith("## "):
            if inside:
                break
            title = stripped[3:].strip()
            if title.lower().startswith("v" + version.lower()) or title.startswith(version):
                inside = True
            continue
        if inside and stripped.startswith("- "):
            notes.append(stripped[2:].strip())
    if not notes:
        return "WuWa Switch " + version + " 自动发布。"
    return "\n".join("- " + note for note in notes)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--if-ready", action="store_true", help="产物未生成时直接跳过")
    args = parser.parse_args()

    version = read_version()
    tag = "v" + version
    assets = asset_paths(version)
    missing = [path for path in assets if not path.is_file()]
    if missing:
        if args.if_ready:
            print("[release] 当前版本 " + version + " 的打包产物尚未生成，跳过上传。")
            return 0
        for path in missing:
            print("[release] missing", path)
        return 1

    token = load_token()
    if not token:
        print("[release] GITEE_TOKEN 未设置，跳过发行版上传。")
        return 0

    encoded_token = urllib.parse.quote(token)
    notes = release_notes(version)
    releases = request(API + "/releases?access_token=" + encoded_token + "&per_page=100")
    release = next((r for r in releases if str(r.get("tag_name", "")).lower() == tag.lower()), None)
    if release is None:
        payload = {
            "access_token": token,
            "tag_name": tag,
            "name": "鸣潮 · 双服切换台 " + version,
            "body": notes,
            "target_commitish": "main",
            "prerelease": False,
        }
        data = json.dumps(payload).encode("utf-8")
        release = request(API + "/releases", "POST", data, {"Content-Type": "application/json"})
        print("[release] created", tag)
    else:
        print("[release] updated", tag)
        payload = {
            "access_token": token,
            "tag_name": tag,
            "name": "鸣潮 · 双服切换台 " + version,
            "body": notes,
            "prerelease": False,
        }
        data = json.dumps(payload).encode("utf-8")
        try:
            request(API + "/releases/" + str(release["id"]), "PATCH", data, {"Content-Type": "application/json"})
        except Exception as exc:  # noqa: BLE001 - 更新说明失败不影响附件上传
            print("[release] update note warning:", exc)

    rid = release["id"]
    attach_url = API + "/releases/" + str(rid) + "/attach_files?access_token=" + encoded_token
    attached = request(attach_url)
    existing: dict[str, list[int]] = {}
    for item in attached if isinstance(attached, list) else []:
        if item.get("id") is not None and item.get("name"):
            existing.setdefault(item["name"], []).append(item["id"])
    for path in assets:
        for old_id in existing.get(path.name, []):
            try:
                request(
                    API + "/releases/" + str(rid) + "/attach_files/" + str(old_id)
                    + "?access_token=" + encoded_token,
                    "DELETE",
                )
            except Exception as exc:  # noqa: BLE001
                print("[release] delete old asset warning:", exc)
        data, content_type = multipart(token, path)
        result = request(
            API + "/releases/" + str(rid) + "/attach_files",
            "POST",
            data,
            {"Content-Type": content_type, "Content-Length": str(len(data))},
        )
        print("[release] uploaded", path.name, "->", result.get("browser_download_url", ""))
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except urllib.error.HTTPError as err:
        print("[release] HTTP", err.code, err.read().decode("utf-8", "replace")[:300])
        sys.exit(1)
    except Exception as err:  # noqa: BLE001
        print("[release] error:", err)
        sys.exit(1)
